using System.Diagnostics;
using ACL_SIM_2.Services.Infrastructure;
using EasyModbus;

namespace ACL_SIM_2.Services.Hardware;

/// <summary>
/// Reads encoder value from a ModbusClient in a background loop.
/// The client instance is provided by the caller (seperate connection per axis).
/// Loop runs until disposed.
/// </summary>
public class AxisEncoder : IDisposable
{
    private int _disposed;
    private readonly ModbusClient _mbc;
    private readonly int _pollIntervalMs;
    private readonly CancellationTokenSource _cts = new CancellationTokenSource();
    private int _currentValue;
    private readonly object _sync = new object();
    private readonly object _modbusLock; // Shared lock for thread-safe Modbus access
    private Task? _loopTask;
    private bool _wasConnected;
    private readonly string _name;
    private readonly Func<bool> _isReversedFunc; // Function to check if motor is reversed
    private readonly TimerResolution _timerResolution;

    /// <summary>
    /// Raised when a new encoder value is read (may be raised on background thread).
    /// </summary>
    public event Action<int>? ValueUpdated;


    /// <summary>
    /// Raised when connection state changes. Argument is true when connected.
    /// </summary>
    public event Action<bool>? ConnectionChanged;

    /// <summary>
    /// Raised when an error occurs (connection failure, read error). Argument is error message. An axis that stays offline
    /// fails about once a second: each different error is raised once until a read succeeds again (<see cref="Recovered"/>).
    /// </summary>
    public event Action<string>? ErrorOccurred;

    /// <summary>Raised when reading works again after errors that were not all raised. Argument is the message.</summary>
    public event Action<string>? Recovered;

    private readonly FailureStreak _failures = new(() => Environment.TickCount64); // read loop only

    /// <summary>
    /// Raised once when the first Modbus register read succeeds, confirming the motor driver
    /// is responding on the RS485 bus (distinct from TCP connection to the adapter).
    /// </summary>
    public event Action? FirstReadSucceeded;

    private volatile bool _hasResponded;

    /// <summary>True once at least one register read has succeeded (the motor driver is answering on RS485).</summary>
    public bool HasResponded => _hasResponded;

    public AxisEncoder(ModbusClient modbusClient, string name, Func<bool> isReversedFunc, object modbusLock, int pollIntervalMs = 200)
    {
        _mbc = modbusClient ?? throw new ArgumentNullException(nameof(modbusClient));
        _name = name ?? "Unknown";
        _isReversedFunc = isReversedFunc ?? (() => false);
        _modbusLock = modbusLock ?? throw new ArgumentNullException(nameof(modbusLock));
        _pollIntervalMs = Math.Max(10, pollIntervalMs);

        // Without this the poll delay rounds up to the ~15.6 ms Windows timer tick.
        _timerResolution = TimerResolution.Request1Ms();

        // start the read loop
        _loopTask = Task.Run(() => ReadLoopAsync(_cts.Token));
    }

    /// <summary>
    /// Minimum pause between reads, even when a read took longer than the poll interval, so other users of the
    /// Modbus lock (movement commands, setting writes) always get a turn.
    /// </summary>
    public const int MinReadGapMs = 1;

    private volatile Action<int>? _readHandler;

    /// <summary>
    /// Called on the encoder thread right after each successful read, while the Modbus lock is still held,
    /// so it can write to the same drive without waiting for the lock. Keep it short: the next read waits for it.
    /// Exceptions are swallowed. Set to null to remove.
    /// </summary>
    public Action<int>? ReadHandler
    {
        get => _readHandler;
        set => _readHandler = value;
    }

