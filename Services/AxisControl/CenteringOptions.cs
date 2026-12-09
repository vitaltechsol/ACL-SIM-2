using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Hardware;

namespace ACL_SIM_2.Services.AxisControl
{
    public sealed class CenteringOptions
    {
        /// <summary>ProSim axis value at center (0..1024 scale).</summary>
        public double TargetProSim { get; init; } = 512;
        public double ProSimMax { get; init; } = 1024;
        /// <summary>ProSim within this distance of 0 or <see cref="ProSimMax"/> is treated as clamped at a rail.</summary>
        public double PeggedMargin { get; init; } = 20;

        /// <summary>Approach ends when ProSim is this close to the target; the slow sweep covers the rest.</summary>
        public double ApproachDoneProSim { get; init; } = 40;
        /// <summary>
        /// Each approach move aims to stop this far before center (on the side it comes from), or
        /// <see cref="ApproachStopShortFraction"/> of the distance if more, so a wrong distance or gain estimate
        /// ends short of center instead of overshooting it. Starting against an end stop is the usual cause: ProSim
        /// stops changing there (e.g. reads 25 while the control is really much further out).
        /// </summary>
        public double ApproachStopShortProSim { get; init; } = 25;
        public double ApproachStopShortFraction { get; init; } = 0.2;

        /// <summary>
        /// Drive acceleration/deceleration ramp (ms) used for every centering move, so moves start and stop gently.
        /// Applied with the drive's own filter (Pn109/Pn110) and restored afterwards. 0 = leave the drive as is.
        /// </summary>
        public int DriveRampMs { get; init; } = 300;
        /// <summary>Acceptable ProSim error when parked at the computed center.</summary>
        public double FinalToleranceProSim { get; init; } = 4;

        /// <summary>Slowest approach speed (short moves).</summary>
        public int ApproachRpm { get; init; } = 5;
        /// <summary>
        /// Fastest approach speed (long moves). In the app this is the axis's Motor Max Speed (see <see cref="ForAxis"/>).
        /// </summary>
        public int ApproachMaxRpm { get; init; } = 20;
        /// <summary>
        /// Each approach move is a single motor command whose speed is chosen so the move takes about this long,
        /// within [<see cref="ApproachRpm"/>, <see cref="ApproachMaxRpm"/>]. A move is never re-issued while it runs:
        /// the drive does not replace an in-flight move on a new trigger.
        /// </summary>
        public int ApproachTargetMs { get; init; } = 1000;
        public int ProbeRpm { get; init; } = 2;

        /// <summary>Size of a direction probe, in ProSim units (converted with the expected gain magnitude).</summary>
        public double ProbeProSim { get; init; } = 15;
        public double MinProbeUnits { get; init; } = 50;
        /// <summary>Largest single approach move, in ProSim units (converted with the gain).</summary>
        public double MaxMoveProSim { get; init; } = 1024;
        public int MaxApproachMoves { get; init; } = 20;

        /// <summary>Sweep extends this many ProSim units either side of the estimated center.</summary>
        public double SweepHalfWidthProSim { get; init; } = 20;
        public double MinSweepHalfWidthUnits { get; init; } = 40;
        /// <summary>Sweep speed in ProSim units per second (converted to RPM with the gain, at least 1 RPM).</summary>
        public double SweepProSimPerSecond { get; init; } = 20;
        public int SamplePeriodMs { get; init; } = 20;
        public int MinFitSamples { get; init; } = 8;
        public double MinFitR2 { get; init; } = 0.8;
        /// <summary>
        /// A fit below <see cref="MinFitR2"/> is still accepted when its center crossing is known to within this many
        /// ProSim units (standard error) and R² is at least <see cref="MinFitR2Precise"/>. A narrow sweep has a small
        /// ProSim range, so R² is low even when the crossing is precise.
        /// </summary>
        public double MaxCrossingErrorProSim { get; init; } = 1.0;
        public double MinFitR2Precise { get; init; } = 0.3;

        /// <summary>
        /// Starting near center with a trusted saved gain (no approach move needed), the center estimate is already
        /// good: sweep this narrower range, more slowly, so the control does not swing far off center.
        /// </summary>
        public double NearCenterSweepHalfWidthProSim { get; init; } = 10;
        public double NearCenterSweepProSimPerSecond { get; init; } = 10;
        /// <summary>Largest acceptable gap (ProSim units) between the two sweep directions' center estimates (lag + backlash).</summary>
        public double MaxDirectionDisagreementProSim { get; init; } = 20;

        public int ProSimAverageSamples { get; init; } = 5;
        public int ProSimAverageIntervalMs { get; init; } = 10;

        public int SettlePollMs { get; init; } = 30;
        public double SettleStableUnits { get; init; } = 3;
        public int SettleStableSamples { get; init; } = 3;

        /// <summary>Command pulses per motor revolution (used only to estimate move durations).</summary>
        public double CountsPerRev { get; init; } = AxisMovement.CountsPerRev;
        public int MaxFallbackCorrections { get; init; } = 6;

        /// <summary>
        /// Options for an axis: long approach moves may run up to the axis's Motor Max Speed
        /// (never below <see cref="ApproachRpm"/>). All other values are the defaults.
        /// </summary>
        public static CenteringOptions ForAxis(AxisSettings settings)
        {
            var defaults = new CenteringOptions();
            return new CenteringOptions { ApproachMaxRpm = Math.Max(defaults.ApproachRpm, settings.MotorSpeedRpm) };
        }
    }
}
