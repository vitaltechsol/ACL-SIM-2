using System.Diagnostics;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Diagnostics;
using ACL_SIM_2.Services.Hardware;

namespace ACL_SIM_2.Services.AxisControl
{
    // Speed loop mode: P only while flying / trimming, PI while the motor positions the control; safe PI -> P switch.
    public partial class AxisManager
    {
        // Speed loop mode (every axis with a drive): P only while the torque limits set the feel (flying, trimming), PI while
        // the motor positions the control or hydraulics are off (WantsProportionalSpeedLoop). Applied right away at those
        // transitions (RequestSpeedLoopUpdate) and checked every SPEED_LOOP_POLL_MS for any other change (e.g. a reconnect).
        private CancellationTokenSource? _speedLoopCts;
        private const int SPEED_LOOP_POLL_MS = 100;
        private readonly object _speedLoopLock = new object();

        /// <summary>
        /// Keeps the speed loop mode up to date (<see cref="UpdateSpeedLoopMode"/>) for changes that do not request it
        /// themselves (e.g. a drive reconnect, the setup window's hydraulics test). Writes to the drive only on a change.
        /// </summary>
        private async Task RunSpeedLoopModeLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && !_isDisposed)
            {
                try { await Task.Delay(SPEED_LOOP_POLL_MS, ct); }
                catch (OperationCanceledException) { break; }

                try { UpdateSpeedLoopMode(); }
                catch (Exception ex) { _logger?.Log($"[{_name}] Speed loop update failed: {ex.Message}"); }

                try { RetryCenteringSpeedIfPending(); }
                catch (Exception ex) { _logger?.Log($"[{_name}] Centering speed retry failed: {ex.Message}"); }
            }
        }

        /// <summary>
        /// Whether the drive's speed loop should be P only (no integral). Measured (trim trace 2026-12-07): with PI, a
        /// control resting 25 units off the drive command at Min Torque made the integral wind up; when the next trim
        /// raised the torque the drive kept pushing the old way ~500 ms at its full limit (598-unit jerk) although the
        /// command was already far the other way. P only cannot store that push. It does not close the last units against
        /// friction, which only matters while the motor positions the control: before the first centering, centering,
        /// autopilot (and its moving torque), return to trim and the position test keep PI. So does hydraulics off: Pitch
        /// and Rudder then set the motor speed limit (Pn051) to 0 so the control does not self-center and stays where the
        /// pilot leaves it, and the integral keeps it there (P only would let it creep under a light steady push like a
        /// damper). All axes, trim or not, so they feel the same.
        /// </summary>
        public static bool WantsProportionalSpeedLoop(bool centeringPerformed, bool centering, bool positionTest,
            bool returningToCenter, bool autopilotOn, bool motorIsMoving, bool isTrimming, bool hydraulicsOn)
            => centeringPerformed && hydraulicsOn && !centering && !positionTest && !returningToCenter && !autopilotOn
               && !(motorIsMoving && !isTrimming);

        /// <summary>Writes the speed loop mode (<see cref="WantsProportionalSpeedLoop"/>) to the drive when it changed.</summary>
        private void UpdateSpeedLoopMode()
        {
            if (_speedLoopCts == null || _isDisposed) return; // axes with a drive only
            lock (_speedLoopLock)
            {
                if (!_axisMovement.IsAvailable)
                {
                    Volatile.Write(ref _speedLoopMode, SpeedLoopUnknown); // after a reconnect the drive may be back to its default
                    ResetSpeedLoopSettle();
                    return;
                }

                var axis = _axisVm.Underlying;
                var proportional = WantsProportionalSpeedLoop(_centeringPerformed, _isCenteringActive, _isPositionTestActive,
                    _isReturningToCenter, axis.AutopilotOn, axis.MotorIsMoving, axis.IsTrimming, axis.HydraulicsOn);
                var mode = proportional ? SpeedLoopP : SpeedLoopPI;
                if (_speedLoopMode == mode)
                {
                    ResetSpeedLoopSettle();
                    return;
                }

                var settledNote = "";
                if (proportional && !SpeedLoopMayTurnProportional(axis, out settledNote)) return; // still PI; checked again at the next poll
                if (!_axisMovement.SetProportionalControl(proportional)) return; // retried on the next pass

                Volatile.Write(ref _speedLoopMode, mode);
                TraceLog(proportional
                    ? "Speed loop: P only (torque limits set the feel; no stored push)" + settledNote
                    : axis.HydraulicsOn ? "Speed loop: PI (the motor positions the control)" : "Speed loop: PI (hydraulics off: control stays where it is left)");
            }
        }

        // Speed loop mode last written to the drive (written under _speedLoopLock, read by the trace on the encoder thread).
        private const int SpeedLoopUnknown = 0, SpeedLoopPI = 1, SpeedLoopP = 2;
        private int _speedLoopMode; // SpeedLoopUnknown: write again

        // PI -> P waits until the drive rests on its command with little effort (SpeedLoopMayTurnProportional). Guarded by
        // _speedLoopLock.
        private long _speedLoopWaitSinceTick;    // when the switch to P started waiting (0 = not waiting)
        private long _speedLoopWaitLogTick;      // last "still waiting" log line
        private long _speedLoopSettleSinceTick;  // first reading of the current run at rest on the command (0 = none)
        private double _speedLoopSettleEncoder;  // control position at the start of that run
        /// <summary>The control must rest on the drive command this long before the speed loop turns P only.</summary>
        private const int SPEED_LOOP_SETTLE_MS = 300;
        /// <summary>Drive deviation (and control movement) counted as resting on the command: fraction of the travel (~50 units).</summary>
        private const double SPEED_LOOP_SETTLE_TRAVEL = 0.005;
        /// <summary>Drive torque counted as little effort (display %, at least Min Torque + 1).</summary>
        private const double SPEED_LOOP_SETTLE_TORQUE_PERCENT = 5.0;
        /// <summary>A wait shorter than this is the normal settle and is not logged.</summary>
        private const int SPEED_LOOP_WAIT_LOG_MS = 600;
        /// <summary>Drive monitors unreadable this long: switch to P without the check (as before it existed).</summary>
        private const int SPEED_LOOP_UNREADABLE_MS = 3000;
        /// <summary>Trace at the start of a logged wait (once per wait).</summary>
        private const int SPEED_LOOP_TRACE_MS = 4000;
        /// <summary>Trace after the switch to P that ends a logged wait.</summary>
        private const int SPEED_LOOP_SWITCH_TRACE_MS = 2000;

        private void ResetSpeedLoopSettle()
        {
            _speedLoopWaitSinceTick = 0;
            _speedLoopWaitLogTick = 0;
            _speedLoopSettleSinceTick = 0;
        }

        /// <summary>
        /// Whether a drive reading counts as the control resting on the drive command with little effort: the deviation
        /// is readable and within <paramref name="maxDeviation"/>, and the drive torque (register scale) within
        /// <paramref name="maxTorqueRegister"/> and at most half the torque limit written to the drive
        /// (<paramref name="torqueLimitRegister"/>). A torque at its limit says nothing about the integral behind it: trace
        /// 2026-12-08 (Roll) rested on its command at +6 = the 2 % Min Torque limit, turned P, and the stored push, released
        /// as the positional torque rose off center, drove the control to the stop.
        /// </summary>
        public static bool DriveRestsOnCommand(int deviation, int driveTorque, double maxDeviation, int maxTorqueRegister,
            int torqueLimitRegister)
            => !ServoPositionSnapshot.IsSaturated(deviation) && Math.Abs(deviation) <= maxDeviation
               && Math.Abs(driveTorque) <= maxTorqueRegister && 2 * Math.Abs(driveTorque) <= torqueLimitRegister;

        /// <summary>
        /// One read of the drive's torque (Dn02, raw signed %) and position deviation (Dn03) in app sign (command minus
        /// control, like <see cref="AxisMovement.ReadPosition"/>). False without a drive or when the read failed.
        /// </summary>
        private bool TryReadDriveMonitors(out int driveTorque, out int deviation)
        {
            deviation = 0;
            driveTorque = 0;
            if (_torqueControl == null || !_torqueControl.TryReadDriveTorqueAndDeviation(out driveTorque, out var raw)) return false;
            deviation = _axisVm.Underlying.Settings.ReversedMotor ? -raw : raw;
            return true;
        }

        /// <summary>
        /// PI -> P only once the speed loop integral holds little: the control has rested on the drive command for
        /// <see cref="SPEED_LOOP_SETTLE_MS"/> with low drive torque. The drive KEEPS the integral when the PC input turns
        /// the loop P only, and P alone can no longer wind it down. Measured (trace 2026-12-07, Roll): hydraulics off (PI,
        /// Hydraulic Off Torque), the control held 3600 units right of center wound the integral up; power back, P only,
        /// the control released went through center to the left stop and stayed there, the drive pushing left at its full
        /// limit (+132) against a command 10 000 units to the right. Under PI the integral winds down as the control comes
        /// back, so the switch waits (logged when it takes longer than the normal settle).
        /// </summary>
        private bool SpeedLoopMayTurnProportional(Axis axis, out string note)
        {
            note = "";
            if (_torqueControl == null) return true; // nothing to read: switch as before
            var now = Environment.TickCount64;
            if (_speedLoopWaitSinceTick == 0) _speedLoopWaitSinceTick = now;
            if (!TryReadDriveMonitors(out var torque, out var deviation))
            {
                if (now - _speedLoopWaitSinceTick < SPEED_LOOP_UNREADABLE_MS) return false;
                note = " (drive torque / deviation unreadable: switched without checking that the control rests)";
                ResetSpeedLoopSettle();
                return true;
            }

            var encoder = LatestEncoderPosition;
            var maxDeviation = TrimMath.TravelUnits(axis.Settings, SPEED_LOOP_SETTLE_TRAVEL, minUnits: 10);
            var maxTorque = TorqueMath.ToRegisterValue(Math.Max(SPEED_LOOP_SETTLE_TORQUE_PERCENT, axis.Settings.MinTorquePercent + 1.0));
            var torqueLimit = TorqueMath.ToRegisterValue(Volatile.Read(ref _appliedTorqueDisplay));
            var rests = DriveRestsOnCommand(deviation, torque, maxDeviation, maxTorque, torqueLimit);
            if (rests && _speedLoopSettleSinceTick != 0 && Math.Abs(encoder - _speedLoopSettleEncoder) > maxDeviation)
                rests = false; // still moving through the command

            var waited = now - _speedLoopWaitSinceTick;
            if (!rests)
            {
                _speedLoopSettleSinceTick = 0;
                if (waited >= SPEED_LOOP_WAIT_LOG_MS && now - _speedLoopWaitLogTick >= 2000)
                {
                    // Trace the start of a long wait once, not all of it: a trace reads the drive on every encoder reading,
                    // which halves the torque update rate, and a hand on the control can keep the wait going for minutes.
                    // The switch itself is traced below.
                    if (_speedLoopWaitLogTick == 0)
                        _trimTrace?.Hold(TrimTraceRecorder.Now, TrimTraceRecorder.Now + SPEED_LOOP_TRACE_MS, "speed-loop");
                    _speedLoopWaitLogTick = now;
                    TraceLog($"Speed loop: staying PI until the control rests on the drive command ({waited} ms so far): " +
                             $"control {encoder:F0}, deviation {deviation:+0;-0;0}{(ServoPositionSnapshot.IsSaturated(deviation) ? " (reporting limit)" : "")}, " +
                             $"drive torque {torque:+0;-0;0} (limit for P {maxTorque}, deviation {maxDeviation:F0})");
                }
                return false;
            }

            if (_speedLoopSettleSinceTick == 0)
            {
                _speedLoopSettleSinceTick = now;
                _speedLoopSettleEncoder = encoder;
            }
            if (now - _speedLoopSettleSinceTick < SPEED_LOOP_SETTLE_MS) return false;

            // A logged wait ends: trace the switch to P (the history before it and SPEED_LOOP_SWITCH_TRACE_MS after).
            if (_speedLoopWaitLogTick != 0)
                _trimTrace?.Hold(TrimTraceRecorder.Now, TrimTraceRecorder.Now + SPEED_LOOP_SWITCH_TRACE_MS, "speed-loop");
            note = waited >= SPEED_LOOP_WAIT_LOG_MS
                ? $" after waiting {waited} ms for the control to rest on the drive command (deviation {deviation:+0;-0;0}, drive torque {torque:+0;-0;0})"
                : $" (deviation {deviation:+0;-0;0}, drive torque {torque:+0;-0;0})";
            ResetSpeedLoopSettle();
            return true;
        }

        /// <summary>A transition that changes who owns the motor: switch the speed loop now instead of at the next poll.</summary>
        private void RequestSpeedLoopUpdate()
        {
            if (_speedLoopCts == null) return;
            _ = Task.Run(() =>
            {
                try { UpdateSpeedLoopMode(); }
                catch (Exception ex) { _logger?.Log($"[{_name}] Speed loop update failed: {ex.Message}"); }
            });
        }
    }
}
