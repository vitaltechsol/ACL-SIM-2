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
            _calibration.Begin();
            IsCalibrationMode = true;
            return;
        }

        // Done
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

        // Center Controls for this axis, so the center matches ProSim's
        if (_axisManager != null)
        {
            ShowToastNotification("↻ Centering axis…");
            _ = CenterAxisAfterCalibrationAsync();
        }
        else
        {
            ShowToastNotification("⚠ Cannot center – axis not connected");
        }
    }

    /// <summary>
    /// Centers the axis (<see cref="Services.AxisControl.AxisManager.CenterToSimPositionAsync"/>) with the autopilot
    /// disengaged and the sim held (<see cref="Services.Simulator.IAircraftManager.HoldForCenteringAsync"/>; not
    /// centered if it refuses), showing the centering overlay. Keeps running when the window closes.
    /// </summary>
    private async Task CenterAxisAfterCalibrationAsync()
    {
        var simHeld = false;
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
                        return;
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

            await _axisManager.CenterToSimPositionAsync(
                getSimValue: _getSimValue,
                log: message => _logger?.Log($"[{AxisName}] {message}")
            );

            ShowToastNotification("✓ Calibration complete – axis centered");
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
