using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Infrastructure;
using ProSimSDK;

namespace ACL_SIM_2.Services.Simulator;

/// <summary>
/// Manages connection to ProSim and provides access to simulator data.
/// </summary>
public class ProSimManager : IAircraftManager
{
    // DataRef Constants
    // These values are used to calculate the Auto-Pilot position (Also difference in target for auto-pilot disconnect from control movement):
    public const string AILERON_LEFT = "aircraft.flightControls.leftAileron";
    public const string AILERON_RIGHT = "aircraft.flightControls.rightAileron";
    public const string ELEVATOR = "aircraft.flightControls.elevator";
    // To calculate if the axis is trimming and position:
    public const string TRIM_ELEVATOR = "aircraft.flightControls.trim.elevator";
    public const string TRIM_AILERON = "aircraft.flightControls.trim.aileron.units";
    public const string TRIM_RUDDER = "aircraft.flightControls.trim.rudder.units";
    // If aircraft is stalling, add additional torque:
    public const string IS_STALLING = "system.gates.B_STICKSHAKER";
    // To add additional torque based on airspeed:
    public const string SPEED_IAS = "aircraft.speed.ias";
    // To center motors based on axis position:
    public const string AILERON_CPTN = "system.analog.A_FC_AILERON_CAPT";
    public const string ELEVATOR_CPTN = "system.analog.A_FC_ELEVATOR_CAPT";
    public const string RUDDER_CAPT = "system.analog.A_FC_RUDDER_CAPT";
    public const string TILLER_CAPT = "system.analog.A_FC_TILLER_CAPT";
    // The pilot's controls sent by the app (AxisSettings.SendPositionToSimulator): 0..1024, 512 = center, two decimals.
    public const string AILERON_CPTN_INPUT = "system.analog.A_DOUBLE_FC_AILERON_CAPT";
    public const string ELEVATOR_CPTN_INPUT = "system.analog.A_DOUBLE_FC_ELEVATOR_CAPT";
    public const string RUDDER_CAPT_INPUT = "system.analog.A_DOUBLE_FC_RUDDER_CAPT";
    public const string TILLER_CAPT_INPUT = "system.analog.A_DOUBLE_FC_TILLER_CAPT";
    // Is auto-pilot on for Pitch:
    public const string PITCH_CMD = "system.gates.B_PITCH_CMD";
    // Is auto-pilot on for Roll: 
    public const string ROLL_CMD = "system.gates.B_ROLL_CMD";
    // Hydraulic power to the controls (HYDRAULICS.md, HydraulicsMath):
    public const string HYD_PRESSURE_A = "aircraft.hydraulics.sysA.pressure";       // psi
    public const string HYD_PRESSURE_B = "aircraft.hydraulics.sysB.pressure";       // psi
    public const string FLT_CTRL_A = "system.switches.S_OH_FLT_CTRL_A";             // 0 Off, 1 Stby Rud, 2 A On
    public const string FLT_CTRL_B = "system.switches.S_OH_FLT_CTRL_B";             // 0 Off, 1 Stby Rud, 2 B On
    public const string STBY_RUD_ON = "system.indicators.I_OH_STDBY_RUD_ON";        // light: standby rudder valve open
    public const string STBY_LOW_PRESS = "system.indicators.I_OH_HYD_STBY_LOW_PRESS"; // light: standby pump pressure low
    public const string NOSEWHEEL_STEERING = "system.switches.S_MIP_NOSEWHEEL_STEERING"; // 0 Normal (A), 1 Alternate (B)
    // Has auto-pilot been disengaged:
    public const string MCP_AP_DISENGAGE = "system.switches.S_MCP_AP_DISENGAGE";
    // For pausing the simulator:
    public const string PAUSE = "simulator.pause";
    // Not used (Todo: remove)
    public const string SPEED_GROUND = "aircraft.speed.ground";

    private readonly object _connectionLock = new object();
    private CancellationTokenSource? _prosimConnectCts;
    private ConnectionState _connectionState = ConnectionState.Disconnected;
    private string _statusMessage = "Not connected";
    private string _lastConnectedIp = "192.168.1.142";
    private bool _isDisposed;

