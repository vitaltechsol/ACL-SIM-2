using System.Windows;
using System.Windows.Input;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Infrastructure;

namespace ACL_SIM_2.ViewModels;

public class GlobalSettingsViewModel : ViewModelBase
{
    private readonly ISettingsService _settingsService;

    public GlobalSettingsViewModel(ISettingsService settingsService)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));

        // load existing or default
        var loaded = _settingsService.LoadGlobalSettings();
        Settings = loaded ?? new GlobalSettings();

        SaveCommand = new RelayCommand(_ => Save());
        CloseCommand = new RelayCommand(_ => CloseAction?.Invoke());
    }

    public GlobalSettings Settings { get; private set; }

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

    private void Save()
    {
        try
        {
            _settingsService.SaveGlobalSettings(Settings);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Global settings could not be saved: {ex.Message}", "Save", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        MessageBox.Show("Global settings saved.", "Save", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
