using System.ComponentModel;
using System.Windows.Input;
using System.Windows.Threading;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Infrastructure;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.ViewModels;

/// <summary>
/// The axis setup window. Partial class: this file (shared state, constructor, positions shown, load / save, toast,
/// cleanup when the window closes), <c>.Settings</c> (the setting sliders), <c>.Calibration</c> (calibration steps,
/// <see cref="AxisCalibration"/>, and the centering after Done), <c>.TestModes</c> (position and hydraulics tests).
/// </summary>
public partial class AxisSetupViewModel : ViewModelBase
{
    private readonly AxisViewModel _axisVm;
    private readonly AxisManager? _axisManager;
    private readonly ISettingsService _settingsService;
    private readonly IAppLogger? _logger;
    private readonly IAircraftManager? _simulator;
    private readonly Func<double> _getSimValue;
    private string _originalRS485Ip;
    private int _originalDriverId;
    private string _toastMessage = string.Empty;
    private bool _showToast;
    private CancellationTokenSource? _toastCts;
    private AxisSettings _savedSettingsSnapshot = new AxisSettings();
    private DispatcherTimer? _simTimer;
    private EventHandler? _simTimerTickHandler;
    private PropertyChangedEventHandler? _axisVmPropertyChangedHandler;

    public AxisSetupViewModel(AxisViewModel axisVm, ISettingsService settingsService, IAppLogger? logger = null, AxisManager? axisManager = null,
        Func<double>? getSimValue = null, IAircraftManager? simulator = null)
    {
        _axisVm = axisVm ?? throw new ArgumentNullException(nameof(axisVm));
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _logger = logger;
        _axisManager = axisManager;
        _simulator = simulator;
        _getSimValue = getSimValue ?? (() => 512.0);
        _calibration = new AxisCalibration(_axisVm.Underlying);
        AxisName = _axisVm.Name;

        // Refresh the ProSim position display periodically
        try
        {
            _simTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _simTimerTickHandler = (s, e) =>
            {
                OnPropertyChanged(nameof(ProSimPosition));
                OnPropertyChanged(nameof(ProSimPositionIsGood));
            };
            _simTimer.Tick += _simTimerTickHandler;
            _simTimer.Start();
        }
        catch
        {
            // Ignore if dispatcher not available in some test contexts
        }

        // Store original connection settings to detect changes
        _originalRS485Ip = Settings.RS485Ip;
        _originalDriverId = Settings.DriverId;

        // Follow the axis: encoder position, turn damping, centering overlay
        _axisVmPropertyChangedHandler = (s, e) =>
        {
            if (e.PropertyName == nameof(AxisViewModel.EncoderPosition))
            {
                OnPropertyChanged(nameof(EncoderPosition));
                OnPropertyChanged(nameof(TurnDampingNowPercent));
                NoteRangeCheckPosition();
            }
            else if (e.PropertyName == nameof(AxisViewModel.CurrentTorque))
            {
                OnPropertyChanged(nameof(TurnDampingNowPercent)); // a fading turn damping changes the torque, not the position
            }
            else if (e.PropertyName == nameof(AxisViewModel.IsCentering))
            {
                OnPropertyChanged(nameof(IsCentering));
            }
        };
        _axisVm.PropertyChanged += _axisVmPropertyChangedHandler;

        LoadSettings();

        SetCenterCommand = new RelayCommand(_ => SetCenter());
        SetFullRightCommand = new RelayCommand(_ => SetFullRight(), _ => IsFullLeftSet);
        SetFullLeftCommand = new RelayCommand(_ => SetFullLeft(), _ => IsCenterSet);
        ToggleReversedCommand = new RelayCommand(_ => Reversed = !Reversed);
        SaveCommand = new RelayCommand(_ => Save());
        TogglePositionTestCommand = new RelayCommand(_ => IsPositionTestEnabled = !IsPositionTestEnabled);
        ToggleHydraulicTestCommand = new RelayCommand(_ => IsHydraulicTestEnabled = !IsHydraulicTestEnabled);
        ToggleCalibrateCommand = new RelayCommand(_ => ToggleCalibrate());
        AcceptRangeCommand = new RelayCommand(_ => AcceptRange(), _ => IsCheckingRange);
        CloseCommand = new RelayCommand(_ => CloseAction?.Invoke());
    }

    public string AxisName { get; }

    /// <summary>ProSim's value for this axis as -100..+100 % (0..1024, 512 = center).</summary>
    public double ProSimPosition
    {
        get
        {
            try
            {
                return (_getSimValue() - 512.0) / 512.0 * 100.0;
            }
            catch
            {
                return 0.0;
            }
        }
    }

