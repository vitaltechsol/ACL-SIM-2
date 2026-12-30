using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Infrastructure;
using Microsoft.FlightSimulator.SimConnect;

namespace ACL_SIM_2.Services.Simulator;

/// <summary>
/// MSFS with a PMDG aircraft over SimConnect, local or on another PC (MANUAL.md, "MSFS + PMDG 737"). Values come
/// from MSFS simulation variables and the PMDG aircraft's data area (<see cref="MsfsPmdgState"/> turns them into what
/// the axes expect from ProSim). Every known aircraft's data area is requested (<see cref="KnownAircraft"/>); the one
/// whose data arrives is the aircraft flown. One background thread owns the SimConnect connection: it receives,
/// raises the change events (like ProSim's SDK thread) and runs the calls other threads queue (autopilot
/// disconnect, hold for centering) and sends the control inputs of axes that send their own position
/// (<see cref="SendControlInput"/>, MSFS axis events).
/// <para>Trim (aileron, rudder) is not available yet: MSFS's trim values stay 0 with the PMDG and its data has none.</para>
/// </summary>
public sealed class MsfsPmdgManager : IAircraftManager
{
    public const string Name = "MSFS (PMDG)";

    /// <summary>A remote connect attempt to an unreachable PC blocks about 20 s inside SimConnect.</summary>
    private const int OpenTimeoutMs = 30_000;
    private const int LoopWaitMs = 100;
    /// <summary>A PMDG data request made before the aircraft created its data area may never deliver: repeated until data comes.</summary>
    private const int PmdgRequestRepeatMs = 10_000;
    private const int NoPmdgDataWarnMs = 15_000;
    /// <summary>After the yoke AP disconnect, how long the autopilot may stay engaged before the MCP disengage bar is used.</summary>
    private const int ApDisconnectCheckMs = 1_000;

    /// <summary>How long the hold for centering waits for a paused MSFS to report it unpaused (a menu or its settings open keep it paused).</summary>
    private const int UnpauseWaitMs = 2_000;
    /// <summary>Before a connection is closed with the aircraft frozen: how long to wait for MSFS to answer after the unfreeze.</summary>
    private const int UnfreezeAnswerMs = 500;
    /// <summary>SimConnect errors name the call that caused them: the last this many calls are remembered.</summary>
    private const int SentPacketsKept = 256;

    // SimConnect ids, one range per kind (data definitions and requests share theirs, as do client events).
    private const uint FirstVarId = 1;
    /// <summary>Aircraft i's fields: <c>FirstFieldId + i * IdsPerAircraft + field</c>; its data area: <c>FirstDataAreaId + i</c>.</summary>
    private const uint FirstFieldId = 1000, IdsPerAircraft = 1000, FirstDataAreaId = 1;
    private const uint PauseEventId = 200;
    private const uint PauseSetEventId = 201;
    private const uint FreezeLatLonEventId = 202;
    private const uint FreezeAltitudeEventId = 203;
    private const uint FreezeAttitudeEventId = 204;
    private static readonly uint[] FreezeEventIds = [FreezeLatLonEventId, FreezeAltitudeEventId, FreezeAttitudeEventId];
    private const uint UnfreezeAnswerId = 205;
    /// <summary>Aircraft i's AP disconnect button: <c>FirstAircraftEventId + i * 10</c>; its fallback: + 1.</summary>
    private const uint FirstAircraftEventId = 1000;
    /// <summary>Control input i's event (<see cref="ControlInputEvents"/>): <c>FirstControlInputEventId + i</c>.</summary>
    private const uint FirstControlInputEventId = 210;

    /// <summary>
    /// The MSFS events that set the pilot's control inputs (<see cref="SendControlInput"/>), -16383..16383, and the
    /// direction that makes MSFS move the control the way it was sent. All -1: the events count the other way from
    /// the positions MSFS reads back (YOKE Y/X POSITION, RUDDER PEDAL POSITION, STEER INPUT CONTROL: positive =
    /// back / right); sent as 1, every axis moved the other way in MSFS with the PMDG 737.
    /// <see cref="MsfsPmdgState"/> logs an input that reads back the other way, and an unknown event name is logged
    /// as a SimConnect error on "map".
    /// </summary>
    internal static readonly IReadOnlyDictionary<ControlInput, (string Event, int Direction)> ControlInputEvents =
        new Dictionary<ControlInput, (string, int)>
        {
            [ControlInput.Elevator] = ("AXIS_ELEVATOR_SET", -1),
            [ControlInput.Aileron] = ("AXIS_AILERONS_SET", -1),
            [ControlInput.Rudder] = ("AXIS_RUDDER_SET", -1),
            [ControlInput.Tiller] = ("STEERING_SET", -1),
        };

