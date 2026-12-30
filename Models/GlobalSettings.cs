namespace ACL_SIM_2.Models;

public class GlobalSettings
{
    /// <summary>Which simulator the app connects to. Read at startup: saving another one in Settings restarts the app.</summary>
    public SimulatorKind Simulator { get; set; } = SimulatorKind.ProSim;

    public string ProsimIp { get; set; } = "127.0.0.1";

    /// <summary>Address of the PC running MSFS (SimConnect network listener, see MANUAL.md).</summary>
    public string MsfsHost { get; set; } = "127.0.0.1";

    /// <summary>Port of the SimConnect network listener in the MSFS PC's SimConnect.xml.</summary>
    public int MsfsPort { get; set; } = 500;

    /// <summary>Connect to the simulator at startup (named for ProSim, kept for existing settings files).</summary>
    public bool AutoConnectProsim { get; set; } = false;
    public bool AutoCenterOnStartup { get; set; } = false;

    /// <summary>
    /// Record trim / hydraulics / speed loop traces (<c>TrimTraceRecorder</c>), for troubleshooting. Off: recording
    /// works on every encoder reading and, while a trace runs, reads the drive once more per reading (half the torque
    /// update rate). Applies at the next start.
    /// </summary>
    public bool RecordTraces { get; set; } = false;

    /// <summary>Limit max angle of the rudder pedals and of the tiller (<c>NoseWheelLimiter</c>). Set in the main window.</summary>
    public SteeringLimitSettings RudderSteeringLimit { get; set; } = new() { MaxDegrees = SteeringLimitSettings.DefaultRudderDegrees };
    public SteeringLimitSettings TillerSteeringLimit { get; set; } = new() { MaxDegrees = SteeringLimitSettings.DefaultTillerDegrees };

    /// <summary>
    /// Where MSFS is reached over SimConnect while <paramref name="simulator"/> runs: with ProSim, MSFS runs on the
    /// ProSim PC (at <see cref="MsfsPort"/>).
    /// </summary>
    public string SimConnectAddressFor(SimulatorKind simulator)
        => $"{(simulator == SimulatorKind.MsfsPmdg ? MsfsHost : ProsimIp)}:{MsfsPort}";

    /// <summary>
    /// The address <see cref="Services.Simulator.IAircraftManager.ConnectAsync"/> takes for <paramref name="simulator"/>
    /// (the one running, which differs from <see cref="Simulator"/> until the app restarts after a change).
    /// </summary>
    public string AddressFor(SimulatorKind simulator) => simulator == SimulatorKind.MsfsPmdg ? $"{MsfsHost}:{MsfsPort}" : ProsimIp;
}
