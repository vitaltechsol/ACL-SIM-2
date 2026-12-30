using System.Windows.Input;
using ACL_SIM_2.Models;

namespace ACL_SIM_2.ViewModels;

// Calibration: the steps (AxisCalibration), torque 0 while calibrating, and the centering after Done.
public partial class AxisSetupViewModel
{
    private readonly AxisCalibration _calibration;
    private bool _isCalibrationMode;

    public bool IsCalibrationMode
    {
        get => _isCalibrationMode;
        set
        {
            if (!SetProperty(ref _isCalibrationMode, value)) return;
            NotifyCalibrationSteps();

            // Torque 0 while calibrating; when it ends, the torque comes back gradually, never in one step (started
            // before calibration mode is off: the encoder thread would write the normal torque at once first).
            if (!value) CurrentManager?.RampTorqueFromApplied(Services.AxisControl.AxisManager.CalibrationExitTorqueRampMs);
            _axisVm.Underlying.CalibrationMode = value;

            // Hydraulic changes are ignored during calibration: catch up with ProSim when it ends.
            if (!value) CurrentManager?.RefreshHydraulics();

            _axisVm.Underlying.RecalculateTorqueTarget();

            // Make AxisManager send the new torque now: the motor may be holding the control still (torque != 0), so
            // no encoder change would trigger it.
            _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.EncoderPosition));
        }
    }

    public bool IsCenterSet => _calibration.IsCenterSet;
    public bool IsFullLeftSet => _calibration.IsFullLeftSet;

    public bool ShowSetCenterButton => IsCalibrationMode && !IsCenterSet;
    public bool ShowSetFullLeftButton => IsCalibrationMode && IsCenterSet && !IsFullLeftSet;
    public bool ShowSetFullRightButton => IsCalibrationMode && IsCenterSet && IsFullLeftSet && !_calibration.IsFullRightSet;
    public bool ShowDoneLabel => IsCalibrationMode && _calibration.IsFullRightSet;

    /// <summary>While calibrating: ProSim shows the control where the next step expects it.</summary>
    public bool ProSimPositionIsGood => !IsCalibrationMode || _calibration.ProSimMatchesNextStep(ProSimPosition);

    /// <summary>A calibration step changed: the buttons, the Done label and the ProSim check follow.</summary>
    private void NotifyCalibrationSteps()
    {
        OnPropertyChanged(nameof(IsCenterSet));
        OnPropertyChanged(nameof(IsFullLeftSet));
        OnPropertyChanged(nameof(ShowSetCenterButton));
        OnPropertyChanged(nameof(ShowSetFullLeftButton));
        OnPropertyChanged(nameof(ShowSetFullRightButton));
        OnPropertyChanged(nameof(ShowDoneLabel));
        OnPropertyChanged(nameof(ProSimPositionIsGood));
        UpdateCenterReached();
        NotifyGuide();
        CommandManager.InvalidateRequerySuggested();
    }

    // ---- Guidance: the step, its lamps (left / center / right, hands off) and text (CalibrationGuide) ----

    private bool _centerReached; // step 4: the control is back near the center set (Done is offered only then)

    public CalibrationStep CalibrationStep => CalibrationGuide.StepFor(IsCentering, IsCheckingRange, IsCalibrationMode,
        _calibration.IsCenterSet, _calibration.IsFullLeftSet, _calibration.IsFullRightSet);

    public CalibrationLamp LeftLamp => CalibrationGuide.Left(CalibrationStep, _rangeCheck.LeftCounts(Settings));
    public CalibrationLamp CenterLamp => CalibrationGuide.Center(CalibrationStep, _centerReached);
    public CalibrationLamp RightLamp => CalibrationGuide.Right(CalibrationStep, _rangeCheck.RightCounts(Settings));
    public CalibrationLamp HandsOffLamp => CalibrationGuide.HandsOff(CalibrationStep, _centerReached);

    public string LeftLampLabel => AxisName == "Pitch" ? "FWD" : "LEFT";
    public string RightLampLabel => AxisName == "Pitch" ? "AFT" : "RIGHT";

    public string CalibrationGuidanceText => CalibrationGuide.Text(CalibrationStep, AxisName == "Pitch",
        Settings.SendPositionToSimulator, _centerReached, _motorActivity);

    /// <summary>What the motor is doing after calibration Done (the banner and the step text): null = centering.</summary>
    private string? _motorActivity;

    /// <summary>The centering banner's title: what the motor is doing ("Finding center" unless a calibration step says).</summary>
    public string MotorActivity => _motorActivity ?? "Finding center";

    private void SetMotorActivity(string? activity)
    {
        _motorActivity = activity;
        OnPropertyChanged(nameof(MotorActivity));
        OnPropertyChanged(nameof(CalibrationGuidanceText));
    }

    /// <summary>
    /// Not calibrating, and Center Controls would skip this axis (<see cref="AxisSettings.CenteringBlockedReason"/>; the
    /// log says why): the window just asks for a calibration.
    /// </summary>
    public bool NeedsCalibration => CalibrationStep == CalibrationStep.Idle && Settings.CenteringBlockedReason() != null;

    /// <summary>"Full left" / "Full forward" (Pitch), for messages.</summary>
    private string FullLeftName => AxisName == "Pitch" ? "Full forward" : "Full left";
    private string FullRightName => AxisName == "Pitch" ? "Full back" : "Full right";

    /// <summary>The step, a lamp or the text may have changed.</summary>
    private void NotifyGuide()
    {
        OnPropertyChanged(nameof(CalibrationStep));
        OnPropertyChanged(nameof(LeftLamp));
        OnPropertyChanged(nameof(CenterLamp));
        OnPropertyChanged(nameof(RightLamp));
        OnPropertyChanged(nameof(HandsOffLamp));
        OnPropertyChanged(nameof(CalibrationGuidanceText));
        OnPropertyChanged(nameof(NeedsCalibration));
        _axisVm.NotifyCenteringStatus(); // the main window's NOT CENTERED / NOT CALIBRATED flag
    }

    /// <summary>
    /// Step 4 (both ends set): follows whether the control is back near the center set
    /// (<see cref="AxisCalibration.IsNearCenter"/>); the center lamp lights and Done is offered only then.
    /// </summary>
    private void UpdateCenterReached()
    {
        var reached = ShowDoneLabel && _calibration.IsNearCenter(_axisVm.EncoderPosition);
        if (reached == _centerReached) return;
        _centerReached = reached;
        NotifyGuide();
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Calibrate, or Done: offered only with the control back near center.</summary>
    private bool CanToggleCalibrate() => !_endingCalibration && !IsCentering && (!ShowDoneLabel || _centerReached);

    // ---- Last step (an axis that sends its own position): the range reached by hand at the normal torque ----

    private readonly RangeCheck _rangeCheck = new();
    private bool _isCheckingRange;
    private bool _closed; // the window closed (Cleanup): no range check starts after

    /// <summary>
    /// After the motor found the stops: the control is moved by hand to both ends at the normal (flight) torque, and
    /// an end not reached is moved in to where the hand got (<see cref="RangeCheck"/>, Accept Range). Calibrate is
    /// hidden meanwhile: one button at a time.
    /// </summary>
    public bool IsCheckingRange
    {
        get => _isCheckingRange;
        private set
        {
            if (!SetProperty(ref _isCheckingRange, value)) return;
            OnPropertyChanged(nameof(RangeCheckText));
            NotifyGuide();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>The range reached against Full Left / Right, and what the simulator gets there.</summary>
    public string RangeCheckText
    {
        get
        {
            if (!IsCheckingRange) return "";
            var s = Settings;
            string Side(double reached, double end, bool counts) => counts
                ? $"{reached:+0;-0;0} of {end:+0;-0;0} (sim {SimInputMath.ToSimAxis(reached, s):F1})"
                : $"{reached:+0;-0;0} of {end:+0;-0;0} (not there yet)";
            return $"Reached: left {Side(_rangeCheck.ReachedLeft, s.FullLeftPosition, _rangeCheck.LeftCounts(s))}, " +
                   $"right {Side(_rangeCheck.ReachedRight, s.FullRightPosition, _rangeCheck.RightCounts(s))}";
        }
    }

    private void BeginRangeCheck()
    {
        _rangeCheck.Begin();
        IsCheckingRange = true;
    }

    /// <summary>Encoder reading while checking the range: from the center the axis was just parked at.</summary>
    private void NoteRangeCheckPosition()
    {
        if (!IsCheckingRange) return;
        if (!_rangeCheck.Note(_axisVm.EncoderPosition - _axisVm.Underlying.EncoderCenterOffsetAtHome)) return;
        OnPropertyChanged(nameof(RangeCheckText));
        OnPropertyChanged(nameof(LeftLamp));
        OnPropertyChanged(nameof(RightLamp));
    }

    /// <summary>Accept Range: ends not reached are moved in to the range reached, saved at once.</summary>
    private void AcceptRange()
    {
        if (!IsCheckingRange) return;
        var bothChecked = _rangeCheck.LeftCounts(Settings) && _rangeCheck.RightCounts(Settings);
        var changed = _rangeCheck.Apply(Settings);
        IsCheckingRange = false;
        try
        {
            _settingsService.SaveAxisSettings(AxisName, Settings);
        }
        catch (Exception ex)
        {
            _logger?.Log($"[{AxisName}] Calibration could not be saved: {ex.Message}");
        }
        _savedSettingsSnapshot = Settings.Clone();
        _logger?.Log($"[{AxisName}] Range checked by hand: {changed}");
        OnPropertyChanged(nameof(Settings));
        NotifyAxisPositionChanged();
        ShowToastNotification(bothChecked ? "✓ Calibration complete" : "✓ Calibration complete (an end you did not reach was kept)");
    }

    /// <summary>A calibration step changed the axis center or travel.</summary>
    private void NotifyCalibrationChanged()
    {
        NotifyCalibrationSteps();
        OnPropertyChanged(nameof(EncoderPosition));
        OnPropertyChanged(nameof(Settings));
        NotifyAxisPositionChanged();
    }

    private void SetCenter()
    {
        _calibration.SetCenter(_axisVm.EncoderPosition);
        NotifyCalibrationChanged();
        ShowToastNotification("✓ Center set");
    }

    private void SetFullLeft()
    {
        _calibration.SetFullLeft(_axisVm.EncoderPosition);
        NotifyCalibrationChanged();
        ShowToastNotification($"✓ {FullLeftName} set");
    }

    private void SetFullRight()
    {
        _calibration.SetFullRight(_axisVm.EncoderPosition);
        NotifyCalibrationChanged();
        ShowToastNotification($"✓ {FullRightName} set");
    }

    /// <summary>Calibrate / Done (an async command handler: everything is caught and logged).</summary>
    private async void ToggleCalibrate()
    {
        try
        {
            await ToggleCalibrateAsync();
        }
        catch (Exception ex)
        {
            _logger?.Log($"[{AxisName}] Calibration failed: {ex.Message}");
            ShowToastNotification("⚠ Calibration failed (see the log)");
        }
    }

    private async Task ToggleCalibrateAsync()
    {
        if (!IsCalibrationMode)
        {
            IsCheckingRange = false; // a new calibration: the range not accepted is not applied
            _calibration.Begin();
            IsCalibrationMode = true;
            return;
        }

        // Done (the button is disabled until then; checked again here)
        if (ShowDoneLabel && !_centerReached)
        {
            ShowToastNotification("⚠ Bring the control back to center first");
            return;
        }
        if (_calibration.Finish())
        {
            OnPropertyChanged(nameof(Reversed));
            OnPropertyChanged(nameof(Settings));
        }

        // Save the calibration at once, before anything is waited for: closing the window meanwhile puts the snapshot back,
        // which was still the old calibration. Closing keeps the new one even if the save failed: it stays applied in
        // memory and Save can be retried.
        try
        {
            _settingsService.SaveAxisSettings(AxisName, Settings);
        }
        catch (Exception ex)
        {
            _logger?.Log($"[{AxisName}] Calibration could not be saved: {ex.Message}");
        }
        _savedSettingsSnapshot = Settings.Clone();

        await EndCalibrationModeAsync(); // torque back, without pulling the control anywhere

        if (CurrentManager is not { } manager)
        {
            ShowToastNotification("⚠ Axis not connected");
            return;
        }

        // No centering before the axis is calibrated (both ends set at one Done): its travel would be a guess.
        if (!Settings.HasCalibratedTravel)
        {
            ShowToastNotification("⚠ Calibration incomplete: set the center and both ends");
            return;
        }

        ShowToastNotification("↻ Hands off: finding the ideal moving torque…");

        // An axis that sends its own position: the simulator cannot show its center. The center set by hand (the steps
        // always set it) is the axis center; the motor finds both stops at Moving Torque (it takes up the slack the hand
        // did not), the differences from Full Left / Right are saved for Center Controls, and the control is parked at
        // center.
        if (Settings.SendPositionToSimulator)
        {
            _ = MeasureStopsThenCheckRangeAsync(manager);
            return;
        }

        // Center Controls for this axis, so the center matches ProSim's, at the Moving Torque found first
        _ = RunCalibrationCenteringAsync(manager,
            WithMovingTorque(manager, (log, ct) => manager.CenterToSimPositionAsync(_getSimValue, log, ct), "Finding center"),
            "✓ Calibration complete", "⚠ Centering failed (see the log)");
    }

    private bool _endingCalibration; // EndCalibrationModeAsync runs: no second Done meanwhile

    /// <summary>
    /// Calibration ends (Done, or the window closes): the drive command is first moved onto the control, while the
    /// torque is still 0 (<see cref="Services.AxisControl.AxisManager.SyncDriveCommandToControlAsync"/>: else the drive
    /// pulls the control to where it was when calibration began as the torque comes back), then calibration mode ends
    /// and the torque comes back gradually.
    /// </summary>
    private async Task EndCalibrationModeAsync()
    {
        if (!IsCalibrationMode || _endingCalibration) return;
        _endingCalibration = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            if (CurrentManager is { } manager) await manager.SyncDriveCommandToControlAsync(m => _logger?.Log(m));
        }
        finally
        {
            _endingCalibration = false;
            IsCalibrationMode = false;
        }
    }

    /// <summary>Set by a calibration step that failed with its own message; <see cref="RunCalibrationCenteringAsync"/> shows it.</summary>
    private string? _stepFailedToast;

    /// <summary>
    /// Calibration Done, every axis: first the Moving Torque is found (<see cref="Services.AxisControl.AxisManager.FindMovingTorqueAsync"/>),
    /// then <paramref name="next"/> (the motor moving the control) runs at it. Nothing more runs if no torque is found.
    /// </summary>
    /// <param name="nextActivity">What the motor does next, for the banner and the toast ("Finding center").</param>
    private Func<Action<string>, CancellationToken, Task<bool>> WithMovingTorque(Services.AxisControl.AxisManager manager,
        Func<Action<string>, CancellationToken, Task<bool>> next, string nextActivity) => async (log, ct) =>
    {
        SetMotorActivity("Finding ideal moving torque");
        if (!await manager.FindMovingTorqueAsync(log, ct))
        {
            _stepFailedToast = "⚠ Calibration failed: the motor could not move the control smoothly (see the log)";
            return false;
        }
        // Saved to disk by the axis: shown in the window, and kept when it closes.
        _savedSettingsSnapshot.MovingTorquePercentage = Settings.MovingTorquePercentage;
        OnPropertyChanged(nameof(MovingTorquePercentage));
        SetMotorActivity(nextActivity);
        ShowToastNotification($"↻ Moving torque set to {Settings.MovingTorquePercentage:F0}%. Hands off: {nextActivity.ToLowerInvariant()}…");
        return await next(log, ct);
    };

    /// <summary>
    /// Runs the motor steps after Done (<paramref name="center"/>, after the moving torque search: <see cref="Services.AxisControl.AxisManager.CenterToSimPositionAsync"/>,
    /// or <see cref="Services.AxisControl.AxisManager.MeasureMotorStopsAsync"/> for an axis that sends its own position)
    /// with the autopilot disengaged and the sim held (<see cref="Services.Simulator.IAircraftManager.HoldForCenteringAsync"/>;
    /// not centered if it refuses), showing the centering overlay. Keeps running when the window closes; the main window's
    /// Cancel stops it (<see cref="AxisViewModel.CenteringRun"/>). Not started while the axis is centering already.
    /// </summary>
    /// <returns>True when the centering succeeded.</returns>
    private async Task<bool> RunCalibrationCenteringAsync(Services.AxisControl.AxisManager manager,
        Func<Action<string>, CancellationToken, Task<bool>> center, string succeeded, string failed)
    {
        if (_axisVm.IsCentering)
        {
            ShowToastNotification("⚠ The axis is already centering");
            return false;
        }
        using var run = new CancellationTokenSource();
        _axisVm.CenteringRun = run;
        _axisVm.IsCentering = true; // from here on, before the simulator is held: Center All skips the axis

        var simHeld = false;
        var ok = false;
        _stepFailedToast = null;
        try
        {
            TryDisengageMcpAutopilot();

            if (_simulator != null)
            {
                try
                {
                    // An axis that sends its own position reads nothing from the simulator: it may stay paused.
                    simHeld = await _simulator.HoldForCenteringAsync(readsControls: !Settings.SendPositionToSimulator);
                    if (!simHeld)
                    {
                        // The simulator logged why (MSFS paused, a menu open).
                        ShowToastNotification("⚠ The simulator is paused: close its menu and try again");
                        return false;
                    }
                }
                catch (Exception ex) { _logger?.Log($"[{AxisName}] Failed to pause / freeze the sim: {ex.Message}"); }
            }

            // Centering overlay and Moving Torque (PrepareCentering first: it starts the torque ramp, so Moving Torque
            // is never applied in one step)
            manager.PrepareCentering();
            _axisVm.Underlying.MotorIsMoving = true;
            _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.MotorIsMoving));
            OnPropertyChanged(nameof(IsCentering));

            // AutopilotOn so AxisManager sends Moving Torque to the motor
            _axisVm.Underlying.AutopilotOn = true;
            _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.AutopilotOn));
            _axisVm.Underlying.RecalculateTorqueTarget();
            _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.EncoderPosition));

            ok = await center(message => _logger?.Log($"[{AxisName}] {message}"), run.Token);
            ShowToastNotification(ok ? succeeded : run.IsCancellationRequested ? "Cancelled: the motor steps were not finished"
                : _stepFailedToast ?? failed);
        }
        catch (Exception ex)
        {
            _logger?.Log($"[{AxisName}] Post-calibration centering failed: {ex.Message}");
            ShowToastNotification("⚠ Centering failed (see the log)");
        }
        finally
        {
            _axisVm.Underlying.AutopilotOn = false;
            _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.AutopilotOn));
            _axisVm.Underlying.RecalculateTorqueTarget();
            _axisVm.Underlying.MotorIsMoving = false;
            _axisVm.CenteringRun = null;
            _axisVm.IsCentering = false;
            SetMotorActivity(null);
            _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.MotorIsMoving));
            _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.EncoderPosition));
            OnPropertyChanged(nameof(IsCentering));

            if (simHeld)
            {
                try { _simulator?.ReleaseAfterCentering(); }
                catch (Exception ex) { _logger?.Log($"[{AxisName}] Failed to unpause / unfreeze the sim: {ex.Message}"); }
            }
        }
        return ok;
    }

    /// <summary>
    /// Calibration Done, an axis that sends its own position: the motor finds the moving torque, then the stops at it
    /// (second step), then the range reached by hand at the normal torque is checked (last step, <see cref="IsCheckingRange"/>).
    /// </summary>
    private async Task MeasureStopsThenCheckRangeAsync(Services.AxisControl.AxisManager axisManager)
    {
        var ok = await RunCalibrationCenteringAsync(axisManager,
            WithMovingTorque(axisManager, (log, ct) => axisManager.MeasureMotorStopsAsync(log, ct), "Finding the end stops"),
            "✓ Now move the control to both ends", "⚠ Calibration failed: the end stops were not found (see the log)");
        if (!ok) return;

        // Saved to disk by the axis: closing the window keeps them (RestoreSavedSettingsSnapshot).
        _savedSettingsSnapshot.MotorStopLeftOffset = Settings.MotorStopLeftOffset;
        _savedSettingsSnapshot.MotorStopRightOffset = Settings.MotorStopRightOffset;
        _savedSettingsSnapshot.MotorStopsMeasured = Settings.MotorStopsMeasured;
        OnPropertyChanged(nameof(NeedsCalibration));
        _axisVm.NotifyCenteringStatus();
        if (!_closed) BeginRangeCheck();
    }

    private void TryDisengageMcpAutopilot()
    {
        try
        {
            _simulator?.DisengageAP();
        }
        catch (Exception ex)
        {
            _logger?.Log($"[{AxisName}] Failed to disengage MCP AP before centering: {ex.Message}");
        }
    }
}
