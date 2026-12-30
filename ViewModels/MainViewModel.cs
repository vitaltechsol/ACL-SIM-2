using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Infrastructure;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.ViewModels;

public partial class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private bool _isDisposed;

    private readonly IAircraftManager _simulator;
    private readonly IAppLogger _appLogger;
    private readonly ISettingsService _settingsService;
    /// <summary>Copy of the log in a file (<see cref="FileLog"/>), with each simulator axis value too.</summary>
    private readonly FileLog _fileLog = new FileLog(FileLog.DefaultFolder);
    /// <summary>Global setting <see cref="GlobalSettings.RecordTraces"/>, read at startup: passed to each axis manager.</summary>
    private bool _recordTraces;
    private readonly Dictionary<string, AxisManager?> _axisManagers = new Dictionary<string, AxisManager?>();
    private readonly Dictionary<string, AxisViewModel> _axes = new Dictionary<string, AxisViewModel>();
    private readonly Dictionary<string, AxisSettings> _axisSettings = new Dictionary<string, AxisSettings>();
    private static readonly string[] AxisNames = { "Pitch", "Roll", "Rudder", "Tiller" };
    private static readonly Dictionary<string, int> DefaultDriverIds = new Dictionary<string, int>
    {
        { "Pitch", 1 },
        { "Roll", 2 },
        { "Rudder", 3 },
        { "Tiller", 4 }
    };

    // Public properties for XAML binding
    public AxisViewModel Pitch => _axes["Pitch"];
    public AxisViewModel Roll => _axes["Roll"];
    public AxisViewModel Rudder => _axes["Rudder"];
    public AxisViewModel Tiller => _axes["Tiller"];

    public ObservableCollection<string> ErrorLog { get; } = new ObservableCollection<string>();

    private string _errorLogText = string.Empty;
    public string ErrorLogText
    {
        get => _errorLogText;
        set
        {
            if (_errorLogText != value)
            {
                _errorLogText = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ErrorLogText)));
            }
        }
    }

    public ICommand SetupCommand { get; }
    public ICommand GlobalSettingsCommand { get; }
    public ICommand ClearErrorLogCommand { get; }
    public ICommand ConnectSimulatorCommand { get; }
    public ICommand CenterControlsCommand { get; }
    public ICommand CancelCenteringCommand { get; }

    /// <summary>
    /// RelayCommand.CanExecute is only re-evaluated by WPF on user input. When state that a
    /// CanExecute depends on changes programmatically (e.g. centering finishes), ask WPF to
    /// re-query so buttons like "Center All" re-enable without the user clicking the window.
    /// Marshalled to the UI dispatcher because RequerySuggested is raised per-dispatcher.
    /// </summary>
    private static void RefreshCommandStates()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null) return;

        if (dispatcher.CheckAccess())
            CommandManager.InvalidateRequerySuggested();
        else
            dispatcher.BeginInvoke(new Action(CommandManager.InvalidateRequerySuggested));
    }

    public MainViewModel(IAircraftManager aircraftManager, IAppLogger appLogger, ISettingsService settingsService, NoseWheelLimiter noseWheelLimiter)
    {
        _simulator = aircraftManager ?? throw new ArgumentNullException(nameof(aircraftManager));
        _appLogger = appLogger ?? throw new ArgumentNullException(nameof(appLogger));
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _noseWheelLimiter = noseWheelLimiter ?? throw new ArgumentNullException(nameof(noseWheelLimiter));

        // Configure logger to write to the error log
        if (_appLogger is AppLogger logger)
        {
            logger.SetLogAction(LogError);
        }
        LogError(_fileLog.Path != null ? $"Log file: {_fileLog.Path}" : $"No log file ({_fileLog.Error})");

        // Load global settings for the simulator address
        var globalSettings = _settingsService.LoadGlobalSettings();
        SimulatorAddress = (globalSettings ?? new GlobalSettings()).AddressFor(RunningSimulator);
        if (globalSettings != null)
        {
            _autoCenterOnStartup = globalSettings.AutoCenterOnStartup;
            _recordTraces = globalSettings.RecordTraces;
            if (_recordTraces) LogError("Diagnostic traces on (Settings): trims and hydraulic power changes are recorded, at some cost to the torque update rate");
        }

        // Limit max angle: independent of the axes and of the simulator connection
        var steeringSettings = globalSettings ?? new GlobalSettings();
        _simConnectAddress = steeringSettings.SimConnectAddressFor(RunningSimulator);
        _rudderLimitSettings = steeringSettings.RudderSteeringLimit;
        _tillerLimitSettings = steeringSettings.TillerSteeringLimit;
        RudderLimit = new SteeringLimitViewModel(_rudderLimitSettings, OnSteeringLimitChanged);
        TillerLimit = new SteeringLimitViewModel(_tillerLimitSettings, OnSteeringLimitChanged);
        _noseWheelLimiter.StateChanged += ShowNoseWheelState;
        ApplySteeringLimits();

        // Initialize ProSim Manager
        try
        {
            _simulator.OnConnectionStateChanged += Simulator_OnConnectionStateChanged;

            // Subscribe to ProSim DataRef changes
            // ProSim raises these on its SDK thread. Never block that thread on the UI (Dispatcher.Invoke):
            // the UI thread also writes to ProSim (pause / AP disengage), and the two would wait on each other.
            _simulator.OnElevatorCptnChanged += (s, e) => OnSimAxisValue("Pitch", e.Value, v => PitchSimAxis = v);
            _simulator.OnAileronCptnChanged += (s, e) => OnSimAxisValue("Roll", e.Value, v => RollSimAxis = v);
            _simulator.OnRudderCaptChanged += (s, e) => OnSimAxisValue("Rudder", e.Value, v => RudderSimAxis = v);
            _simulator.OnTillerCaptChanged += (s, e) => OnSimAxisValue("Tiller", e.Value, v => TillerSimAxis = v);
            _simulator.OnElevatorChanged += (s, e) => RunOnUi(() => PitchFlightControl = e.Value * 100);
            _simulator.OnAileronRightChanged += (s, e) => RunOnUi(() => RollFlightControl = e.Value * 100);
            _simulator.OnTrimElevatorChanged += (s, e) => RunOnUi(() => PitchTrim = e.Value);
            _simulator.OnTrimAileronChanged += (s, e) => RunOnUi(() => RollTrim = e.Value);
            _simulator.OnTrimRudderChanged += (s, e) => RunOnUi(() => RudderTrim = e.Value);

            // Auto-connect if enabled in settings
            if (globalSettings?.AutoConnectProsim == true)
            {
                _ = ConnectSimulatorAsync();
            }
        }
        catch (System.Exception ex)
        {
            LogError($"Failed to set up the simulator connection: {ex.Message}");
        }

        // Load settings and create ViewModels for all axes
        foreach (var axisName in AxisNames)
        {
            var settings = _settingsService.LoadAxisSettings(axisName)
                ?? AxisSettings.ForNewSystem(DefaultDriverIds[axisName]); // first run: no settings file yet

            _axisSettings[axisName] = settings;
            var axisVm = new AxisViewModel(new Axis(axisName, settings));
            _axes[axisName] = axisVm;

            // Subscribe to Enabled property changes
            axisVm.PropertyChanged += (s, e) =>
            {
                HandleAxisEnabledChanged(axisName, axisVm, e);
                if (e.PropertyName == nameof(AxisViewModel.IsCentering)) RefreshCommandStates(); // Setup (CanOpenSetup)
            };
        }

        // Populate with some initial value
        Pitch.EncoderPosition = 0;
        Roll.EncoderPosition = 0;
        Rudder.EncoderPosition = 0;
        Tiller.EncoderPosition = 0;

        SetupCommand = new RelayCommand(OnSetup,
            p => !_axes.TryGetValue(p?.ToString() ?? string.Empty, out var axis) || axis.CanOpenSetup);
        GlobalSettingsCommand = new RelayCommand(_ => OnGlobalSettings());
        ClearErrorLogCommand = new RelayCommand(_ => ClearErrorLog());
        ConnectSimulatorCommand = new RelayCommand(_ => ToggleSimulatorConnection());
        CenterControlsCommand = new RelayCommand(_ => CenterAllControls(), _ => CanCenterControls());
        CancelCenteringCommand = new RelayCommand(CancelCentering);

        // Subscribe to ErrorLog collection changes to update ErrorLogText
        ErrorLog.CollectionChanged += (s, e) => UpdateErrorLogText();

        // Defer all Modbus connections until after the UI has rendered
        Application.Current?.Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.ApplicationIdle,
            new Action(InitializeModbus));
    }

    /// <summary>Runs <paramref name="action"/> now when on the UI thread, otherwise queues it there without waiting.</summary>
    private static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
            action();
        else
            dispatcher.BeginInvoke(action);
    }

    /// <summary>
    /// A simulator axis value (the pilot's control input): shown, noted for auto-center, and written to the log file
    /// while that axis centers, for troubleshooting (several per second: not to the window).
    /// </summary>
    private void OnSimAxisValue(string axisName, double value, Action<double> show) => RunOnUi(() =>
    {
        show(value);
        _simAxisValueReceived.Add(axisName);
        if (_axes.TryGetValue(axisName, out var axis) && axis.IsCentering)
            _fileLog.Write($"[Sim axis] {axisName} {value:F1}");
    });

    private void UpdateErrorLogText()
    {
        ErrorLogText = string.Join(System.Environment.NewLine, ErrorLog);
    }

    private void ClearErrorLog()
    {
        ErrorLog.Clear();
        ErrorLogText = string.Empty;
    }

    private void OnSetup(object? parameter)
    {
        var axisName = parameter?.ToString() ?? string.Empty;

        if (!_axes.TryGetValue(axisName, out var axisVm))
        {
            MessageBox.Show($"Unknown axis: {axisName}", "Setup", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!axisVm.CanOpenSetup) return;

        // The window asks for the AxisManager each time: a new one replaces it when the connection settings are saved there.
        var vm = new AxisSetupViewModel(axisVm, _settingsService, _appLogger, () => _axisManagers.GetValueOrDefault(axisName), () => GetSimAxisValue(axisName), _simulator);

        // Subscribe to settings saved event to update encoder registration
        vm.OnSettingsSaved += (savedAxisName, rs485Ip, connectionSettingsChanged) =>
        {
            if (_modbusRegistry != null && axisVm.Enabled)
            {
                try
                {
                    if (axisVm.AutopilotOn)
                    {
                        LogError(connectionSettingsChanged
                            ? $"[{savedAxisName}] Settings saved while autopilot is active. Connection changes will apply after autopilot is off."
                            : $"[{savedAxisName}] Settings saved while autopilot is active. Skipped axis reset/re-center.");
                        return;
                    }

                    if (connectionSettingsChanged)
                    {
                        StopAxis(savedAxisName);
                        if (StartAxis(savedAxisName))
                            LogError($"[{savedAxisName}] Connection settings changed - encoder and torque control reconnected");
                    }
                    else
                    {
                        LogError($"[{savedAxisName}] Settings saved");
                    }
                }
                catch (System.Exception ex)
                {
                    LogError($"[{savedAxisName}] Failed to update settings: {ex.Message}");
                }
            }
        };

        var win = new Views.AxisSetupWindow(vm);
        win.Owner = Application.Current?.MainWindow;
        win.ShowDialog();
    }

    /// <summary>
    /// Closes the app and starts it again (set by <c>App</c>): the simulator is chosen once, at startup, so saving
    /// another one in Settings restarts.
    /// </summary>
    public Action? RestartApp { get; set; }

    private void OnGlobalSettings()
    {
        var vm = new GlobalSettingsViewModel(_settingsService, RunningSimulator);
        var win = new Views.GlobalSettingsWindow(vm);
        win.Owner = Application.Current?.MainWindow;
        win.ShowDialog();

        if (vm.RestartRequested)
        {
            LogError($"Simulator set to {vm.Settings.Simulator}: restarting ACL-SIM (was using {SimulatorName})");
            RestartApp?.Invoke();
            return;
        }

        // Reload the simulator address after the settings window closes
        var globalSettings = _settingsService.LoadGlobalSettings();
        if (globalSettings != null)
        {
            var newAddress = globalSettings.AddressFor(RunningSimulator);
            if (SimulatorAddress != newAddress)
            {
                SimulatorAddress = newAddress;
                LogError($"[{SimulatorName}] Address updated to {newAddress}");
            }
            _simConnectAddress = globalSettings.SimConnectAddressFor(RunningSimulator);
            ApplySteeringLimits();
            if (globalSettings.Simulator != RunningSimulator)
                LogError($"Simulator set to {globalSettings.Simulator}: restart ACL-SIM to switch (still using {SimulatorName})");
        }
    }

    public void LogError(string message)
    {
        var timestamped = $"{System.DateTime.Now:HH:mm:ss} - {message}";
        Debug.WriteLine(timestamped);
        _fileLog.Write(message);
        // ObservableCollection must only be modified on the UI thread.
        // LogError can be called from background threads (e.g. Task.Run in UpdateTorqueAsync),
        // so marshal the collection mutation to the dispatcher.

        if (Application.Current?.Dispatcher is System.Windows.Threading.Dispatcher dispatcher
            && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() =>
            {
                ErrorLog.Insert(0, timestamped);
                while (ErrorLog.Count > 100)
                    ErrorLog.RemoveAt(ErrorLog.Count - 1);
            });
        }
        else
        {
            ErrorLog.Insert(0, timestamped);
            while (ErrorLog.Count > 100)
                ErrorLog.RemoveAt(ErrorLog.Count - 1);
        }
    }

    /// <summary>
    /// App exit (App.OnExit disposes the DI container): stops the axes in dependency order. First the axis managers
    /// (autopilot, trim, return and speed loop tasks; a motor still moving is stopped), then the encoders (poll
    /// loops), then the Modbus connections they all use. The torque limits stay on the drives, as before.
    /// </summary>
    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _noseWheelLimiter.StateChanged -= ShowNoseWheelState;

        foreach (var manager in _axisManagers.Values)
        {
            try { manager?.Dispose(); } catch { /* exiting: keep stopping the others */ }
        }
        _axisManagers.Clear();

        foreach (var axisName in _axisEncoders.Keys.ToList())
            DisposeEncoder(axisName);

        try { _modbusRegistry?.Dispose(); } catch { /* exiting */ }
        _modbusRegistry = null;

        _fileLog.Dispose();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