    private readonly ProSimConnect connection;
    private DataRef? _mcpApDisengageWriteRef;
    private DataRef? _pauseWriteRef;

    // DataRef collections
    private readonly Dictionary<string, DataRef> _dataRefs = new();
    private readonly Dictionary<string, double> _doubleValues = new();
    private readonly Dictionary<string, bool> _boolValues = new();

    // DataRef metadata: name -> isBoolean
    private readonly Dictionary<string, bool> _dataRefMetadata = new()
    {
        { AILERON_LEFT, false },
        { AILERON_RIGHT, false },
        { ELEVATOR, false },
        { TRIM_ELEVATOR, false },
        { TRIM_AILERON, false },
        { TRIM_RUDDER, false },
        { IS_STALLING, true },
        { SPEED_IAS, false },
        { AILERON_CPTN, false },
        { ELEVATOR_CPTN, false },
        { RUDDER_CAPT, false },
        { TILLER_CAPT, false },
        { PITCH_CMD, true },
        { ROLL_CMD, true },
        { HYD_PRESSURE_A, false },
        { HYD_PRESSURE_B, false },
        { FLT_CTRL_A, false },
        { FLT_CTRL_B, false },
        { STBY_RUD_ON, true },
        { STBY_LOW_PRESS, true },
        { NOSEWHEEL_STEERING, false },
        { MCP_AP_DISENGAGE, true },
        { PAUSE, true },
        { SPEED_GROUND, false }
    };

    private readonly IAppLogger? _logger;

    private readonly Lock _holdLock = new();
    private int _holds;
    private bool _pausedForCentering;

    // Control inputs sent by the app (SendControlInput): written by their own thread, since a DataRef write goes
    // through the SDK connection and must never hold up the encoder thread that sets them.
    private readonly PendingControlInputs _controlInputs = new();
    private readonly AutoResetEvent _controlInputQueued = new(false);
    private readonly Lock _controlInputLock = new();
    private Thread? _controlInputThread;
    /// <summary>Raised at each disconnect: the writer thread drops its DataRefs (they belong to the old connection).</summary>
    private int _connectionGeneration;

    public ProSimManager(IAppLogger? logger = null)
    {
        _logger = logger;
        connection = new ProSimConnect();
        connection.onConnect += Connection_onConnect;
        connection.onDisconnect += Connection_onDisconnect;
    }

    public const string Name = "ProSim";

    public string SimulatorName => Name;

    public SimulatorKind Kind => SimulatorKind.ProSim;

    /// <summary>
    /// Current connection state.
    /// </summary>
    public ConnectionState State
    {
        get
        {
            lock (_connectionLock)
            {
                return _connectionState;
            }
        }
        private set
        {
            lock (_connectionLock)
            {
                if (_connectionState == value) return;
                _connectionState = value;
            }
            OnConnectionStateChanged?.Invoke(this, new ConnectionStateEventArgs(value, _statusMessage));
        }
    }

    /// <summary>
    /// Current status message.
    /// </summary>
    public string StatusMessage
    {
        get
        {
            lock (_connectionLock)
            {
                return _statusMessage;
            }
        }
        private set
        {
            lock (_connectionLock)
            {
                _statusMessage = value;
            }
        }
    }

    /// <summary>
    /// Event raised when connection state changes.
    /// </summary>
    public event EventHandler<ConnectionStateEventArgs>? OnConnectionStateChanged;

    // Public properties to expose values
    public double AileronLeft => _doubleValues.GetValueOrDefault(AILERON_LEFT) * 10000;
    public double AileronRight => _doubleValues.GetValueOrDefault(AILERON_RIGHT) * 10000;
    public double Elevator => _doubleValues.GetValueOrDefault(ELEVATOR) * 10000;
    public double TrimElevator => _doubleValues.GetValueOrDefault(TRIM_ELEVATOR);
    public double TrimAileron => _doubleValues.GetValueOrDefault(TRIM_AILERON);
    public double TrimRudder => _doubleValues.GetValueOrDefault(TRIM_RUDDER);
    public bool IsStalling => _boolValues.GetValueOrDefault(IS_STALLING);
    public double SpeedIas => _doubleValues.GetValueOrDefault(SPEED_IAS);
    public double AileronCptn => _doubleValues.GetValueOrDefault(AILERON_CPTN);
    public double ElevatorCptn => _doubleValues.GetValueOrDefault(ELEVATOR_CPTN);
    public double RudderCapt => _doubleValues.GetValueOrDefault(RUDDER_CAPT);
    public double TillerCapt => _doubleValues.GetValueOrDefault(TILLER_CAPT);
    public bool PitchCmd => _boolValues.GetValueOrDefault(PITCH_CMD);
    public bool RollCmd => _boolValues.GetValueOrDefault(ROLL_CMD);
    // Built on the ProSim SDK thread (the one that writes the value dictionaries) and read from any thread.
    private readonly object _hydraulicsLock = new object();
    private Models.HydraulicReadings _hydraulics;

