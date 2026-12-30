using System.Diagnostics;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Hardware;
using ACL_SIM_2.Services.Infrastructure;

namespace ACL_SIM_2.Services.AxisControl;

// Center Controls: PrepareCentering, CenterAsync (CenteringController against the simulator, or HardStopFinder for an
// axis that sends its own position, or its center set at calibration), and the saved gain.
public partial class AxisManager
{
    /// <summary>The simulator the saved centering gain belongs to (ProSim when there is no simulator, as in tests).</summary>
    private SimulatorKind Simulator => _simulator?.Kind ?? SimulatorKind.ProSim;

    /// <summary>True once a centering (or, for an axis that sends its own position, calibration) has found this axis's center.</summary>
    internal bool IsCentered => _centeringPerformed;

    /// <summary>Whether a centering has found this axis's center; also in the model (<see cref="Axis.Centered"/>) for the UI.</summary>
    private void SetCentered(bool centered)
    {
        _centeringPerformed = centered;
        _axis.Centered = centered;
        _observer?.StateChanged(AxisStateChange.Centered);
    }

    /// <summary>A centering is prepared or running (tests).</summary>
    internal bool IsCenteringActive => _isCenteringActive;

    /// <summary>
    /// Pre-activates the centering state before the async centering task begins executing.
    /// Sets <c>_isCenteringActive</c> to <c>true</c> and immediately sends the configured centering speed
    /// (<see cref="ApplyCenteringSpeed"/>), so that a hydraulics-off event arriving in the small window between
    /// <see cref="CenterAllControls"/> setup and the task start cannot set the speed to 0.
    /// </summary>
    public void PrepareCentering()
    {
        StartMovingTorqueRamp(CenteringTorqueRampMs); // before the caller sets MotorIsMoving (Moving Torque)
        _isCenteringActive = true;
        RequestSpeedLoopUpdate(); // PI for positioning
        ApplyCenteringSpeed();
    }

    /// <summary>
    /// Center Controls for this axis: against the simulator's reading of the control
    /// (<see cref="CenterToSimPositionAsync"/>), or, for an axis that sends its own position to the simulator
    /// (<see cref="AxisSettings.SendPositionToSimulator"/>: the simulator only reads back what it is sent), from the
    /// left hard stop (<see cref="CenterOnHardStopsAsync"/>).
    /// </summary>
    public Task<bool> CenterAsync(Func<double> getSimValue, Action<string> log, CancellationToken cancellationToken = default)
        => _axis.Settings.SendPositionToSimulator
            ? CenterOnHardStopsAsync(log, cancellationToken)
            : CenterToSimPositionAsync(getSimValue, log, cancellationToken);

    /// <summary>
    /// Centers the axis so ProSim reads it at 512 (Center Controls), using <see cref="CenteringController"/>:
    /// smooth approach, a slow two-direction sweep through center with a line fit (cancels ProSim lag and
    /// backlash), then park at the computed center. The learned encoder-per-ProSim gain is saved so the next
    /// centering skips the direction probe.
    /// </summary>
    /// <param name="getSimValue">Function to get the current ProSim axis value (0-1024 range, 512 = center)</param>
    /// <param name="log">Action to log status messages</param>
    /// <param name="cancellationToken">Token to cancel centering early</param>
    /// <returns>True when a center was found and applied; false when centering failed or was cancelled.</returns>
    public Task<bool> CenterToSimPositionAsync(Func<double> getSimValue, Action<string> log, CancellationToken cancellationToken = default)
    {
        var settings = _axis.Settings;
        var magnitude = CenteringController.EstimateGainMagnitude(settings);
        var savedGain = CenteringController.UsableSavedGain(settings, magnitude, Simulator);
        var start = $"Centering started - EncoderCenterOffset = {_axis.EncoderCenterOffset:F2}" +
            (savedGain != 0 ? $", saved gain {savedGain:F3}" : settings.CenteringGain != 0 ? ", saved gain ignored (Motor Reversed or simulator changed, or out of range)" : "");

        return RunCenteringAsync(start, requireCalibration: true, log, cancellationToken, async stopwatch =>
        {
            var options = CenteringOptions.ForAxis(settings);
            log($"[{_name}] Approach cruise speed {options.ApproachMaxRpm} RPM (Motor Max Speed)");
            var controller = new CenteringController(_axisMovement, getSimValue, options, log: m => log($"[{_name}] {m}"));
            // Run entirely on the thread pool: every step does blocking Modbus I/O (and sleeps), which must not
            // run on the UI thread.
            var result = await Task.Run(() => controller.RunAsync(magnitude, savedGain, cancellationToken));

            log($"[{_name}] Centering {result.Outcome} in {stopwatch.ElapsedMilliseconds} ms: center={result.CenterEncoder:F1}, " +
                $"ProSim={result.FinalProSim:F1}, gain={result.Gain:F3}, moves={result.Moves} ({result.Detail})");
            if (!result.Succeeded) return false;

            ApplyCenter(result.CenterEncoder, log);
            SaveCenteringGain(result.Gain, log);
            return true;
        });
    }

