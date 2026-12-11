using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Hardware;
using EasyModbus;

namespace ACL_SIM_2.Tests;

/// <summary>
/// <see cref="AxisManager"/> with a real <see cref="AxisEncoder"/> against an in-process Modbus TCP server, set up as in
/// the app: the client is not connected yet when the axis is created (the encoder's read loop connects it).
/// EasyModbus server registers are 1-based: address N lives at holdingRegisters[N + 1].
/// </summary>
public class AxisManagerModbusTests : IDisposable
{
    private const int MotorResponse = 37;
    private const int SelfCenteringSpeed = 40;

    private static int _nextPort = 15500;
    private readonly int _port = Interlocked.Increment(ref _nextPort);
    private readonly ModbusServer _server = new();
    private readonly ModbusClient _client;
    private readonly object _modbusLock = new();
    private readonly List<string> _errors = new();
    private readonly List<int> _forwardTorqueWrites = new(); // every value seen in the forward torque register (Pn008)
    private readonly AxisEncoder _encoder;
    private readonly AxisManager _manager;

    public AxisManagerModbusTests()
    {
        _server.Port = _port;
        _server.Listen();
        _server.HoldingRegistersChanged += (_, _) => { lock (_forwardTorqueWrites) _forwardTorqueWrites.Add(Register(8)); };
        _client = new ModbusClient("127.0.0.1", _port); // not connected: like StartAxis
        var modbusLock = _modbusLock;
        _encoder = new AxisEncoder(_client, "Tiller", () => false, modbusLock, pollIntervalMs: 20);
        _encoder.ErrorOccurred += m => { lock (_errors) _errors.Add(m); };
        var settings = new AxisSettings
        {
            RS485Ip = "127.0.0.1", DriverId = 1, Enabled = true,
            MotorResponse = MotorResponse, SelfCenteringSpeed = SelfCenteringSpeed,
            MinTorquePercent = 10, MaxTorquePercent = 40, MovingTorquePercentage = 50,
            FullLeftPosition = -10000, FullRightPosition = 10000,
        };
        _manager = new AxisManager("Tiller", new Axis("Tiller", settings), observer: null, _client, modbusLock,
            proSimManager: null, logger: null, _encoder);
    }

    public void Dispose()
    {
        _manager.Dispose();
        _encoder.Dispose();
        try { _client.Disconnect(); } catch { }
        try { _server.StopListening(); } catch { }
    }

    private int Register(int address) => _server.holdingRegisters[address + 1];

    private static int ExpectedPn192 => AxisSettings.ConvertMotorResponseToActual(MotorResponse);
    private static int ExpectedPn051 => AxisSettings.ConvertCenteringSpeedToActual(SelfCenteringSpeed);

    private static async Task<bool> WaitForAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var end = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < end)
        {
            if (condition()) return true;
            await Task.Delay(20);
        }
        return condition();
    }

    [Fact]
    public async Task DriveParameters_AreWrittenOnceTheDriveAnswers()
    {
        // Before the fix these were written when the axis was created, while the client was not connected yet:
        // SetMotorResponse returned without writing, so Pn192 never reached the drive.
        Assert.True(await WaitForAsync(() => Register(192) == ExpectedPn192), $"Pn192 = {Register(192)}, expected {ExpectedPn192}");
        Assert.True(await WaitForAsync(() => Register(51) == ExpectedPn051), $"Pn051 = {Register(51)}, expected {ExpectedPn051}");
    }

    [Fact]
    public async Task DriveSetup_WritesTheTorqueTheAxisWants_NeverMovingTorqueInOneStep()
    {
        // The first speed loop write runs the drive setup (InitServo: position mode, Pn002 = 2). It wrote Moving Torque
        // (50 % = 150) to the torque registers in one step, with the control at rest at center (Min Torque 10 % = 30).
        Assert.True(await WaitForAsync(() => Register(2) == 2), "the drive setup did not run");
        await Task.Delay(200);

        int[] seen;
        lock (_forwardTorqueWrites) seen = _forwardTorqueWrites.Distinct().ToArray();
        Assert.Contains(TorqueMath.ToRegisterValue(10), seen);
        Assert.DoesNotContain(TorqueMath.ToRegisterValue(50), seen);
    }

    [Fact]
    public async Task DriveParameters_AreWrittenAgain_AfterTheLinkWasLost()
    {
        Assert.True(await WaitForAsync(() => Register(192) == ExpectedPn192));

        // The link goes down: the connection drops and every reconnect attempt fails (a closed port: EasyModbus's server
        // keeps accepting connections after StopListening). Meanwhile the drive restarts with its stored values.
        lock (_modbusLock)
        {
            _client.Disconnect();
            _client.Port = 1; // nothing listens there
        }
        Assert.True(await WaitForAsync(() => { lock (_errors) return _errors.Count > 0; }, 3000), "the encoder saw no failure");
        _server.holdingRegisters[192 + 1] = 0;
        _server.holdingRegisters[51 + 1] = 0;
        lock (_modbusLock) _client.Port = _port; // the link is back

        Assert.True(await WaitForAsync(() => Register(192) == ExpectedPn192), $"Pn192 = {Register(192)} after reconnecting; encoder errors: [{string.Join(" | ", _errors)}]");
        Assert.True(await WaitForAsync(() => Register(51) == ExpectedPn051), $"Pn051 = {Register(51)} after reconnecting");
    }
}
