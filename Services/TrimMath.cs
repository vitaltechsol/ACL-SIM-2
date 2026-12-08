using System;
using ACL_SIM_2.Models;

namespace ACL_SIM_2.Services
{
    /// <summary>
    /// Pure trim calculations shared by the trim move loop and the autopilot return-to-trim.
    /// </summary>
    public static class TrimMath
    {
        /// <summary>
        /// Whether the trim assist may start ramping up after a trim starts (or reverses): not while the drive command is
        /// still behind the control in the trim direction (by <paramref name="thresholdUnits"/> or more). The drive pushes
        /// the control toward its command, so more torque then would pull it the wrong way. That happens when the last trim
        /// left the control short and the new trim goes the other way: the command first has to come past it.
        /// </summary>
        /// <param name="direction">Trim direction (+1 / -1, encoder units).</param>
        /// <param name="command">Drive command position now (feedback + deviation).</param>
        /// <param name="feedback">Control position now.</param>
        /// <param name="thresholdUnits">How far behind counts, against noise.</param>
        public static bool TrimAssistMayStart(int direction, double command, double feedback, double thresholdUnits)
            => (command - feedback) * Math.Sign(direction) > -thresholdUnits;

        /// <summary>
        /// A control further than this fraction of the calibrated travel per side AHEAD of the moving trim center is held
        /// there by hand (see <c>Axis.TrimControlHeld</c>); less is just a small overshoot.
        /// </summary>
        public const double TrimHeldAheadTravel = 0.005;

        /// <summary>How far the control is behind the trim center moving in <paramref name="trimDirection"/> (negative = ahead of it).</summary>
        public static double TrimLag(double relativePosition, int trimDirection) => -relativePosition * Math.Sign(trimDirection);

        /// <summary>Encoder units ahead of the moving trim center beyond which the control is held by hand (<see cref="TrimHeldAheadTravel"/>, at least 2 units).</summary>
        public static double TrimHeldAheadUnits(AxisSettings settings) => TravelUnits(settings, TrimHeldAheadTravel);

        /// <summary>Axes with a ProSim trim (<see cref="ScaleTrimToPercent"/>): Roll (aileron) and Rudder.</summary>
        public static bool HasTrim(string axisName)
            => string.Equals(axisName, "Roll", StringComparison.OrdinalIgnoreCase)
               || string.Equals(axisName, "Rudder", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Converts a raw ProSim trim value to a percentage of axis travel.
        /// Roll: ±9 → ±50%. Rudder: ±15 → ±50%. Other axes have no trim (0).
        /// </summary>
        public static double ScaleTrimToPercent(string axisName, double rawTrim)
        {
            var sign = Math.Sign(rawTrim);
            var magnitude = Math.Abs(rawTrim);

            if (string.Equals(axisName, "Roll", StringComparison.OrdinalIgnoreCase))
                return sign * Math.Min(50.0, magnitude / 9.0 * 50.0);

            if (string.Equals(axisName, "Rudder", StringComparison.OrdinalIgnoreCase))
                return sign * Math.Min(50.0, magnitude / 15.0 * 50.0);

            return 0.0;
        }

        /// <summary>Converts a trim percentage to an encoder offset using the per-side calibrated range.</summary>
        public static double TrimPercentToEncoderOffset(double trimPercent, AxisSettings settings)
        {
            if (trimPercent >= 0)
                return trimPercent / 100.0 * settings.FullRightPosition;

            return trimPercent / 100.0 * Math.Abs(settings.FullLeftPosition);
        }

        /// <summary>
        /// Encoder units for <paramref name="fraction"/> of the calibrated travel per side (average of left and right), at
        /// least <paramref name="minUnits"/>: a distance that means the same on any gearing / encoder resolution.
        /// </summary>
        public static double TravelUnits(AxisSettings settings, double fraction, double minUnits = 2)
            => Math.Max(minUnits, fraction * (Math.Abs(settings.FullLeftPosition) + Math.Abs(settings.FullRightPosition)) / 2);

        /// <summary>Absolute encoder position of the trimmed center: calibrated center plus trim offset.</summary>
        public static double TrimmedCenter(double calibratedCenter, string axisName, double rawTrim, AxisSettings settings)
            => calibratedCenter + TrimPercentToEncoderOffset(ScaleTrimToPercent(axisName, rawTrim), settings);
    }
}
