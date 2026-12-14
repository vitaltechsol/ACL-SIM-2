namespace ACL_SIM_2.Models;

/// <summary>The simulator the axes follow (Settings; applied when the app starts).</summary>
public enum SimulatorKind
{
    /// <summary>ProSim-AR 737 (ProSimSDK).</summary>
    ProSim,

    /// <summary>Microsoft Flight Simulator with the PMDG 737, over SimConnect (local or remote).</summary>
    MsfsPmdg,
}