    public Models.HydraulicReadings Hydraulics
    {
        get { lock (_hydraulicsLock) return _hydraulics; }
    }

    // Pressures to whole psi: ProSim sends fractions that jitter, which would raise OnHydraulicsChanged for nothing.
    private Models.HydraulicReadings BuildHydraulicReadings() => new(
        PressureA: _doubleValues.TryGetValue(HYD_PRESSURE_A, out var a) ? Math.Round(a) : null,
        PressureB: _doubleValues.TryGetValue(HYD_PRESSURE_B, out var b) ? Math.Round(b) : null,
        FltControlA: _doubleValues.TryGetValue(FLT_CTRL_A, out var fa) ? (int)Math.Round(fa) : Models.HydraulicsMath.FltControlOn,
        FltControlB: _doubleValues.TryGetValue(FLT_CTRL_B, out var fb) ? (int)Math.Round(fb) : Models.HydraulicsMath.FltControlOn,
        StandbyRudderOn: _boolValues.GetValueOrDefault(STBY_RUD_ON),
        StandbyLowPressure: _boolValues.GetValueOrDefault(STBY_LOW_PRESS),
        NoseWheelSteeringAlternate: _doubleValues.GetValueOrDefault(NOSEWHEEL_STEERING) >= 0.5);
    public bool McpApDisengage => _boolValues.GetValueOrDefault(MCP_AP_DISENGAGE);
    public bool Pause => _boolValues.GetValueOrDefault(PAUSE);
    public double SpeedGround => _doubleValues.GetValueOrDefault(SPEED_GROUND);

