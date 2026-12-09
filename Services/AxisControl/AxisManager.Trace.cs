using ACL_SIM_2.Services.Diagnostics;

namespace ACL_SIM_2.Services.AxisControl
{
    // Trim / hydraulics traces (TrimTraceRecorder) and TraceLog.
    public partial class AxisManager
    {
        // Trace (every axis with a drive): every reading around each trim (Roll, Rudder) and each hydraulic power change, with
        // the drive torque and command, written to %APPDATA%\ACL-SIM-2\trim-traces; jumps of the control during trims go to
        // the app log (TrimTraceRecorder).
        private readonly TrimTraceRecorder? _trimTrace;
        /// <summary>Movement against the trim direction logged as a jump (fraction of the calibrated travel per side, ~10 units).</summary>
        private const double TRIM_JUMP_WRONG_WAY_TRAVEL = 0.001;
        /// <summary>Speed logged as a jump: this fraction of the travel per second (~0.5 units/ms; a held trim moves ~0.17).</summary>
        private const double TRIM_JUMP_SPEED_TRAVEL_PER_S = 0.05;

        /// <summary>
        /// Encoder thread, Modbus lock held: adds this reading to the trim trace. The drive torque and deviation are read
        /// (one extra request) only while a trim is traced; between trims the history keeps positions only.
        /// </summary>
        private void RecordTrimTrace(TrimTraceRecorder trace, int value)
        {
            try
            {
                var ms = TrimTraceRecorder.Now;
                int? deviation = null, driveTorque = null;
                if (trace.WantsDriveReadings() && TryReadDriveMonitors(out var torque, out var appDeviation))
                {
                    driveTorque = torque;
                    deviation = appDeviation;
                }

                var axis = _axisVm.Underlying;
                var now = Environment.TickCount64;
                var speedLoop = Volatile.Read(ref _speedLoopMode) switch { SpeedLoopPI => "PI", SpeedLoopP => "P", _ => null };
                trace.AddSample(new TrimTraceSample(ms, value, deviation, driveTorque, axis.EncoderCenterOffset,
                    axis.IsTrimming, axis.EffectiveTrimAssist(now), axis.TrimControlHeld,
                    Volatile.Read(ref _appliedTorqueDisplay), axis.HydraulicPowerLevel(now), speedLoop));
            }
            catch
            {
                // Tracing must never disturb the torque path.
            }
        }

        /// <summary>An app log line (axis-prefixed) that also goes into the trace (trim loop, speed loop, hydraulics).</summary>
        private void TraceLog(string message)
        {
            _logger?.Log($"[{_name}] {message}");
            _trimTrace?.AddEvent(TrimTraceRecorder.Now, message);
        }
    }
}
