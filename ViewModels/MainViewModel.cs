using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Hardware;
using ACL_SIM_2.Services.Infrastructure;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.ViewModels
{
    public class MainViewModel : INotifyPropertyChanged, IDisposable
    {
        private bool _isDisposed;
        private AxisModbusRegistry? _modbusRegistry;
        private readonly Dictionary<string, AxisEncoder> _axisEncoders = new Dictionary<string, AxisEncoder>();
        private readonly IAircraftManager _proSimManager;
        private readonly IAppLogger _appLogger;
        private readonly ISettingsService _settingsService;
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

        private bool _hasCenteredControls = false;
        private bool _autoCenterPending;
        /// <summary>Axes whose ProSim position has arrived since the last connect (UI thread only).</summary>
        private readonly HashSet<string> _proSimAxisValueReceived = new HashSet<string>();
        private bool _autoCenterOnStartup = false;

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

        private double _pitchTrim;
        public double PitchTrim
        {
            get => _pitchTrim;
            set
            {
                if (Math.Abs(_pitchTrim - value) > 0.001)
                {
                    _pitchTrim = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PitchTrim)));
                }
            }
        }

        private double _rollTrim;
        public double RollTrim
        {
            get => _rollTrim;
            set
            {
                if (Math.Abs(_rollTrim - value) > 0.001)
                {
                    _rollTrim = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RollTrim)));
                }
            }
        }

        private double _rudderTrim;
        public double RudderTrim
        {
            get => _rudderTrim;
            set
            {
                if (Math.Abs(_rudderTrim - value) > 0.001)
                {
                    _rudderTrim = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RudderTrim)));
                }
            }
        }

        // ProSim properties
        private string _proSimIp = "127.0.0.1";
        public string ProSimIp
        {
            get => _proSimIp;
            set
            {
                if (_proSimIp != value)
                {
                    _proSimIp = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProSimIp)));
                }
            }
        }

        private ConnectionState _proSimConnectionState = ConnectionState.Disconnected;
        public ConnectionState ProSimConnectionState
        {
            get => _proSimConnectionState;
            set
            {
                if (_proSimConnectionState != value)
                {
                    _proSimConnectionState = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProSimConnectionState)));
                    RefreshCommandStates();
                }
            }
        }

        private string _proSimStatusMessage = "Not connected";
        public string ProSimStatusMessage
        {
            get => _proSimStatusMessage;
            set
            {
                if (_proSimStatusMessage != value)
                {
                    _proSimStatusMessage = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProSimStatusMessage)));
                }
            }
        }

        // ProSim Axis Values
        private double _pitchProSimAxis;
        public double PitchProSimAxis
        {
            get => _pitchProSimAxis;
            set
            {
                if (Math.Abs(_pitchProSimAxis - value) > 0.001)
                {
                    _pitchProSimAxis = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PitchProSimAxis)));
                }
            }
        }

        private double _rollProSimAxis;
        public double RollProSimAxis
        {
            get => _rollProSimAxis;
            set
            {
                if (Math.Abs(_rollProSimAxis - value) > 0.001)
                {
                    _rollProSimAxis = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RollProSimAxis)));
                }
            }
        }

        private double _rudderProSimAxis;
        public double RudderProSimAxis
        {
            get => _rudderProSimAxis;
            set
            {
                if (Math.Abs(_rudderProSimAxis - value) > 0.001)
                {
                    _rudderProSimAxis = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RudderProSimAxis)));
                }
            }
        }

        private double _tillerProSimAxis;
        public double TillerProSimAxis
        {
            get => _tillerProSimAxis;
            set
            {
                if (Math.Abs(_tillerProSimAxis - value) > 0.001)
                {
                    _tillerProSimAxis = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TillerProSimAxis)));
                }
            }
        }

        // ProSim Flight Control Values (Pitch and Roll only)
        private double _pitchFlightControl;
        public double PitchFlightControl
        {
            get => _pitchFlightControl;
            set
            {
                if (Math.Abs(_pitchFlightControl - value) > 0.001)
                {
                    _pitchFlightControl = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PitchFlightControl)));
                }
            }
        }

        private double _rollFlightControl;
        public double RollFlightControl
        {
            get => _rollFlightControl;
            set
            {
                if (Math.Abs(_rollFlightControl - value) > 0.001)
                {
                    _rollFlightControl = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RollFlightControl)));
                }
            }
        }

        public ICommand SetupCommand { get; }
        public ICommand GlobalSettingsCommand { get; }
        public ICommand ClearErrorLogCommand { get; }
        public ICommand ConnectProSimCommand { get; }
        public ICommand CenterControlsCommand { get; }
        public ICommand CancelCenteringCommand { get; }

        private readonly Dictionary<string, CancellationTokenSource> _centeringCtsByAxis = new Dictionary<string, CancellationTokenSource>();

        private bool _simIsPaused = false;

        private bool _isCentering;
        public bool IsCentering
        {
            get => _isCentering;
            set
            {
                if (_isCentering != value)
                {
                    _isCentering = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCentering)));
                    RefreshCommandStates();
                }
            }
        }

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

        public MainViewModel(IAircraftManager aircraftManager, IAppLogger appLogger, ISettingsService settingsService)
        {
            _proSimManager = aircraftManager ?? throw new ArgumentNullException(nameof(aircraftManager));
            _appLogger = appLogger ?? throw new ArgumentNullException(nameof(appLogger));
            _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));

            // Configure logger to write to the error log
            if (_appLogger is AppLogger logger)
            {
                logger.SetLogAction(LogError);
            }

            // Load global settings for ProSim IP
            var globalSettings = _settingsService.LoadGlobalSettings();
            if (globalSettings != null)
            {
                ProSimIp = globalSettings.ProsimIp ?? "127.0.0.1";
                _autoCenterOnStartup = globalSettings.AutoCenterOnStartup;
            }

            // Initialize ProSim Manager
            try
            {
                _proSimManager.OnConnectionStateChanged += ProSimManager_OnConnectionStateChanged;

                // Subscribe to ProSim DataRef changes
                // ProSim raises these on its SDK thread. Never block that thread on the UI (Dispatcher.Invoke):
                // the UI thread also writes to ProSim (pause / AP disengage), and the two would wait on each other.
                _proSimManager.OnElevatorCptnChanged += (s, e) => RunOnUi(() => { PitchProSimAxis = e.Value; _proSimAxisValueReceived.Add("Pitch"); });
                _proSimManager.OnAileronCptnChanged += (s, e) => RunOnUi(() => { RollProSimAxis = e.Value; _proSimAxisValueReceived.Add("Roll"); });
                _proSimManager.OnRudderCaptChanged += (s, e) => RunOnUi(() => { RudderProSimAxis = e.Value; _proSimAxisValueReceived.Add("Rudder"); });
                _proSimManager.OnTillerCaptChanged += (s, e) => RunOnUi(() => { TillerProSimAxis = e.Value; _proSimAxisValueReceived.Add("Tiller"); });
                _proSimManager.OnElevatorChanged += (s, e) => RunOnUi(() => PitchFlightControl = e.Value * 100);
                _proSimManager.OnAileronRightChanged += (s, e) => RunOnUi(() => RollFlightControl = e.Value * 100);
                _proSimManager.OnTrimElevatorChanged += (s, e) => RunOnUi(() => PitchTrim = e.Value);
                _proSimManager.OnTrimAileronChanged += (s, e) => RunOnUi(() => RollTrim = e.Value);
                _proSimManager.OnTrimRudderChanged += (s, e) => RunOnUi(() => RudderTrim = e.Value);
                _proSimManager.OnPauseChanged += (s, e) => _simIsPaused = e.Value != 0;

                // Auto-connect if enabled in settings
                if (globalSettings?.AutoConnectProsim == true)
                {
                    _ = ConnectProSimAsync();
                }
            }
            catch (System.Exception ex)
            {
                LogError($"Failed to initialize ProSim manager: {ex.Message}");
            }

            // Load settings and create ViewModels for all axes
            foreach (var axisName in AxisNames)
            {
                var settings = _settingsService.LoadAxisSettings(axisName)
                    ?? new AxisSettings { DriverId = DefaultDriverIds[axisName] };

                _axisSettings[axisName] = settings;
                var axisVm = new AxisViewModel(new Axis(axisName, settings));
                _axes[axisName] = axisVm;

                // Subscribe to Enabled property changes
                axisVm.PropertyChanged += (s, e) => HandleAxisEnabledChanged(axisName, axisVm, settings.RS485Ip, e);
            }

            // Populate with some initial value
            Pitch.EncoderPosition = 0;
            Roll.EncoderPosition = 0;
            Rudder.EncoderPosition = 0;
            Tiller.EncoderPosition = 0;

            SetupCommand = new RelayCommand(OnSetup);
            GlobalSettingsCommand = new RelayCommand(_ => OnGlobalSettings());
            ClearErrorLogCommand = new RelayCommand(_ => ClearErrorLog());
            ConnectProSimCommand = new RelayCommand(_ => ToggleProSimConnection());
            CenterControlsCommand = new RelayCommand(_ => CenterAllControls(), _ => CanCenterControls());
            CancelCenteringCommand = new RelayCommand(CancelCentering);

            // Subscribe to ErrorLog collection changes to update ErrorLogText
            ErrorLog.CollectionChanged += (s, e) => UpdateErrorLogText();

            // Defer all Modbus connections until after the UI has rendered
            Application.Current?.Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                new Action(InitializeModbus));
        }

        // -----------------------------------------------------------------
        // Per-axis encoder helpers
        // -----------------------------------------------------------------

        private AxisEncoder CreateEncoder(string axisName, AxisViewModel axisVm, EasyModbus.ModbusClient modbusClient, object modbusLock)
        {
            var encoder = new AxisEncoder(modbusClient, axisName, () => axisVm.IsReversed, modbusLock, pollIntervalMs: 10);
            WireEncoderEvents(axisName, axisVm, encoder);
            _axisEncoders[axisName] = encoder;
            return encoder;
        }

        private void DisposeEncoder(string axisName)
        {
            if (_axisEncoders.TryGetValue(axisName, out var encoder))
            {
                try { encoder.Dispose(); } catch { }
                _axisEncoders.Remove(axisName);
            }
        }

        private void WireEncoderEvents(string axisName, AxisViewModel axisVm, AxisEncoder encoder)
        {
            encoder.ConnectionChanged += (connected) =>
            {
                try
                {
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        axisVm.ConnectionState = connected
                            ? AxisViewModel.EncoderConnectionState.Connected
                            : AxisViewModel.EncoderConnectionState.Failed;
                        if (connected)
                            LogError($"[{axisName}] RS485 TCP link established (waiting for Servo Driver response...)");
                    }));
                }
                catch { }
            };

            encoder.FirstReadSucceeded += () =>
            {
                try
                {
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                        LogError($"[{axisName}] RS485 Modbus ready - motor driver responding")));
                }
                catch { }
            };

            encoder.ErrorOccurred += (errorMsg) =>
            {
                try
                {
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                        LogError(errorMsg)));
                }
                catch { }
            };
        }

        private void InitializeModbus()
        {
            // Create the shared Modbus connection registry first
            _modbusRegistry = new AxisModbusRegistry();
            foreach (var axisName in AxisNames)
            {
                var axisVm = _axes[axisName];
                var settings = _axisSettings[axisName];
                if (axisVm.Enabled && !string.IsNullOrWhiteSpace(settings.RS485Ip))
                    _modbusRegistry.Register(axisName, settings.RS485Ip, (byte)settings.DriverId);
            }

            // Create one AxisEncoder per axis, then one AxisManager wired to it. One axis failing does not stop the others.
            foreach (var axisName in AxisNames)
            {
                try
                {
                    var axisVm = _axes[axisName];
                    var modbusClient = _modbusRegistry.GetModbusClient(axisName);
                    var modbusLock = _modbusRegistry.GetModbusLock(axisName);
                    if (!axisVm.Enabled || modbusClient == null || modbusLock == null) continue;

                    var encoder = CreateEncoder(axisName, axisVm, modbusClient, modbusLock);
                    _axisManagers[axisName] = new AxisManager(axisName, axisVm.Underlying, axisVm, modbusClient, modbusLock, _proSimManager, _appLogger, encoder, _settingsService);
                }
                catch (Exception ex)
                {
                    LogError($"[{axisName}] Axis setup failed at startup: {ex.Message}");
                }
            }

            // Send initial centering speed and motor response values to all enabled axes
            foreach (var axisName in AxisNames)
            {
                if (_axisManagers.TryGetValue(axisName, out var mgr) && mgr != null && _axisSettings.TryGetValue(axisName, out var s))
                {
                    mgr.ApplyCenteringSpeed(); // the configured speed, or 0 for Pitch / Rudder without hydraulic power
                    mgr.SendMotorResponse(AxisSettings.ConvertMotorResponseToActual(s.MotorResponse));
                }
            }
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

        private void ProSimManager_OnConnectionStateChanged(object? sender, ConnectionStateEventArgs e)
        {
            // Update UI on main thread (without blocking the ProSim SDK thread)
            RunOnUi(() =>
            {
                ProSimConnectionState = e.State;
                ProSimStatusMessage = e.Message;
                LogError($"[ProSim] {e.Message}");

                if (ProSimConnectionState == ConnectionState.Connected)
                    StartAutoCenterIfNeeded();
                else
                    _proSimAxisValueReceived.Clear(); // positions are stale until ProSim sends them again
            });
        }

        /// <summary>
        /// "Auto center axis on startup": starts a single wait-then-center task. ProSim can report Connected before
        /// the motors are set up, before the motor drivers answer, and before it has sent the axis positions, so
        /// centering waits for all of that (see <see cref="AutoCenterGate"/>).
        /// </summary>
        private void StartAutoCenterIfNeeded()
        {
            if (!_autoCenterOnStartup || _hasCenteredControls || _autoCenterPending) return;
            _autoCenterPending = true;
            _ = AutoCenterWhenReadyAsync();
        }

        private async System.Threading.Tasks.Task AutoCenterWhenReadyAsync()
        {
            try
            {
                var stopwatch = Stopwatch.StartNew();
                var ready = await AutoCenterGate.WaitUntilReadyAsync(GetAutoCenterPending, LogError);

                if (ProSimConnectionState != ConnectionState.Connected)
                {
                    LogError("[Center] Auto-center skipped: ProSim is not connected");
                    return;
                }
                if (IsCentering || _hasCenteredControls) return;

                LogError(ready
                    ? $"[Center] Auto-center: ready after {stopwatch.ElapsedMilliseconds} ms, starting"
                    : "[Center] Auto-center: starting with the axes that are ready");
                await CenterAllControlsAsync();
            }
            catch (System.Exception ex)
            {
                LogError($"[Center] Auto-center failed: {ex.Message}");
            }
            finally
            {
                _autoCenterPending = false;
            }
        }

        private IReadOnlyList<string> GetAutoCenterPending()
        {
            var axes = new List<AxisReadiness>();
            foreach (var axisName in AxisNames)
            {
                // Only axes that can actually be driven (enabled and with an RS485 adapter configured)
                if (!_axes[axisName].Enabled || string.IsNullOrWhiteSpace(_axisSettings[axisName].RS485Ip)) continue;

                _axisManagers.TryGetValue(axisName, out var manager);
                axes.Add(new AxisReadiness(axisName,
                    HasManager: manager != null,
                    ServoReady: manager?.IsServoReady == true,
                    ProSimValueReceived: _proSimAxisValueReceived.Contains(axisName)));
            }
            return AutoCenterGate.WaitingFor(ProSimConnectionState == ConnectionState.Connected, axes);
        }

        // async void (command handler): an exception would crash the app, so it is logged here.
        private async void ToggleProSimConnection()
        {
            try
            {
                if (_proSimManager == null) return;

                if (ProSimConnectionState == ConnectionState.Connected)
                {
                    _proSimManager.Disconnect();
                }
                else
                {
                    await ConnectProSimAsync();
                }
            }
            catch (Exception ex)
            {
                LogError($"[ProSim] Connect / disconnect failed: {ex.Message}");
            }
        }

        private async System.Threading.Tasks.Task ConnectProSimAsync()
        {
            if (_proSimManager == null) return;

            try
            {
                await _proSimManager.ConnectAsync(ProSimIp);
            }
            catch (System.Exception ex)
            {
                LogError($"[ProSim] Connection error: {ex.Message}");
            }
        }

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

            // Get the AxisManager for this axis (if available)
            _axisManagers.TryGetValue(axisName, out var axisManager);

            // Open the axis setup window with AxisManager for position testing
            var vm = new AxisSetupViewModel(axisVm, _settingsService, _appLogger, axisManager, () => GetProSimAxisValue(axisName), _proSimManager);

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
                            DisposeEncoder(savedAxisName);
                            _modbusRegistry.Unregister(savedAxisName);

                            if (_axisManagers.TryGetValue(savedAxisName, out var oldManager))
                            {
                                oldManager?.Dispose();
                                _axisManagers[savedAxisName] = null;
                            }

                            if (!string.IsNullOrWhiteSpace(rs485Ip))
                            {
                                var settings = _axisSettings[savedAxisName];
                                _modbusRegistry.Register(savedAxisName, rs485Ip, (byte)settings.DriverId);

                                var modbusClient = _modbusRegistry.GetModbusClient(savedAxisName);
                                var modbusLock = _modbusRegistry.GetModbusLock(savedAxisName);
                                if (modbusClient != null && modbusLock != null)
                                {
                                    var encoder = CreateEncoder(savedAxisName, axisVm, modbusClient, modbusLock);
                                    _axisManagers[savedAxisName] = new AxisManager(savedAxisName, axisVm.Underlying, axisVm, modbusClient, modbusLock, _proSimManager, _appLogger, encoder, _settingsService);
                                }

                                LogError($"[{savedAxisName}] Connection settings changed - encoder and torque control reconnected");
                            }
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

        private void OnGlobalSettings()
        {
            var vm = new GlobalSettingsViewModel(_settingsService);
            var win = new Views.GlobalSettingsWindow(vm);
            win.Owner = Application.Current?.MainWindow;
            win.ShowDialog();

            // Reload ProSim IP after settings window closes
            var globalSettings = _settingsService.LoadGlobalSettings();
            if (globalSettings != null)
            {
                var newIp = globalSettings.ProsimIp ?? "127.0.0.1";
                if (ProSimIp != newIp)
                {
                    ProSimIp = newIp;
                    LogError($"[ProSim] IP updated to {newIp}");
                }
            }
        }

        public void LogError(string message)
        {
            var timestamped = $"{System.DateTime.Now:HH:mm:ss} - {message}";
            Debug.WriteLine(timestamped);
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

        private bool CanCenterControls()
        {
            return _proSimManager != null &&
                   ProSimConnectionState == ConnectionState.Connected &&
                   !IsCentering;
        }

        private void UpdateCenteringState()
        {
            IsCentering = _centeringCtsByAxis.Count > 0;
        }

        private async System.Threading.Tasks.Task<bool> CenterAxisAsync(string axisName, AxisViewModel axisVm, AxisManager axisManager, CancellationToken cancellationToken)
        {
            try
            {
                LogError($"[Center] Starting {axisName}...");

                return await axisManager.CenterToProSimPositionAsync(
                    getProSimValue: () => GetProSimAxisValue(axisName),
                    log: message => LogError($"[Center] {message}"),
                    cancellationToken: cancellationToken
                );
            }
            finally
            {
                if (_centeringCtsByAxis.TryGetValue(axisName, out var cts))
                {
                    cts.Dispose();
                    _centeringCtsByAxis.Remove(axisName);
                }

                Application.Current?.Dispatcher.Invoke(() =>
                {
                    axisVm.Underlying.MotorIsMoving = false;
                    axisVm.IsCentering = false;
                    axisVm.NotifyPropertyChanged(nameof(AxisViewModel.MotorIsMoving));
                });

                LogError($"[Center] {axisName} - MotorIsMoving disabled (back to normal torque)");
                UpdateCenteringState();
            }
        }

        // async void (command handler): an exception would crash the app, so it is logged here.
        private async void CenterAllControls()
        {
            try
            {
                await CenterAllControlsAsync();
            }
            catch (Exception ex)
            {
                LogError($"[Center] Centering failed: {ex.Message}");
            }
        }

        /// <returns>True when at least one axis was centered.</returns>
        private async System.Threading.Tasks.Task<bool> CenterAllControlsAsync()
        {
            if (IsCentering || _proSimManager == null) return false;

            LogError("[Center] Starting concurrent centering for all axes...");
            var simPaused = false;
            var wasAlreadyPaused = _simIsPaused;
            var anyCentered = false;

            try
            {
                var centeringTasks = new List<System.Threading.Tasks.Task<bool>>();
                var toCenter = new List<(string Name, AxisViewModel Vm, AxisManager Manager, CancellationToken Token)>();

                foreach (var axisName in AxisNames)
                {
                    if (!_axes.TryGetValue(axisName, out var axisVm) || !axisVm.Enabled)
                    {
                        // LogError($"[Center] Skipping {axisName} (not enabled)");
                        continue;
                    }

                    if (!_axisManagers.TryGetValue(axisName, out var axisManager) || axisManager == null)
                    {
                        // LogError($"[Center] Skipping {axisName} (no axis manager)");
                        continue;
                    }

                    if (_centeringCtsByAxis.ContainsKey(axisName))
                    {
                        continue;
                    }

                    var axisCts = new CancellationTokenSource();
                    _centeringCtsByAxis[axisName] = axisCts;

                    // Pre-activate centering state so the hydraulics-off handler cannot set
                    // centering speed to 0 between now and when the async task begins executing.
                    // Before MotorIsMoving: it starts the torque ramp, so Moving Torque is never applied in one step.
                    axisManager.PrepareCentering();

                    axisVm.Underlying.MotorIsMoving = true;
                    axisVm.IsCentering = true;
                    axisVm.NotifyPropertyChanged(nameof(AxisViewModel.MotorIsMoving));
                    //LogError($"[Center] {axisName} - MotorIsMoving enabled (using Movement Torque)");

                    toCenter.Add((axisName, axisVm, axisManager, axisCts.Token));
                }

                UpdateCenteringState();

                if (toCenter.Count > 0)
                {
                    // ProSim writes go through the SDK connection; keep them off the UI thread so they can never
                    // wait on a ProSim callback that is itself waiting for the UI thread.
                    var proSim = _proSimManager;
                    var pauseNow = !wasAlreadyPaused;
                    var (apError, pauseError) = await System.Threading.Tasks.Task.Run(() =>
                    {
                        string? apErr = null, pauseErr = null;
                        try { proSim.DisengageAP(); } catch (System.Exception ex) { apErr = ex.Message; }
                        if (pauseNow)
                        {
                            try { proSim.PauseSim(); } catch (System.Exception ex) { pauseErr = ex.Message; }
                        }
                        return (apErr, pauseErr);
                    });

                    LogError(apError == null ? "[Center] MCP AP disengage sent" : $"[Center] Failed to disengage MCP AP: {apError}");
                    if (pauseNow)
                    {
                        if (pauseError == null)
                        {
                            simPaused = true;
                            LogError("[Center] Simulator paused during centering");
                        }
                        else
                        {
                            LogError($"[Center] Failed to pause simulator: {pauseError}");
                        }
                    }
                }

                foreach (var axis in toCenter)
                    centeringTasks.Add(CenterAxisAsync(axis.Name, axis.Vm, axis.Manager, axis.Token));

                var results = await System.Threading.Tasks.Task.WhenAll(centeringTasks);
                anyCentered = results.Any(r => r);

                // Only count as done when something was actually centered, so auto-center can still run
                // (e.g. after a reconnect) if this attempt centered nothing.
                if (anyCentered) _hasCenteredControls = true;

                LogError(centeringTasks.Count == 0
                    ? "[Center] No axes were ready to center"
                    : $"[Center] All axis centering tasks complete ({results.Count(r => r)}/{results.Length} centered)");
            }
            catch (System.Exception ex)
            {
                LogError($"[Center] Error: {ex.Message}");
            }
            finally
            {
                foreach (var kvp in _centeringCtsByAxis)
                {
                    kvp.Value.Dispose();
                }

                _centeringCtsByAxis.Clear();
                UpdateCenteringState();

                if (simPaused && !wasAlreadyPaused)
                {
                    var proSim = _proSimManager;
                    _ = System.Threading.Tasks.Task.Run(() =>
                    {
                        try
                        {
                            proSim.UnpauseSim();
                            LogError("[Center] Simulator unpaused");
                        }
                        catch (System.Exception ex)
                        {
                            LogError($"[Center] Failed to unpause simulator: {ex.Message}");
                        }
                    });
                }
            }

            return anyCentered;
        }

        private void CancelCentering(object? parameter)
        {
            var axisName = parameter?.ToString();
            if (string.IsNullOrWhiteSpace(axisName))
            {
                return;
            }

            if (_axes.TryGetValue(axisName, out var axisVm))
            {
                axisVm.IsCentering = false;
            }

            if (_centeringCtsByAxis.TryGetValue(axisName, out var cts) && !cts.IsCancellationRequested)
            {
                LogError($"[Center] Cancelling centering for {axisName}...");
                cts.Cancel();
            }
        }

        private double GetProSimAxisValue(string axisName)
        {
            return axisName switch
            {
                "Pitch" => PitchProSimAxis,
                "Roll" => RollProSimAxis,
                "Rudder" => RudderProSimAxis,
                "Tiller" => TillerProSimAxis,
                _ => 512.0 // Default to center if unknown
            };
        }

        private void HandleAxisEnabledChanged(string axisName, AxisViewModel vm, string rs485Ip, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(AxisViewModel.Enabled)) return;

            try
            {
                _settingsService.SaveAxisSettings(axisName, vm.Underlying.Settings);
            }
            catch (Exception ex)
            {
                LogError($"[{axisName}] Could not save the Enabled setting: {ex.Message}");
            }

            if (_modbusRegistry == null) return;

            if (vm.Enabled)
            {
                if (string.IsNullOrWhiteSpace(rs485Ip))
                {
                    LogError($"[{axisName}] enabled");
                    LogError($"[{axisName}] RS485 IP is missing");
                    return;
                }
                try
                {
                    var settings = _axisSettings[axisName];
                    _modbusRegistry.Register(axisName, rs485Ip, (byte)settings.DriverId);

                    var modbusClient = _modbusRegistry.GetModbusClient(axisName);
                    var modbusLock = _modbusRegistry.GetModbusLock(axisName);
                    if (modbusClient != null && modbusLock != null)
                    {
                        var encoder = CreateEncoder(axisName, vm, modbusClient, modbusLock);
                        _axisManagers[axisName] = new AxisManager(axisName, vm.Underlying, vm, modbusClient, modbusLock, _proSimManager, _appLogger, encoder, _settingsService);
                    }

                    LogError($"[{axisName}] Encoder and torque control enabled");
                }
                catch (Exception ex)
                {
                    LogError($"[{axisName}] Failed to enable encoder: {ex.Message}");
                }
            }
            else
            {
                try
                {
                    DisposeEncoder(axisName);
                    _modbusRegistry.Unregister(axisName);

                    if (_axisManagers.TryGetValue(axisName, out var manager))
                    {
                        manager?.Dispose();
                        _axisManagers[axisName] = null;
                    }

                    LogError($"[{axisName}] Encoder and torque control disabled");
                }
                catch (Exception ex)
                {
                    LogError($"[{axisName}] Failed to disable encoder: {ex.Message}");
                }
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

            foreach (var manager in _axisManagers.Values)
            {
                try { manager?.Dispose(); } catch { /* exiting: keep stopping the others */ }
            }
            _axisManagers.Clear();

            foreach (var axisName in _axisEncoders.Keys.ToList())
                DisposeEncoder(axisName);

            try { _modbusRegistry?.Dispose(); } catch { /* exiting */ }
            _modbusRegistry = null;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