    /// <summary>Control position (raw encoder); while calibrating, relative to the center set this session.</summary>
    public double EncoderPosition => IsCalibrationMode
        ? _calibration.DisplayPosition(_axisVm.EncoderPosition)
        : _axisVm.EncoderPosition;

    public AxisSettings Settings => _axisVm.Underlying.Settings;

    public bool IsCentering => _axisVm.IsCentering;

    public string ToastMessage
    {
        get => _toastMessage;
        set => SetProperty(ref _toastMessage, value);
    }

    public bool ShowToast
    {
        get => _showToast;
        set => SetProperty(ref _showToast, value);
    }

    public ICommand SetCenterCommand { get; }
    public ICommand SetFullRightCommand { get; }
    public ICommand SetFullLeftCommand { get; }
    public ICommand ToggleReversedCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand TogglePositionTestCommand { get; }
    public ICommand ToggleHydraulicTestCommand { get; }
    public ICommand ToggleCalibrateCommand { get; }
    public ICommand AcceptRangeCommand { get; }
    public ICommand CloseCommand { get; }

    // An action the Window can set to close itself when VM requests
    public Action? CloseAction { get; set; }

    public event Action<string, string, bool>? OnSettingsSaved; // axis name, RS485 IP, connectionSettingsChanged

    /// <summary>
    /// The window closed: ends the position and hydraulics tests and calibration mode, puts back the settings not
    /// saved (<see cref="RestoreSavedSettingsSnapshot"/>) and stops following the axis. A centering started by
    /// calibration Done keeps running.
    /// </summary>
    public void Cleanup()
    {
        try
        {
            if (IsPositionTestEnabled) IsPositionTestEnabled = false;
            if (IsHydraulicTestEnabled) IsHydraulicTestEnabled = false;
            if (IsCalibrationMode) IsCalibrationMode = false;
            _closed = true;
            IsCheckingRange = false; // the range not accepted is not applied
        }
        catch (Exception ex)
        {
            _logger?.Log($"[{AxisName}] Ending the setup window's tests failed: {ex.Message}");
        }
        finally
        {
            RestoreSavedSettingsSnapshot();
            StopFollowingAxis();
        }
    }

    private void StopFollowingAxis()
    {
        try
        {
            if (_simTimer != null && _simTimerTickHandler != null)
            {
                _simTimer.Tick -= _simTimerTickHandler;
                _simTimer.Stop();
                _simTimer = null;
                _simTimerTickHandler = null;
            }

            if (_axisVmPropertyChangedHandler != null)
            {
                _axisVm.PropertyChanged -= _axisVmPropertyChangedHandler;
                _axisVmPropertyChangedHandler = null;
            }
        }
        catch
        {
            // ignore cleanup exceptions
        }
    }

    private void LoadSettings()
    {
        var loaded = _settingsService.LoadAxisSettings(AxisName);
        if (loaded != null)
        {
            // copy loaded values into existing settings instance
            Settings.CenterPosition = loaded.CenterPosition;
            Settings.FullLeftPosition = loaded.FullLeftPosition;
            Settings.FullRightPosition = loaded.FullRightPosition;
            Settings.MinTorquePercent = loaded.MinTorquePercent;
            Settings.MaxTorquePercent = loaded.MaxTorquePercent;
            Settings.ReversedMotor = loaded.ReversedMotor;
            Settings.MovingTorquePercentage = loaded.MovingTorquePercentage;
            Settings.TrimTorquePercent = loaded.TrimTorquePercent;
            Settings.SelfCenteringSpeed = loaded.SelfCenteringSpeed;
            Settings.MotorResponse = loaded.MotorResponse;
            Settings.HydraulicOffTorquePercent = loaded.HydraulicOffTorquePercent;
            Settings.AutopilotOverridePercent = loaded.AutopilotOverridePercent;
            Settings.TurnDampingPercent = Math.Clamp(loaded.TurnDampingPercent, 0.0, 100.0);
            Settings.OutputIntervalMs = loaded.OutputIntervalMs;
            Settings.SpeedRateLimitPercent = loaded.SpeedRateLimitPercent;
            Settings.InputIntervalMs = loaded.InputIntervalMs;
            Settings.TargetFilterAlpha = loaded.TargetFilterAlpha;
            Settings.MinMotorCommandIntervalMs = loaded.MinMotorCommandIntervalMs;
            Settings.MotorSpeedRpm = loaded.MotorSpeedRpm;
            Settings.MotorAccelMode = loaded.MotorAccelMode;
            Settings.MotorAccelParam1Ms = loaded.MotorAccelParam1Ms;
            Settings.MotorAccelParam2Ms = loaded.MotorAccelParam2Ms;
            Settings.Enabled = loaded.Enabled;
            Settings.RS485Ip = loaded.RS485Ip;
            Settings.DriverId = loaded.DriverId;
            Settings.AirspeedAdditionalTorquePercent = Math.Max(1.0, Math.Min(50.0, loaded.AirspeedAdditionalTorquePercent));
            Settings.StallAdditionalTorquePercent = loaded.StallAdditionalTorquePercent;
            Settings.CenteringGain = loaded.CenteringGain;
            Settings.CenteringGainReversedMotor = loaded.CenteringGainReversedMotor;
            Settings.CenteringGainSimulator = loaded.CenteringGainSimulator;
            Settings.SendPositionToSimulator = loaded.SendPositionToSimulator;
            Settings.Calibrated = loaded.Calibrated;
            Settings.MotorStopLeftOffset = loaded.MotorStopLeftOffset;
            Settings.MotorStopRightOffset = loaded.MotorStopRightOffset;
            Settings.MotorStopsMeasured = loaded.MotorStopsMeasured;

            OnPropertyChanged(string.Empty);
        }

        _savedSettingsSnapshot = Settings.Clone();
    }

