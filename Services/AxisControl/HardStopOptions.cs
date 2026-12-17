using ACL_SIM_2.Services.Hardware;

namespace ACL_SIM_2.Services.AxisControl;

/// <summary>Tuning of <see cref="HardStopFinder"/>.</summary>
public sealed class HardStopOptions
{
    /// <summary>
    /// The speed of every move: into the stops at calibration Done and at Center Controls, and to center. Both run at
    /// the same speed (and at Moving Torque), so the motor pushes the stops alike in both.
    /// </summary>
    public const int DefaultRpm = 8;
    public int Rpm { get; init; } = DefaultRpm;

    /// <summary>Each search goes this many travels before giving up (the control may start at the far stop).</summary>
    public double SearchTravelFactor { get; init; } = 1.25;

    /// <summary>
    /// Calibration Done: a stop the motor finds may lie this fraction of Full Left / Full Right (set by hand) beyond or
    /// short of it; more means a hand held the control, or the end was not set at the stop.
    /// </summary>
    public double StopMatchFraction { get; init; } = 0.25;

    /// <summary>
    /// At a stop the drive command runs on while the control stays: stalled once the command is this far ahead and
    /// the control moved at most <see cref="StillUnits"/> in the last <see cref="StallWindowMs"/>. Fixed, so
    /// calibration and centering stop at the same push.
    /// </summary>
    public double StallDeviationUnits { get; init; } = 50;
    public double StillUnits { get; init; } = 5;
    public int StallWindowMs { get; init; } = 200;

    /// <summary>
    /// Center Controls: the control may have started at most the travel right of the stop found, plus this fraction of
    /// it (at least <see cref="MinTravelToleranceUnits"/>); further means the calibration is off.
    /// </summary>
    public double TravelToleranceFraction { get; init; } = 0.03;
    public double MinTravelToleranceUnits { get; init; } = 20;

    /// <summary>Drive acceleration ramp for every move (Pn109/Pn110, restored afterwards), so moves start and stop gently.</summary>
    public int DriveRampMs { get; init; } = 300;
    public int PollMs { get; init; } = 20;
    public int SettlePollMs { get; init; } = 30;
    public double SettleStableUnits { get; init; } = 3;
    public int SettleStableSamples { get; init; } = 3;
    public double CountsPerRev { get; init; } = AxisMovement.CountsPerRev;
}
