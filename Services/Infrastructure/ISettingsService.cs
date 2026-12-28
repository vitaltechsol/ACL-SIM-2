using ACL_SIM_2.Models;

namespace ACL_SIM_2.Services.Infrastructure;

/// <summary>Loads and saves the per-axis and global settings.</summary>
public interface ISettingsService
{
    /// <summary>The saved settings of <paramref name="axisName"/>, or null when none are saved or the file cannot be read.</summary>
    AxisSettings? LoadAxisSettings(string axisName);

    void SaveAxisSettings(string axisName, AxisSettings settings);

    /// <summary>The saved global settings, or null when none are saved or the file cannot be read.</summary>
    GlobalSettings? LoadGlobalSettings();

    void SaveGlobalSettings(GlobalSettings settings);

    /// <summary>
    /// Changes some of the saved global settings and keeps the others as they are in the file. Throws, and saves
    /// nothing, when there is a file that cannot be read: saving would replace all the others by defaults.
    /// </summary>
    void UpdateGlobalSettings(Action<GlobalSettings> change);
}