    private void Save()
    {
        Settings.AirspeedAdditionalTorquePercent = Math.Max(1.0, Math.Min(50.0, Settings.AirspeedAdditionalTorquePercent));
        try
        {
            _settingsService.SaveAxisSettings(AxisName, Settings);
        }
        catch (Exception ex)
        {
            _logger?.Log($"[{AxisName}] Settings could not be saved: {ex.Message}");
            ShowToastNotification($"⚠ Settings could not be saved: {ex.Message}");
            return;
        }
        _savedSettingsSnapshot = Settings.Clone();

        // Check if connection-related settings changed
        var connectionSettingsChanged = Settings.RS485Ip != _originalRS485Ip || Settings.DriverId != _originalDriverId;

        // Update originals so a subsequent Save() does not re-trigger a reconnect
        if (connectionSettingsChanged)
        {
            _originalRS485Ip = Settings.RS485Ip;
            _originalDriverId = Settings.DriverId;
        }

        // Notify that settings have changed
        OnSettingsSaved?.Invoke(AxisName, Settings.RS485Ip, connectionSettingsChanged);

        // Calibration settings may have changed
        NotifyAxisPositionChanged();

        ShowToastNotification("✓ Settings saved successfully");
    }

    /// <summary>
    /// Puts back the settings as last saved (or loaded): what was changed in the window and not saved is dropped
    /// when it closes.
    /// </summary>
    private void RestoreSavedSettingsSnapshot()
    {
        // The centering gain (learned by Center Controls) and the stops measured by the motor (after calibration Done)
        // are saved to disk by the axis, not edited in this window: keep the current values instead of reverting them
        // to what they were when the window opened.
        var centeringGain = Settings.CenteringGain;
        var (motorStopLeft, motorStopRight, motorStopsMeasured) =
            (Settings.MotorStopLeftOffset, Settings.MotorStopRightOffset, Settings.MotorStopsMeasured);
        var centeringGainReversed = Settings.CenteringGainReversedMotor;
        var centeringGainSimulator = Settings.CenteringGainSimulator;

        Settings.CopyFrom(_savedSettingsSnapshot);

        Settings.CenteringGain = centeringGain;
        Settings.CenteringGainReversedMotor = centeringGainReversed;
        Settings.CenteringGainSimulator = centeringGainSimulator;
        Settings.MotorStopLeftOffset = motorStopLeft;
        Settings.MotorStopRightOffset = motorStopRight;
        Settings.MotorStopsMeasured = motorStopsMeasured;

        OnPropertyChanged(string.Empty);

        _axisVm.Underlying.RecalculateTorqueTarget();
        NotifyAxisPositionChanged();
        _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.EncoderPosition));

        ApplyMotionTuningPreview();
    }

    /// <summary>The axis's calibrated position (percent, normalized) changed: the main window shows it.</summary>
    private void NotifyAxisPositionChanged()
    {
        _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.EncoderPercentage));
        _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.EncoderNormalized));
    }

    private async void ShowToastNotification(string message)
    {
        // Cancel any existing toast
        _toastCts?.Cancel();
        _toastCts = new CancellationTokenSource();
        var token = _toastCts.Token;

        ToastMessage = message;
        ShowToast = true;

        try
        {
            // Show toast for 3 seconds
            await Task.Delay(3000, token);
            ShowToast = false;
        }
        catch (TaskCanceledException)
        {
            // Toast was cancelled, hide it immediately
            ShowToast = false;
        }
        catch (Exception ex)
        {
            // async void: an exception here would crash the app.
            _logger?.Log($"[{AxisName}] Toast failed: {ex.Message}");
        }
    }
}