    // Events for value changes
    public event EventHandler<DataRefValueChangedEventArgs>? OnAileronLeftChanged;
    public event EventHandler<DataRefValueChangedEventArgs>? OnAileronRightChanged;
    public event EventHandler<DataRefValueChangedEventArgs>? OnElevatorChanged;
    public event EventHandler<DataRefValueChangedEventArgs>? OnTrimElevatorChanged;
    public event EventHandler<DataRefValueChangedEventArgs>? OnTrimAileronChanged;
    public event EventHandler<DataRefValueChangedEventArgs>? OnTrimRudderChanged;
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
    /// Connects to ProSim at the specified IP address.
    /// </summary>
    /// <param name="prosimIp">ProSim server IP address. Defaults to 192.168.1.142</param>
    /// <returns>Task that completes when connection attempt finishes</returns>
    public async Task ConnectAsync(string prosimIp = "127.0.0.0")
    {
        if (_isDisposed)
            throw new ObjectDisposedException(nameof(ProSimManager));

        // Cancel any existing connection attempt
        try { _prosimConnectCts?.Cancel(); } catch { }
        _prosimConnectCts = new CancellationTokenSource();
        var token = _prosimConnectCts.Token;

        _lastConnectedIp = prosimIp;
        SetStatus(ConnectionState.Connecting, $"Connecting to {prosimIp}...");

        // Safe background connect (no crash on timeout)
        Task<Exception?> connectTask = Task.Run(() =>
        {
            try
            {
                connection.Connect(prosimIp);
                return (Exception?)null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }, token);

        Task timeoutTask = Task.Delay(TimeSpan.FromSeconds(5), token);

        Task completed;
        try
        {
            completed = await Task.WhenAny(connectTask, timeoutTask);
        }
        catch (OperationCanceledException)
        {
            SetStatus(ConnectionState.Disconnected, "Connection cancelled");
            return;
        }

        if (completed == timeoutTask)
        {
            // Observe connectTask result so it can't crash later
            _ = connectTask.ContinueWith(t => { var _ignore = t.Result; }, TaskScheduler.Default);
            SetStatus(ConnectionState.Failed, $"Timeout connecting to {prosimIp}");
            return;
        }

        var err = await connectTask;
        if (err != null)
        {
            SetStatus(ConnectionState.Failed, $"Failed: {err.Message}");
            return;
        }

        SetStatus(ConnectionState.Connected, $"Connected");
    }

    /// <summary>
    /// Disconnects from ProSim.
    /// </summary>
    public void Disconnect()
    {
        if (_isDisposed) return;

        try
        {
            _prosimConnectCts?.Cancel();
        }
        catch { }

        try
        {
            // ProSim SDK connection will auto-disconnect on disposal
            // connection?.Close(); // Method not available in ProSim SDK
        }
        catch { }

        SetStatus(ConnectionState.Disconnected, "Disconnected");
    }

    public void DisengageAP()
    {
        WriteDataRefValue(MCP_AP_DISENGAGE, 1);
    }

    /// <summary>
    /// Pauses ProSim, unless it already is (it reads the controls' hardware itself, paused or not). Nested calls
    /// are counted: only the first pauses. Never refuses: paused or not, ProSim keeps reading the controls
    /// (so <paramref name="readsControls"/> changes nothing).
    /// </summary>
    public Task<bool> HoldForCenteringAsync(bool readsControls)
    {
        lock (_holdLock)
        {
            if (_holds == 0 && !Pause)
            {
                WriteDataRefValue(PAUSE, true);
                _pausedForCentering = true;
                _logger?.Log("[ProSim] Paused for centering");
            }
            _holds++;
        }
        return Task.FromResult(true);
    }

    /// <summary>Unpauses ProSim when the last hold ends, if <see cref="HoldForCenteringAsync"/> paused it.</summary>
    public void ReleaseAfterCentering()
    {
        lock (_holdLock)
        {
            if (_holds == 0 || --_holds > 0 || !_pausedForCentering) return;
            _pausedForCentering = false;
            WriteDataRefValue(PAUSE, false);
            _logger?.Log("[ProSim] Unpaused after centering");
        }
    }

    /// <summary>Queues the control position for A_DOUBLE_FC_*_CAPT (written by its own thread, latest value wins).</summary>
    public void SendControlInput(ControlInput input, double simAxisValue)
    {
        if (_isDisposed || State != ConnectionState.Connected) return;
        if (!_controlInputs.Set(input, simAxisValue)) return;
        try
        {
            EnsureControlInputThread();
            _controlInputQueued.Set();
        }
        catch (ObjectDisposedException) { } // disposed meanwhile
    }

    private static string ControlInputDataRef(ControlInput input) => input switch
    {
        ControlInput.Elevator => ELEVATOR_CPTN_INPUT,
        ControlInput.Aileron => AILERON_CPTN_INPUT,
        ControlInput.Rudder => RUDDER_CAPT_INPUT,
        _ => TILLER_CAPT_INPUT,
    };

    private void EnsureControlInputThread()
    {
        lock (_controlInputLock)
        {
            if (_controlInputThread != null) return;
            _controlInputThread = new Thread(WriteControlInputs) { IsBackground = true, Name = "ProSim control inputs" };
            _controlInputThread.Start();
        }
    }

    /// <summary>
    /// Writer thread: writes the queued control inputs until disposed. A failed write is logged once until a write
    /// succeeds again (it would otherwise be logged at the encoder rate).
    /// </summary>
    private void WriteControlInputs()
    {
        var dataRefs = new Dictionary<ControlInput, DataRef>();
        var generation = Volatile.Read(ref _connectionGeneration);
        var failing = false;
        while (!_isDisposed)
        {
            try { _controlInputQueued.WaitOne(500); }
            catch (ObjectDisposedException) { return; }

            var current = Volatile.Read(ref _connectionGeneration);
            if (current != generation)
            {
                dataRefs.Clear();
                generation = current;
            }
            if (_isDisposed || State != ConnectionState.Connected) continue;

            foreach (var (input, value) in _controlInputs.Take())
            {
                var name = ControlInputDataRef(input);
                try
                {
                    if (!dataRefs.TryGetValue(input, out var dataRef))
                        dataRefs[input] = dataRef = new DataRef(name, connection);
                    dataRef.value = value;
                    failing = false;
                }
                catch (Exception ex)
                {
                    dataRefs.Remove(input);
                    if (!failing) _logger?.Log($"[ProSim] Could not send the control position to {name}: {ex.Message}");
                    failing = true;
                }
            }
        }
    }

    private void WriteDataRefValue(string dataRefName, object value)
    {
        if (_isDisposed)
            throw new ObjectDisposedException(nameof(ProSimManager));

        if (State != ConnectionState.Connected)
            throw new InvalidOperationException("Not connected to ProSim");

        try
        {
            var numericValue = value switch
            {
                bool boolValue => boolValue ? 1.0 : 0.0,
                IConvertible convertible => convertible.ToDouble(System.Globalization.CultureInfo.InvariantCulture),
                _ => throw new InvalidOperationException($"Unsupported DataRef value type: {value.GetType().Name}")
            };

            var dataRef = GetWritableDataRef(dataRefName);
            dataRef.value = value;

            if (_dataRefMetadata.TryGetValue(dataRefName, out var isBoolean))
            {
                if (isBoolean)
                {
                    _boolValues[dataRefName] = value is bool boolValue ? boolValue : numericValue != 0;
                }
                else
                {
                    _doubleValues[dataRefName] = Math.Round(numericValue, 3);
                }

                InvokeChangeEvent(dataRefName, numericValue);
            }
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Failed to write value for '{dataRefName}': {ex.Message}", ex);
        }
    }

    private DataRef GetWritableDataRef(string dataRefName)
    {
        return dataRefName switch
        {
            MCP_AP_DISENGAGE => _mcpApDisengageWriteRef ??= new DataRef(MCP_AP_DISENGAGE, connection),
            PAUSE => _pauseWriteRef ??= new DataRef(PAUSE, connection),
            _ => new DataRef(dataRefName, connection)
        };
    }

    private void SetStatus(ConnectionState state, string message)
    {
        StatusMessage = message;
        State = state;
    }

    // Event handlers for ProSim connection events
    private void Connection_onConnect()
    {
        // Called when ProSim notifies successful connection
        SetStatus(ConnectionState.Connected, $"Connected");
        InitializeDataRefs();
    }

    private void Connection_onDisconnect()
    {
        // Called when ProSim notifies disconnection
        SetStatus(ConnectionState.Disconnected, "Disconnected from ProSim");
        CleanupDataRefs();
    }

    /// <summary>
    /// Initialize all DataRef subscriptions when connected.
    /// </summary>
    private void InitializeDataRefs()
    {
        try
        {
            foreach (var (dataRefName, _) in _dataRefMetadata)
            {
                var dataRef = new DataRef(dataRefName, 5, connection);
                dataRef.onDataChange += DataRef_onDataChange;
                _dataRefs[dataRefName] = dataRef;
            }
        }
        catch (Exception ex)
        {
            // Without these the axes get no ProSim values (positions, autopilot, trim, hydraulics).
            _logger?.Log($"[ProSim] Error initializing DataRefs: {ex.Message}");
        }
    }

    /// <summary>
    /// Cleanup all DataRef subscriptions.
    /// </summary>
    private void CleanupDataRefs()
    {
        try
        {
            foreach (var (_, dataRef) in _dataRefs)
            {
                dataRef.onDataChange -= DataRef_onDataChange;
            }
            _dataRefs.Clear();
            _doubleValues.Clear();
            _boolValues.Clear();
            lock (_hydraulicsLock) _hydraulics = default;
            _mcpApDisengageWriteRef = null;
            _pauseWriteRef = null;
            // Control inputs: the writer drops its DataRefs, and each input is sent again at the next connection.
            Interlocked.Increment(ref _connectionGeneration);
            _controlInputs.Clear();
            // A new connection starts unheld: ProSim may have been restarted, unpaused.
            lock (_holdLock)
            {
                _holds = 0;
                _pausedForCentering = false;
            }
        }
        catch (Exception ex)
        {
            _logger?.Log($"[ProSim] Error cleaning up DataRefs: {ex.Message}");
        }
    }

    // Generic DataRef change handler
    private void DataRef_onDataChange(DataRef dataRef)
    {
        // Find the dataRef name by searching the dictionary
        string? dataRefName = null;
        foreach (var kvp in _dataRefs)
        {
            if (kvp.Value == dataRef)
            {
                dataRefName = kvp.Key;
                break;
            }
        }

        if (dataRefName == null)
            return;

        var rawValue = Convert.ToDouble(dataRef.value);
        var roundedValue = Math.Round(rawValue, 3);

        if (_dataRefMetadata.TryGetValue(dataRefName, out var isBoolean))
        {
            if (isBoolean)
            {
                _boolValues[dataRefName] = rawValue != 0;
            }
            else
            {
                _doubleValues[dataRefName] = roundedValue;
            }

            // Invoke the specific event
            InvokeChangeEvent(dataRefName, rawValue);
        }
    }

    // Helper to invoke the appropriate change event
    private void InvokeChangeEvent(string dataRefName, double value)
    {
        var eventArgs = new DataRefValueChangedEventArgs(dataRefName, value);

        switch (dataRefName)
        {
            case AILERON_LEFT: OnAileronLeftChanged?.Invoke(this, eventArgs); break;
            case AILERON_RIGHT: OnAileronRightChanged?.Invoke(this, eventArgs); break;
            case ELEVATOR: OnElevatorChanged?.Invoke(this, eventArgs); break;
            case TRIM_ELEVATOR: OnTrimElevatorChanged?.Invoke(this, eventArgs); break;
            case TRIM_AILERON: OnTrimAileronChanged?.Invoke(this, eventArgs); break;
            case TRIM_RUDDER: OnTrimRudderChanged?.Invoke(this, eventArgs); break;
            case IS_STALLING: OnIsStallingChanged?.Invoke(this, eventArgs); break;
            case SPEED_IAS: OnSpeedIasChanged?.Invoke(this, eventArgs); break;
            case AILERON_CPTN: OnAileronCptnChanged?.Invoke(this, eventArgs); break;
            case ELEVATOR_CPTN: OnElevatorCptnChanged?.Invoke(this, eventArgs); break;
            case RUDDER_CAPT: OnRudderCaptChanged?.Invoke(this, eventArgs); break;
            case TILLER_CAPT: OnTillerCaptChanged?.Invoke(this, eventArgs); break;
            case PITCH_CMD: OnPitchCmdChanged?.Invoke(this, eventArgs); break;
            case ROLL_CMD: OnRollCmdChanged?.Invoke(this, eventArgs); break;
            case HYD_PRESSURE_A:
            case HYD_PRESSURE_B:
            case FLT_CTRL_A:
            case FLT_CTRL_B:
            case STBY_RUD_ON:
            case STBY_LOW_PRESS:
            case NOSEWHEEL_STEERING:
                var readings = BuildHydraulicReadings();
                lock (_hydraulicsLock)
                {
                    if (readings == _hydraulics) break; // nothing the axes use changed
                    _hydraulics = readings;
                }
                OnHydraulicsChanged?.Invoke(this, eventArgs); break;
            case MCP_AP_DISENGAGE: OnMcpApDisengageChanged?.Invoke(this, eventArgs); break;
            case PAUSE: OnPauseChanged?.Invoke(this, eventArgs); break;
            case SPEED_GROUND: OnSpeedGroundChanged?.Invoke(this, eventArgs); break;
        }
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        try
        {
            _prosimConnectCts?.Cancel();
            _prosimConnectCts?.Dispose();
        }
        catch { }

        try
        {
            CleanupDataRefs();

            if (connection != null)
            {
                connection.onConnect -= Connection_onConnect;
                connection.onDisconnect -= Connection_onDisconnect;
            }
        }
        catch { }

        // The writer thread sees _isDisposed and ends.
        try { _controlInputQueued.Set(); } catch { }
        try { _controlInputThread?.Join(1000); } catch { }
        try { _controlInputQueued.Dispose(); } catch { }
    }
}
