using System.IO;
using System.Text.Json;
using ACL_SIM_2.Models;

namespace ACL_SIM_2.Services.Infrastructure;

/// <summary>
/// Settings as JSON files: <c>axis-&lt;axis&gt;-settings.json</c> and <c>global-settings.json</c> in
/// <c>%APPDATA%\ACL-SIM-2</c> (or the folder given, for tests).
/// </summary>
public sealed class JsonSettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    private readonly string _folder;
    private readonly IAppLogger? _logger;

    public JsonSettingsService(IAppLogger? logger = null) : this(DefaultFolder, logger) { }

    public JsonSettingsService(string folder, IAppLogger? logger = null)
    {
        _folder = folder ?? throw new ArgumentNullException(nameof(folder));
        _logger = logger;
    }

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ACL-SIM-2");

    public AxisSettings? LoadAxisSettings(string axisName) => Load<AxisSettings>(AxisFile(axisName));

    public void SaveAxisSettings(string axisName, AxisSettings settings) => Save(AxisFile(axisName), settings);

    public GlobalSettings? LoadGlobalSettings() => Load<GlobalSettings>(GlobalFile);

    public void SaveGlobalSettings(GlobalSettings settings) => Save(GlobalFile, settings);

    public void UpdateGlobalSettings(Action<GlobalSettings> change)
    {
        var settings = LoadGlobalSettings();
        if (settings == null && File.Exists(GlobalFile))
            throw new IOException($"{GlobalFile} cannot be read, so it was left as it is (Save in Settings replaces it)");
        settings ??= new GlobalSettings();
        change(settings);
        SaveGlobalSettings(settings);
    }

    private string AxisFile(string axisName) => Path.Combine(_folder, $"axis-{axisName}-settings.json");

    private string GlobalFile => Path.Combine(_folder, "global-settings.json");

    private T? Load<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path));
        }
        catch (Exception ex)
        {
            // The caller falls back to defaults, and the next save overwrites the file: say so.
            _logger?.Log($"[Settings] Could not read {path}, using defaults: {ex.Message}");
            return null;
        }
    }

    private void Save<T>(string path, T settings)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(path, JsonSerializer.Serialize(settings, WriteOptions));
    }
}