    /// <summary>The value sent with <paramref name="input"/>'s event for a control position 0..1024 (512 = center).</summary>
    internal static int ControlInputEventValue(ControlInput input, double simAxisValue)
        => MsfsPmdgState.ToAxisEvent(simAxisValue) * ControlInputEvents[input].Direction;

    private static readonly MsfsVar[] Vars = Enum.GetValues<MsfsVar>();

    private readonly IAppLogger? _logger;
    private readonly MsfsPmdgState _state;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _connectionLock = new();
    private readonly ConcurrentQueue<(string What, Action<SimConnect> Call)> _calls = new();
    private readonly AutoResetEvent _callQueued = new(false);
    /// <summary>Control inputs to send (<see cref="SendControlInput"/>), latest value wins: sent by the loop thread.</summary>
    private readonly PendingControlInputs _controlInputs = new();
    private readonly Lock _holdLock = new();

    private ConnectionState _connectionState = ConnectionState.Disconnected;
    private string _statusMessage = "Not connected";
    private CancellationTokenSource? _loopCts;
    private Thread? _loopThread;
    private bool _isDisposed;
    /// <summary>Nested <see cref="HoldForCenteringAsync"/> calls not yet released (under <see cref="_holdLock"/>).</summary>
    private int _holds;

    // Loop thread only.
    private readonly Dictionary<uint, string> _sentPackets = [];
    private readonly Queue<uint> _sentOrder = new();
    private long _openMs;
    private long _lastPmdgRequestMs;
    private bool _noPmdgDataWarned;
    private (int Aircraft, long AtMs)? _apDisconnectSent;
    /// <summary>The aircraft held for centering, and what is still owed to MSFS.</summary>
    private readonly AircraftHold _hold = new();

    public MsfsPmdgManager(IAppLogger? logger = null)
    {
        _logger = logger;
        _state = new MsfsPmdgState(KnownAircraft(Log), Log);
    }

    /// <summary>The PMDG aircraft supported, each with its own values (a new list for each manager).</summary>
    private static IPmdgAircraft[] KnownAircraft(Action<string> log) => [new Pmdg737(log)];

    /// <summary>"MSFS (PMDG 737)" once the aircraft's data has arrived.</summary>
    public string SimulatorName => _state.Active is { } a ? $"MSFS ({a.Name})" : Name;

    public SimulatorKind Kind => SimulatorKind.MsfsPmdg;

    public ConnectionState State
    {
        get { lock (_connectionLock) return _connectionState; }
    }

    public string StatusMessage
    {
        get { lock (_connectionLock) return _statusMessage; }
    }

    public event EventHandler<ConnectionStateEventArgs>? OnConnectionStateChanged;

    public double AileronLeft => _state.Aileron;
    public double AileronRight => _state.Aileron;
    public double Elevator => _state.Elevator;
    public double TrimElevator => 0;
    public double TrimAileron => 0;
    public double TrimRudder => 0;
    public bool IsStalling => _state.IsStalling;
    public double SpeedIas => _state.SpeedIas;
    public double AileronCptn => _state.AileronCaptain;
    public double ElevatorCptn => _state.ElevatorCaptain;
    public double RudderCapt => _state.RudderCaptain;
    public double TillerCapt => _state.TillerCaptain;
    public bool PitchCmd => _state.PitchCmd;
    public bool RollCmd => _state.RollCmd;
    public Models.HydraulicReadings Hydraulics => _state.Hydraulics;
    public bool McpApDisengage => _state.McpApDisengage;
    public bool Pause => _state.Paused;
    public double SpeedGround => _state.SpeedGround;

