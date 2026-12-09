using System.Diagnostics;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Hardware;
using ACL_SIM_2.Services.Simulator;
using ACL_SIM_2.ViewModels;

namespace ACL_SIM_2.Services.AxisControl
{
    // Autopilot: the tracking loop, the manual override and the return to trim.
    public partial class AxisManager
    {
        /// <summary>
        /// Delay between autopilot tracking loop iterations.
        /// Lower values increase responsiveness; higher values reduce command churn and can smooth motion.
        /// </summary>
        private const int AUTOPILOT_LOOP_INTERVAL_MS = 100; //100
        private CancellationTokenSource? _autopilotLoopCts;
        private Task? _autopilotLoopTask;
        private long _latestAutopilotTargetBits = BitConverter.DoubleToInt64Bits(double.NaN);

        // Autopilot override / return-to-trim
        private const int RETURN_TO_CENTER_RPM = 1500;
        private readonly AutopilotOverrideDetector _overrideDetector = new AutopilotOverrideDetector();
        private readonly object _overrideLock = new object();
        private readonly ReturnToCenterController _returnController;
        private CancellationTokenSource? _returnCts;
        private Task? _returnTask;
        private readonly object _returnLock = new object();
        private long _overrideTriggeredAtTick;

        /// <summary>Result of the most recent autopilot return-to-trim (for diagnostics and tests).</summary>
        public ReturnToCenterResult? LastReturnResult { get; private set; }

        private double LatestAutopilotTarget
        {
            get => BitConverter.Int64BitsToDouble(Interlocked.Read(ref _latestAutopilotTargetBits));
            set => Interlocked.Exchange(ref _latestAutopilotTargetBits, BitConverter.DoubleToInt64Bits(value));
        }

