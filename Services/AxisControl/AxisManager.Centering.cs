using System.Diagnostics;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Infrastructure;

namespace ACL_SIM_2.Services.AxisControl;

// Center Controls: PrepareCentering, CenterAsync (CenteringController against the simulator, or HardStopFinder for an
// axis that sends its own position, or its center set at calibration), and the saved gain.
public partial class AxisManager
{
    /// <summary>The simulator the saved centering gain belongs to (ProSim when there is no simulator, as in tests).</summary>
    private SimulatorKind Simulator => _simulator?.Kind ?? SimulatorKind.ProSim;

    /// <summary>True once a centering (or, for an axis that sends its own position, calibration) has found this axis's center.</summary>
    public bool IsCentered => _centeringPerformed;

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
    public async Task<bool> CenterToSimPositionAsync(Func<double> getSimValue, Action<string> log, CancellationToken cancellationToken = default)
    {
        if (_isDisposed)
        {
            log($"[{_name}] ERROR: AxisManager is disposed");
            return false;
        }
        if (RefuseUncalibrated(log)) return false;

        var settings = _axis.Settings;
        var magnitude = CenteringController.EstimateGainMagnitude(settings);
        var savedGain = CenteringController.UsableSavedGain(settings, magnitude, Simulator);
        log($"[{_name}] Centering started - EncoderCenterOffset = {_axis.EncoderCenterOffset:F2}" +
            (savedGain != 0 ? $", saved gain {savedGain:F3}" : settings.CenteringGain != 0 ? ", saved gain ignored (Motor Reversed or simulator changed, or out of range)" : ""));

        var stopwatch = Stopwatch.StartNew();
        await BeginCenteringAsync();
        try
        {
            await RaiseCenteringTorqueAsync(stopwatch, log, cancellationToken);

            var options = CenteringOptions.ForAxis(settings);
            log($"[{_name}] Approach cruise speed {options.ApproachMaxRpm} RPM (Motor Max Speed)");
            var controller = new CenteringController(_axisMovement, getSimValue, options, log: m => log($"[{_name}] {m}"));
            // Run entirely on the thread pool: every step does blocking Modbus I/O (and sleeps), which must not
            // run on the UI thread.
            var result = await Task.Run(() => controller.RunAsync(magnitude, savedGain, cancellationToken));

            log($"[{_name}] Centering {result.Outcome} in {stopwatch.ElapsedMilliseconds} ms: center={result.CenterEncoder:F1}, " +
                $"ProSim={result.FinalProSim:F1}, gain={result.Gain:F3}, moves={result.Moves} ({result.Detail})");

            if (!result.Succeeded)
                return false;

            ApplyCenter(result.CenterEncoder, log);
            SaveCenteringGain(result.Gain, log);
            return true;
        }
        catch (Exception ex)
        {
            log($"[{_name}] Error: {ex.Message}");
            return false;
        }
        finally
        {
            EndCentering();
        }
    }