    public event EventHandler<DataRefValueChangedEventArgs>? OnAileronLeftChanged;
    public event EventHandler<DataRefValueChangedEventArgs>? OnAileronRightChanged;
    public event EventHandler<DataRefValueChangedEventArgs>? OnElevatorChanged;
    // Trim is not available from MSFS / PMDG yet (class summary): never raised.
    public event EventHandler<DataRefValueChangedEventArgs>? OnTrimElevatorChanged { add { } remove { } }
    public event EventHandler<DataRefValueChangedEventArgs>? OnTrimAileronChanged { add { } remove { } }
    public event EventHandler<DataRefValueChangedEventArgs>? OnTrimRudderChanged { add { } remove { } }
    public event EventHandler<DataRefValueChangedEventArgs>? OnIsStallingChanged;
    public event EventHandler<DataRefValueChangedEventArgs>? OnSpeedIasChanged;
    public event EventHandler<DataRefValueChangedEventArgs>? OnAileronCptnChanged;
    public event EventHandler<DataRefValueChangedEventArgs>? OnElevatorCptnChanged;
    public event EventHandler<DataRefValueChangedEventArgs>? OnRudderCaptChanged;
    public event EventHandler<DataRefValueChangedEventArgs>? OnTillerCaptChanged;
    public event EventHandler<DataRefValueChangedEventArgs>? OnPitchCmdChanged;
    public event EventHandler<DataRefValueChangedEventArgs>? OnRollCmdChanged;
    public event EventHandler<DataRefValueChangedEventArgs>? OnHydraulicsChanged;
    public event EventHandler<DataRefValueChangedEventArgs>? OnMcpApDisengageChanged;
    public event EventHandler<DataRefValueChangedEventArgs>? OnPauseChanged;
    public event EventHandler<DataRefValueChangedEventArgs>? OnSpeedGroundChanged;

    /// <summary>
    /// Connects to MSFS at <paramref name="address"/>: "host" or "host:port" (port <see cref="SimConnectAddress.DefaultPort"/> if
    /// omitted). A local address uses MSFS's local connection; any other is reached through the network listener
    /// set up in the MSFS PC's SimConnect.xml.
    /// </summary>
    public async Task ConnectAsync(string address = "127.0.0.1")
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        StopLoop();

        var (host, port) = SimConnectAddress.Parse(address);
        SetStatus(ConnectionState.Connecting, $"Connecting to MSFS at {host}:{port}...");

        var opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cts = new CancellationTokenSource();
        var thread = new Thread(() => RunLoop(host, port, opened, cts)) { IsBackground = true, Name = "SimConnect" };
        lock (_connectionLock)
        {
            _loopCts = cts;
            _loopThread = thread;
        }
        thread.Start();

