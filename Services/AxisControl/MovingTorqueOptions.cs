using ACL_SIM_2.Services.Hardware;

namespace ACL_SIM_2.Services.AxisControl;

/// <summary>Tuning of <see cref="MovingTorqueFinder"/> (torques on the 0..100 display scale). Thresholds untuned on hardware.</summary>
public sealed class MovingTorqueOptions
{
    /// <summary>The first torque tried, and how much each next trial adds.</summary>
    public double StartPercent { get; init; } = 5;
    public double StepPercent { get; init; } = 3;
    /// <summary>The highest torque tried: not smooth up to here means something holds the control.</summary>
    public double MaxPercent { get; init; } = 90;
    /// <summary>Added to the lowest smooth torque for safety: Moving Torque = smooth × (1 + this), rounded up.</summary>
    public double MarginFraction { get; init; } = 0.15;

    /// <summary>
    /// The test speed: the hard stop search and centering speed, where a control that sticks shows. Motor Max Speed
    /// was tested too at first, and made the search far too long for a speed the axis never needs (2026-12-18).
    /// </summary>
    public int Rpm { get; init; } = HardStopOptions.DefaultRpm;
    /// <summary>Near center: each test move goes this fraction of the shorter side's travel out, then back (quick).</summary>
    public double MoveTravelFraction { get; init; } = 0.25;
    /// <summary>
    /// Full travel: once smooth near center, the torque is checked out to this fraction of Full Left and of Full Right
    /// and back: the ends need more torque (2026-12-18: a torque smooth near center was too low there). Short of the
    /// stops: the hand set the ends at them.
    /// </summary>
    public double EndTravelFraction { get; init; } = 0.85;
    /// <summary>
    /// Each new torque is reached at this rate, never in one step, and over at least <see cref="TorqueStepRampMs"/>:
    /// +3 points take 0.75 s, +6 points 1.5 s (every step in 0.5 s looked like a jump after the 3 s ramp to the start,
    /// 2026-12-18).
    /// </summary>
    public double TorqueRampPercentPerSecond { get; init; } = 4;
    public int TorqueStepRampMs { get; init; } = 500;

    /// <summary>How long a change from <paramref name="from"/> to <paramref name="to"/> % takes (<see cref="TorqueRampPercentPerSecond"/>).</summary>
    public int TorqueRampMs(double from, double to)
        => double.IsNaN(from) ? TorqueStepRampMs
            : (int)Math.Max(TorqueStepRampMs, Math.Abs(to - from) / TorqueRampPercentPerSecond * 1000);

    /// <summary>
    /// Smooth: in the constant-speed part of a move the control keeps up with the command (its speed at least
    /// <see cref="MinSpeedRatio"/> of it), and the drive's position deviation (command − control) stays steady: its
    /// spread within max(<see cref="MaxSpreadUnits"/>, <see cref="MaxSpreadMs"/> of travel at that speed), its mean
    /// within max(<see cref="MaxLagUnits"/>, <see cref="MaxLagMs"/> of travel). A control that sticks and slips
    /// makes the deviation saw up and down; one too weak to follow lets it grow.
    /// </summary>
    public double MinSpeedRatio { get; init; } = 0.85;
    public double MaxSpreadUnits { get; init; } = 40;
    public double MaxSpreadMs { get; init; } = 40;
    public double MaxLagUnits { get; init; } = 100;
    public double MaxLagMs { get; init; } = 150;
    /// <summary>The constant-speed part starts this long after the drive ramp, once the control has caught up.</summary>
    public int SettleAfterRampMs { get; init; } = 100;
    /// <summary>Fewer samples than this in the constant-speed part: too short to judge (counted as smooth, logged).</summary>
    public int MinWindowSamples { get; init; } = 4;

    /// <summary>Drive acceleration ramp for every move (Pn109/Pn110, restored afterwards).</summary>
    public int DriveRampMs { get; init; } = 150;
    public int PollMs { get; init; } = 20;
    public int SettlePollMs { get; init; } = 30;
    public double SettleStableUnits { get; init; } = 3;
    public int SettleStableSamples { get; init; } = 3;
    public double CountsPerRev { get; init; } = AxisMovement.CountsPerRev;
}
