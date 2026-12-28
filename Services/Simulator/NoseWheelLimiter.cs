using System.Diagnostics;
using System.Runtime.InteropServices;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Infrastructure;
using Microsoft.FlightSimulator.SimConnect;

namespace ACL_SIM_2.Services.Simulator;

/// <summary>
/// "Limit max angle" (Rudder, Tiller): scales how far the pedals and the tiller turn the nose wheel in MSFS. It has a
/// SimConnect connection of its own, whichever simulator the axes use, and uses nothing of ProSim. The controls'
/// inputs are only read, never changed (so the lower display still shows their full range): every sim frame, MSFS's
/// nose wheel limit is moved to the angle they should give (<see cref="SteeringMath"/>).
/// <para>This class only does SimConnect, on one thread; what to do when is decided by
/// <see cref="NoseWheelLimitLogic"/>. Connected only while a limit is on (retried until MSFS answers) or while MSFS
/// may still have one of ours: turning both off, and <see cref="Dispose"/>, give the aircraft its full angle back.</para>
/// </summary>
public sealed class NoseWheelLimiter : IDisposable
{
    private const string LimitEvent = "NOSE_WHEEL_STEERING_LIMIT_SET";
    private const int LoopWaitMs = 100;
    private const int RetryMs = 5_000;
    private const int PublishIntervalMs = 100;
    /// <summary>Enough to give the full angle back (<see cref="NoseWheelLimitLogic.GiveBackMs"/>).</summary>
    private const int ExitWaitMs = 2_000;

    /// <summary>The variables of <see cref="SteeringReading"/>, in its order.</summary>
    private static readonly (string Name, string Units)[] Vars =
    [
        ("RUDDER PEDAL POSITION", "position"),
        ("STEER INPUT CONTROL", "percent over 100"),
        ("GEAR STEER ANGLE:0", "degrees"),
        ("GEAR STEER ANGLE PCT:0", "percent over 100"),
        ("NOSEWHEEL MAX STEERING ANGLE", "degrees"),
    ];

    private const SimConnectId ReadingId = (SimConnectId)1, SecondReadingId = (SimConnectId)2, LimitEventId = (SimConnectId)3, PauseEventId = (SimConnectId)4;
    /// <summary>The questions MSFS answers (<see cref="NoseWheelStep.Ask"/>): this + the question's id.</summary>
    private const uint FirstAskId = 100;

    private readonly IAppLogger? _logger;
    private readonly Lock _lock = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private volatile NoseWheelConfig _config = new(SimConnectAddress.Parse(null), null, null);
    private volatile bool _isDisposed;
    private Thread? _thread;
    private volatile NoseWheelState _state = new(ConnectionState.Disconnected, "Off");

    // Limiter thread only.
    private readonly NoseWheelLimitLogic _logic = new();
    private double? _wheelDegrees;
    private long _publishedMs;
    private string? _lastLogged;

    public NoseWheelLimiter(IAppLogger? logger = null) => _logger = logger;

    public NoseWheelState State => _state;

    /// <summary>Raised on the limiter's thread, at most every 100 ms while the controls move.</summary>
    public event Action<NoseWheelState>? StateChanged;

    /// <summary>
    /// Sets the limits (degrees at full travel, null = off) and where MSFS runs ("host" or "host:port"). Returns at
    /// once; connects, reconnects or disconnects as needed.
    /// </summary>
    public void Configure(string address, double? rudderLimit, double? tillerLimit)
    {
        lock (_lock)
        {
            if (_isDisposed) return;
            _config = new NoseWheelConfig(SimConnectAddress.Parse(address), rudderLimit, tillerLimit);
            if (_thread == null)
            {
                if (!_config.Active) return;
                _thread = new Thread(Run) { IsBackground = true, Name = "Nose wheel limiter" };
                _thread.Start();
            }
            _wake.Set();
        }
    }

    public void Dispose()
    {
        Thread? thread;
        lock (_lock)
        {
            if (_isDisposed) return;
            _isDisposed = true;
            thread = _thread;
            _wake.Set();
        }
        // Not waited for longer: a connect attempt to an unreachable PC blocks about 20 s.
        thread?.Join(ExitWaitMs);
    }

    private void Run()
    {
        while (true)
        {
            var exiting = _isDisposed;
            var config = _config;
            if (_logic.ConnectTo(config, exiting) is not { } address)
            {
                if (exiting) return;
                _lastLogged = null;
                SetState(new(ConnectionState.Disconnected, "Off"));
                _wake.WaitOne();
                continue;
            }

            var failure = Connect(address, config.Active);
            if (failure == null) continue; // turned off, another address, or closing

            // Turned off, this is only about giving the full angle back: nothing for the cards.
            if (config.Active) SetState(new(ConnectionState.Failed, failure));
            LogOnce(_config.Active ? failure : $"{failure}: the nose wheel gets its full angle back once MSFS answers");
            if (!_isDisposed) _wake.WaitOne(RetryMs);
        }
    }

