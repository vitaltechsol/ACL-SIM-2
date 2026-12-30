namespace ACL_SIM_2.Models;

/// <summary>
/// The measured feel of an aircraft, all axes: everything a feel file would hold. Plain data (it serializes to JSON) and
/// passed to <see cref="Axis"/>, so reading it from a file only means deserializing it; for now it is <see cref="Boeing737"/>.
/// </summary>
public sealed record FeelConfig
{
    public AxisFeelConfig? Pitch { get; init; }
    public AxisFeelConfig? Roll { get; init; }
    public AxisFeelConfig? Rudder { get; init; }
    public AxisFeelConfig? Tiller { get; init; }

    /// <summary>The 737NG. No data for the tiller, nor for the rudder without hydraulic power.</summary>
    public static FeelConfig Boeing737 { get; } = new()
    {
        Pitch = new() { Normal = FeelCurveConfig.Elevator737 },
        Roll = new() { Normal = FeelCurveConfig.Aileron737, HydraulicsOff = FeelCurveConfig.AileronManualReversion737 },
        Rudder = new() { Normal = FeelCurveConfig.Rudder737 },
    };

    /// <summary>The curves of the axis called <paramref name="axisName"/>, or null when there are none.</summary>
    public AxisFeelConfig? ForAxis(string axisName) => axisName?.ToUpperInvariant() switch
    {
        "PITCH" => Pitch,
        "ROLL" => Roll,
        "RUDDER" => Rudder,
        "TILLER" => Tiller,
        _ => null
    };
}
