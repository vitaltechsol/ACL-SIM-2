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

        /// <summary>Absolute encoder position of the trimmed center: calibrated center plus trim offset.</summary>
        public static double TrimmedCenter(double calibratedCenter, string axisName, double rawTrim, AxisSettings settings)
            => calibratedCenter + TrimPercentToEncoderOffset(ScaleTrimToPercent(axisName, rawTrim), settings);
    }
}
