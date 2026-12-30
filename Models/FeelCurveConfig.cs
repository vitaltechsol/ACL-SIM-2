namespace ACL_SIM_2.Models;

/// <summary>
/// The numbers of a feel curve, as measured on the aircraft: force against deflection on each side of center, joined by
/// straight lines. Each side starts at 0 degrees and ends at its stop. Plain data, part of <see cref="FeelConfig"/>;
/// <see cref="FeelCurve"/> does the math.
/// </summary>
public sealed record FeelCurveConfig
{
    /// <summary>Left of center (Pitch: forward, nose down).</summary>
    public required FeelPoint[] Left { get; init; }

    /// <summary>Right of center (Pitch: aft, nose up).</summary>
    public required FeelPoint[] Right { get; init; }

    /// <summary>
    /// 737 control column at zero airspeed: hydraulic systems A and B normal (190-210 psi at the feel cylinder),
    /// stabilizer trim at 4 units, force measured 33.5 inches from the pivot (ACL Docs/ElevatorFeel0Airspeed.pdf, and
    /// Elevator_UpDn.pdf for the bends and stops: the first shows the forward stop at 16.82 degrees, the second at 13.6).
    /// The points are the breakout force, the bends and the stop. The bend at 2.4 degrees is not labeled: it is where the
    /// lines through the labeled values cross.
    /// </summary>
    public static FeelCurveConfig Elevator737 { get; } = new()
    {
        Left = [new(0, 5.5), new(2.4, 19.5), new(6.29, 32.0), new(13.6, 41.27)],
        Right = [new(0, 5.0), new(2.0, 18.14), new(15.0, 44.68)],
    };

    /// <summary>737 control wheel, neutral trim, hydraulic systems A and B normal, force measured at 6.5 inches radius (ACL Docs/Ail_Force.pdf).</summary>
    public static FeelCurveConfig Aileron737 { get; } = Symmetric(
        new(0, 4.5), new(2, 4.5), new(5, 5.5), new(20, 8.5), new(40, 14.0), new(57.5, 16.5), new(75, 19.0), new(90, 21.1), new(105, 23.3));

    /// <summary>737 control wheel in manual reversion (no hydraulic systems A and B), as <see cref="Aileron737"/>.</summary>
    public static FeelCurveConfig AileronManualReversion737 { get; } = Symmetric(
        new(0, 33.1), new(2, 33.1), new(20, 37.4), new(40, 42.9), new(75, 51.2), new(90, 54.8), new(105, 58.3));

    /// <summary>
    /// 737 rudder pedals, hydraulic systems A and B normal (ACL Docs/Rudder_Pedal_Force.pdf: the maximum pedal force; the
    /// maintenance manual, 27-21-00, allows up to 18 pounds at breakout and 60 to 82 at 3.6 inches of pedal). It ends at
    /// 13 degrees, where the force stops rising: the graph hatches 13 to 15.
    /// </summary>
    public static FeelCurveConfig Rudder737 { get; } = Symmetric(
        new(0, 18), new(0.5, 23), new(1, 33), new(2, 46), new(4, 60), new(6, 70), new(8, 77), new(10, 82), new(12, 85), new(13, 86));

    private static FeelCurveConfig Symmetric(params FeelPoint[] side) => new() { Left = side, Right = side };
}