        /// <summary>
        /// Handles changes to ProSim autopilot command state (B_PITCH_CMD / B_ROLL_CMD).
        /// Updates AutopilotOn for this axis.
        /// </summary>
        private void ProSimManager_OnAutopilotChanged(object? sender, DataRefValueChangedEventArgs e)
        {
            var autopilotOn = e.Value != 0;

            if (!_axisVm.Underlying.CalibrationMode)
            {
                _axisVm.Underlying.AutopilotOn = autopilotOn;

                if (autopilotOn)
                {
                    // A return-to-trim from a previous disengage must not fight the new engagement.
                    CancelReturnToCenter();
                    _returnSkippedUnpowered = false;
                    lock (_overrideLock) _overrideDetector.Arm(Environment.TickCount64);
                    Interlocked.Exchange(ref _overrideTriggeredAtTick, 0);

                    // Ramp first, so the encoder thread never writes Moving Torque in one step.
                    StartMovingTorqueRamp(AUTOPILOT_TORQUE_RAMP_MS);
                    // Actual movement is driven by ProSimManager_OnFlightControlChanged (elevator / aileron events).
                    _axisVm.Underlying.MotorIsMoving = true;
                    RequestSpeedLoopUpdate(); // PI while the autopilot positions the control
                    _ = Task.Run(() => RunMovingTorqueRampAsync());

                    if (!_isPositionTestActive)
                        StartAutopilotTrackingLoop();
                }
                else
                {
                    lock (_overrideLock) _overrideDetector.Disarm();

                    var overrideTick = Interlocked.Exchange(ref _overrideTriggeredAtTick, 0);
                    if (overrideTick != 0)
                        _logger?.Log($"[{_name}] ProSim reported AP off {Environment.TickCount64 - overrideTick} ms after manual override");

                    // AP disengaged: stop the loop and return to the trimmed center (or keep the return already
                    // started by a manual override). MotorIsMoving stays true (moving torque) until the return finishes.
                    StartReturnToCenter(fromOverride: false);
                }

                // Notify the ViewModel to update UI bindings (BeginInvoke: never block the ProSim SDK thread on the UI)
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.AutopilotOn));
                    _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.MotorIsMoving));
                });

               //  _ = UpdateTorqueAsync();
            }
        }

        /// <summary>
        /// Handles ProSim flight control value changes (elevator for Pitch, aileron for Roll).
        /// Stores the latest target for the background tracking loop to pick up.
        /// Raw ProSim flight-control values are approximately -1..+1; multiply by 100 to
        /// obtain the -100..+100 percentage expected by <see cref="AxisMovement.GoToPosition"/>.
        /// </summary>
        private void ProSimManager_OnFlightControlChanged(object? sender, DataRefValueChangedEventArgs e)
        {
            if (_isDisposed || !_axisVm.Underlying.AutopilotOn) return;
            var newTarget = Math.Max(-100.0, Math.Min(100.0, e.Value * 100.0));
            var prev = LatestAutopilotTarget;
            LatestAutopilotTarget = newTarget;
            if (!double.IsNaN(prev) && Math.Abs(newTarget - prev) >= 1.0)
            {
                Debug.WriteLine($"[{_name}] AP target changed: {prev:F1}% -> {newTarget:F1}% (raw={e.Value:F4})");
            }
        }

        /// <summary>
        /// Starts a background loop that continuously commands the servo to follow
        /// the latest ProSim target while autopilot is engaged.
        /// </summary>
        private void StartAutopilotTrackingLoop()
        {
            StopAutopilotTrackingLoop();
            _axisMovement.Reset();
            _autopilotLoopCts = new CancellationTokenSource();
            var token = _autopilotLoopCts.Token;

            _autopilotLoopTask = Task.Run(async () =>
            {
                Debug.WriteLine($"[{_name}] Autopilot tracking loop started");
                var lastTarget = double.NaN;
                var smoothedTarget = double.NaN;
                var arrived = true;
                var lastMotorCommandTick = 0L;
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        if (_isSimPaused)
                        {
                            await Task.Delay(AUTOPILOT_LOOP_INTERVAL_MS, token);
                            continue;
                        }

                        // After a manual override the motor is stopped and must not be commanded again:
                        // every further move would wind the command up against the pilot's hand.
                        // Only re-send the disengage request (slowly) until ProSim reports AP off.
                        bool overrideTriggered;
                        lock (_overrideLock) overrideTriggered = _overrideDetector.IsTriggered;
                        if (overrideTriggered)
                        {
                            RetryDisengageIfDue();
                            await Task.Delay(AUTOPILOT_LOOP_INTERVAL_MS, token);
                            continue;
                        }

                        var raw = LatestAutopilotTarget;
                        if (double.IsNaN(raw))
                        {
                            await Task.Delay(AUTOPILOT_LOOP_INTERVAL_MS, token);
                            continue;
                        }

                        // Apply low-pass smoothing (TargetFilterAlpha: 1.0=no smoothing, 0.0=max smoothing)
                        var alpha = _axisVm.Underlying.Settings.TargetFilterAlpha;
                        smoothedTarget = double.IsNaN(smoothedTarget)
                            ? raw
                            : alpha * raw + (1.0 - alpha) * smoothedTarget;
                        var target = smoothedTarget;

                        if (double.IsNaN(lastTarget) || Math.Abs(target - lastTarget) > 0.01)
                        {
                            if (arrived)
                                _axisMovement.BeginMove();
                            else
                                _axisMovement.RefreshMoveTimeout();
                            lastTarget = target;
                            arrived = false;
                        }

                        if (!arrived)
                        {
                            var now = Environment.TickCount64;
                            var minIntervalMs = _axisVm.Underlying.Settings.MinMotorCommandIntervalMs;
                            if (now - lastMotorCommandTick >= minIntervalMs)
                            {
                                arrived = _axisMovement.MoveToward(target);
                                if (arrived)
                                    _axisMovement.Stop();
                                lastMotorCommandTick = now;
                            }
                        }

                        CheckAutopilotManualOverride();
                        await Task.Delay(AUTOPILOT_LOOP_INTERVAL_MS, token);
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[{_name}] Autopilot tracking error: {ex.Message}");
                        try { await Task.Delay(AUTOPILOT_LOOP_INTERVAL_MS, token); }
                        catch (OperationCanceledException) { break; }
                    }
                }
                Debug.WriteLine($"[{_name}] Autopilot tracking loop stopped");
            }, token);
        }

        /// <summary>
        /// Checks whether the pilot has manually overridden the autopilot by measuring the
        /// external (physical) torque reported by the motor driver (register 370, Dn002).
        /// When the absolute external torque exceeds MovingTorquePercentage + AutopilotOverridePercent
        /// (after the grace period), the motor is stopped once and ProSim is asked to disengage.
        /// The AP-off event then triggers the return to the trimmed center.
        /// </summary>
        private void CheckAutopilotManualOverride()
        {
            if (_torqueControl == null) return;

            lock (_overrideLock)
            {
                if (_overrideDetector.IsTriggered) return;
            }

            // Register 370 (Dn02) reports the average torque the drive puts out, in percent. Not readable: check next time.
            if (!_torqueControl.TryReadDriveTorqueAndDeviation(out var rawTorque, out _)) return;

            var settings = _axisVm.Underlying.Settings;
            bool fired;
            lock (_overrideLock)
            {
                fired = _overrideDetector.Evaluate(Environment.TickCount64, rawTorque, settings.MovingTorquePercentage, settings.AutopilotOverridePercent);
            }
            if (!fired) return;

            var threshold = AutopilotOverrideDetector.Threshold(settings.MovingTorquePercentage, settings.AutopilotOverridePercent);
            _logger?.Log(
                $"[{_name}] MANUAL OVERRIDE TRIGGERED " +
                $"externalTorque={rawTorque:F1}% threshold={threshold:F1}% " +
                $"(movingTorque={settings.MovingTorquePercentage:F1}% + override={settings.AutopilotOverridePercent:F1}%)");

            // Ask ProSim to disengage and start returning right away, without waiting for ProSim's AP-off
            // event. The return stops the drive first, so nothing further is commanded against the hand.
            Interlocked.Exchange(ref _overrideTriggeredAtTick, Environment.TickCount64);
            RequestDisengage();
            StartReturnToCenter(fromOverride: true);
        }

        private void RetryDisengageIfDue()
        {
            bool retry;
            lock (_overrideLock) retry = _overrideDetector.ShouldRetryDisengage(Environment.TickCount64);
            if (!retry) return;

            _logger?.Log($"[{_name}] Autopilot still engaged after override, re-sending disengage");
            RequestDisengage();
        }

        private void RequestDisengage()
        {
            if (_proSimManager == null) return;
            try { _proSimManager.DisengageAP(); }
            catch (Exception ex) { Debug.WriteLine($"[{_name}] DisengageAP failed: {ex.Message}"); }
        }

        /// <summary>
        /// Cancels the autopilot tracking loop and clears the stored target without touching the servo.
        /// Returns the loop task so the caller can wait for it to exit (it may be mid Modbus write).
        /// </summary>
        private Task? CancelAutopilotTrackingLoop()
        {
            var loopTask = _autopilotLoopTask;
            if (_autopilotLoopCts != null)
            {
                _autopilotLoopCts.Cancel();
                _autopilotLoopCts.Dispose();
                _autopilotLoopCts = null;
            }
            _autopilotLoopTask = null;
            LatestAutopilotTarget = double.NaN;
            return loopTask;
        }

        /// <summary>
        /// Cancels the autopilot tracking loop and stops the servo immediately.
        /// </summary>
        private void StopAutopilotTrackingLoop()
        {
            CancelAutopilotTrackingLoop();
            _axisMovement.Stop();
        }

        private void CancelReturnToCenter()
        {
            lock (_returnLock) _returnCts?.Cancel();
        }

        /// <summary>
        /// Starts the return to the trimmed center (calibrated center + current ProSim trim).
        /// <para>
        /// <paramref name="fromOverride"/> = true: started the moment a manual override is detected, without
        /// waiting for ProSim to report AP off. The tracking loop is left running (it is idle in the override
        /// state and only re-sends the disengage request).
        /// </para>
        /// <para>
        /// <paramref name="fromOverride"/> = false: ProSim reported AP off. The tracking loop is cancelled and,
        /// if an override-initiated return is already under way, that return is kept rather than restarted.
        /// </para>
        /// </summary>
        private void StartReturnToCenter(bool fromOverride)
        {
            var loopTask = fromOverride ? null : CancelAutopilotTrackingLoop();

            lock (_returnLock)
            {
                // _returnCts is non-null exactly while a return is active (cleared in its finally under this lock).
                if (_returnCts != null && !_returnCts.IsCancellationRequested)
                {
                    _logger?.Log($"[{_name}] Return to trim already in progress ({(fromOverride ? "override" : "AP off")}), not restarting");
                    return;
                }

                var previous = _returnTask;
                var cts = new CancellationTokenSource();
                _returnCts = cts;
                _isReturningToCenter = true;
                RequestSpeedLoopUpdate(); // PI for the return
                _returnTask = Task.Run(() => RunReturnToCenterAsync(previous, loopTask, cts, fromOverride));
            }
        }

        /// <summary>
        /// Runs the closed-loop <see cref="ReturnToCenterController"/>. Moving torque stays active for the
        /// duration of the return. A trim change that arrives during the return is applied afterwards.
        /// </summary>
        private async Task RunReturnToCenterAsync(Task? previousReturn, Task? loopTask, CancellationTokenSource cts, bool fromOverride)
        {
            var stopwatch = Stopwatch.StartNew();
            var usedRawTrim = _lastRawTrimValue;

            try
            {
                // A previous (cancelled) return may still be finishing a Modbus call.
                if (previousReturn != null)
                {
                    try { await previousReturn.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
                }

                // No hydraulic power (Pitch, Rudder): the control does not self-center, so it stays where the autopilot
                // left it (the drive could not move it anyway, its speed limit is 0). Done once power is back.
                var unpowered = SelfCenteringStopped;
                _returnSkippedUnpowered = unpowered && !_isDisposed && _centeringPerformed;
                var skipReason = _isDisposed || !_centeringPerformed
                    ? $"disposed={_isDisposed}, centeringPerformed={_centeringPerformed}"
                    : unpowered ? "hydraulics off, the control stays where it is" : null;
                if (skipReason != null)
                {
                    if (loopTask != null)
                    {
                        try { await loopTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
                    }
                    _axisMovement.Stop();
                    _logger?.Log($"[{_name}] Return to trim skipped: {skipReason}");
                    return;
                }

                // Keep moving torque while returning (position torque is near its minimum at center).
                _axisVm.Underlying.MotorIsMoving = true;
                await UpdateTorqueAsync();

                var target = TrimMath.TrimmedCenter(_trimBaseCenterOffset, _name, usedRawTrim, _axisVm.Underlying.Settings);
                ApplyRuntimeCenterOffset(target);
                _logger?.Log($"[{_name}] Returning to trimmed center ({(fromOverride ? "override" : "AP off")}): target={target:F0} " +
                             $"(calibrated center={_trimBaseCenterOffset:F0}, trim={usedRawTrim:F2}), setup {stopwatch.ElapsedMilliseconds} ms");

                var result = await _returnController.RunAsync(target, loopTask, cts.Token);
                LastReturnResult = result;

                _logger?.Log($"[{_name}] Return to trim: {result.Outcome} in {stopwatch.ElapsedMilliseconds} ms " +
                             $"(feedbackErr={result.FeedbackError:F0}, commandErr={result.CommandError:F0}, moves={result.MovesIssued})");
            }
            catch (Exception ex)
            {
                _logger?.Log($"[{_name}] Return to trim failed: {ex.Message}");
            }
            finally
            {
                // Read AutopilotOn under the same lock StartReturnToCenter uses: either an AP-off that arrives now
                // sees no active return and starts its own, or it saw this one active and we see AutopilotOn=false here.
                bool autopilotOn;
                lock (_returnLock)
                {
                    if (ReferenceEquals(_returnCts, cts))
                    {
                        _returnCts = null;
                        _isReturningToCenter = false;
                    }
                    autopilotOn = _axisVm.Underlying.AutopilotOn;
                }
                cts.Dispose();

                if (!_isDisposed && !autopilotOn)
                {
                    _axisVm.Underlying.MotorIsMoving = false;
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                        _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.MotorIsMoving)));
                    _ = UpdateTorqueAsync();
                    RequestSpeedLoopUpdate(); // back to P only

                    if (_centeringPerformed && _lastRawTrimValue != usedRawTrim)
                        ScheduleTrimMove(ScaleTrimToPercent(_lastRawTrimValue));
                }
            }
        }
    }
}
