using System;

namespace ACL_SIM_2.Models
{
    /// <summary>Which rule decides the torque sent to the drive.</summary>
    public enum TorqueMode
    {
        /// <summary>Calibration: no torque at all.</summary>
        Calibration,
        /// <summary>Motor is moving the control (centering, position test, autopilot, return to trim): fixed Moving Torque.</summary>
        Moving,
        /// <summary>Hydraulics off: fixed Hydraulic Off Torque.</summary>
        HydraulicsOff,
        /// <summary>Normal operation (including trimming): torque grows with distance from center.</summary>
        Positional
    }

    /// <summary>Torque decided for one moment, in the 0..100 display scale.</summary>
    public readonly struct TorqueResult
    {
        public TorqueResult(TorqueMode mode, double displayPercent, double airspeedAdditionalPercent)
        {
            Mode = mode;
            DisplayPercent = displayPercent;
            AirspeedAdditionalPercent = airspeedAdditionalPercent;
        }

        public TorqueMode Mode { get; }

        /// <summary>Total torque, display scale 0..100.</summary>
        public double DisplayPercent { get; }

        /// <summary>Airspeed share included in <see cref="DisplayPercent"/> (Pitch, positional mode only).</summary>
        public double AirspeedAdditionalPercent { get; }
    }

    /// <summary>
    /// The single implementation of the torque formula. Used by <see cref="Axis"/> (display) and by
    /// <c>AxisManager</c> (the value written to the drive), so both always agree.
    /// All methods are allocation-free and safe to call on the encoder thread for every reading.
    /// </summary>
    public static class TorqueMath
    {
        /// <summary>While trimming, below this normalized distance from the (trim-shifted) center the trim assist applies.</summary>
        public const double TrimAssistZone = 0.05;

        /// <summary>While trimming near the trim target, Min Torque is multiplied by this (capped at Max Torque) so the motor can finish the trim move.</summary>
        public const double TrimAssistMinTorqueMultiplier = 4.0;

        /// <summary>Largest value the drive's torque registers accept.</summary>
        public const int RegisterMax = (int)AxisSettings.TorqueActualMax;

        /// <summary>
        /// Picks the torque rule. Trimming deliberately stays positional (even while the motor moves)
        /// so the resistance follows the trim-shifted center.
        /// </summary>
        public static TorqueMode SelectMode(bool calibrationMode, bool motorIsMoving, bool isTrimming, bool hydraulicsOn)
        {
            if (calibrationMode) return TorqueMode.Calibration;
            if (motorIsMoving && !isTrimming) return TorqueMode.Moving;
            if (!hydraulicsOn) return TorqueMode.HydraulicsOff;
            return TorqueMode.Positional;
        }

        /// <summary>
        /// Distance from center as 0..1, using the calibrated travel on the side the control is on.
        /// <paramref name="relativePosition"/> is encoder position minus center offset (negative = left).
        /// </summary>
        public static double NormalizedDistance(double relativePosition, AxisSettings settings)
        {
            var distance = relativePosition >= 0
                ? relativePosition / Math.Max(1e-6, settings.FullRightPosition)
                : -relativePosition / Math.Max(1e-6, Math.Abs(settings.FullLeftPosition));
            return distance < 1.0 ? distance : 1.0;
        }

        /// <summary>
        /// Position-based torque (display scale, clamped 0..100): Min Torque at center rising linearly to Max Torque
        /// at full travel, plus the trim assist, the airspeed share and the stall boost.
        /// </summary>
        public static double PositionalDisplayPercent(
            double relativePosition,
            AxisSettings settings,
            bool isTrimming,
            double airspeedAdditionalPercent,
            bool stallActive)
        {
            var normalizedDistance = NormalizedDistance(relativePosition, settings);
            var minTorque = settings.MinTorquePercent;
            var maxTorque = settings.MaxTorquePercent;

            if (isTrimming && normalizedDistance < TrimAssistZone)
                minTorque = Math.Min(maxTorque, minTorque * TrimAssistMinTorqueMultiplier);

            var baseTorque = minTorque + normalizedDistance * (maxTorque - minTorque);
            var stallTorque = stallActive ? baseTorque * (settings.StallAdditionalTorquePercent / 100.0) : 0.0;

            return ClampDisplay(baseTorque + airspeedAdditionalPercent + stallTorque);
        }

        /// <summary>Converts a display torque (0..100) to the integer the drive registers take (0..300).</summary>
        public static int ToRegisterValue(double displayPercent)
            => (int)Math.Round(ClampDisplay(displayPercent) / 100.0 * AxisSettings.TorqueActualMax);

        private static double ClampDisplay(double displayPercent)
        {
            if (!(displayPercent > 0.0)) return 0.0; // also maps NaN to 0
            return displayPercent < 100.0 ? displayPercent : 100.0;
        }
    }
}
