using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using ACL_SIM_2.Services.Infrastructure;
using Microsoft.FlightSimulator.SimConnect;

namespace ACL_SIM_2.Services.Simulator;

/// <summary>
/// MSFS with the PMDG 737 over SimConnect, local or on another PC (MANUAL.md, "MSFS + PMDG 737"). Values come
/// from MSFS simulation variables and the PMDG data area (<see cref="MsfsPmdgState"/> turns them into what the axes
/// expect from ProSim). One background thread owns the SimConnect connection: it receives, raises the change events
/// (like ProSim's SDK thread) and runs the calls other threads queue (autopilot disconnect, pause).
/// <para>Trim (aileron, rudder) is not available yet: MSFS's trim values stay 0 with the PMDG and its data has none.</para>
/// </summary>
public sealed class MsfsPmdgManager : IAircraftManager
{
    public const string Name = "MSFS (PMDG 737)";
    public const int DefaultPort = 500;

    /// <summary>A remote connect attempt to an unreachable PC blocks about 20 s inside SimConnect.</summary>
    private const int OpenTimeoutMs = 30_000;
    private const int LoopWaitMs = 100;
    /// <summary>A PMDG data request made before the aircraft created its data area may never deliver: repeated until data comes.</summary>
    private const int PmdgRequestRepeatMs = 10_000;
    private const int NoPmdgDataWarnMs = 15_000;
    /// <summary>After the yoke AP disconnect, how long the autopilot may stay engaged before the MCP disengage bar is used.</summary>
    private const int ApDisconnectCheckMs = 1_000;
    private const string ConfigMarker = "; Written by ACL-SIM-2 (MsfsPmdgManager)";

    // SimConnect ids, one range per kind.
    private const uint FirstVarId = 1;
    private const uint PmdgDataAreaId = 1;
    private const uint FirstFieldId = 100;
    private const uint PauseEventId = 200;
    private const uint YokeApDisconnectEventId = 300;
    private const uint McpDisengageBarEventId = 301;
    private const uint FreezeLatLonEventId = 302;
    private const uint FreezeAltitudeEventId = 303;
    private const uint FreezeAttitudeEventId = 304;
    private static readonly uint[] FreezeEventIds = [FreezeLatLonEventId, FreezeAltitudeEventId, FreezeAttitudeEventId];

    private static readonly MsfsVar[] Vars = Enum.GetValues<MsfsVar>();
    private static readonly PmdgField[] Fields = Enum.GetValues<PmdgField>();

    private readonly IAppLogger? _logger;
    private readonly MsfsPmdgState _state;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _connectionLock = new();
    private readonly ConcurrentQueue<(string What, Action<SimConnect> Call)> _calls = new();
    private readonly AutoResetEvent _callQueued = new(false);
    private readonly Dictionary<uint, string> _sentPackets = [];

    private ConnectionState _connectionState = ConnectionState.Disconnected;
    private string _statusMessage = "Not connected";
    private CancellationTokenSource? _loopCts;
    private Thread? _loopThread;
    private bool _isDisposed;

    // Loop thread only.
    private long _openMs;
    private long _lastPmdgRequestMs;
    private bool _noPmdgDataWarned;
    private long _apDisconnectSentMs = -1;

    public MsfsPmdgManager(IAppLogger? logger = null)
    {
        _logger = logger;
        _state = new MsfsPmdgState(Log);
    }

    public string SimulatorName => Name;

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
    /// Connects to MSFS at <paramref name="address"/>: "host" or "host:port" (port <see cref="DefaultPort"/> if
    /// omitted). A local address uses MSFS's local connection; any other is reached through the network listener
    /// set up in the MSFS PC's SimConnect.xml.
    /// </summary>
    public async Task ConnectAsync(string address = "127.0.0.1")
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        StopLoop();

        var (host, port) = ParseAddress(address);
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

    /// <summary>ProSim reference values do not exist here.</summary>
    public double GetProSimRefVal(string refName) => 0;

