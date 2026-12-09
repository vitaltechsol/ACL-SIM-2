using System.Windows;
using ACL_SIM_2.Services.Infrastructure;
using ACL_SIM_2.Services.Simulator;
using ACL_SIM_2.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace ACL_SIM_2
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        private ServiceProvider? _serviceProvider;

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
            services.AddSingleton<IAircraftManager, ProSimManager>();
            services.AddSingleton<ISettingsService>(sp => new JsonSettingsService(sp.GetRequiredService<IAppLogger>()));

            // Register ViewModels. Singleton: disposed with the container at exit (MainViewModel.Dispose stops the
            // axes, encoders and Modbus connections), before the ProSim connection it depends on.
            services.AddSingleton<MainViewModel>();
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            var mainWindow = new MainWindow();
            mainWindow.DataContext = _serviceProvider?.GetService<MainViewModel>();
            mainWindow.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _serviceProvider?.Dispose();
            base.OnExit(e);
        }
    }

}
