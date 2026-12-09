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
        /// <summary>Trim Torque when the setting is not set: Min Torque times this (capped at Max Torque).</summary>
        public const double TrimAssistMinTorqueMultiplier = 4.0;

        /// <summary>
        /// Time every trim assist change takes (ms), however small: a quick rise releases the effort the drive has built up
        /// holding the control (measured: 66% → 100% in 170 ms pushed the wheel 48 units the wrong way; over 500 ms, 5).
        /// </summary>
        public const int TrimAssistFadeMs = 500;

        /// <summary>Trim assist level at <paramref name="nowTick"/> while it moves from <paramref name="from"/> (at <paramref name="startTick"/>) to <paramref name="to"/> over <see cref="TrimAssistFadeMs"/>.</summary>
        public static double TrimAssistRamp(double from, double to, long startTick, long nowTick)
            => LinearRamp(from, to, startTick, nowTick, TrimAssistFadeMs);

        /// <summary>Value at <paramref name="nowTick"/> moving linearly from <paramref name="from"/> (at <paramref name="startTick"/>) to <paramref name="to"/> over <paramref name="durationMs"/>.</summary>
        public static double LinearRamp(double from, double to, long startTick, long nowTick, double durationMs)
            => durationMs <= 0 ? to : from + (to - from) * Math.Clamp((nowTick - startTick) / durationMs, 0.0, 1.0);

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
        /// <param name="trimAssistLevel">0..1: raises Min Torque toward Trim Torque (the curve then still rises to Max Torque with
        /// distance), so the trim move can fade the assist in and out instead of stepping the torque.</param>
        public static double PositionalDisplayPercent(
            double relativePosition,
            AxisSettings settings,
            double trimAssistLevel,
            double airspeedAdditionalPercent,
            bool stallActive)
        {
            var normalizedDistance = NormalizedDistance(relativePosition, settings);
            var minTorque = settings.MinTorquePercent;
            var maxTorque = settings.MaxTorquePercent;

            var level = trimAssistLevel > 0.0 ? Math.Min(1.0, trimAssistLevel) : 0.0; // also maps NaN to 0
            if (level > 0.0)
            {
                var assisted = Math.Max(minTorque, settings.EffectiveTrimTorquePercent);
                minTorque += level * (assisted - minTorque);
            }

            var baseTorque = minTorque + normalizedDistance * (maxTorque - minTorque);
            var stallTorque = stallActive ? baseTorque * (settings.StallAdditionalTorquePercent / 100.0) : 0.0;

            return ClampDisplay(baseTorque + airspeedAdditionalPercent + stallTorque);
        }

        /// <summary>
        /// Turn damping torque (display scale, not clamped): <see cref="AxisSettings.TurnDampingPercent"/> ×
        /// <see cref="AxisSettings.TurnDampingScale"/> per side's travel
        /// (average of the two calibrated sides) per second of the speed the drive can resist, scaled by the position
        /// (<see cref="TurnDampingPositionFactor"/>: full at full travel, Min / Max Torque at center).
        /// <para>The drive pushes toward its command (center) at the torque limit whenever the pilot moves the control away,
        /// whatever the speed, so a raised limit is felt as resistance: the whole speed counts. Moving toward center, the
        /// drive's speed loop pushes toward center up to the self-centering speed and brakes only above it, so only the
        /// speed beyond <paramref name="centeringSpeedUnitsPerMs"/> counts: a raised limit below it would pull the control
        /// toward center harder, the opposite of damping.</para>
        /// </summary>
        /// <param name="relativePosition">Encoder position minus center offset (negative = left).</param>
        /// <param name="velocityUnitsPerMs">Control speed, encoder units per ms (same sign convention as the position).</param>
        /// <param name="centeringSpeedUnitsPerMs">Self-centering speed in encoder units per ms.</param>
        public static double TurnDampingDisplayPercent(double relativePosition, double velocityUnitsPerMs, AxisSettings settings,
            double centeringSpeedUnitsPerMs)
        {
            var damping = settings.TurnDampingPercent * AxisSettings.TurnDampingScale;
            if (!(damping > 0.0) || !(Math.Abs(velocityUnitsPerMs) > 0.0)) return 0.0; // also maps NaN to 0

            var speed = Math.Abs(velocityUnitsPerMs);
            var awayFromCenter = relativePosition * velocityUnitsPerMs >= 0.0;
            var resisted = awayFromCenter ? speed : Math.Max(0.0, speed - centeringSpeedUnitsPerMs);
            return damping * TurnDampingPositionFactor(relativePosition, settings) * (resisted * 1000.0 / AverageSideTravel(settings));
        }

        /// <summary>Average of the two calibrated sides' travel (encoder units, at least 1).</summary>
        public static double AverageSideTravel(AxisSettings settings)
            => Math.Max(1.0, (settings.FullRightPosition + Math.Abs(settings.FullLeftPosition)) / 2.0);

        /// <summary>
        /// Share of the turn damping applied at <paramref name="relativePosition"/>: it follows the position-based torque,
        /// Min Torque / Max Torque at center rising to 1 at full travel. Near center, where the torque limit is low, a
        /// full-strength damping changed the limit by a large share of itself and was felt as ticks on slow turns.
        /// </summary>
        public static double TurnDampingPositionFactor(double relativePosition, AxisSettings settings)
        {
            var max = settings.MaxTorquePercent;
            if (!(max > 0.0)) return 1.0;
            var min = Math.Clamp(settings.MinTorquePercent, 0.0, max);
            var baseTorque = min + NormalizedDistance(relativePosition, settings) * (max - min);
            return Math.Clamp(baseTorque / max, 0.0, 1.0);
        }

        /// <summary>Converts a display torque (0..100) to the integer the drive registers take (0..300).</summary>
        public static int ToRegisterValue(double displayPercent)
            => (int)Math.Round(ClampDisplay(displayPercent) / 100.0 * AxisSettings.TorqueActualMax);

        /// <summary>Clamps a display torque to 0..100 (NaN → 0).</summary>
        public static double ClampDisplay(double displayPercent)
        {
            if (!(displayPercent > 0.0)) return 0.0; // also maps NaN to 0
            return displayPercent < 100.0 ? displayPercent : 100.0;
        }
    }
}