    /// <summary>
    /// Presses the captain's yoke autopilot disconnect, as a pilot would. If the autopilot is still flying a second
    /// later, the MCP disengage bar is used (it stays down: raise it before engaging the autopilot again).
    /// </summary>
    public void DisengageAP() => Queue("autopilot disconnect", sc =>
    {
        Transmit(sc, YokeApDisconnectEventId, PmdgNg3.MouseLeftClick);
        Transmit(sc, YokeApDisconnectEventId, PmdgNg3.MouseLeftRelease);
        _apDisconnectSentMs = _clock.ElapsedMilliseconds;
    });

    /// <summary>Center Controls freezes the aircraft (<see cref="PauseSim"/>), which keeps the control positions updating.</summary>
    public bool PauseWhileCentering => true;

    /// <summary>
    /// Freezes the aircraft in place (position, altitude, attitude) instead of pausing MSFS: paused, the control
    /// positions stopped updating (even requested per visual frame; the PMDG is paused too), and the centering
    /// reads them throughout (2026-12-14). Frozen, MSFS and the PMDG keep running.
    /// </summary>
    public void PauseSim() => Queue("freeze", sc =>
    {
        foreach (var id in FreezeEventIds) Transmit(sc, id, 1);
        Log("[MSFS] Aircraft frozen in place (position, altitude, attitude) instead of pausing MSFS");
    });

