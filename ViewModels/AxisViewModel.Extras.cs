using System.ComponentModel;

namespace ACL_SIM_2.ViewModels
{
    public partial class AxisViewModel
    {
        private bool _enabled = true;

        /// <summary>Axis enabled (main window checkbox). Saved by <see cref="MainViewModel"/>, which also starts / stops the drive.</summary>
        public bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                _axis.Settings.Enabled = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Enabled)));
            }
        }
    }
}
