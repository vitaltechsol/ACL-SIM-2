using ACL_SIM_2.Models;

namespace ACL_SIM_2.Services.Infrastructure
{
    /// <summary>Loads and saves the per-axis and global settings.</summary>
    public interface ISettingsService
    {
        /// <summary>The saved settings of <paramref name="axisName"/>, or null when none are saved or the file cannot be read.</summary>
        AxisSettings? LoadAxisSettings(string axisName);

        void SaveAxisSettings(string axisName, AxisSettings settings);

        /// <summary>The saved global settings, or null when none are saved or the file cannot be read.</summary>
        GlobalSettings? LoadGlobalSettings();

        void SaveGlobalSettings(GlobalSettings settings);
    }
}
