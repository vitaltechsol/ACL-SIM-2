using System.Diagnostics;
using System.Windows;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Infrastructure;
using ACL_SIM_2.Services.Simulator;
using ACL_SIM_2.Services.Updates;
using ACL_SIM_2.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace ACL_SIM_2;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private ServiceProvider? _serviceProvider;
    /// <summary>Start the app again once this run has shut down (<see cref="Restart"/>).</summary>
    private bool _restartOnExit;
    /// <summary>Install the downloaded update once this run has shut down (<see cref="InstallUpdate"/>).</summary>
    private bool _installOnExit;

    public App()
    {
        var services = new ServiceCollection();
        ConfigureServices(services);
        _serviceProvider = services.BuildServiceProvider();
    }

    private void ConfigureServices(IServiceCollection services)
    {
        // Register services as singletons
        services.AddSingleton<IAppLogger, AppLogger>();
        services.AddSingleton<ISettingsService>(sp => new JsonSettingsService(sp.GetRequiredService<IAppLogger>()));
        // The simulator chosen in Settings (saving another one there restarts the app: Restart).
        services.AddSingleton<IAircraftManager>(sp =>
        {
            var logger = sp.GetRequiredService<IAppLogger>();
            var simulator = sp.GetRequiredService<ISettingsService>().LoadGlobalSettings()?.Simulator ?? SimulatorKind.ProSim;
            return simulator == SimulatorKind.MsfsPmdg ? new MsfsPmdgManager(logger) : new ProSimManager(logger);
        });

        // Limit max angle: a SimConnect connection of its own, with either simulator.
        services.AddSingleton<NoseWheelLimiter>();

        // Register ViewModels. Singleton: disposed with the container at exit (MainViewModel.Dispose stops the
        // axes, encoders and Modbus connections), before the ProSim connection it depends on.
        services.AddSingleton<MainViewModel>();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var mainWindow = new MainWindow();
        var mainViewModel = _serviceProvider?.GetService<MainViewModel>();
        if (mainViewModel != null)
        {
            mainViewModel.RestartApp = Restart;
            mainViewModel.InstallUpdate = InstallUpdate;
            UpdateInstaller.AfterStart(AppContext.BaseDirectory, AppVersion.Text, mainViewModel.LogError);
        }
        mainWindow.DataContext = mainViewModel;
        mainWindow.Show();
    }

    /// <summary>Closes the app as usual, then starts it again (Settings: another simulator was saved).</summary>
    private void Restart()
    {
        _restartOnExit = true;
        Shutdown();
    }

    /// <summary>Closes the app as usual, installs the downloaded update, then starts it again.</summary>
    private void InstallUpdate()
    {
        _installOnExit = true;
        Restart();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _serviceProvider?.Dispose();
        // Only now: the drives are stopped, and nothing of the app is needed any more that is not loaded yet.
        if (_installOnExit && UpdateInstaller.Run(AppContext.BaseDirectory, FileLog.DefaultFolder) is { } problem)
            MessageBox.Show(problem, "ACL-SIM update", MessageBoxButton.OK, MessageBoxImage.Warning);
        // Only now: the new run connects to the same drives, which this one has just stopped and disconnected from.
        if (_restartOnExit) StartNewInstance();
        base.OnExit(e);
    }

    private static void StartNewInstance()
    {
        try
        {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("the path of ACL-SIM is not known");
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })?.Dispose();
        }
        catch (Exception ex)
        {
            // The log window and the log file are closed by now: a message box is all that is left to say it.
            MessageBox.Show($"ACL-SIM could not restart: {ex.Message}\nStart it again by hand.", "ACL-SIM",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
