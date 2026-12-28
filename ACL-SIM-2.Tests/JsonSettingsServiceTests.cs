using System.IO;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Infrastructure;

namespace ACL_SIM_2.Tests;

public class JsonSettingsServiceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "acl-sim-2-tests", Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = new();
    private readonly JsonSettingsService _service;

    public JsonSettingsServiceTests()
    {
        _service = new JsonSettingsService(_folder, new ListLogger(_log));
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void AxisSettings_SaveThenLoad_RoundTrips()
    {
        var saved = new AxisSettings { DriverId = 3, FullLeftPosition = -12000, FullRightPosition = 11500, MinTorquePercent = 7, Enabled = false };

        _service.SaveAxisSettings("Rudder", saved);
        var loaded = _service.LoadAxisSettings("Rudder");

        Assert.NotNull(loaded);
        Assert.Equal(3, loaded!.DriverId);
        Assert.Equal(-12000, loaded.FullLeftPosition);
        Assert.Equal(11500, loaded.FullRightPosition);
        Assert.Equal(7, loaded.MinTorquePercent);
        Assert.False(loaded.Enabled);
        Assert.True(File.Exists(Path.Combine(_folder, "axis-Rudder-settings.json")));
    }

    [Fact]
    public void GlobalSettings_SaveThenLoad_RoundTrips()
    {
        _service.SaveGlobalSettings(new GlobalSettings { ProsimIp = "10.0.0.5", AutoConnectProsim = true, AutoCenterOnStartup = true });
        var loaded = _service.LoadGlobalSettings();

        Assert.NotNull(loaded);
        Assert.Equal("10.0.0.5", loaded!.ProsimIp);
        Assert.True(loaded.AutoConnectProsim);
        Assert.True(loaded.AutoCenterOnStartup);
    }

    [Fact]
    public void UpdateGlobalSettings_KeepsTheOtherSettings()
    {
        _service.SaveGlobalSettings(new GlobalSettings { ProsimIp = "10.0.0.5" });
        _service.UpdateGlobalSettings(g => g.RudderSteeringLimit.Enabled = true);
        var loaded = _service.LoadGlobalSettings()!;
        Assert.Equal("10.0.0.5", loaded.ProsimIp);
        Assert.True(loaded.RudderSteeringLimit.Enabled);
    }

    [Fact]
    public void UpdateGlobalSettings_WithoutAFile_CreatesIt()
    {
        _service.UpdateGlobalSettings(g => g.RudderSteeringLimit.Enabled = true);
        Assert.True(_service.LoadGlobalSettings()!.RudderSteeringLimit.Enabled);
    }

    [Fact]
    public void UpdateGlobalSettings_NeverReplacesAFileItCannotRead()
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "global-settings.json");
        File.WriteAllText(path, "{ \"ProsimIp\": \"10.0.0.5\", damaged");
        Assert.Throws<IOException>(() => _service.UpdateGlobalSettings(g => g.RudderSteeringLimit.Enabled = true));
        Assert.Contains("10.0.0.5", File.ReadAllText(path));
    }

    [Fact]
    public void GlobalSettings_Simulator_SavedByName_AndRoundTrips()
    {
        _service.SaveGlobalSettings(new GlobalSettings { Simulator = SimulatorKind.MsfsPmdg, MsfsHost = "192.168.1.142", MsfsPort = 501 });

        Assert.Contains("\"MsfsPmdg\"", File.ReadAllText(Path.Combine(_folder, "global-settings.json")));
        var loaded = _service.LoadGlobalSettings()!;
        Assert.Equal(SimulatorKind.MsfsPmdg, loaded.Simulator);
        Assert.Equal("192.168.1.142", loaded.MsfsHost);
        Assert.Equal(501, loaded.MsfsPort);
    }

    [Fact]
    public void GlobalSettings_FromBeforeMsfsSupport_LoadAsProSim()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "global-settings.json"), """{ "ProsimIp": "10.0.0.5", "AutoConnectProsim": true }""");

        var loaded = _service.LoadGlobalSettings()!;
        Assert.Equal(SimulatorKind.ProSim, loaded.Simulator);
        Assert.Equal("10.0.0.5", loaded.AddressFor(loaded.Simulator));
    }

    [Fact]
    public void Load_NothingSaved_ReturnsNullWithoutLogging()
    {
        Assert.Null(_service.LoadAxisSettings("Pitch"));
        Assert.Null(_service.LoadGlobalSettings());
        Assert.Empty(_log);
    }

    [Fact]
    public void Load_CorruptFile_ReturnsNullAndLogs()
    {
        // The app then starts the axis from defaults and the next save overwrites the file: that must be visible.
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "axis-Roll-settings.json"), "{ not json");

        Assert.Null(_service.LoadAxisSettings("Roll"));
        var line = Assert.Single(_log);
        Assert.Contains("axis-Roll-settings.json", line);
        Assert.Contains("using defaults", line);
    }

    private sealed class ListLogger(List<string> lines) : IAppLogger
    {
        public void Log(string message) => lines.Add(message);
    }
}