    /// <summary>
    /// Wait between reads so reads start every <paramref name="pollIntervalMs"/> (start to start), never less than
    /// <see cref="MinReadGapMs"/>. <paramref name="elapsedMs"/> is how long the current cycle took.
    /// </summary>
    public static int ComputeDelayMs(int pollIntervalMs, long elapsedMs)
    {
        var remaining = pollIntervalMs - elapsedMs;
        return remaining > MinReadGapMs ? (int)remaining : MinReadGapMs;
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        var cycle = Stopwatch.StartNew();
        while (!ct.IsCancellationRequested)
        {
            cycle.Restart();
            var readSucceeded = false;
            var readValue = 0;
            try
            {
                if (_mbc != null)
                {
                    lock (_modbusLock)
                    {
                        if (!_mbc.Connected)
                        {
                            try 
                            { 
                                _mbc.Connect(); 
                            } 
                            catch (Exception ex)
                            {
                                ReportError($"[{_name}] Connection failed: {ex.Message}");
                            }
                        }

                        // connection state changed?
                        var nowConnected = _mbc.Connected;
                        if (nowConnected != _wasConnected)
                        {
                            _wasConnected = nowConnected;
                            try { ConnectionChanged?.Invoke(nowConnected); } catch { }
                            if (!nowConnected)
                            {
                                ReportError($"[{_name}] Connection lost");
                            }
                        }

                        if (nowConnected)
                        {
                            try
                            {
                                var absolutePosition = ReadFeedbackPosition();

                                if (_isReversedFunc())
                                    absolutePosition = -absolutePosition;

                                lock (_sync)
                                {
                                    _currentValue = absolutePosition;
                                }
                                readSucceeded = true;
                                readValue = absolutePosition;

                                try { _readHandler?.Invoke(absolutePosition); } catch { }
                            }
                            catch (Exception ex)
                            {
                                ReportError($"[{_name}] Read error: {ex.Message.Split('.')[0]}");
                            }
                        }
                    }
                }
            }
            catch
            {
                // swallow top-level loop exceptions
            }

            // Raised outside the Modbus lock so subscribers can never hold up the bus.
            if (readSucceeded)
            {
                ReportWorking();
                try { ValueUpdated?.Invoke(readValue); } catch { }
            }

            try
            {
                // Start-to-start pacing: the read time counts toward the interval. When not reading
                // (disconnected / read failed) wait the full interval so a failing connection does not spin.
                var delayMs = readSucceeded
                    ? ComputeDelayMs(_pollIntervalMs, cycle.ElapsedMilliseconds)
                    : _pollIntervalMs;
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
            catch (TaskCanceledException)
            {
                break;
            }
        }
    }

    private void ReportError(string message)
    {
        if (!_failures.Failed(message)) return;
        try { ErrorOccurred?.Invoke(message); } catch { }
    }

    /// <summary>After each successful read: the first one ever, or the first after errors, is reported.</summary>
    private void ReportWorking()
    {
        var ended = _failures.Worked();
        if (!_hasResponded)
        {
            _hasResponded = true;
            try { FirstReadSucceeded?.Invoke(); } catch { }
        }
        else if (ended is { } e)
        {
            try { Recovered?.Invoke($"[{_name}] Motor driver answers again after {e.Duration.TotalSeconds:F0} s ({e.Failures} failed attempts)"); } catch { }
        }
    }

    // -----------------------------
    // Read monitored positions
    // Dn009/Dn010 = command accumulated value
    // Dn011/Dn012 = feedback accumulated value
    // -----------------------------

    private int ReadBase10000Value(int lowAddress)
    {
        int[] regs = _mbc.ReadHoldingRegisters(lowAddress, 2);

        int low = regs[0];
        int high = regs[1];

        return (high * 10000) + low;
    }

    public int ReadFeedbackPosition()
    {
        // Dn011 = 379, Dn012 = 380
        return ReadBase10000Value(379);
    }
    
    // Dn03 = 371 (single register) = position deviation (command - feedback)
    public int ReadPositionDeviation()
    {
        return unchecked((short)_mbc.ReadHoldingRegisters(371, 1)[0]);
    }

    /// <summary>
    /// Gets the most recently read encoder value.
    /// </summary>
    public int CurrentValue
    {
        get
        {
            lock (_sync) { return _currentValue; }
        }
    }


    /// <summary>Stops the read loop (waits up to 500 ms for it). Called by the owner (MainViewModel), also at app exit.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;

        try
        {
            _cts.Cancel();
        }
        catch { }

        try
        {
            _loopTask?.Wait(500);
        }
        catch { }

        _cts.Dispose();
        _timerResolution.Dispose();
        GC.SuppressFinalize(this);
    }
}
