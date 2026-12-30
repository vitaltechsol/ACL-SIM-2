using System.Diagnostics;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Diagnostics;
using ACL_SIM_2.Services.Hardware;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.Services.AxisControl;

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
    // Set by a manual override, or when the pilot takes the control during a return to trim (ReleaseToPilot), until the
    // autopilot engages again: the pilot flies the control, so the return to trim (also the one ProSim's AP-off may start
    // after an override) runs without Moving Torque.
    private volatile bool _overrideReleased;
    // The speed loop integral was cleared after that override: P only at once (WantsProportionalSpeedLoop).
    private volatile bool _overridePushCleared;
    private const int OVERRIDE_TRACE_MS = 8000;
    private const int RETURN_PATH_READINGS = 60; // of a return to trim, in the log (~4 s): a jerk shows there without traces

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
    private void Simulator_OnAutopilotChanged(object? sender, DataRefValueChangedEventArgs e) => SetAutopilot(e.Value != 0);

    // What the simulator said last. Not Axis.AutopilotOn: the centering after calibration sets that one too.
    private volatile bool _simulatorAutopilotOn;

    /// <summary>
    /// The simulator is gone and sends no "autopilot off" and no "unpaused": both are over for this axis. Else the control
    /// stayed at Moving Torque, following the last target, and an axis that thought the simulator paused ignored the
    /// autopilot and the trim after a reconnect (values that read "off" from the start raise no change then).
    /// </summary>
    private void Simulator_OnConnectionLost(object? sender, ConnectionStateEventArgs e)
    {
        if (_isDisposed || e.State == ConnectionState.Connected) return;
        _isSimPaused = false;
        if (!_simulatorAutopilotOn) return;
        _logger?.Log($"[{_name}] Simulator connection lost with the autopilot on: back to manual control");
        SetAutopilot(false);
    }

    private void SetAutopilot(bool autopilotOn)
    {
        if (!_axis.CalibrationMode)
        {
            _simulatorAutopilotOn = autopilotOn;
            _axis.AutopilotOn = autopilotOn;

            if (autopilotOn)
            {
                // A return-to-trim from a previous disengage must not fight the new engagement.
                CancelReturnToCenter();
                _returnSkippedUnpowered = false;
                lock (_overrideLock) _overrideDetector.Arm(Environment.TickCount64);
                Interlocked.Exchange(ref _overrideTriggeredAtTick, 0);
                _overrideReleased = false;

                // Ramp first, so the encoder thread never writes Moving Torque in one step.
                StartMovingTorqueRamp(AUTOPILOT_TORQUE_RAMP_MS);
                // Actual movement is driven by Simulator_OnFlightControlChanged (elevator / aileron events).
                _axis.MotorIsMoving = true;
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
                // started by a manual override). MotorIsMoving stays true (moving torque) until the return finishes,
                // except after a manual override (already released).
                StartReturnToCenter(fromOverride: false);
            }

            // The UI shows it (the observer never blocks the ProSim SDK thread on the UI)
            _observer?.StateChanged(AxisStateChange.Autopilot);

           //  _ = UpdateTorqueAsync();
        }
    }

    /// <summary>
    /// Handles ProSim flight control value changes (elevator for Pitch, aileron for Roll).
    /// Stores the latest target for the background tracking loop to pick up.
    /// Raw ProSim flight-control values are approximately -1..+1; multiply by 100 to
    /// obtain the -100..+100 percentage expected by <see cref="AxisMovement.GoToPosition"/>.
    /// </summary>
    private void Simulator_OnFlightControlChanged(object? sender, DataRefValueChangedEventArgs e)
    {
        if (_isDisposed || !_axis.AutopilotOn) return;
        var newTarget = Math.Max(-100.0, Math.Min(100.0, e.Value * 100.0));
        LatestAutopilotTarget = newTarget;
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
        Task? endingReturn;
        lock (_returnLock) endingReturn = _returnTask;

        _autopilotLoopTask = Task.Run(async () =>
        {
            // A return just cancelled stops the drive and puts its acceleration filter back before the first move here.
            if (endingReturn != null)
            {
                try { await endingReturn.WaitAsync(TimeSpan.FromSeconds(1), token); } catch { }
            }

            var tracker = new TargetTracker(_axisMovement);
            var smoothedTarget = double.NaN;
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
                    var alpha = _axis.Settings.TargetFilterAlpha;
                    smoothedTarget = double.IsNaN(smoothedTarget)
                        ? raw
                        : alpha * raw + (1.0 - alpha) * smoothedTarget;

                    tracker.Step(smoothedTarget, _axis.Settings.MinMotorCommandIntervalMs);

                    CheckAutopilotManualOverride();
                    await Task.Delay(AUTOPILOT_LOOP_INTERVAL_MS, token);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    _logger?.Log($"[{_name}] Autopilot tracking error: {ex.Message}");
                    try { await Task.Delay(AUTOPILOT_LOOP_INTERVAL_MS, token); }
                    catch (OperationCanceledException) { break; }
                }
            }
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

        var settings = _axis.Settings;
        bool fired;
        lock (_overrideLock)
        {
            fired = _overrideDetector.Evaluate(Environment.TickCount64, rawTorque, settings.MovingTorquePercentage, settings.AutopilotOverridePercent);
        }
        if (!fired) return;

        var threshold = AutopilotOverrideDetector.Threshold(settings.MovingTorquePercentage, settings.AutopilotOverridePercent);
        _trimTrace?.Hold(TrimTraceRecorder.Now, TrimTraceRecorder.Now + OVERRIDE_TRACE_MS, "override");
        TraceLog(
            $"MANUAL OVERRIDE TRIGGERED " +
            $"externalTorque={rawTorque:F1}% threshold={threshold:F1}% " +
            $"(movingTorque={settings.MovingTorquePercentage:F1}% + override={settings.AutopilotOverridePercent:F1}%)");

        // Ask ProSim to disengage and start returning right away, without waiting for ProSim's AP-off
        // event. The return stops the drive first, so nothing further is commanded against the hand.
        Interlocked.Exchange(ref _overrideTriggeredAtTick, Environment.TickCount64);
        // The pilot is flying the control: back to the normal feel at once (ramped), not Moving Torque during the return.
        _overridePushCleared = false;
        _overrideReleased = true;
        ReleaseMovingTorque(OVERRIDE_TORQUE_RELEASE_MS);
        RequestDisengage();
        StartReturnToCenter(fromOverride: true);
    }

    /// <summary>
    /// After a manual override: clears what the speed loop integral stored while the pilot pushed against the autopilot, and
    /// turns the loop P only at once (<see cref="SpeedLoopController.TurnProportionalClearingPush"/>). The wait for the
    /// control to rest first took seconds, and never ended with a hand on the control. When it fails: PI and that wait.
    /// Do not remove it although the push is often still there afterwards: without it the control jerks hard at the override.
    /// </summary>
    private void ClearStoredPushAfterOverride()
    {
        if (_speedLoop == null) return;
        _overridePushCleared = true; // before the switch: the poll must not turn it back to PI
        if (!_speedLoop.TurnProportionalClearingPush()) _overridePushCleared = false;
    }

    /// <summary>
    /// The pilot took the control during a return to trim (<see cref="ReturnToCenterController.IsHeld"/>): back to the normal torque now,
    /// ramped, instead of when the return ends, which waits for the control to stop moving (9.9 and 11.5 s at Moving Torque
    /// with a hand on the wheel). The return itself goes on: the drive command is to end at the trimmed center.
    /// </summary>
    private void ReleaseToPilot(CancellationTokenSource returnCts, ServoPositionSnapshot position, double target, long elapsedMs)
    {
        lock (_returnLock)
        {
            // The autopilot engaging sets AutopilotOn, then cancels the return under this lock, then applies Moving Torque:
            // either it is seen here, or its Moving Torque comes after this release.
            if (_isDisposed || returnCts.IsCancellationRequested || _axis.AutopilotOn) return;
            _overridePushCleared = false; // nothing cleared the stored push here: PI until the control rests
            _overrideReleased = true;
            ReleaseMovingTorque(OVERRIDE_TORQUE_RELEASE_MS);
        }
        TraceLog($"Return to trim: control taken by hand after {elapsedMs} ms ({position.Feedback - target:F0} units from the target, {position.Deviation:+0;-0;0} from the drive command), back to normal torque");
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
        if (_simulator == null) return;
        try { _simulator.DisengageAP(); }
        catch (Exception ex) { _logger?.Log($"[{_name}] DisengageAP failed: {ex.Message}"); }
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
    /// duration of the return, or until the pilot takes the control (<see cref="ReleaseToPilot"/>). A trim change that arrives during the return is applied afterwards.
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

            // Keep moving torque while returning (position torque is near its minimum at center). Not after a manual
            // override: the pilot holds the control, and Moving Torque pulling it toward center for the whole return
            // (2-3 s at 50 %) made it hard to fly. The drive command still goes to the trimmed center; released, the
            // control returns there at Self Centering Speed.
            var released = _overrideReleased;
            _trim.NoteReturnToTrim(); // the control may stop short of the trim center: not held by hand at the next trim
            if (!released)
            {
                _trimTrace?.Hold(TrimTraceRecorder.Now, TrimTraceRecorder.Now + OVERRIDE_TRACE_MS, "return");
                // Normally still at Moving Torque from the autopilot. Not when the return was postponed (no hydraulic
                // power): Moving Torque was released then, and is ramped in again, never in one step.
                var rampIn = !_axis.MotorIsMoving;
                if (rampIn) StartMovingTorqueRamp(AUTOPILOT_TORQUE_RAMP_MS); // before MotorIsMoving
                _axis.MotorIsMoving = true;
                if (rampIn) _observer?.StateChanged(AxisStateChange.MotorIsMoving);
                await UpdateTorqueAsync();
                if (rampIn) _ = Task.Run(() => RunMovingTorqueRampAsync(CancellationToken.None));
            }

            if (fromOverride) ClearStoredPushAfterOverride();

            var target = TrimMath.TrimmedCenter(_trimBaseCenterOffset, _name, usedRawTrim, _axis.Settings);
            ApplyRuntimeCenterOffset(target);
            TraceLog($"Returning to trimmed center ({(fromOverride ? "override" : "AP off")}{(released ? ", normal torque" : ", Moving Torque")}): target={target:F0} " +
                         $"(calibrated center={_trimBaseCenterOffset:F0}, trim={usedRawTrim:F2}), setup {stopwatch.ElapsedMilliseconds} ms");

            bool OnHand(ServoPositionSnapshot position)
            {
                // While the centering speed still rises after the power came back, a control lagging behind means nothing.
                if (CenteringSpeedRising) return false;
                ReleaseToPilot(cts, position, target, stopwatch.ElapsedMilliseconds);
                return true;
            }

            var path = new List<string>();
            // At Moving Torque the command goes to center gradually: in one step the whole Moving Torque pulled at once.
            var result = await _returnController.RunAsync(target, loopTask, cts.Token, gentle: !released, OnHand,
                onReading: p => { if (path.Count < RETURN_PATH_READINGS) path.Add($"{stopwatch.ElapsedMilliseconds}:{p.Feedback - target:F0}/{p.Deviation:F0}"); });
            LastReturnResult = result;

            TraceLog($"Return to trim: {result.Outcome} in {stopwatch.ElapsedMilliseconds} ms " +
                         $"(feedbackErr={result.FeedbackError:F0}, commandErr={result.CommandError:F0}, moves={result.MovesIssued}, resent={result.Resent})");
            if (path.Count > 0)
                _logger?.Log($"[{_name}] Return path (ms:control from the target/drive command ahead of it): {string.Join(" ", path)}");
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
                autopilotOn = _axis.AutopilotOn;
            }
            cts.Dispose();

            if (!_isDisposed && !autopilotOn)
            {
                // Ramped: with the control held off center the normal torque can be far from Moving Torque (20 to 50 % with
                // the stall feel on), and a step releases the effort the drive holds. After an override: already released.
                if (_axis.MotorIsMoving)
                    ReleaseMovingTorque(RETURN_TORQUE_RELEASE_MS);
                else
                    _ = UpdateTorqueAsync();
                RequestSpeedLoopUpdate(); // back to P only

                if (_centeringPerformed && _lastRawTrimValue != usedRawTrim)
                    ScheduleTrimMove(ScaleTrimToPercent(_lastRawTrimValue));
            }
        }
    }
}
