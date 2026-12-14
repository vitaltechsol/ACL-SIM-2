namespace ACL_SIM_2.Services.Simulator;

/// <summary>
/// Defines the contract for aircraft simulator managers.
/// This interface allows for easy swapping between different aircraft SDKs (ProSim, PMDG, etc.).
/// </summary>
public interface IAircraftManager : IDisposable
{
    /// <summary>
    /// The simulator, as shown to the user ("ProSim", "MSFS (PMDG 737)"). A centering gain learned with one is not
    /// used with another: the two read the pilot's controls from different inputs.
    /// </summary>
    string SimulatorName { get; }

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
    Task ConnectAsync(string ipAddress = "127.0.0.0");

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
    /// Whether Center Controls pauses the simulator while it runs. Only if the control positions keep updating
    /// while paused: the centering reads them throughout.
    /// </summary>
    bool PauseWhileCentering { get; }

    /// <summary>
    /// Pause the simulator for Center Controls: the aircraft must not react to the controls moving, while their
    /// positions keep updating (MSFS: the aircraft is frozen in place instead, see <see cref="MsfsPmdgManager"/>).
    /// </summary>
    void PauseSim();

    /// <summary>
    /// Undo <see cref="PauseSim"/>.
    /// </summary>
    void UnpauseSim();

    /// <summary>
    /// Gets a reference value from the simulator by name.
    /// </summary>
    /// <param name="refName">Name of the reference variable</param>
    /// <returns>The current value of the reference variable</returns>
    double GetProSimRefVal(string refName);
}
