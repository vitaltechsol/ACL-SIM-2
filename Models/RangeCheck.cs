namespace ACL_SIM_2.Models;

/// <summary>
/// Calibration, last step for an axis that sends its own position (<see cref="AxisSettings.SendPositionToSimulator"/>):
/// after the motor has found the stops, the control is moved by hand to both ends at the normal (flight) torque, and
/// the range reached is compared with Full Left / Full Right set at torque 0. The hand reaches less in flight (the motor
/// pushes back at Max Torque near the ends, so the stops give less: ~5 sim units short, 2026-12-16), so an end the hand
/// did not reach is moved in to where it did (<see cref="Apply"/>); an end reached or passed is kept. The stops as the
/// motor found them stay where they are, so Center Controls still finds the same center.
/// </summary>
public sealed class RangeCheck
{
    /// <summary>
    /// An end counts as reached (its lamp lights) once the control went at least this fraction of the end set by hand:
    /// at half of it the lamp lit far too soon (2026-12-18). So an end is moved in by at most the rest.
    /// </summary>
    public const double MinSideFraction = 0.95;

    /// <summary>Furthest left reached, from center (0 or negative).</summary>
    public double ReachedLeft { get; private set; }
    /// <summary>Furthest right reached, from center (0 or positive).</summary>
    public double ReachedRight { get; private set; }

    public void Begin() => ReachedLeft = ReachedRight = 0;

    /// <summary>A position, <paramref name="fromCenter"/> encoder units from center. True when the range grew.</summary>
    public bool Note(double fromCenter)
    {
        if (double.IsNaN(fromCenter)) return false;
        if (fromCenter < ReachedLeft) { ReachedLeft = fromCenter; return true; }
        if (fromCenter > ReachedRight) { ReachedRight = fromCenter; return true; }
        return false;
    }

    /// <summary>Whether the control went far enough left / right for that side to count (<see cref="MinSideFraction"/>).</summary>
    public bool LeftCounts(AxisSettings s) => s.FullLeftPosition < 0 && ReachedLeft <= s.FullLeftPosition * MinSideFraction;
    public bool RightCounts(AxisSettings s) => s.FullRightPosition > 0 && ReachedRight >= s.FullRightPosition * MinSideFraction;

    /// <summary>
    /// Moves Full Left / Full Right in to the range reached where the hand fell short of them (only sides that count),
    /// keeping the stops as the motor found them (the offsets change by as much). Returns what happened to each end:
    /// moved in, reached (kept), or not reached (kept: the control did not get near enough that end).
    /// </summary>
    public string Apply(AxisSettings s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var motorLeft = s.MotorFullLeftPosition;
        var motorRight = s.MotorFullRightPosition;

        string left, right;
        if (!LeftCounts(s)) left = "Full Left not reached, kept";
        else if (ReachedLeft > s.FullLeftPosition)
        {
            left = $"Full Left {s.FullLeftPosition:F0} → {ReachedLeft:F0}";
            s.FullLeftPosition = ReachedLeft;
        }
        else left = "Full Left reached";

        if (!RightCounts(s)) right = "Full Right not reached, kept";
        else if (ReachedRight < s.FullRightPosition)
        {
            right = $"Full Right +{s.FullRightPosition:F0} → +{ReachedRight:F0}";
            s.FullRightPosition = ReachedRight;
        }
        else right = "Full Right reached";

        if (s.MotorStopsMeasured)
        {
            s.MotorStopLeftOffset = motorLeft - s.FullLeftPosition;
            s.MotorStopRightOffset = motorRight - s.FullRightPosition;
        }
        return $"{left}, {right}";
    }
}
