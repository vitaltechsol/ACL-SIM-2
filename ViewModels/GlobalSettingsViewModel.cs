using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Infrastructure;

namespace ACL_SIM_2.ViewModels
{
    public class GlobalSettingsViewModel : INotifyPropertyChanged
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

        public string ProsimIp
        {
            get => Settings.ProsimIp;
            set
            {
                if (Settings.ProsimIp == value) return;
                Settings.ProsimIp = value;
                OnPropertyChanged(nameof(ProsimIp));
            }
        }

        public bool AutoConnectProsim
        {
            get => Settings.AutoConnectProsim;
            set
            {
                if (Settings.AutoConnectProsim == value) return;
                Settings.AutoConnectProsim = value;
                OnPropertyChanged(nameof(AutoConnectProsim));
            }
        }

        public bool AutoCenterOnStartup
        {
            get => Settings.AutoCenterOnStartup;
            set
            {
                if (Settings.AutoCenterOnStartup == value) return;
                Settings.AutoCenterOnStartup = value;
                OnPropertyChanged(nameof(AutoCenterOnStartup));
            }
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

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