    /// <summary>
    /// Center Controls for an axis that sends its own position (<see cref="AxisSettings.SendPositionToSimulator"/>):
    /// at Moving Torque, the motor finds the left hard stop (<see cref="HardStopFinder.CenterAsync"/>) as it did at
    /// calibration; the center is that stop less its distance from center as the motor found it then
    /// (<see cref="AxisSettings.MotorFullLeftPosition"/>: Full Left set by hand plus the slack the motor takes up), and
    /// the control is parked there.
    /// </summary>
    /// <returns>True when a center was found and applied.</returns>
    public Task<bool> CenterOnHardStopsAsync(Action<string> log, CancellationToken cancellationToken = default)
    {
        var settings = _axis.Settings;
        var motorLeft = settings.MotorFullLeftPosition;
        var motorRight = settings.MotorFullRightPosition;
        var start = $"Centering on the left hard stop ({motorLeft:F0} from center as the motor finds it: Full Left " +
                    $"{settings.FullLeftPosition:F0} {settings.MotorStopLeftOffset:+0;-0;0})";

        return RunCenteringAsync(start, requireCalibration: true, log, cancellationToken, async stopwatch =>
        {
            var finder = new HardStopFinder(_axisMovement, new HardStopOptions(), log: m => log($"[{_name}] {m}"));
            var result = await Task.Run(() => finder.CenterAsync(motorLeft, motorRight, cancellationToken));

            log($"[{_name}] Centering on the hard stop {(result.Succeeded ? "done" : "FAILED")} in {stopwatch.ElapsedMilliseconds} ms: " +
                $"center={result.Center:F1} ({result.Detail})");
            if (!result.Succeeded) return false;

            ApplyCenter(result.Center, log);
            return true;
        });
    }

    /// <summary>
    /// Calibration Done with Set Center on an axis that sends its own position: the center set by hand
    /// (<see cref="Axis.EncoderCenterOffset"/>) is the axis center. At Moving Torque, the motor finds both stops as Center
    /// Controls will (<see cref="HardStopFinder.MeasureAsync"/>), saves how far each lies from Full Left / Full Right set
    /// by hand (<see cref="AxisSettings.MotorStopLeftOffset"/> / <see cref="AxisSettings.MotorStopRightOffset"/>: the
    /// slack the motor takes up), and parks the control at center. If the stops are not found near the ends set by hand,
    /// nothing is saved and the control is moved to center directly (<see cref="HardStopFinder.ParkAtAsync"/>). The
    /// center is applied either way: it is known from Set Center.
    /// </summary>
    /// <returns>True when the stops were measured and the control moved to center.</returns>
    public Task<bool> MeasureMotorStopsAsync(Action<string> log, CancellationToken cancellationToken = default)
    {
        var settings = _axis.Settings;
        var center = _axis.EncoderCenterOffset;
        var start = $"Finding the stops with the motor around the center set at calibration ({center:F0})";

        // Not refused before the stops are measured: this is what measures them.
        return RunCenteringAsync(start, requireCalibration: false, log, cancellationToken, async stopwatch =>
        {
            var finder = new HardStopFinder(_axisMovement, new HardStopOptions(), log: m => log($"[{_name}] {m}"));
            var result = await Task.Run(() => finder.MeasureAsync(center, settings.FullLeftPosition, settings.FullRightPosition, cancellationToken));
            log($"[{_name}] Stops {(result.Succeeded ? "measured" : "NOT measured")} in {stopwatch.ElapsedMilliseconds} ms ({result.Detail})");
            if (result.Succeeded)
            {
                SaveMotorStops(result.LeftStop - center - settings.FullLeftPosition,
                    result.RightStop - center - settings.FullRightPosition, log);
                return true;
            }

            if (cancellationToken.IsCancellationRequested) return false;
            var parked = await Task.Run(() => finder.ParkAtAsync(center, cancellationToken));
            log($"[{_name}] Move to center {(parked.Succeeded ? "done" : "FAILED")} ({parked.Detail})");
            return false;
        }, always: () => ApplyCenter(center, log)); // known from Set Center, whatever the motor found
    }