    /// <summary>One connection, until it ends. Returns why it failed, or null when it is not needed any more.</summary>
    private string? Connect(SimConnectAddress address, bool show)
    {
        if (show) SetState(new(ConnectionState.Connecting, "Connecting to MSFS..."));
        if (SimConnectConfig.Prepare(address) is { } error) return error;

        var opened = false;
        try
        {
            using var messageReady = new AutoResetEvent(false);
            using var sc = new SimConnect("ACL-SIM-2 steering", IntPtr.Zero, 0, messageReady, 0);
            opened = true;
            return RunConnection(sc, messageReady, address);
        }
        catch (COMException ex)
        {
            return opened ? $"Connection to MSFS lost ({ex.Message})" : $"MSFS not reachable at {address} (SimConnect)";
        }
        catch (Exception ex)
        {
            return $"MSFS connection error: {ex.Message}";
        }
    }

    private string? RunConnection(SimConnect sc, AutoResetEvent messageReady, SimConnectAddress address)
    {
        _wheelDegrees = null;
        _logic.Opened(address, Now);
        var quit = false;
        sc.OnRecvQuit += (_, _) => quit = true;
        sc.OnRecvException += (_, e) => LogOnce($"SimConnect error {(SIMCONNECT_EXCEPTION)e.dwException}");
        sc.OnRecvSystemState += (_, e) => _logic.Answered(e.dwRequestID - FirstAskId, Now);
        sc.OnRecvEvent += (_, e) =>
        {
            if (e.uEventID == (uint)PauseEventId) _logic.SetPaused(e.dwData != 0, Now);
        };
        sc.OnRecvSimobjectData += (_, e) =>
        {
            if (e.dwData[0] is not SteeringReading reading) return;
            _logic.Read(reading, Now);
            _wheelDegrees = reading.WheelDegrees;
        };
        Setup(sc);

        WaitHandle[] handles = [messageReady, _wake];
        while (true)
        {
            if (WaitHandle.WaitAny(handles, LoopWaitMs) == 0) sc.ReceiveMessage();
            if (quit)
            {
                _logic.SimulatorClosed();
                return "MSFS closed the connection";
            }

            var config = _config;
            var step = _logic.Next(config, _isDisposed, Now);
            if (step.SendDegrees is { } degrees) SendLimit(sc, degrees);
            if (step.Ask is { } id) sc.RequestSystemState((SimConnectId)(FirstAskId + id), "Sim");
            if (step.OtherProgram)
                Log("Another program is setting the nose wheel limit in MSFS too, so the angle can be wrong: turn its " +
                    "steering limit off (look on the MSFS PC), or this one");
            switch (step.End)
            {
                case NoseWheelEnd.NoAnswer:
                    return "MSFS does not answer";
                case NoseWheelEnd.Done:
                    Log("Off: the nose wheel turns its full angle again");
                    return null;
            }
            if (config.Active && _wheelDegrees is { } wheel) Publish(config, wheel);
        }
    }

    private static void Setup(SimConnect sc)
    {
        foreach (var (name, units) in Vars)
            sc.AddToDataDefinition(ReadingId, name, units, SIMCONNECT_DATATYPE.FLOAT64, 0, SimConnect.SIMCONNECT_UNUSED);
        sc.RegisterDataDefineStruct<SteeringReading>(ReadingId);
        sc.MapClientEventToSimEvent(LimitEventId, LimitEvent);
        sc.SubscribeToSystemEvent(PauseEventId, "Pause_EX1");
        sc.RequestDataOnSimObject(ReadingId, ReadingId, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_PERIOD.SIM_FRAME,
            SIMCONNECT_DATA_REQUEST_FLAG.CHANGED, 0, 0, 0);
        // Also once a second: a limit set again by another program in the same frame never shows as a change.
        sc.RequestDataOnSimObject(SecondReadingId, ReadingId, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_PERIOD.SECOND,
            SIMCONNECT_DATA_REQUEST_FLAG.DEFAULT, 0, 0, 0);
    }

    private long Now => _clock.ElapsedMilliseconds;

    /// <summary>Shows the wheel's angle; the loop comes back within <see cref="LoopWaitMs"/>, so the last one is always shown.</summary>
    private void Publish(NoseWheelConfig config, double wheelDegrees)
    {
        if (_state.Connection != ConnectionState.Connected)
        {
            _lastLogged = null;
            Log($"Connected to MSFS at {config.Address} (SimConnect): full travel gives " +
                $"{Describe(config.RudderLimit)} with the rudder pedals, {Describe(config.TillerLimit)} with the tiller");
        }
        else if (Now - _publishedMs < PublishIntervalMs)
        {
            return;
        }
        _publishedMs = Now;
        SetState(new(ConnectionState.Connected, "Connected to MSFS", wheelDegrees));
    }

    private static string Describe(double? limit) => limit is { } l ? $"{l:0.#}°" : "the aircraft's own angle";

    private static void SendLimit(SimConnect sc, double degrees)
        => sc.TransmitClientEvent(SimConnect.SIMCONNECT_OBJECT_ID_USER, LimitEventId, SteeringMath.ToLimitEvent(degrees),
            SimConnectGroupPriority.Highest, SIMCONNECT_EVENT_FLAG.GROUPID_IS_PRIORITY);

    private void SetState(NoseWheelState state)
    {
        if (_state == state) return;
        _state = state;
        try { StateChanged?.Invoke(state); }
        catch (Exception ex) { Log($"Error showing the nose wheel angle: {ex.Message}"); } // must not end the connection
    }

    /// <summary>Retries every 5 s: the same failure is logged once.</summary>
    private void LogOnce(string message)
    {
        if (_lastLogged == message) return;
        _lastLogged = message;
        Log(message);
    }

    private void Log(string message) => _logger?.Log($"[Limit max angle] {message}");
}
