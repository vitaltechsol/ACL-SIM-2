namespace ACL_SIM_2.Services.Simulator;

/// <summary>
/// Defines the contract for aircraft simulator managers.
/// This interface allows for easy swapping between different aircraft SDKs (ProSim, PMDG, etc.).
/// </summary>
public interface IAircraftManager : IDisposable
{
    /// <summary>The simulator, as shown to the user ("ProSim", "MSFS (PMDG 737)").</summary>
    string SimulatorName { get; }

    /// <summary>
    /// Which simulator this is. A centering gain learned with one is not used with another: they read the pilot's
    /// controls from different inputs.
    /// </summary>
    Models.SimulatorKind Kind { get; }

    // Connection Management
    /// <summary>
    /// Current connection state.
    /// </summary>
    ConnectionState State { get; }

    /// <summary>
    /// Current status message.
    /// </summary>
    string StatusMessage { get; }

    /// <summary>
    /// Event raised when connection state changes.
    /// </summary>
    event EventHandler<ConnectionStateEventArgs>? OnConnectionStateChanged;

    /// <summary>
    /// Connects to the aircraft simulator at the specified IP address.
    /// </summary>
    /// <param name="ipAddress">Simulator server IP address.</param>
    /// <returns>Task that completes when connection attempt finishes</returns>
    Task ConnectAsync(string ipAddress = "127.0.0.1");

    /// <summary>
    /// Disconnects from the aircraft simulator.
    /// </summary>
    void Disconnect();

    // Flight Control Positions (Autopilot/Actuator positions)
    double AileronLeft { get; }
    double AileronRight { get; }
    double Elevator { get; }

    // Trim Positions
    double TrimElevator { get; }
    double TrimAileron { get; }
    double TrimRudder { get; }

    // Flight State
    bool IsStalling { get; }
    double SpeedIas { get; }

    // Captain's Control Positions (Physical control positions)
    double AileronCptn { get; }
    double ElevatorCptn { get; }
    double RudderCapt { get; }
    double TillerCapt { get; }

    // Autopilot State
    bool PitchCmd { get; }
    bool RollCmd { get; }

    // Aircraft Systems
    /// <summary>Hydraulic pressures, FLT CONTROL switches, standby rudder and nose wheel steering (one snapshot).</summary>
    Models.HydraulicReadings Hydraulics { get; }
    bool McpApDisengage { get; }
    bool Pause { get; }
    double SpeedGround { get; }

    // Events for value changes
    event EventHandler<DataRefValueChangedEventArgs>? OnAileronLeftChanged;
    event EventHandler<DataRefValueChangedEventArgs>? OnAileronRightChanged;
    event EventHandler<DataRefValueChangedEventArgs>? OnElevatorChanged;
    event EventHandler<DataRefValueChangedEventArgs>? OnTrimElevatorChanged;
    event EventHandler<DataRefValueChangedEventArgs>? OnTrimAileronChanged;
    event EventHandler<DataRefValueChangedEventArgs>? OnTrimRudderChanged;
    event EventHandler<DataRefValueChangedEventArgs>? OnIsStallingChanged;
    event EventHandler<DataRefValueChangedEventArgs>? OnSpeedIasChanged;
    event EventHandler<DataRefValueChangedEventArgs>? OnAileronCptnChanged;
    event EventHandler<DataRefValueChangedEventArgs>? OnElevatorCptnChanged;
    event EventHandler<DataRefValueChangedEventArgs>? OnRudderCaptChanged;
    event EventHandler<DataRefValueChangedEventArgs>? OnTillerCaptChanged;
    event EventHandler<DataRefValueChangedEventArgs>? OnPitchCmdChanged;
    event EventHandler<DataRefValueChangedEventArgs>? OnRollCmdChanged;
    /// <summary>Raised when any of the values in <see cref="Hydraulics"/> changes.</summary>
    event EventHandler<DataRefValueChangedEventArgs>? OnHydraulicsChanged;
    event EventHandler<DataRefValueChangedEventArgs>? OnMcpApDisengageChanged;
    event EventHandler<DataRefValueChangedEventArgs>? OnPauseChanged;
    event EventHandler<DataRefValueChangedEventArgs>? OnSpeedGroundChanged;

    // Control Methods
    /// <summary>
    /// Disengage the autopilot.
    /// </summary>
    void DisengageAP();

    /// <summary>
    /// Center Controls is starting: hold the aircraft so it does not react to the controls moving, while their
    /// positions keep updating (the centering reads them throughout). ProSim is paused; MSFS is not (paused, it stops
    /// updating them) but the aircraft frozen in place, after unpausing it if it is paused. Calls nest: the hold lasts
    /// until the last release, and an already paused simulator stays paused once released.
    /// </summary>
    /// <param name="readsControls">
    /// True when a control being centered is centered against the simulator's reading of it. False when every one
    /// sends its own position (<see cref="Models.AxisSettings.SendPositionToSimulator"/>, centered on its hard stop):
    /// nothing is read from the simulator, so a paused MSFS stays paused and the centering is never refused.
    /// </param>
    /// <returns>
    /// False when the centering must not run: the control positions would not update (MSFS stays paused, e.g. with
    /// a menu or its settings open). The simulator has logged why, and nothing is held (no release needed). Throws
    /// when it cannot be held for another reason (not connected): the centering may still run, unheld.
    /// </returns>
    Task<bool> HoldForCenteringAsync(bool readsControls);

    /// <summary>Undo <see cref="HoldForCenteringAsync"/> (the last of nested calls does).</summary>
    void ReleaseAfterCentering();

    /// <summary>
    /// The pilot's control position, sent by the app instead of read by the simulator from the control's hardware
    /// (<see cref="Models.AxisSettings.SendPositionToSimulator"/>): <paramref name="simAxisValue"/> on ProSim's scale,
    /// 0..1024 with 512 at center (<see cref="Models.SimInputMath"/>). Called on the encoder thread at its rate: never
    /// blocks and never throws. The latest value wins; dropped while not connected.
    /// </summary>
    void SendControlInput(ControlInput input, double simAxisValue);
}
