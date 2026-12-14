using System.Text.Json.Serialization;

namespace ACL_SIM_2.Models;

/// <summary>The simulator the axes follow (Settings; applied when the app starts). Saved by name.</summary>
[JsonConverter(typeof(SimulatorKindJsonConverter))]
public enum SimulatorKind
{
    /// <summary>ProSim-AR 737 (ProSimSDK).</summary>
    ProSim,

    /// <summary>Microsoft Flight Simulator with a PMDG aircraft, over SimConnect (local or remote).</summary>
    MsfsPmdg,
}
