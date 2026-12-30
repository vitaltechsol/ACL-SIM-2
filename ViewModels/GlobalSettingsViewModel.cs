using System.Windows;
using System.Windows.Input;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Infrastructure;
using ACL_SIM_2.Services.Updates;

namespace ACL_SIM_2.ViewModels;

public class GlobalSettingsViewModel : ViewModelBase
{
    private readonly ISettingsService _settingsService;
    /// <summary>The simulator this run connects to: saving another one needs a restart.</summary>
    private readonly SimulatorKind _runningSimulator;

    public GlobalSettingsViewModel(ISettingsService settingsService, SimulatorKind runningSimulator, IAppLogger? logger = null)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _runningSimulator = runningSimulator;

        // load existing or default
        var loaded = _settingsService.LoadGlobalSettings();
        Settings = loaded ?? new GlobalSettings();

        Updates = new UpdateViewModel(new Updater(), logger) { InstallRequested = () => CloseAction?.Invoke() };
        SaveCommand = new RelayCommand(_ => Save());
        CloseCommand = new RelayCommand(_ => CloseAction?.Invoke());
    }

    public GlobalSettings Settings { get; private set; }

    /// <summary>"Check for updates". With one ready to install the window closes, and the app must too.</summary>
    public UpdateViewModel Updates { get; }

    /// <summary>The choices for <see cref="Simulator"/>, as shown.</summary>
    public IReadOnlyList<KeyValuePair<SimulatorKind, string>> SimulatorChoices { get; } =
    [
        new(SimulatorKind.ProSim, "ProSim-AR 737"),
        new(SimulatorKind.MsfsPmdg, "MSFS + PMDG 737"),
    ];

    public SimulatorKind Simulator
    {
        get => Settings.Simulator;
        set
        {
            if (SetProperty(Settings.Simulator, value, v => Settings.Simulator = v))
            {
                OnPropertyChanged(nameof(IsProSim));
                OnPropertyChanged(nameof(IsMsfs));
            }
        }
    }

    public bool IsProSim => Settings.Simulator == SimulatorKind.ProSim;
    public bool IsMsfs => Settings.Simulator == SimulatorKind.MsfsPmdg;

    public string MsfsHost
    {
        get => Settings.MsfsHost;
        set => SetProperty(Settings.MsfsHost, value, v => Settings.MsfsHost = v);
    }

    public int MsfsPort
    {
        get => Settings.MsfsPort;
        set => SetProperty(Settings.MsfsPort, value, v => Settings.MsfsPort = v);
    }

    public string ProsimIp
    {
        get => Settings.ProsimIp;
        set => SetProperty(Settings.ProsimIp, value, v => Settings.ProsimIp = v);
    }

    public bool AutoConnectProsim
    {
        get => Settings.AutoConnectProsim;
        set => SetProperty(Settings.AutoConnectProsim, value, v => Settings.AutoConnectProsim = v);
    }

    public bool AutoCenterOnStartup
    {
        get => Settings.AutoCenterOnStartup;
        set => SetProperty(Settings.AutoCenterOnStartup, value, v => Settings.AutoCenterOnStartup = v);
    }

    public bool RecordTraces
    {
        get => Settings.RecordTraces;
        set => SetProperty(Settings.RecordTraces, value, v => Settings.RecordTraces = v);
    }

    public ICommand SaveCommand { get; }
    public ICommand CloseCommand { get; }

    public Action? CloseAction { get; set; }

    /// <summary>
    /// Save stored another simulator than the one running: the window has closed and the app must restart
    /// (the simulator is chosen once, at startup).
    /// </summary>
    public bool RestartRequested { get; private set; }

    /// <summary>Shows a message to the user (a message box; replaced in tests).</summary>
    internal Action<string, MessageBoxImage> ShowMessage { get; set; } =
        (text, image) => MessageBox.Show(text, "Save", MessageBoxButton.OK, image);

    private void Save()
    {
        try
        {
            _settingsService.SaveGlobalSettings(Settings);
        }
        catch (Exception ex)
        {
            ShowMessage($"Global settings could not be saved: {ex.Message}", MessageBoxImage.Error);
            return;
        }

        if (Settings.Simulator == _runningSimulator)
        {
            ShowMessage("Global settings saved.", MessageBoxImage.Information);
            return;
        }

        var simulatorName = SimulatorChoices.First(c => c.Key == Settings.Simulator).Value;
        ShowMessage($"Global settings saved. ACL-SIM restarts now to use {simulatorName}. Center the axes again after it.",
            MessageBoxImage.Information);
        RestartRequested = true;
        CloseAction?.Invoke();
    }
}
