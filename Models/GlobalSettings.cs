using System.Text.Json.Serialization;

namespace ACL_SIM_2.Models;

public class GlobalSettings
{
    /// <summary>Which simulator the app connects to. A change applies at the next start.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<SimulatorKind>))]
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
    /// The address <see cref="Services.Simulator.IAircraftManager.ConnectAsync"/> takes for <paramref name="simulator"/>
    /// (the one running, which differs from <see cref="Simulator"/> until the app restarts after a change).
    /// </summary>
    public string AddressFor(SimulatorKind simulator) => simulator == SimulatorKind.MsfsPmdg ? $"{MsfsHost}:{MsfsPort}" : ProsimIp;
}