        if (await Task.WhenAny(opened.Task, Task.Delay(OpenTimeoutMs)) != opened.Task)
        {
            cts.Cancel();
            SetStatus(ConnectionState.Failed, $"Timeout connecting to MSFS at {host}:{port}");
        }
    }

    public void Disconnect()
    {
        if (_isDisposed) return;
        StopLoop();
        SetStatus(ConnectionState.Disconnected, "Disconnected");
    }

    /// <summary>
    /// Presses the captain's yoke autopilot disconnect of the aircraft flown, as a pilot would. If the autopilot is
    /// still flying a second later, the aircraft's fallback is used (737: the MCP disengage bar, which stays down).
    /// Nothing is sent before an aircraft's data has arrived: another aircraft's event could press another button.
    /// </summary>
    public void DisengageAP() => Queue("autopilot disconnect", sc =>
    {
        var index = ActiveAircraftIndex();
        if (index < 0)
        {
            Log("[MSFS] Autopilot disconnect not sent: no PMDG aircraft data yet");
            return;
        }
        var eventId = AircraftEventId(index, fallback: false);
        Transmit(sc, eventId, Pmdg.MouseLeftClick);
        Transmit(sc, eventId, Pmdg.MouseLeftRelease);
        _apDisconnectSent = (index, _clock.ElapsedMilliseconds);
    });

    /// <summary>
    /// Freezes the aircraft in place (position, altitude, attitude) instead of pausing MSFS: paused, the control
    /// positions stopped updating (requested per sim frame and also per visual frame; the PMDG is paused too), and
    /// the centering reads them throughout. Frozen, MSFS and the PMDG keep running. If MSFS is paused,
    /// it is unpaused for the centering and paused again on release; if it stays paused (a menu or its settings
    /// open keep it paused whatever the app sends), nothing is held and the centering must not run. Without
    /// <paramref name="readsControls"/> (every control centered sends its own position: centered on its hard stop,
    /// nothing read from MSFS) a paused MSFS stays paused and is never a reason to refuse.
    /// </summary>
    public async Task<bool> HoldForCenteringAsync(bool readsControls)
    {
        lock (_holdLock)
        {
            // Every call, not only the first: a nested one that reads the controls unpauses an MSFS the first left paused.
            Queue("hold for centering", sc => Hold(sc, unpause: readsControls));
            _holds++;
        }
        if (!readsControls) return true;

        // MSFS confirms an unpause with Pause_EX1.
        var waited = Stopwatch.StartNew();
        while (_state.Paused && waited.ElapsedMilliseconds < UnpauseWaitMs)
            await Task.Delay(50).ConfigureAwait(false);
        if (!_state.Paused) return true;

        Log("[MSFS] MSFS is paused and did not unpause (a menu or its settings open, or active pause): its control " +
            "positions do not update while paused, so the controls are not centered. Close the menu or unpause MSFS, " +
            "then center again.");
        try { ReleaseAfterCentering(); }
        catch (InvalidOperationException) { } // disconnected meanwhile: nothing to undo
        return false;
    }

    public void ReleaseAfterCentering()
    {
        lock (_holdLock)
        {
            if (_holds == 0 || --_holds > 0) return;
            Queue("release after centering", Release);
        }
    }

    /// <summary>Queues the control position for its MSFS event (<see cref="ControlInputEvents"/>), sent by the loop thread.</summary>
    public void SendControlInput(ControlInput input, double simAxisValue)
    {
        if (_isDisposed || State != ConnectionState.Connected) return;
        if (!_controlInputs.Set(input, simAxisValue)) return;
        try { _callQueued.Set(); } catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        var thread = _loopThread;
        StopLoop();
        try { thread?.Join(1000); } catch { }
        _callQueued.Dispose();
    }

    private void Queue(string what, Action<SimConnect> call)
    {
        if (_isDisposed) throw new ObjectDisposedException(nameof(MsfsPmdgManager));
        if (State != ConnectionState.Connected) throw new InvalidOperationException("Not connected to MSFS");
        _calls.Enqueue((what, call));
        try { _callQueued.Set(); } catch (ObjectDisposedException) { }
    }

    private void StopLoop()
    {
        CancellationTokenSource? cts;
        lock (_connectionLock)
        {
            cts = _loopCts;
            _loopCts = null;
            _loopThread = null;
        }
        try { cts?.Cancel(); } catch { }
        try { _callQueued.Set(); } catch { }
    }

    private void RunLoop(string host, int port, TaskCompletionSource<bool> opened, CancellationTokenSource loop)
    {
        var token = loop.Token;
        SimConnect? sc = null;
        var quit = false;
        using var messageReady = new AutoResetEvent(false);
        try
        {
            if (!PrepareConfig(host, port))
            {
                opened.TrySetResult(false);
                return;
            }

            try
            {
                sc = new SimConnect("ACL-SIM-2", IntPtr.Zero, 0, messageReady, 0);
            }
            catch (COMException)
            {
                if (!token.IsCancellationRequested)
                {
                    SetStatus(ConnectionState.Failed, $"MSFS not reachable at {host}:{port}");
                    Log(new SimConnectAddress(host, port).IsLocal
                        ? "[MSFS] Not reachable: is MSFS running on this PC?"
                        : $"[MSFS] Not reachable at {host}:{port}: is MSFS running there, with the SimConnect.xml network " +
                          "listener on that port and the port open in its firewall (MANUAL.md, MSFS + PMDG 737)?");
                }
                opened.TrySetResult(false);
                return;
            }
            if (token.IsCancellationRequested) return;

            sc.OnRecvOpen += (s, data) =>
            {
                Setup(s);
                _openMs = _clock.ElapsedMilliseconds;
                SetStatus(ConnectionState.Connected, $"Connected to MSFS ({data.szApplicationName} {data.dwApplicationVersionMajor}.{data.dwApplicationVersionMinor})");
                opened.TrySetResult(true);
            };
            sc.OnRecvQuit += (_, _) => quit = true;
            sc.OnRecvException += OnException;
            sc.OnRecvSimobjectData += OnSimObjectData;
            sc.OnRecvClientData += OnClientData;
            sc.OnRecvEvent += OnEvent;

            WaitHandle[] handles = [messageReady, _callQueued];
            while (!token.IsCancellationRequested)
            {
                if (WaitHandle.WaitAny(handles, LoopWaitMs) == 0)
                    sc.ReceiveMessage();
                if (token.IsCancellationRequested) break;
                if (quit)
                {
                    _hold.SimulatorClosed();
                    SetStatus(ConnectionState.Disconnected, "MSFS closed the connection");
                    break;
                }
                while (_calls.TryDequeue(out var call))
                {
                    try { call.Call(sc); }
                    catch (COMException ex) { Log($"[MSFS] {call.What} failed: {ex.Message}"); }
                }
                if (State == ConnectionState.Connected)
                {
                    SendControlInputs(sc);
                    Periodic(sc);
                }
            }
            if (!quit) ReleaseBeforeClosing(sc, messageReady);
        }
        catch (COMException ex)
        {
            if (!token.IsCancellationRequested)
                SetStatus(ConnectionState.Disconnected, $"Connection to MSFS lost ({ex.Message})");
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                SetStatus(ConnectionState.Failed, $"MSFS connection error: {ex.Message}");
        }
        finally
        {
            try { sc?.Dispose(); } catch { }
            // An abandoned attempt (timed out, blocked in SimConnect) can end after a newer connection started:
            // the values and queued calls are that one's then.
            bool current;
            lock (_connectionLock) current = _loopCts is null || ReferenceEquals(_loopCts, loop);
            if (current)
            {
                _state.Clear();
                _controlInputs.Clear();
                while (_calls.TryDequeue(out _)) { }
                lock (_holdLock) _holds = 0;
            }
            opened.TrySetResult(false);
        }
    }

    private bool PrepareConfig(string host, int port)
    {
        if (SimConnectConfig.Prepare(new SimConnectAddress(host, port)) is not { } error) return true;
        SetStatus(ConnectionState.Failed, "Cannot write SimConnect.cfg");
        Log($"[MSFS] {error}");
        return false;
    }

    private void Setup(SimConnect sc)
    {
        _sentPackets.Clear();
        _sentOrder.Clear();
        _noPmdgDataWarned = false;
        _apDisconnectSent = null;

        Send(sc, "subscribe Pause_EX1", () => sc.SubscribeToSystemEvent((SimConnectId)PauseEventId, "Pause_EX1"));

        foreach (var v in Vars)
        {
            var (name, units, epsilon) = MsfsVars.Spec[v];
            var id = (SimConnectId)(FirstVarId + (uint)v);
            Send(sc, $"define {name}", () => sc.AddToDataDefinition(id, name, units, SIMCONNECT_DATATYPE.FLOAT64, epsilon, SimConnect.SIMCONNECT_UNUSED));
            sc.RegisterDataDefineStruct<SimConnectDouble>(id);
            Send(sc, $"request {name}", () => sc.RequestDataOnSimObject(id, id, SimConnect.SIMCONNECT_OBJECT_ID_USER,
                SIMCONNECT_PERIOD.SIM_FRAME, SIMCONNECT_DATA_REQUEST_FLAG.CHANGED, 0, 0, 0));
        }

        for (var i = 0; i < _state.Aircraft.Count; i++)
        {
            var aircraft = _state.Aircraft[i];
            var area = (SimConnectId)(FirstDataAreaId + (uint)i);
            Send(sc, $"map {aircraft.DataAreaName}", () => sc.MapClientDataNameToID(aircraft.DataAreaName, area));
            for (var f = 0; f < aircraft.Fields.Count; f++)
            {
                var (offset, size) = aircraft.Fields[f];
                var id = FieldId(i, f);
                Send(sc, $"define {aircraft.Name} field {f}", () => sc.AddToClientDataDefinition(id, (uint)offset, (uint)size, 0, SimConnect.SIMCONNECT_UNUSED));
                if (size == 2)
                    sc.RegisterStruct<SIMCONNECT_RECV_CLIENT_DATA, PmdgUShort>(id);
                else
                    sc.RegisterStruct<SIMCONNECT_RECV_CLIENT_DATA, PmdgByte>(id);
            }

            var ap = aircraft.ApDisconnect;
            Send(sc, $"map {aircraft.Name} AP disconnect", () =>
                sc.MapClientEventToSimEvent((SimConnectId)AircraftEventId(i, fallback: false), $"#{ap.ButtonEvent}"));
            if (ap.FallbackEvent is { } fallback)
                Send(sc, $"map {aircraft.Name} AP disconnect fallback", () =>
                    sc.MapClientEventToSimEvent((SimConnectId)AircraftEventId(i, fallback: true), $"#{fallback}"));
        }
        RequestPmdgData(sc);

        Send(sc, "map PAUSE_SET", () => sc.MapClientEventToSimEvent((SimConnectId)PauseSetEventId, "PAUSE_SET"));
        Send(sc, "map FREEZE_LATITUDE_LONGITUDE_SET", () => sc.MapClientEventToSimEvent((SimConnectId)FreezeLatLonEventId, "FREEZE_LATITUDE_LONGITUDE_SET"));
        Send(sc, "map FREEZE_ALTITUDE_SET", () => sc.MapClientEventToSimEvent((SimConnectId)FreezeAltitudeEventId, "FREEZE_ALTITUDE_SET"));
        Send(sc, "map FREEZE_ATTITUDE_SET", () => sc.MapClientEventToSimEvent((SimConnectId)FreezeAttitudeEventId, "FREEZE_ATTITUDE_SET"));

        foreach (var (input, (name, _)) in ControlInputEvents)
            Send(sc, $"map {name}", () => sc.MapClientEventToSimEvent((SimConnectId)ControlInputEventId(input), name));
        _controlInputs.Clear(); // a new connection: send every input again

        var owed = _hold.Connected();
        Perform(sc, owed);
        if (owed.Count > 0) Log("[MSFS] Aircraft unfrozen (the connection was lost while it was held for centering)");
    }

    private static uint ControlInputEventId(ControlInput input) => FirstControlInputEventId + (uint)input;

    /// <summary>Loop thread: sends the control inputs queued since the last pass (<see cref="SendControlInput"/>).</summary>
    private void SendControlInputs(SimConnect sc)
    {
        foreach (var (input, value) in _controlInputs.Take())
        {
            var data = ControlInputEventValue(input, value);
            Transmit(sc, ControlInputEventId(input), unchecked((uint)data)); // a failure is a lost connection (RunLoop)
            _state.NoteInputSent(input, value);
        }
    }

    private static SimConnectId FieldId(int aircraft, int field) => (SimConnectId)(FirstFieldId + (uint)aircraft * IdsPerAircraft + (uint)field);

    private static uint AircraftEventId(int aircraft, bool fallback) => FirstAircraftEventId + (uint)aircraft * 10 + (fallback ? 1u : 0u);

    private int ActiveAircraftIndex()
    {
        for (var i = 0; i < _state.Aircraft.Count; i++)
            if (ReferenceEquals(_state.Aircraft[i], _state.Active)) return i;
        return -1;
    }

    private void RequestPmdgData(SimConnect sc)
    {
        _lastPmdgRequestMs = _clock.ElapsedMilliseconds;
        for (var i = 0; i < _state.Aircraft.Count; i++)
        {
            var aircraft = _state.Aircraft[i];
            var area = (SimConnectId)(FirstDataAreaId + (uint)i);
            for (var f = 0; f < aircraft.Fields.Count; f++)
            {
                var id = FieldId(i, f);
                Send(sc, $"request {aircraft.Name} field {f}", () => sc.RequestClientData(area, id, id,
                    SIMCONNECT_CLIENT_DATA_PERIOD.ON_SET, SIMCONNECT_CLIENT_DATA_REQUEST_FLAG.CHANGED, 0, 0, 0));
            }
        }
    }

    /// <summary>
    /// Loop thread: freezes the aircraft, with <paramref name="unpause"/> first unpausing MSFS if it is paused
    /// (<see cref="HoldForCenteringAsync"/>).
    /// </summary>
    private void Hold(SimConnect sc, bool unpause)
    {
        var paused = _state.Paused;
        Perform(sc, _hold.Hold(paused, unpause));
        Log(paused && unpause
            ? "[MSFS] Paused: unpausing for centering (paused, MSFS stops updating the control positions), aircraft " +
              "frozen in place (position, altitude, attitude); paused again when done"
            : paused
                ? "[MSFS] Paused, and left paused for centering (the controls centered send their own position: " +
                  "nothing is read from MSFS); aircraft frozen in place (position, altitude, attitude)"
                : "[MSFS] Aircraft frozen in place for centering (position, altitude, attitude)");
    }

    private void Release(SimConnect sc)
    {
        var actions = _hold.Release();
        if (actions.Count == 0) return;
        Perform(sc, actions);
        Log(actions.Contains(HoldAction.Pause) ? "[MSFS] Aircraft unfrozen, MSFS paused again" : "[MSFS] Aircraft unfrozen");
    }

    private void Perform(SimConnect sc, IReadOnlyList<HoldAction> actions)
    {
        foreach (var action in actions)
        {
            switch (action)
            {
                case HoldAction.Unpause: Transmit(sc, PauseSetEventId, 0); break;
                case HoldAction.Pause: Transmit(sc, PauseSetEventId, 1); break;
                case HoldAction.Freeze: foreach (var id in FreezeEventIds) Transmit(sc, id, 1); break;
                case HoldAction.Unfreeze: foreach (var id in FreezeEventIds) Transmit(sc, id, 0); break;
            }
        }
    }

    /// <summary>
    /// The app disconnects or closes during a centering: MSFS keeps the aircraft frozen when its client goes, and the
    /// queued release is dropped with the connection. Waits for the answer to a request sent after the unfreeze (answers
    /// come in order), so the connection is not closed before MSFS got it.
    /// </summary>
    private void ReleaseBeforeClosing(SimConnect sc, AutoResetEvent messageReady)
    {
        if (!_hold.IsFrozen) return;
        // Disconnected for the axes already: no more values to them.
        sc.OnRecvSimobjectData -= OnSimObjectData;
        sc.OnRecvClientData -= OnClientData;
        sc.OnRecvEvent -= OnEvent;
        Release(sc);

        var answered = false;
        sc.OnRecvSystemState += (_, _) => answered = true;
        sc.RequestSystemState((SimConnectId)UnfreezeAnswerId, "Sim");
        var waited = Stopwatch.StartNew();
        while (!answered && waited.ElapsedMilliseconds < UnfreezeAnswerMs)
            if (messageReady.WaitOne(20)) sc.ReceiveMessage();
        if (!answered) Log($"[MSFS] No answer within {UnfreezeAnswerMs} ms: check that the aircraft is not left frozen");
    }

    /// <summary>Every loop pass (at least every 100 ms) while connected.</summary>
    private void Periodic(SimConnect sc)
    {
        var now = _clock.ElapsedMilliseconds;
        Raise(_state.Tick(now));

        if (!_state.HasPmdgData)
        {
            if (now - _lastPmdgRequestMs >= PmdgRequestRepeatMs)
                RequestPmdgData(sc);
            if (!_noPmdgDataWarned && now - _openMs >= NoPmdgDataWarnMs)
            {
                _noPmdgDataWarned = true;
                var hints = string.Join("; ", _state.Aircraft.Select(a => $"{a.Name}: {a.DataBroadcastHint}"));
                Log($"[MSFS] No PMDG data after {NoPmdgDataWarnMs / 1000} s: is a supported PMDG aircraft loaded, with " +
                    $"its data broadcast on ({hints}; restart MSFS after adding it)? " +
                    "Without it there is no autopilot, hydraulics or AP disconnect.");
            }
        }

        if (_apDisconnectSent is { } sent && now - sent.AtMs >= ApDisconnectCheckMs)
        {
            _apDisconnectSent = null;
            var ap = _state.Aircraft[sent.Aircraft].ApDisconnect;
            if ((_state.PitchCmd || _state.RollCmd) && ap.FallbackEvent != null)
            {
                Transmit(sc, AircraftEventId(sent.Aircraft, fallback: true), Pmdg.MouseLeftClick);
                Log($"[MSFS] The yoke AP disconnect did not disengage the autopilot: {ap.FallbackNote}");
            }
        }
    }

    private void Transmit(SimConnect sc, uint eventId, uint data)
        => Send(sc, $"event {eventId}", () => sc.TransmitClientEvent(SimConnect.SIMCONNECT_OBJECT_ID_USER, (SimConnectId)eventId, data,
            SimConnectGroupPriority.Highest, SIMCONNECT_EVENT_FLAG.GROUPID_IS_PRIORITY));

    /// <summary>Makes one SimConnect call and remembers its packet id, so an exception reported later can name it.</summary>
    private void Send(SimConnect sc, string what, Action call)
    {
        call();
        var id = sc.GetLastSentPacketID();
        if (!_sentPackets.TryAdd(id, what))
        {
            _sentPackets[id] = what;
            return;
        }
        _sentOrder.Enqueue(id);
        if (_sentOrder.Count > SentPacketsKept)
            _sentPackets.Remove(_sentOrder.Dequeue());
    }

    private void OnException(SimConnect sender, SIMCONNECT_RECV_EXCEPTION data)
    {
        var what = _sentPackets.GetValueOrDefault(data.dwSendID, $"packet {data.dwSendID}");
        Log($"[MSFS] SimConnect error {(SIMCONNECT_EXCEPTION)data.dwException} on {what}");
    }

    private void OnSimObjectData(SimConnect sender, SIMCONNECT_RECV_SIMOBJECT_DATA data)
    {
        var index = data.dwRequestID - FirstVarId;
        if (index < Vars.Length && data.dwData[0] is SimConnectDouble value)
            Raise(_state.SetVar(Vars[index], value.Value));
    }

    private void OnClientData(SimConnect sender, SIMCONNECT_RECV_CLIENT_DATA data)
    {
        if (data.dwRequestID < FirstFieldId) return;
        var index = data.dwRequestID - FirstFieldId;
        int? value = data.dwData[0] switch
        {
            PmdgByte b => b.Value,
            PmdgUShort u => u.Value,
            _ => null,
        };
        if (value is { } v)
            Raise(_state.SetField((int)(index / IdsPerAircraft), (int)(index % IdsPerAircraft), v, _clock.ElapsedMilliseconds));
    }

    private void OnEvent(SimConnect sender, SIMCONNECT_RECV_EVENT data)
    {
        if (data.uEventID == PauseEventId)
            Raise(_state.SetPause(data.dwData));
    }

    private void Raise(IReadOnlyList<AircraftValueChange> changes)
    {
        foreach (var (value, newValue) in changes)
        {
            var handler = value switch
            {
                AircraftValue.AileronLeft => OnAileronLeftChanged,
                AircraftValue.AileronRight => OnAileronRightChanged,
                AircraftValue.Elevator => OnElevatorChanged,
                AircraftValue.IsStalling => OnIsStallingChanged,
                AircraftValue.SpeedIas => OnSpeedIasChanged,
                AircraftValue.SpeedGround => OnSpeedGroundChanged,
                AircraftValue.AileronCaptain => OnAileronCptnChanged,
                AircraftValue.ElevatorCaptain => OnElevatorCptnChanged,
                AircraftValue.RudderCaptain => OnRudderCaptChanged,
                AircraftValue.TillerCaptain => OnTillerCaptChanged,
                AircraftValue.PitchCmd => OnPitchCmdChanged,
                AircraftValue.RollCmd => OnRollCmdChanged,
                AircraftValue.Hydraulics => OnHydraulicsChanged,
                AircraftValue.McpApDisengage => OnMcpApDisengageChanged,
                AircraftValue.Pause => OnPauseChanged,
                _ => null,
            };
            try
            {
                handler?.Invoke(this, new DataRefValueChangedEventArgs(value.ToString(), newValue));
            }
            catch (Exception ex)
            {
                // A handler's error must not end the connection.
                Log($"[MSFS] Error handling {value}: {ex.Message}");
            }
        }
    }

    private void SetStatus(ConnectionState state, string message)
    {
        bool changed;
        lock (_connectionLock)
        {
            changed = _connectionState != state || _statusMessage != message;
            _connectionState = state;
            _statusMessage = message;
        }
        if (!changed) return;
        try { OnConnectionStateChanged?.Invoke(this, new ConnectionStateEventArgs(state, message)); } catch { }
    }

    private void Log(string message) => _logger?.Log(message);
}