    public void UnpauseSim() => Queue("unfreeze", sc =>
    {
        foreach (var id in FreezeEventIds) Transmit(sc, id, 0);
        Log("[MSFS] Aircraft unfrozen");
    });

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        var thread = _loopThread;
        StopLoop();
        try { thread?.Join(1000); } catch { }
        _callQueued.Dispose();
    }

    /// <summary>"host" or "host:port"; an empty host is this PC.</summary>
    internal static (string Host, int Port) ParseAddress(string? address)
    {
        var text = (address ?? "").Trim();
        var colon = text.LastIndexOf(':');
        if (colon > 0 && int.TryParse(text[(colon + 1)..], out var port) && port is > 0 and < 65536)
            return (text[..colon].Trim(), port);
        return (text.Length == 0 ? "127.0.0.1" : text, DefaultPort);
    }

    internal static bool IsLocal(string host)
        => host is "127.0.0.1" or "localhost" or "::1" || string.Equals(host, Environment.MachineName, StringComparison.OrdinalIgnoreCase);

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
                    Log(IsLocal(host)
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
                    SetStatus(ConnectionState.Disconnected, "MSFS closed the connection");
                    break;
                }
                while (_calls.TryDequeue(out var call))
                {
                    try { call.Call(sc); }
                    catch (COMException ex) { Log($"[MSFS] {call.What} failed: {ex.Message}"); }
                }
                if (State == ConnectionState.Connected)
                    Periodic(sc);
            }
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
                while (_calls.TryDequeue(out _)) { }
            }
            opened.TrySetResult(false);
        }
    }

    /// <summary>
    /// SimConnect reads its network address from SimConnect.cfg in the folder the app runs from: written next to
    /// the exe for a remote MSFS (and the app runs from there), removed again for a local one (if this app wrote it).
    /// </summary>
    private bool PrepareConfig(string host, int port)
    {
        var folder = AppContext.BaseDirectory;
        var path = Path.Combine(folder, "SimConnect.cfg");
        try
        {
            if (IsLocal(host))
            {
                if (File.Exists(path) && File.ReadLines(path).FirstOrDefault() == ConfigMarker)
                    File.Delete(path);
                return true;
            }
            File.WriteAllText(path,
                $"{ConfigMarker}\n[SimConnect]\nProtocol=IPv4\nAddress={host}\nPort={port}\nMaxReceiveSize=41088\nDisableNagle=1\n");
            Directory.SetCurrentDirectory(folder);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus(ConnectionState.Failed, "Cannot write SimConnect.cfg");
            Log($"[MSFS] Cannot write {path} ({ex.Message}): the app folder must be writable to reach MSFS on another PC.");
            return false;
        }
    }

    private void Setup(SimConnect sc)
    {
        _sentPackets.Clear();
        _noPmdgDataWarned = false;
        _apDisconnectSentMs = -1;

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

        Send(sc, $"map {PmdgNg3.DataAreaName}", () => sc.MapClientDataNameToID(PmdgNg3.DataAreaName, (SimConnectId)PmdgDataAreaId));
        foreach (var f in Fields)
        {
            var (offset, size) = PmdgNg3.Layout[f];
            var id = (SimConnectId)(FirstFieldId + (uint)f);
            Send(sc, $"define PMDG {f}", () => sc.AddToClientDataDefinition(id, (uint)offset, (uint)size, 0, SimConnect.SIMCONNECT_UNUSED));
            if (size == 2)
                sc.RegisterStruct<SIMCONNECT_RECV_CLIENT_DATA, PmdgUShort>(id);
            else
                sc.RegisterStruct<SIMCONNECT_RECV_CLIENT_DATA, PmdgByte>(id);
        }
        RequestPmdgData(sc);

        Send(sc, "map yoke AP disconnect", () => sc.MapClientEventToSimEvent((SimConnectId)YokeApDisconnectEventId, $"#{PmdgNg3.EventYokeApDisconnect}"));
        Send(sc, "map MCP disengage bar", () => sc.MapClientEventToSimEvent((SimConnectId)McpDisengageBarEventId, $"#{PmdgNg3.EventMcpDisengageBar}"));
        Send(sc, "map FREEZE_LATITUDE_LONGITUDE_SET", () => sc.MapClientEventToSimEvent((SimConnectId)FreezeLatLonEventId, "FREEZE_LATITUDE_LONGITUDE_SET"));
        Send(sc, "map FREEZE_ALTITUDE_SET", () => sc.MapClientEventToSimEvent((SimConnectId)FreezeAltitudeEventId, "FREEZE_ALTITUDE_SET"));
        Send(sc, "map FREEZE_ATTITUDE_SET", () => sc.MapClientEventToSimEvent((SimConnectId)FreezeAttitudeEventId, "FREEZE_ATTITUDE_SET"));
    }

    private void RequestPmdgData(SimConnect sc)
    {
        _lastPmdgRequestMs = _clock.ElapsedMilliseconds;
        foreach (var f in Fields)
        {
            var id = (SimConnectId)(FirstFieldId + (uint)f);
            Send(sc, $"request PMDG {f}", () => sc.RequestClientData((SimConnectId)PmdgDataAreaId, id, id,
                SIMCONNECT_CLIENT_DATA_PERIOD.ON_SET, SIMCONNECT_CLIENT_DATA_REQUEST_FLAG.CHANGED, 0, 0, 0));
        }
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
                Log($"[MSFS] No PMDG 737 data after {NoPmdgDataWarnMs / 1000} s: is the PMDG 737 loaded, and is " +
                    "EnableDataBroadcast=1 under [SDK] in its 737NG3_Options.ini (restart MSFS after adding it)? " +
                    "Without it there is no autopilot, hydraulics or AP disconnect.");
            }
        }

        if (_apDisconnectSentMs >= 0 && now - _apDisconnectSentMs >= ApDisconnectCheckMs)
        {
            _apDisconnectSentMs = -1;
            if (_state.PitchCmd || _state.RollCmd)
            {
                Transmit(sc, McpDisengageBarEventId, PmdgNg3.MouseLeftClick);
                Log("[MSFS] The yoke AP disconnect did not disengage the autopilot: used the MCP disengage bar " +
                    "(raise it before engaging the autopilot again)");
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
        _sentPackets[sc.GetLastSentPacketID()] = what;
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
        var index = data.dwRequestID - FirstFieldId;
        if (index >= Fields.Length) return;
        int? value = data.dwData[0] switch
        {
            PmdgByte b => b.Value,
            PmdgUShort u => u.Value,
            _ => null,
        };
        if (value is { } v)
            Raise(_state.SetField(Fields[index], v, _clock.ElapsedMilliseconds));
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
