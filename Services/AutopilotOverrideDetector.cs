using System;

namespace ACL_SIM_2.Services
{
    /// <summary>
    /// Decides when the pilot has overpowered the autopilot (Manual §10, Autopilot Override %).
    /// Triggers once per engagement (latched) so the motor is stopped and ProSim is asked to
    /// disengage a single time, with a slow retry if ProSim has not responded.
    /// </summary>
    public sealed class AutopilotOverrideDetector
    {
        public const int DefaultGracePeriodMs = 1000;
        public const int DefaultDisengageRetryMs = 1000;

        private readonly int _gracePeriodMs;
        private readonly int _disengageRetryMs;
        private long _armedAtMs;
        private long _lastDisengageRequestMs;
        private bool _armed;

        public AutopilotOverrideDetector(int gracePeriodMs = DefaultGracePeriodMs, int disengageRetryMs = DefaultDisengageRetryMs)
        {
            _gracePeriodMs = Math.Max(0, gracePeriodMs);
            _disengageRetryMs = Math.Max(1, disengageRetryMs);
        }

        /// <summary>True once an override has been detected for the current engagement.</summary>
        public bool IsTriggered { get; private set; }

        /// <summary>Last external torque that caused the trigger (for logging).</summary>
        public double TriggerTorque { get; private set; }

        /// <summary>Torque (display %) the pilot must exceed to override.</summary>
        public static double Threshold(double movingTorquePercent, double overridePercent)
            => movingTorquePercent + overridePercent;

        /// <summary>Call when the autopilot engages. Clears any previous trigger and starts the grace period.</summary>
        public void Arm(long nowMs)
        {
            _armed = true;
            _armedAtMs = nowMs;
            IsTriggered = false;
            TriggerTorque = 0;
            _lastDisengageRequestMs = 0;
        }

        /// <summary>Call when the autopilot disengages.</summary>
        public void Disarm()
        {
            _armed = false;
            IsTriggered = false;
        }

        /// <summary>
        /// Evaluates one external-torque sample. Returns true only on the sample that first
        /// crosses the threshold; afterwards the detector stays triggered until re-armed.
        /// </summary>
        public bool Evaluate(long nowMs, double externalTorquePercent, double movingTorquePercent, double overridePercent)
        {
            if (!_armed || IsTriggered) return false;
            if (nowMs - _armedAtMs < _gracePeriodMs) return false;
            if (Math.Abs(externalTorquePercent) <= Threshold(movingTorquePercent, overridePercent)) return false;

            IsTriggered = true;
            TriggerTorque = externalTorquePercent;
            _lastDisengageRequestMs = nowMs;
            return true;
        }

        /// <summary>
        /// While triggered and the autopilot is still reported engaged, returns true at most once per
        /// retry interval so the disengage request can be re-sent if ProSim missed it.
        /// </summary>
        public bool ShouldRetryDisengage(long nowMs)
        {
            if (!_armed || !IsTriggered) return false;
            if (nowMs - _lastDisengageRequestMs < _disengageRetryMs) return false;
            _lastDisengageRequestMs = nowMs;
            return true;
        }
    }
}
