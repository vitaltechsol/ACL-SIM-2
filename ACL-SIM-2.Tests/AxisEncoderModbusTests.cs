using ACL_SIM_2.Services.Hardware;
using EasyModbus;

namespace ACL_SIM_2.Tests;

/// <summary>
/// Reads the encoder through a real in-process Modbus TCP server (EasyModbus ModbusServer) on localhost.
/// Feedback position = Dn011/Dn012 at registers 379/380 (low/high, base 10000).
/// </summary>
public class AxisEncoderModbusTests : IDisposable
{
    private readonly ModbusServer _server = new ModbusServer();
    private readonly ModbusClient _client;
    private readonly AxisEncoder _encoder;
    private static int _nextPort = 15020;

    // AxisEncoder reads in the background on the same connection; like production code,
    // every direct read must hold the shared Modbus lock or replies can interleave.
    private readonly object _lock = new object();
    private T Locked<T>(Func<T> read) { lock (_lock) return read(); }

    public AxisEncoderModbusTests()
    {
        var port = Interlocked.Increment(ref _nextPort);
        _server.Port = port;
        _server.Listen();
        _client = new ModbusClient("127.0.0.1", port);
        _client.Connect();
        _encoder = new AxisEncoder(_client, "Test", () => false, _lock, 10000); // slow poll: tests call Read directly
    }

    public void Dispose()
    {
        _encoder.Dispose();
        try { _client.Disconnect(); } catch { }
        _server.StopListening();
    }

    // EasyModbus server holdingRegisters is 1-based: address N lives at localArray[N + 1].
    private void SetFeedback(int low, int high)
    {
        _server.holdingRegisters[379 + 1] = (short)low;
        _server.holdingRegisters[380 + 1] = (short)high;
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1234, 0, 1234)]
    [InlineData(5678, 3, 35678)]
    public void ReadFeedbackPosition_PositiveValues_UseBase10000(int low, int high, int expected)
    {
        SetFeedback(low, high);
        Assert.Equal(expected, Locked(_encoder.ReadFeedbackPosition));
    }

    [Fact]
    public async Task HasResponded_BecomesTrue_OnceTheDriverAnswers()
    {
        for (var i = 0; i < 40 && !_encoder.HasResponded; i++)
            await Task.Delay(50);
        Assert.True(_encoder.HasResponded);
    }

    [Fact]
    public async Task OfflineForManyAttempts_IsRaisedOnce_ThenRecovered()
    {
        _encoder.Dispose(); // this test polls fast, on its own
        using var encoder = new AxisEncoder(_client, "Roll", () => false, _lock, pollIntervalMs: 10);
        var errors = new List<string>();
        var recovered = new List<string>();
        encoder.ErrorOccurred += m => { lock (errors) errors.Add(m); };
        encoder.Recovered += m => { lock (errors) recovered.Add(m); };
        async Task WaitAsync(Func<bool> condition)
        {
            for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(20);
            Assert.True(condition());
        }
        await WaitAsync(() => encoder.HasResponded);

        var port = _client.Port;
        lock (_lock)
        {
            _client.Disconnect();
            _client.Port = 1; // nothing listens there
        }
        await Task.Delay(3500); // several attempts (each fails after about a second)
        lock (_lock) _client.Port = port;
        await WaitAsync(() => { lock (errors) return recovered.Count > 0; });

        lock (errors)
        {
            Assert.NotEmpty(errors);
            Assert.Equal(errors.Distinct(), errors); // each once
            Assert.Contains("[Roll] Motor driver answers again", Assert.Single(recovered));
        }
    }

    [Fact]
    public void ReadPositionDeviation_IsSignedSingleRegister()
    {
        _server.holdingRegisters[371 + 1] = -250;
        Assert.Equal(-250, Locked(_encoder.ReadPositionDeviation));
    }

    /// <summary>
    /// The drive's accumulated position is signed (centre can be anywhere, the control moves both ways).
    /// -2500 in base-10000 notation is high=-1, low=7500. EasyModbus returns signed values, so this
    /// decodes correctly (verified; not a bug).
    /// </summary>
    [Fact]
    public void ReadFeedbackPosition_NegativeValue_IsDecodedAsNegative()
    {
        SetFeedback(low: 7500, high: -1);
        Assert.Equal(-2500, Locked(_encoder.ReadFeedbackPosition));
    }
}
