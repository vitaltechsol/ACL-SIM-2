namespace ACL_SIM_2.Models;

/// <summary>
/// The numbers of a feel curve, as measured on the aircraft: force against deflection on each side of center, joined by
/// straight lines. Each side starts at 0 degrees and ends at its stop. Plain data (it serializes to JSON), so the curve
/// can later be read from a file; for now the values are the ones below. <see cref="FeelCurve"/> does the math.
/// </summary>
public sealed record FeelCurveConfig
{
    /// <summary>Left of center (Pitch: forward, nose down).</summary>
    public required FeelPoint[] Left { get; init; }

    /// <summary>Right of center (Pitch: aft, nose up).</summary>
    public required FeelPoint[] Right { get; init; }

    /// <summary>
    /// 737 control column at zero airspeed: hydraulic systems A and B normal (190-210 psi at the feel cylinder),
    /// stabilizer trim at 4 units, force measured 33.5 inches from the pivot (ACL Docs/ElevatorFeel0Airspeed.pdf).
    /// The points are the breakout force, the bends and the stop. The forward bends are not labeled on the graph: they
    /// are where the lines through the labeled values cross.
    /// </summary>
    public static FeelCurveConfig Elevator737 { get; } = new()
    {
        Left = [new(0, 5.5), new(2.4, 19.5), new(6.3, 32.0), new(16.82, 45.59)],
        Right = [new(0, 5.0), new(2.0, 18.14), new(14.0, 42.64)],
    };
}
