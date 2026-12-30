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
    private readonly Func<AxisManager?> _getAxisManager;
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

    /// <param name="getAxisManager">The axis's manager now, null while it is not connected. Asked each time: saving the
    /// connection settings in this window replaces it (a first setup has none until then).</param>
    public AxisSetupViewModel(AxisViewModel axisVm, ISettingsService settingsService, IAppLogger? logger = null, Func<AxisManager?>? getAxisManager = null,
        Func<double>? getSimValue = null, IAircraftManager? simulator = null)
    {
        _axisVm = axisVm ?? throw new ArgumentNullException(nameof(axisVm));
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _logger = logger;
        _getAxisManager = getAxisManager ?? (() => null);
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
                UpdateCenterReached();
            }
            else if (e.PropertyName == nameof(AxisViewModel.CurrentTorque))
            {
                OnPropertyChanged(nameof(TurnDampingNowPercent)); // a fading turn damping changes the torque, not the position
            }
            else if (e.PropertyName == nameof(AxisViewModel.IsCentering))
            {
                OnPropertyChanged(nameof(IsCentering));
                NotifyGuide(); // hands off while the motor moves the control
                CommandManager.InvalidateRequerySuggested(); // Calibrate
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
        ToggleCalibrateCommand = new RelayCommand(_ => ToggleCalibrate(), _ => CanToggleCalibrate());
        AcceptRangeCommand = new RelayCommand(_ => AcceptRange(), _ => IsCheckingRange);
        CloseCommand = new RelayCommand(_ => CloseAction?.Invoke());
    }

    public string AxisName { get; }

    private AxisManager? CurrentManager => _getAxisManager();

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
            _ = EndCalibrationModeAsync(); // the drive command onto the control first, then the torque back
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
            // While the motor moves the control, Moving Torque is the axis's (RestoreSavedSettingsSnapshot): put in the
            // loaded settings, as the encoder thread would write the saved one if it were copied first.
            if (IsCentering) loaded.MovingTorquePercentage = Settings.MovingTorquePercentage;

            // copy loaded values into existing settings instance (the axis uses it), then bring old values into range
            Settings.CopyFrom(loaded);
            Settings.TurnDampingPercent = Math.Clamp(loaded.TurnDampingPercent, 0.0, 100.0);

            OnPropertyChanged(string.Empty);
        }

        _savedSettingsSnapshot = Settings.Clone();
    }

    private void Save()
    {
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
        // The centering gain is learned (and saved to disk) by Center Controls, not edited in this window:
        // keep the current value instead of reverting it to what it was when the window opened. (The stops measured
        // by the motor are put in the snapshot when measured, MeasureStopsThenCheckRangeAsync: a calibration left
        // unfinished, which clears them, must not keep them cleared.)
        var centeringGain = Settings.CenteringGain;
        var centeringGainReversed = Settings.CenteringGainReversedMotor;
        var centeringGainSimulator = Settings.CenteringGainSimulator;
        var movingTorque = Settings.MovingTorquePercentage;

        Settings.CopyFrom(_savedSettingsSnapshot);

        Settings.CenteringGain = centeringGain;
        Settings.CenteringGainReversedMotor = centeringGainReversed;
        Settings.CenteringGainSimulator = centeringGainSimulator;
        // While the motor runs (the moving torque search after Done keeps going when the window closes), Moving Torque
        // is the axis's: the search sets it as it goes and the ramp follows the setting, so putting the saved value back
        // stepped the torque mid-search. The search saves its result itself, or puts the value before it back.
        if (IsCentering) Settings.MovingTorquePercentage = movingTorque;

        OnPropertyChanged(string.Empty);
        _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.SendsPositionToSimulator)); // an unsaved switch put back
        _axisVm.NotifyCenteringStatus();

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
