using System.Diagnostics;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Diagnostics;
using ACL_SIM_2.Services.Hardware;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.Services.AxisControl
{
    // Trim (Roll, Rudder): following the ProSim trim with relative moves and the trim assist (RunTrimMoveLoopAsync).
    public partial class AxisManager
    {
        private readonly object _trimCommandLock = new object();
        private double _pendingTrimPercent;
        private long _trimRequestSeq;
        private bool _trimMoveLoopRunning;
        private double _trimBaseCenterOffset;
        private double _lastRawTrimValue;

        /// <summary>How often the trim loop checks for a new trim value.</summary>
        private const int TRIM_POLL_MS = 100;
        /// <summary>Expected time between trim moves before it has been measured (100 ms poll + sending the move).</summary>
        private const int TRIM_EXPECTED_INTERVAL_MS = 220;
        /// <summary>Drive position smoothing filter (Pn110) while trimming: blends the whole-RPM trim moves.</summary>
        private const int TRIM_DRIVE_FILTER_MS = 500;
        /// <summary>Drive command error at the end of a trim move that gets corrected (fraction of the calibrated travel per side).</summary>
        private const double TRIM_TOLERANCE_TRAVEL = 0.0005;
        /// <summary>Trim assist gate (TrimMath.TrimAssistMayStart): a drive command this far behind the control (~3 units) counts as behind.</summary>
        private const double TRIM_ASSIST_GATE_TRAVEL = 0.0003;
        /// <summary>A control within this fraction of travel (~20 units) of where the last trim left it has not been moved since.</summary>
        private const double TRIM_LEFT_BY_LAST_TRIM_TRAVEL = 0.002;
        private double _trimRestPosition = double.NaN; // control position when the last trim finished (trim loop only)

        private void ProSimManager_OnTrimChanged(object? sender, DataRefValueChangedEventArgs e)
        {
            _lastRawTrimValue = e.Value;

            // No trim without hydraulic power: no aileron trim in manual reversion, and pedals that do not self-center do
            // not follow the rudder trim. UpdateHydraulicState applies the latest trim once the power is back.
            if (IsTrimMoveBlocked || !_centeringPerformed) return;

            ScheduleTrimMove(ScaleTrimToPercent(e.Value));
        }

        private double ScaleTrimToPercent(double trimValue) => TrimMath.ScaleTrimToPercent(_name, trimValue);

        private void ScheduleTrimMove(double trimPercent)
        {
            var shouldStartLoop = false;

            lock (_trimCommandLock)
            {
                _pendingTrimPercent = trimPercent;
                _trimRequestSeq++;

                if (!_trimMoveLoopRunning)
                {
                    _trimMoveLoopRunning = true;
                    shouldStartLoop = true;
                }
            }

            if (shouldStartLoop)
            {
                _ = Task.Run(RunTrimMoveLoopAsync);
            }
        }

        /// <summary>True while something else owns the motor and trim moves must not be issued.</summary>
        private bool IsTrimMoveBlocked =>
            _isDisposed || _axisVm.Underlying.CalibrationMode || _axisVm.Underlying.AutopilotOn || _isReturningToCenter
            || !_axisVm.Underlying.HydraulicsOn;

        /// <summary>
        /// Follows the ProSim trim (latest value wins). Measured on hardware:
        /// <list type="bullet">
        /// <item>One relative move per new trim value (about every 210 ms), at the speed that makes it last until the next one
        ///       (a held trim needs about 1 RPM). A fixed 8 RPM finished each step in ~30 ms and then stood still.</item>
        /// <item>The drive's position smoothing filter blends those whole-RPM moves while trimming.</item>
        /// <item>Moves are sized from where the issued moves end, not from the drive's current command, which lags while
        ///       moves and the filter are still running (that would add the distance twice).</item>
        /// <item>The trim assist (Trim Torque near the trim center) ramps in and out over 500 ms instead of switching, so the
        ///       torque limit never jumps. Once the trim has stopped changing and the issued moves have run, it fades back to
        ///       Min Torque. That is decided from the trim and the moves only, never from where the control is, so a hand
        ///       moving the control right after a trim cannot keep the torque up.</item>
        /// <item>When a trim starts or reverses, the assist waits while the drive command is still behind the control
        ///       (<see cref="TrimMath.TrimAssistMayStart"/>): more torque then would pull the control the wrong way, toward
        ///       the command. Once it started, the trim settles no earlier than when it has fully ramped up, so a short trim
        ///       still gets it.</item>
        /// </list>
        /// </summary>
        private async Task RunTrimMoveLoopAsync()
        {
            var axis = _axisVm.Underlying;
            var servo = _axisMovement.IsAvailable;
            // Scales with the calibrated travel, so it means the same on any gearing.
            var toleranceUnits = TrimMath.TravelUnits(axis.Settings, TRIM_TOLERANCE_TRAVEL);
            var gateUnits = TrimMath.TravelUnits(axis.Settings, TRIM_ASSIST_GATE_TRAVEL);
            var gateDirection = 0;                // trim direction the assist gate is set up for (0 = no move yet)
            var assistGateOpen = false;           // the assist may ramp up
            var gateStartTick = 0L;               // when the trim started / reversed
            var assistFullTick = 0L;              // when the assist is fully up after the gate opened
            var applied = double.NaN;   // trim percent last sent to the motor
            var target = double.NaN;    // its trim center (encoder units)
            var issuedEnd = double.NaN; // where the drive command ends once the issued moves have run
            var movesDoneTick = 0L;     // when the issued pulses should be finished
            var lastSendTick = 0L;
            double intervalMs = TRIM_EXPECTED_INTERVAL_MS;
            long consumedSeq;
            var released = false;
            IDisposable? filter = null;

            lock (_trimCommandLock) consumedSeq = _trimRequestSeq;

            bool TrimChanged()
            {
                lock (_trimCommandLock)
                    return double.IsNaN(applied) || Math.Abs(_pendingTrimPercent - applied) > 0.01;
            }

            // Waits up to maxMs while keepWaiting() holds; false when the trim changed or trimming must stop.
            async Task<bool> WaitAsync(long maxMs, Func<bool> keepWaiting, Action? eachStep = null)
            {
                var end = Environment.TickCount64 + maxMs;
                while (Environment.TickCount64 < end && keepWaiting())
                {
                    await Task.Delay(20);
                    if (IsTrimMoveBlocked || TrimChanged()) return false;
                    eachStep?.Invoke();
                }
                return true;
            }

            void MoveToLatestTrim()
            {
                lock (_trimCommandLock)
                {
                    applied = _pendingTrimPercent;
                    consumedSeq = _trimRequestSeq;
                }
                // Always from the ORIGINAL base center, never from the current encoder.
                var previousCenter = axis.EncoderCenterOffset;
                target = _trimBaseCenterOffset + ConvertTrimPercentToEncoderOffset(applied);
                // Which way the trim center moves: a control ahead of it is held by hand (Axis.NoteTrimControlPosition).
                var moveDirection = Math.Abs(target - previousCenter) > 0.5 ? Math.Sign(target - previousCenter) : 0;
                if (moveDirection != 0)
                    axis.TrimDirection = moveDirection;
                // A trim that starts or reverses waits until the drive command is no longer behind the control before
                // the assist rises (TrimMath.TrimAssistMayStart).
                if (moveDirection != 0 && moveDirection != gateDirection)
                {
                    // A reversal within this trim: the control lagging behind the old direction is now "ahead" of the new
                    // one. That is the motor's lag, not a hand: held detection arms once the trim center has reached it.
                    if (gateDirection != 0 && !axis.TrimControlHeld)
                        axis.TrimHeldDetectionArmed = false;
                    CloseAssistGate(moveDirection);
                }
                if (moveDirection != 0)
                    _trimTrace?.SetDirection(moveDirection, TrimTraceRecorder.Now); // jumps measured from here
                ApplyRuntimeCenterOffset(target);
                _ = UpdateTorqueAsync();

                var units = double.IsNaN(issuedEnd) ? 0 : (int)Math.Round(target - issuedEnd);
                if (units == 0) return;

                var now = Environment.TickCount64;
                if (lastSendTick > 0)
                    intervalMs = 0.7 * intervalMs + 0.3 * Math.Clamp(now - lastSendTick, 50, 1000);
                var rpm = TrimRpmFor(units, intervalMs, axis.Settings.MotorSpeedRpm);
                _axisMovement.MoveRelative(units, rpm);
                issuedEnd += units;
                lastSendTick = now;
                movesDoneTick = Math.Max(now, movesDoneTick) + (long)Math.Ceiling(Math.Abs(units) / (rpm * AxisMovement.UnitsPerMsAtOneRpm));
                TraceLog($"Trim move {units} @ {rpm} RPM (interval {intervalMs:F0} ms)");
            }

            void CloseAssistGate(int direction)
            {
                var now = Environment.TickCount64;
                gateDirection = direction;
                // Already fully up (a reversal while the motor moves the control): no rise left that could release anything.
                if (assistGateOpen && axis.TrimAssistLevel(now) >= 0.99) return;
                assistGateOpen = false;
                gateStartTick = now;
                axis.SetTrimAssist(axis.TrimAssistLevel(now), now); // hold it where it is (normally Min Torque)
            }

            // Opens the assist gate once the drive command is no longer behind the control (TrimMath.TrimAssistMayStart).
            void UpdateAssistGate()
            {
                if (assistGateOpen || gateDirection == 0) return;
                if (servo)
                {
                    try
                    {
                        var snap = _axisMovement.ReadPosition();
                        if (!TrimMath.TrimAssistMayStart(gateDirection, snap.Command, snap.Feedback, gateUnits)) return;
                    }
                    catch
                    {
                        // Drive not readable: nothing to wait for that we could see, start as without a drive.
                    }
                }

                var now = Environment.TickCount64;
                assistGateOpen = true;
                assistFullTick = now + TorqueMath.TrimAssistFadeMs;
                axis.SetTrimAssist(1.0, now);
                _ = UpdateTorqueAsync();
                if (servo && now - gateStartTick > TRIM_POLL_MS)
                    TraceLog($"Trim assist ramps up {now - gateStartTick} ms after the trim started (the drive command has passed the control)");
            }

            // The trim is settled when the issued moves (and the drive filter) have run and, if the assist started, it has
            // fully ramped up, so even a short trim gets Trim Torque. Time-based only, never from where the control is.
            long SettledTick()
            {
                var settled = TrimMovesSettledTick(movesDoneTick);
                return assistGateOpen ? Math.Max(settled, assistFullTick) : settled;
            }

            axis.TrimControlHeld = false;
            // A control still where the last trim left it (it stopped short) is not held by hand, even if the new trim
            // finds it "ahead": held detection arms once the trim center has reached it. One moved since may be a hand.
            var startPosition = LatestEncoderPosition;
            var leftByLastTrim = !double.IsNaN(_trimRestPosition)
                && Math.Abs(startPosition - _trimRestPosition) <= TrimMath.TravelUnits(axis.Settings, TRIM_LEFT_BY_LAST_TRIM_TRAVEL);
            axis.TrimHeldDetectionArmed = !leftByLastTrim;
            axis.IsTrimming = true;
            _trimTrace?.BeginTrim(TrimTraceRecorder.Now);
            if (leftByLastTrim && Math.Abs(startPosition - axis.EncoderCenterOffset) > TrimMath.TravelUnits(axis.Settings, TRIM_TOLERANCE_TRAVEL))
                TraceLog($"Trim: control at {startPosition:F0} is where the last trim left it ({startPosition - axis.EncoderCenterOffset:+0;-0} from the trim center): " +
                        "not counted as held by hand");

            try
            {
                if (servo)
                {
                    filter = _axisMovement.UseAccelRamp(TRIM_DRIVE_FILTER_MS);
                    var start = _axisMovement.ReadPosition();
                    issuedEnd = start.Command;
                    if (start.DeviationSaturated)
                    {
                        // A hand holds the control too far from the command for the drive to report it: the issued trim
                        // moves left the command on the trim center, so size the moves from there.
                        issuedEnd = axis.EncoderCenterOffset;
                        TraceLog($"Trim start: drive deviation at its reporting limit ({start.Deviation:+0;-0}), command taken as the trim center {issuedEnd:F0}");
                    }
                    var driveTorque = _torqueControl != null && _torqueControl.TryReadDriveTorqueAndDeviation(out var t, out _) ? $"{t:+0;-0;0} %" : "?";
                    // The state the trim starts from: a gap between the drive command and the control is what jerked.
                    TraceLog($"Trim start: encoder {start.Feedback:F0}, drive command {start.Command:F0} (gap {start.Deviation:+0;-0;0}), " +
                            $"trim center {axis.EncoderCenterOffset:F0}, torque limit {Volatile.Read(ref _appliedTorqueDisplay):F1} %, drive torque {driveTorque}");
                }

                while (!IsTrimMoveBlocked)
                {
                    if (_isSimPaused)
                    {
                        // SetSimPaused stopped the drive part-way: once unpaused, start again from where its command is.
                        while (_isSimPaused && !IsTrimMoveBlocked) await Task.Delay(TRIM_POLL_MS);
                        await Task.Delay(TRIM_DRIVE_FILTER_MS);
                        if (servo) issuedEnd = _axisMovement.ReadPosition().Command;
                        applied = double.NaN;
                        continue;
                    }

                    // ---- Follow the trim: one move per new value ----
                    if (TrimChanged()) MoveToLatestTrim();
                    UpdateAssistGate();
                    if (assistGateOpen) axis.SetTrimAssist(1.0, Environment.TickCount64); // (again) after a fade-out
                    await Task.Delay(TRIM_POLL_MS);
                    UpdateAssistGate();
                    // A control ahead of the moving trim center is held by hand: no assist for it (Axis.TrimControlHeld).
                    var wasHeld = axis.TrimControlHeld;
                    axis.NoteTrimControlPosition(LatestEncoderPosition);
                    if (!wasHeld && axis.TrimControlHeld)
                        TraceLog($"Trim: control at {LatestEncoderPosition:F0} is ahead of the trim center {axis.EncoderCenterOffset:F0}: " +
                                "counted as held by hand, no Trim Torque for the rest of this trim");
                    if (TrimChanged() || _isSimPaused) continue;

                    // ---- The trim stopped: let the last move, the drive filter and the assist ramp finish ----
                    if (!await WaitAsync(10_000, () => Environment.TickCount64 < SettledTick(), UpdateAssistGate)) continue;

                    // ---- Make sure the drive holds exactly the trim center (a safety net; normally already there) ----
                    if (servo)
                    {
                        var snap = _axisMovement.ReadPosition();
                        var command = snap.Command;
                        var error = (int)Math.Round(target - command);
                        if (snap.DeviationSaturated)
                        {
                            // Command unknown (Dn03 capped at ±9999): "correcting" from it moved the trim center by
                            // hundreds of units (trace 2026-12-07, +547 then -507). Leave the command alone.
                            TraceLog($"Trim: control {snap.Feedback:F0} is held beyond the drive's deviation reporting limit: drive command not checked");
                        }
                        else if (Math.Abs(error) > toleranceUnits)
                        {
                            TraceLog($"Trim: drive command {command:F0} is {error} from the trim center {target:F0}, correcting");
                            _axisMovement.MoveRelative(error, 1);
                            issuedEnd = target;
                            movesDoneTick = Environment.TickCount64 + (long)Math.Ceiling(Math.Abs(error) / AxisMovement.UnitsPerMsAtOneRpm);
                            continue;
                        }
                    }

                    // ---- Trim done: fade the assist out, back to Min Torque ----
                    // Decided from the trim and the issued moves only, never from where the control is: a hand moving
                    // the control right after a trim must not keep the torque up.
                    axis.SetTrimAssist(0.0, Environment.TickCount64);
                    _trimTrace?.AddEvent(TrimTraceRecorder.Now, "trim settled: assist fading out");
                    if (!await WaitAsync(TorqueMath.TrimAssistFadeMs, () => true)) continue;

                    lock (_trimCommandLock)
                    {
                        if (Math.Abs(_pendingTrimPercent - applied) <= 0.01)
                        {
                            _trimMoveLoopRunning = false;
                            axis.IsTrimming = false;
                            released = true;
                        }
                    }
                    if (released) break;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[{_name}] Trim move failed: {ex.Message}");
            }
            finally
            {
                filter?.Dispose();
                // Before a possible restart below, whose BeginTrim then carries the same trace on.
                _trimTrace?.EndTrim(TrimTraceRecorder.Now);
                _trimRestPosition = LatestEncoderPosition; // where this trim left the control

                if (!released)
                {
                    var shouldRestart = false;
                    lock (_trimCommandLock)
                    {
                        // A trim value that arrived while this loop was exiting must not be lost.
                        if (!IsTrimMoveBlocked && _trimRequestSeq != consumedSeq)
                        {
                            shouldRestart = true;
                        }
                        else
                        {
                            _trimMoveLoopRunning = false;
                            axis.IsTrimming = false;
                        }
                    }

                    if (shouldRestart)
                        _ = Task.Run(RunTrimMoveLoopAsync);
                    else
                        axis.SetTrimAssist(0.0, Environment.TickCount64); // interrupted: never leave the assist up
                }

                _ = UpdateTorqueAsync();
            }
        }

        /// <summary>When the issued trim moves, including the drive's smoothing filter, have run (the trim is then settled).</summary>
        public static long TrimMovesSettledTick(long movesDoneTick) => movesDoneTick + TRIM_DRIVE_FILTER_MS + 50;

        /// <summary>Test hook: as if Center Controls had found the center at <paramref name="center"/> (trim moves are then allowed).</summary>
        internal void SetCenteredForTests(double center)
        {
            _trimBaseCenterOffset = center;
            _centeringPerformed = true;
            ApplyRuntimeCenterOffset(center);
        }

        /// <summary>Test hook: a ProSim trim value, as if received from the simulator.</summary>
        internal void ReceiveTrimForTests(double rawTrim)
            => ProSimManager_OnTrimChanged(this, new DataRefValueChangedEventArgs("trim", rawTrim));

        /// <summary>
        /// Whole RPM (1..max) at which <paramref name="units"/> take about <paramref name="intervalMs"/>, so a move lasts
        /// until the next one is expected instead of sprinting and stopping.
        /// </summary>
        public static int TrimRpmFor(int units, double intervalMs, int maxRpm)
        {
            var rpm = Math.Abs(units) / (Math.Max(1, intervalMs) * AxisMovement.UnitsPerMsAtOneRpm);
            return (int)Math.Clamp(Math.Round(rpm), 1, Math.Max(1, maxRpm));
        }

        private double ConvertTrimPercentToEncoderOffset(double trimPercent)
            => TrimMath.TrimPercentToEncoderOffset(trimPercent, _axisVm.Underlying.Settings);
    }
}
