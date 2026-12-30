using System.IO;
using System.Runtime.InteropServices;
using ACL_SIM_2.Services.Updates;

namespace ACL_SIM_2.Tests;

public class UpdateInstallerTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "acl-sim-2-tests", Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = new();

    public void Dispose()
    {
        foreach (var file in Directory.GetFiles(_folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private string Put(string folder, string file, string text)
    {
        var path = Path.Combine(_folder, folder, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string AppFolder => Path.Combine(_folder, "app");
    private string Work => Updater.WorkFolder(AppFolder);
    private const string New = "app\\ACL-SIM-2_update\\package";
    private const string Old = "app\\ACL-SIM-2_update\\old";

    private string Installed(string file) => File.ReadAllText(Path.Combine(AppFolder, file));

    private void Install(double timeoutSeconds = 0.3) => UpdateInstaller.Install(AppFolder, _log.Add, TimeSpan.FromSeconds(timeoutSeconds));

    [Fact]
    public async Task Install_ReplacesTheApp_AndTheNextStartCleansUp()
    {
        string[] app = ["ACL-SIM-2.exe", "ACL-SIM-2.dll", "MANUAL.md", "de\\x.dll"];
        foreach (var file in app)
        {
            Put("app", file, "old");
            Put(New, file, "new");
        }
        Put("app", "SimConnect.cfg", "old");
        Put(New, "added\\new.dll", "new");
        File.SetAttributes(Path.Combine(AppFolder, "MANUAL.md"), FileAttributes.ReadOnly);

        Install();

        Assert.All(app, file => Assert.Equal("new", Installed(file)));
        Assert.Equal("new", Installed("added\\new.dll"));
        Assert.Equal("old", Installed("SimConnect.cfg"));

        _log.Clear();
        UpdateInstaller.AfterStart(AppFolder, "9.0.0", _log.Add, () => false);
        await UpdateInstaller.CleanUp;
        Assert.Equal("Updated to version 9.0.0", Assert.Single(_log));
        Assert.False(Directory.Exists(Work));
    }

    /// <summary>What the installer relies on: the files of a running program can be renamed.</summary>
    [Fact]
    public void Install_ReplacesALoadedDll()
    {
        var dll = Path.Combine(AppFolder, "ACL-SIM-2.dll");
        Directory.CreateDirectory(AppFolder);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "SimConnect.dll"), dll);
        Put(New, "ACL-SIM-2.exe", "new");
        Put(New, "ACL-SIM-2.dll", "new");
        var loaded = NativeLibrary.Load(dll);
        try
        {
            Assert.ThrowsAny<Exception>(() => File.WriteAllText(dll, "overwritten"));
            Install();
            Assert.Equal("new", Installed("ACL-SIM-2.dll"));
        }
        finally
        {
            NativeLibrary.Free(loaded);
        }
    }

    [Fact]
    public void Install_WithAFileInUse_PutsTheOldVersionBack()
    {
        string[] files = ["ACL-SIM-2.exe", "a.dll", "z.dll"];
        foreach (var file in files)
        {
            Put("app", file, $"old {file}");
            Put(New, file, "new");
        }
        Put(New, "b-added.dll", "new");

        using (new FileStream(Path.Combine(AppFolder, "z.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var ex = Assert.Throws<UpdateException>(() => Install());
            Assert.Contains("z.dll could not be replaced", ex.Message);
            Assert.Contains("The version you had was put back", ex.Message);
        }
        Assert.All(files, file => Assert.Equal($"old {file}", Installed(file)));
        Assert.False(File.Exists(Path.Combine(AppFolder, "b-added.dll")));
        Assert.False(Directory.Exists(Work));
    }

    [Fact]
    public async Task Install_WaitsForAFileInUseForAMoment()
    {
        var hold = new FileStream(Put("app", "a.dll", "old"), FileMode.Open, FileAccess.Read, FileShare.Read);
        Put(New, "ACL-SIM-2.exe", "new");
        Put(New, "a.dll", "new");
        var release = Task.Run(async () => { await Task.Delay(500); hold.Dispose(); });

        Install(timeoutSeconds: 30);

        await release;
        Assert.Equal("new", Installed("a.dll"));
    }

    [Fact]
    public void Run_WithoutADownload_ChangesNothing_AndWritesTheLog()
    {
        Put("app", "ACL-SIM-2.exe", "old");
        var logs = Path.Combine(_folder, "logs");

        Assert.Contains("downloaded files are gone", UpdateInstaller.Run(AppFolder, logs));

        Assert.Equal("old", Installed("ACL-SIM-2.exe"));
        Assert.Contains("Failed", File.ReadAllText(Path.Combine(logs, "update.log")));
    }

    [Fact]
    public void AnInterruptedUpdate_KeepsTheOldFiles()
    {
        Put(Old, "ACL-SIM-2.exe", "old");
        Put(New, "a.dll", "new");

        UpdateInstaller.AfterStart(AppFolder, "9.0.0", _log.Add);

        Assert.Contains("interrupted", Assert.Single(_log));
        Assert.True(File.Exists(Path.Combine(UpdateInstaller.OldFolder(Work), "ACL-SIM-2.exe")));
    }

    [Fact]
    public async Task CleanUp_WaitsForAnotherCopyOfTheApp()
    {
        Put(New, "a.dll", "new"); // its download, not installed yet
        var asked = 0;

        await UpdateInstaller.CleanUpAsync(Work, () => { asked++; return true; }, TimeSpan.Zero);
        Assert.Equal(20, asked);
        Assert.True(Directory.Exists(Work));

        await UpdateInstaller.CleanUpAsync(Work, () => false, TimeSpan.Zero);
        Assert.False(Directory.Exists(Work));
    }
}
