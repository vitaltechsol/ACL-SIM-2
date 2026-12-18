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

            // Torque 0 while calibrating
            _axisVm.Underlying.CalibrationMode = value;

            // Hydraulic changes are ignored during calibration: catch up with ProSim when it ends.
            if (!value) _axisManager?.RefreshHydraulics();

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
        CommandManager.InvalidateRequerySuggested();
    }

    // ---- Last step (an axis that sends its own position): the range reached by hand at the normal torque ----

    private readonly RangeCheck _rangeCheck = new();
    private bool _isCheckingRange;
    private bool _closed; // the window closed (Cleanup): no range check starts after

    /// <summary>
    /// After the motor found the stops: the control is moved by hand to both ends at the normal (flight) torque, and
    /// an end not reached is moved in to where the hand got (<see cref="RangeCheck"/>, Accept Range).
    /// </summary>
    public bool IsCheckingRange
    {
        get => _isCheckingRange;
        private set
        {
            if (!SetProperty(ref _isCheckingRange, value)) return;
            OnPropertyChanged(nameof(RangeCheckText));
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
        if (_rangeCheck.Note(_axisVm.EncoderPosition - _axisVm.Underlying.EncoderCenterOffsetAtHome))
            OnPropertyChanged(nameof(RangeCheckText));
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
        ShowToastNotification(bothChecked ? $"✓ Calibration complete – {changed}" : $"⚠ Range accepted – {changed}");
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
        var relative = _calibration.SetFullLeft(_axisVm.EncoderPosition);
        NotifyCalibrationChanged();
        ShowToastNotification($"✓ Full left position saved: {relative:F2}");
    }

    private void SetFullRight()
    {
        var relative = _calibration.SetFullRight(_axisVm.EncoderPosition);
        NotifyCalibrationChanged();
        ShowToastNotification($"✓ Full right position saved: {relative:F2}");
    }

    private void ToggleCalibrate()
    {
        if (!IsCalibrationMode)
        {
            IsCheckingRange = false; // a new calibration: the range not accepted is not applied
            _calibration.Begin();
            IsCalibrationMode = true;
            return;
        }

        // Done
        var centerSetNow = _calibration.IsCenterSet;
        if (_calibration.Finish())
        {
            OnPropertyChanged(nameof(Reversed));
            OnPropertyChanged(nameof(Settings));
        }
        IsCalibrationMode = false; // torque back

        // Save the calibration at once; closing the window keeps it (not put back to the old values) even if the save
        // failed: it stays applied in memory and Save can be retried.
        try
        {
            _settingsService.SaveAxisSettings(AxisName, Settings);
        }
        catch (Exception ex)
        {
            _logger?.Log($"[{AxisName}] Calibration could not be saved: {ex.Message}");
        }
        _savedSettingsSnapshot = Settings.Clone();

        if (_axisManager == null)
        {
            ShowToastNotification("⚠ Cannot center – axis not connected");
            return;
        }

        // No centering before the axis is calibrated (both ends set at one Done): its travel would be a guess.
        if (!Settings.HasCalibratedTravel)
        {
            ShowToastNotification("⚠ Not centered: calibrate first (Set Center, Full Left, Full Right, Done)");
            return;
        }

        // An axis that sends its own position: the simulator cannot show its center. The center set by hand is the
        // axis center; the motor finds both stops at Moving Torque (it takes up the slack the hand did not), the
        // differences from Full Left / Right are saved for Center Controls, and the control is parked at center.
        // Without Set Center the motor finds the center on the left stop, as Center Controls.
        if (Settings.SendPositionToSimulator)
        {
            if (centerSetNow)
            {
                ShowToastNotification("↻ Finding the stops with the motor…");
                _ = MeasureStopsThenCheckRangeAsync(_axisManager);
                return;
            }
            if (!Settings.MotorStopsMeasured)
            {
                ShowToastNotification("⚠ Not centered: the stops are measured at Done after Set Center");
                return;
            }
            ShowToastNotification("↻ Centering on the left hard stop…");
            _ = RunCalibrationCenteringAsync(log => _axisManager.CenterOnHardStopsAsync(log),
                "✓ Calibration complete – axis centered", "⚠ Not centered (see the log)");
            return;
        }

        // Center Controls for this axis, so the center matches ProSim's
        ShowToastNotification("↻ Centering axis…");
        _ = RunCalibrationCenteringAsync(log => _axisManager.CenterToSimPositionAsync(_getSimValue, log),
            "✓ Calibration complete – axis centered", "⚠ Not centered (see the log)");
    }

    /// <summary>
    /// Runs the centering after Done (<paramref name="center"/>: <see cref="Services.AxisControl.AxisManager.CenterToSimPositionAsync"/>,
    /// or <see cref="Services.AxisControl.AxisManager.MeasureMotorStopsAsync"/> or <see cref="Services.AxisControl.AxisManager.CenterOnHardStopsAsync"/> for an axis that sends its own
    /// position) with the autopilot disengaged and the sim held (<see cref="Services.Simulator.IAircraftManager.HoldForCenteringAsync"/>;
    /// not centered if it refuses), showing the centering overlay. Keeps running when the window closes.
    /// </summary>
    /// <returns>True when the centering succeeded.</returns>
    private async Task<bool> RunCalibrationCenteringAsync(Func<Action<string>, Task<bool>> center, string succeeded, string failed)
    {
        var simHeld = false;
        var ok = false;
        try
        {
            TryDisengageMcpAutopilot();

            if (_simulator != null)
            {
                try
                {
                    simHeld = await _simulator.HoldForCenteringAsync();
                    if (!simHeld)
                    {
                        // The simulator logged why (MSFS paused, a menu open).
                        ShowToastNotification("⚠ Not centered: the simulator is paused (close its menu)");
                        return false;
                    }
                }
                catch (Exception ex) { _logger?.Log($"[{AxisName}] Failed to pause / freeze the sim: {ex.Message}"); }
            }

            // Centering overlay and Moving Torque (PrepareCentering first: it starts the torque ramp, so Moving Torque
            // is never applied in one step)
            _axisManager!.PrepareCentering();
            _axisVm.Underlying.MotorIsMoving = true;
            _axisVm.IsCentering = true;
            _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.MotorIsMoving));
            OnPropertyChanged(nameof(IsCentering));

            // AutopilotOn so AxisManager sends Moving Torque to the motor
            _axisVm.Underlying.AutopilotOn = true;
            _axisVm.Underlying.RecalculateTorqueTarget();
            _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.EncoderPosition));

            ok = await center(message => _logger?.Log($"[{AxisName}] {message}"));
            ShowToastNotification(ok ? succeeded : failed);
        }
        catch (Exception ex)
        {
            _logger?.Log($"[{AxisName}] Post-calibration centering failed: {ex.Message}");
            ShowToastNotification($"⚠ Centering failed: {ex.Message}");
        }
        finally
        {
            _axisVm.Underlying.AutopilotOn = false;
            _axisVm.Underlying.RecalculateTorqueTarget();
            _axisVm.Underlying.MotorIsMoving = false;
            _axisVm.IsCentering = false;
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
    /// Calibration Done, an axis that sends its own position: the motor finds the stops (second step), then the range
    /// reached by hand at the normal torque is checked (last step, <see cref="IsCheckingRange"/>).
    /// </summary>
    private async Task MeasureStopsThenCheckRangeAsync(Services.AxisControl.AxisManager axisManager)
    {
        var ok = await RunCalibrationCenteringAsync(log => axisManager.MeasureMotorStopsAsync(log),
            "✓ Stops measured – now move the control by hand to both ends", "⚠ Center set, but the stops were not measured (see the log)");
        if (!ok) return;

        // Saved to disk by the axis: closing the window keeps them (RestoreSavedSettingsSnapshot).
        _savedSettingsSnapshot.MotorStopLeftOffset = Settings.MotorStopLeftOffset;
        _savedSettingsSnapshot.MotorStopRightOffset = Settings.MotorStopRightOffset;
        _savedSettingsSnapshot.MotorStopsMeasured = Settings.MotorStopsMeasured;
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