    /// <summary>
    /// Calibration Done, before the motor moves the control on its own: finds the lowest torque that moves it smoothly
    /// out to 85 % of its longer side, at 8 RPM (<see cref="MovingTorqueFinder"/>), and makes that plus 15 % the Moving
    /// Torque, in memory and in the settings file. The torque rises gradually from where it is to the search's start,
    /// and each torque tried is ramped in, never stepped; if none is smooth, the Moving Torque set before is ramped back
    /// and kept.
    /// </summary>
    /// <returns>True when a Moving Torque was found and applied.</returns>
    public async Task<bool> FindMovingTorqueAsync(Action<string> log, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _centeringRunning) != 0) // before Moving Torque is changed under the run in progress
        {
            log($"[{_name}] Moving torque not searched: {AlreadyRunning}");
            return false;
        }

        var settings = _axis.Settings;
        var options = new MovingTorqueOptions();
        var before = settings.MovingTorquePercentage;
        var found = false;

        // Start low: the centering ramp (PrepareCentering's, already running; it reads the setting as it goes) heads
        // straight to the search's first torque. Before, it rose to the Moving Torque set before over 3 s and then fell
        // to 5 % in 0.5 s, and the axis bounced.
        settings.MovingTorquePercentage = options.StartPercent;
        try
        {
            // Not refused before the axis is calibrated: this is part of its calibration.
            return await RunCenteringAsync($"Finding the moving torque (now {before:F0} %)", requireCalibration: false, log,
                cancellationToken, async stopwatch =>
                {
                    var finder = new MovingTorqueFinder(_axisMovement,
                        (percent, ct) => RampMovingTorqueToAsync(percent, options.TorqueRampMs(AppliedTorqueDisplay, percent), ct), options,
                        log: m => log($"[{_name}] {m}"));
                    var result = await Task.Run(() => finder.FindAsync(
                        Math.Min(Math.Abs(settings.FullLeftPosition), Math.Abs(settings.FullRightPosition)) * options.MoveTravelFraction,
                        settings.FullLeftPosition * options.EndTravelFraction, settings.FullRightPosition * options.EndTravelFraction,
                        cancellationToken));
                    log($"[{_name}] Moving torque {(result.Succeeded ? "found" : "NOT found")} in {stopwatch.ElapsedMilliseconds} ms ({result.Detail})");
                    if (!result.Succeeded) return false;

                    await RampMovingTorqueToAsync(result.MovingTorque, options.TorqueRampMs(AppliedTorqueDisplay, result.MovingTorque), cancellationToken);
                    SaveToSettingsFile(onDisk => onDisk.MovingTorquePercentage = result.MovingTorque, "moving torque", log);
                    found = true;
                    return true;
                });
        }
        finally
        {
            // Not found (or refused): back to the Moving Torque set before, ramped from the torque the search left.
            if (!found) _ = RampMovingTorqueToAsync(before, options.TorqueRampMs(AppliedTorqueDisplay, before));
        }
    }

    /// <summary>
    /// Calibration ends, torque still 0: moves the drive command onto the control. Calibrating, the control is moved by
    /// hand at torque 0 while the drive command stays where it was (Set Center does not move it), so as the torque came
    /// back the drive pulled the control there, as fast as its speed limit allows: the axis jumped as calibration Done
    /// started the motor, however gradually the torque rose. Moving the command takes no torque and moves
    /// nothing (<see cref="ServoMotion.SyncCommandToControlAsync"/>).
    /// </summary>
    public Task SyncDriveCommandToControlAsync(Action<string>? log = null) => Task.Run(async () =>
    {
        if (!_axisMovement.IsAvailable) return;
        var motion = new ServoMotion(_axisMovement, (ms, ct) => Task.Delay(ms, ct), settlePollMs: 30, settleStableUnits: 3,
            settleStableSamples: 2, AxisMovement.CountsPerRev);
        try
        {
            var off = await motion.SyncCommandToControlAsync(CommandSyncRpm, CancellationToken.None);
            if (Math.Abs(off) >= 2)
                log?.Invoke($"[{_name}] Drive command moved onto the control ({off:+0;-0} units off) before the torque comes back");
        }
        catch (Exception ex)
        {
            log?.Invoke($"[{_name}] Could not move the drive command onto the control: {ex.Message}");
        }
    });

    /// <summary>Speed of <see cref="SyncDriveCommandToControlAsync"/>: only the command moves (torque 0), so it can be quick.</summary>
    private const int CommandSyncRpm = 60;

    private int _centeringRunning; // 1 while RunCenteringAsync runs (Interlocked)

    /// <summary>
    /// Every centering run, one at a time: a second one started meanwhile is refused and leaves the first alone (both
    /// would send moves to the same drive, and the first to end would end the centering state under the other).
    /// Refused too when disposed or, with <paramref name="requireCalibration"/>, when the axis may not
    /// be centered (<see cref="AxisSettings.CenteringBlockedReason"/>: its travel would be a guess); either way the
    /// centering state <see cref="PrepareCentering"/> may have started is ended. Otherwise: logs <paramref name="start"/>,
    /// starts the centering (<see cref="BeginCenteringAsync"/>), waits for Moving Torque (a step made the controls
    /// jump), runs <paramref name="run"/> (given the time since the start), then <paramref name="always"/> and the end
    /// of the centering whatever happened.
    /// </summary>
    /// <returns>What <paramref name="run"/> returned; false when refused or on an error (logged).</returns>
    private async Task<bool> RunCenteringAsync(string start, bool requireCalibration, Action<string> log,
        CancellationToken cancellationToken, Func<Stopwatch, Task<bool>> run, Action? always = null)
    {
        if (Interlocked.CompareExchange(ref _centeringRunning, 1, 0) != 0)
        {
            log($"[{_name}] Not centered: {AlreadyRunning}");
            return false;
        }
        try
        {
            return await RunOnlyCenteringAsync(start, requireCalibration, log, cancellationToken, run, always);
        }
        finally
        {
            Volatile.Write(ref _centeringRunning, 0);
        }
    }

    private const string AlreadyRunning = "the motor is already centering or calibrating this axis";

    /// <summary><see cref="RunCenteringAsync"/>, once it is known to be the only run.</summary>
    private async Task<bool> RunOnlyCenteringAsync(string start, bool requireCalibration, Action<string> log,
        CancellationToken cancellationToken, Func<Stopwatch, Task<bool>> run, Action? always)
    {
        if (_isDisposed)
        {
            log($"[{_name}] ERROR: AxisManager is disposed");
            EndCentering();
            return false;
        }
        if (requireCalibration && _axis.Settings.CenteringBlockedReason() is { } reason)
        {
            log($"[{_name}] Not centered: {reason}");
            NoteCenteringFailed(log);
            EndCentering();
            return false;
        }

        log($"[{_name}] {start}");
        var stopwatch = Stopwatch.StartNew();
        await BeginCenteringAsync();
        var succeeded = false;
        try
        {
            await RunMovingTorqueRampAsync(cancellationToken);
            log($"[{_name}] Torque raised to {AppliedTorqueDisplay:F0}% over {CenteringTorqueRampMs} ms (waited {stopwatch.ElapsedMilliseconds} ms)");
            succeeded = await run(stopwatch);
            return succeeded;
        }
        catch (Exception ex)
        {
            log($"[{_name}] Error: {ex.Message}");
            return false;
        }
        finally
        {
            always?.Invoke();
            if (!succeeded) NoteCenteringFailed(log);
            EndCentering();
        }
    }

    /// <summary>
    /// Stores how far the stops the motor found lie from Full Left / Full Right, in memory and in the axis settings file
    /// (only those fields, as the gain).
    /// </summary>
    private void SaveMotorStops(double leftOffset, double rightOffset, Action<string> log)
    {
        static void Set(AxisSettings s, double left, double right)
        {
            s.MotorStopLeftOffset = left;
            s.MotorStopRightOffset = right;
            s.MotorStopsMeasured = true;
        }

        Set(_axis.Settings, leftOffset, rightOffset);
        SaveToSettingsFile(onDisk => Set(onDisk, leftOffset, rightOffset), "stops measured by the motor", log);
    }

    /// <summary>
    /// Start of a centering run: Moving Torque ramp (kept if <see cref="PrepareCentering"/> started it; none when Moving
    /// Torque is already applied: after the moving torque search, the stop search waited 3 s for a ramp from 20 % to
    /// 20 %), the configured centering speed even without hydraulic power, and the speed loop PI (centering
    /// needs the integral to land exactly).
    /// </summary>
    private async Task BeginCenteringAsync()
    {
        var movingTorqueApplied = _axis.MotorIsMoving
            && Math.Abs(AppliedTorqueDisplay - _axis.Settings.MovingTorquePercentage) < 0.01;
        if (!movingTorqueApplied) StartMovingTorqueRamp(CenteringTorqueRampMs, unlessRunning: true);
        _isCenteringActive = true;
        ApplyCenteringSpeed();
        await Task.Run(UpdateSpeedLoopMode);
    }

    private void EndCentering()
    {
        _isCenteringActive = false;
        RequestSpeedLoopUpdate(); // P only again once centered
        ApplyCenteringSpeed();    // back to 0 if Pitch / Rudder have no hydraulic power
    }

    /// <summary>The center found: positions, torque, trim and the position sent to the simulator are relative to it from now on.</summary>
    private void ApplyCenter(double center, Action<string> log)
    {
        _trimBaseCenterOffset = center;
        _sentRange.Reset();
        _axis.ResetTrimAssist();
        var first = !_centeringPerformed;
        SetCentered(true);
        _axis.EncoderCenterOffsetAtHome = center;
        ApplyRuntimeCenterOffset(center);

        if (first && _axis.Settings.SendPositionToSimulator && _controlInput is { } input)
            log($"[{_name}] Centered: sending the control position to {_simulator?.SimulatorName ?? "the simulator"} from now on ({input})");

        if (_lastRawTrimValue != 0.0)
            ScheduleTrimMove(ScaleTrimToPercent(_lastRawTrimValue));
    }

    /// <summary>
    /// Stores the learned centering gain in memory and in the axis settings file. Only the gain fields are
    /// written to the file, so unsaved edits in an open Axis Setup window are not persisted by this.
    /// </summary>
    private void SaveCenteringGain(double gain, Action<string> log)
    {
        if (gain == 0 || double.IsNaN(gain) || double.IsInfinity(gain)) return;

        var settings = _axis.Settings;
        settings.CenteringGain = gain;
        settings.CenteringGainReversedMotor = settings.ReversedMotor;
        settings.CenteringGainSimulator = Simulator;

        SaveToSettingsFile(onDisk =>
        {
            onDisk.CenteringGain = gain;
            onDisk.CenteringGainReversedMotor = settings.ReversedMotor;
            onDisk.CenteringGainSimulator = Simulator;
        }, "centering gain", log);
    }

    private void SaveToSettingsFile(Action<AxisSettings> change, string what, Action<string> log)
    {
        if (_settingsService == null) return; // in memory only
        try
        {
            var onDisk = _settingsService.LoadAxisSettings(_name);
            if (onDisk == null) return;
            change(onDisk);
            _settingsService.SaveAxisSettings(_name, onDisk);
        }
        catch (Exception ex)
        {
            log($"[{_name}] Could not save the {what}: {ex.Message}");
        }
    }
}
