using ACL_SIM_2.Models;

namespace ACL_SIM_2.ViewModels;

// The setting sliders and fields: bindable proxies to AxisSettings (sliders use 0..100 ranges), applied as previews.
public partial class AxisSetupViewModel
{
    public double MinTorquePercent
    {
        get => Settings.MinTorquePercent;
        set
        {
            if (!SetProperty(Settings.MinTorquePercent, value, v => Settings.MinTorquePercent = v)) return;
            OnPropertyChanged(nameof(TrimTorquePercent)); // the default follows Min Torque
            PreviewTorque();
        }
    }

    public double MaxTorquePercent
    {
        get => Settings.MaxTorquePercent;
        set
        {
            if (!SetProperty(Settings.MaxTorquePercent, value, v => Settings.MaxTorquePercent = v)) return;
            OnPropertyChanged(nameof(TrimTorquePercent)); // the default is capped at Max Torque
            PreviewTorque();
        }
    }

    /// <summary>
    /// Trim Torque (Roll, Rudder). Until it is set, shows (and follows) the default: 4x Min Torque, capped at Max Torque.
    /// </summary>
    public double TrimTorquePercent
    {
        get => Settings.EffectiveTrimTorquePercent;
        set
        {
            if (Math.Abs(Settings.EffectiveTrimTorquePercent - value) < 1e-9) return; // also keeps "not set" when the slider echoes the default
            Settings.TrimTorquePercent = value;
            OnPropertyChanged();
            PreviewTorque();
        }
    }

    public double MovingTorquePercentage
    {
        get => Settings.MovingTorquePercentage;
        set
        {
            if (SetProperty(Settings.MovingTorquePercentage, value, v => Settings.MovingTorquePercentage = v))
                ApplyMotionTuningPreview();
        }
    }

    public int MotorSpeedRpm
    {
        get => Settings.MotorSpeedRpm;
        set
        {
            if (SetProperty(Settings.MotorSpeedRpm, Math.Clamp(value, 1, 50), v => Settings.MotorSpeedRpm = v))
                ApplyMotionTuningPreview();
        }
    }

    public double MotionSmoothingPercent
    {
        get => (1.0 - Settings.TargetFilterAlpha) * 100.0;
        set
        {
            var alpha = 1.0 - Math.Clamp(value, 0.0, 100.0) / 100.0;
            if (Math.Abs(Settings.TargetFilterAlpha - alpha) < 0.0001) return;

            Settings.TargetFilterAlpha = alpha;
            OnPropertyChanged();
            ApplyMotionTuningPreview();
        }
    }

    public int MinMotorCommandIntervalMs
    {
        get => Settings.MinMotorCommandIntervalMs;
        set
        {
            if (SetProperty(Settings.MinMotorCommandIntervalMs, Math.Clamp(value, 0, 1000), v => Settings.MinMotorCommandIntervalMs = v))
                ApplyMotionTuningPreview();
        }
    }

    public int MotorAccelParam1Ms
    {
        get => Settings.MotorAccelParam1Ms;
        set
        {
            if (SetProperty(Settings.MotorAccelParam1Ms, Math.Clamp(value, 50, 3000), v => Settings.MotorAccelParam1Ms = v))
                ApplyMotionTuningPreview();
        }
    }

    public int MotorAccelParam2Ms
    {
        get => Settings.MotorAccelParam2Ms;
        set
        {
            if (SetProperty(Settings.MotorAccelParam2Ms, Math.Clamp(value, 0, 1500), v => Settings.MotorAccelParam2Ms = v))
                ApplyMotionTuningPreview();
        }
    }

    public double SelfCenteringSpeed
    {
        get => Settings.SelfCenteringSpeed;
        set
        {
            if (SetProperty(Settings.SelfCenteringSpeed, value, v => Settings.SelfCenteringSpeed = v))
                _axisManager?.ApplyCenteringSpeed(); // stays 0 while Pitch / Rudder have no hydraulic power
        }
    }

    public double MotorResponse
    {
        get => Settings.MotorResponse;
        set
        {
            if (SetProperty(Settings.MotorResponse, value, v => Settings.MotorResponse = v))
                _axisManager?.SendMotorResponse(AxisSettings.ConvertMotorResponseToActual(value));
        }
    }

    public double HydraulicOffTorquePercent
    {
        get => Settings.HydraulicOffTorquePercent;
        set => SetProperty(Settings.HydraulicOffTorquePercent, value, v => Settings.HydraulicOffTorquePercent = v);
    }

    /// <summary>Turn Damping (Tiller): applied on the next encoder reading, like the torque settings.</summary>
    public double TurnDampingPercent
    {
        get => Settings.TurnDampingPercent;
        set
        {
            if (SetProperty(Settings.TurnDampingPercent, Math.Clamp(value, 0.0, 100.0), v => Settings.TurnDampingPercent = v))
                OnPropertyChanged(nameof(TurnDampingNowPercent));
        }
    }

    /// <summary>Turn damping torque (display %) being added right now (before the hydraulic level), refreshed with the encoder.</summary>
    public double TurnDampingNowPercent => _axisVm.Underlying.TurnDampingDisplayPercent;

    public double AutopilotOverridePercent
    {
        get => Settings.AutopilotOverridePercent;
        set => SetProperty(Settings.AutopilotOverridePercent, value, v => Settings.AutopilotOverridePercent = v);
    }

    public double AirspeedAdditionalTorquePercent
    {
        get => Settings.AirspeedAdditionalTorquePercent;
        set
        {
            var clamped = Math.Clamp(value, 1.0, AxisSettings.AirspeedAdditionalTorqueMax);
            if (Math.Abs(Settings.AirspeedAdditionalTorquePercent - clamped) < 0.0001) return;

            Settings.AirspeedAdditionalTorquePercent = clamped;
            OnPropertyChanged();
        }
    }

    // Communication / driver settings: saved at once (a new connection is made by the main window)
    public string RS485Ip
    {
        get => Settings.RS485Ip;
        set
        {
            if (SetProperty(Settings.RS485Ip, value, v => Settings.RS485Ip = v))
                Save();
        }
    }

    public int DriverId
    {
        get => Settings.DriverId;
        set
        {
            if (SetProperty(Settings.DriverId, value, v => Settings.DriverId = v))
                Save();
        }
    }

    public bool Reversed
    {
        get => Settings.ReversedMotor;
        set => SetProperty(Settings.ReversedMotor, value, v => Settings.ReversedMotor = v);
    }

    /// <summary>
    /// Send position to simulator: the encoder's reading of the control goes to the simulator, which no longer reads
    /// the control's own hardware; Center Controls then finds the center on the left hard stop (Full Left).
    /// </summary>
    public bool SendPositionToSimulator
    {
        get => Settings.SendPositionToSimulator;
        set
        {
            if (!SetProperty(Settings.SendPositionToSimulator, value, v => Settings.SendPositionToSimulator = v)) return;
            NotifyCalibrationSteps(); // the Sim tile is not checked against the steps then; the step count changes
            _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.SendsPositionToSimulator)); // the main window's marker
        }
    }

    /// <summary>Recalculates the torque for the current position and the changed settings, so it is felt at once.</summary>
    private void PreviewTorque()
    {
        _axisVm.Underlying.RecalculateTorqueTarget();
        OnPropertyChanged(nameof(EncoderPosition));
    }

    private void ApplyMotionTuningPreview()
    {
        _axisManager?.ApplyMotionTuningPreview();
    }
}