    /// <summary>
    /// Center Controls for an axis that sends its own position (<see cref="AxisSettings.SendPositionToSimulator"/>):
    /// at Moving Torque, the motor finds the left hard stop (<see cref="HardStopFinder.CenterAsync"/>) as it did at
    /// calibration; the center is that stop less its distance from center as the motor found it then
    /// (<see cref="AxisSettings.MotorFullLeftPosition"/>: Full Left set by hand plus the slack the motor takes up), and
    /// the control is parked there.
    /// </summary>
    /// <returns>True when a center was found and applied.</returns>
    public async Task<bool> CenterOnHardStopsAsync(Action<string> log, CancellationToken cancellationToken = default)
    {
        if (_isDisposed)
        {
            log($"[{_name}] ERROR: AxisManager is disposed");
            return false;
        }

        if (RefuseUncalibrated(log)) return false;
        var settings = _axis.Settings;
        var motorLeft = settings.MotorFullLeftPosition;
        var motorRight = settings.MotorFullRightPosition;

        log($"[{_name}] Centering on the left hard stop ({motorLeft:F0} from center as the motor finds it: Full Left " +
            $"{settings.FullLeftPosition:F0} {settings.MotorStopLeftOffset:+0;-0;0})");
        var stopwatch = Stopwatch.StartNew();
        await BeginCenteringAsync();
        try
        {
            await RaiseCenteringTorqueAsync(stopwatch, log, cancellationToken);

            var finder = new HardStopFinder(_axisMovement, new HardStopOptions(), log: m => log($"[{_name}] {m}"));
            var result = await Task.Run(() => finder.CenterAsync(motorLeft, motorRight, cancellationToken));

            log($"[{_name}] Centering on the hard stop {(result.Succeeded ? "done" : "FAILED")} in {stopwatch.ElapsedMilliseconds} ms: " +
                $"center={result.Center:F1} ({result.Detail})");
            if (!result.Succeeded) return false;

            ApplyCenter(result.Center, log);
            return true;
        }
        catch (Exception ex)
        {
            log($"[{_name}] Error: {ex.Message}");
            return false;
        }
        finally
        {
            EndCentering();
        }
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
    public async Task<bool> MeasureMotorStopsAsync(Action<string> log, CancellationToken cancellationToken = default)
    {
        if (_isDisposed)
        {
            log($"[{_name}] ERROR: AxisManager is disposed");
            EndCentering();
            return false;
        }

        var settings = _axis.Settings;
        var center = _axis.EncoderCenterOffset;
        log($"[{_name}] Finding the stops with the motor around the center set at calibration ({center:F0})");
        var stopwatch = Stopwatch.StartNew();
        await BeginCenteringAsync();
        try
        {
            await RaiseCenteringTorqueAsync(stopwatch, log, cancellationToken);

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
        }
        catch (Exception ex)
        {
            log($"[{_name}] Error: {ex.Message}");
            return false;
        }
        finally
        {
            ApplyCenter(center, log);
            EndCentering();
        }
    }

    /// <summary>
    /// No centering on an axis that is not calibrated (<see cref="AxisSettings.Calibrated"/>, and Full Left / Right on
    /// their sides of center; an axis that sends its own position also needs its stops measured by the motor,
    /// <see cref="AxisSettings.MotorStopsMeasured"/>): its travel would be a guess. Ends the centering state
    /// <see cref="PrepareCentering"/> may have started.
    /// </summary>
    /// <returns>True when refused (logged).</returns>
    private bool RefuseUncalibrated(Action<string> log)
    {
        var s = _axis.Settings;
        var calibrated = s.Calibrated && s.FullLeftPosition < 0 && s.FullRightPosition > 0;
        if (calibrated && (!s.SendPositionToSimulator || s.MotorStopsMeasured)) return false;
        log(calibrated
            ? $"[{_name}] Not centered: the stops have not been measured by the motor since the last calibration. " +
              "Calibrate it again (Axis Setup, Calibrate: Set Center, Full Left, Full Right, Done: the motor then finds the stops)."
            : $"[{_name}] Not centered: the axis is not calibrated. Calibrate it first (Axis Setup, Calibrate: Set Center, " +
              "Full Left, Full Right, Done).");
        EndCentering();
        return true;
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
    /// Start of a centering run: Moving Torque ramp (kept if <see cref="PrepareCentering"/> started it), the configured
    /// centering speed even without hydraulic power, and the speed loop PI (centering needs the integral to land exactly).
    /// </summary>
    private async Task BeginCenteringAsync()
    {
        StartMovingTorqueRamp(CenteringTorqueRampMs, unlessRunning: true);
        _isCenteringActive = true;
        ApplyCenteringSpeed();
        await Task.Run(UpdateSpeedLoopMode);
    }

    /// <summary>Waits for the torque to reach Moving Torque before the first move: a step made the controls jump.</summary>
    private async Task RaiseCenteringTorqueAsync(Stopwatch stopwatch, Action<string> log, CancellationToken cancellationToken)
    {
        await RunMovingTorqueRampAsync(cancellationToken);
        log($"[{_name}] Torque raised to {AppliedTorqueDisplay:F0}% over {CenteringTorqueRampMs} ms (waited {stopwatch.ElapsedMilliseconds} ms)");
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
        _centeringPerformed = true;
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
