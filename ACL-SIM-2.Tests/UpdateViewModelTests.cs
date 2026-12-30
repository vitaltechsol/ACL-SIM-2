using System.IO;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Infrastructure;
using ACL_SIM_2.Services.Updates;
using ACL_SIM_2.ViewModels;

namespace ACL_SIM_2.Tests;

public class UpdateViewModelTests : IDisposable
{
    private readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "acl-sim-2-tests", Guid.NewGuid().ToString("N"))).FullName;
    private readonly FakeGitHub _gitHub = new();
    private readonly List<string> _questions = new();
    private bool _answer = true;
    private int _installRequests;

    public void Dispose() => Updater.DeleteFolder(_folder);

    private UpdateViewModel NewViewModel() => new(new Updater(_gitHub))
    {
        AppFolder = _folder,
        Ask = text => { _questions.Add(text); return _answer; },
        InstallRequested = () => _installRequests++,
    };

    [Fact]
    public async Task UpToDate_AsksNothing()
    {
        foreach (var tag in new[] { $"v{AppVersion.Text}", "v0.9.0" })
        {
            _gitHub.Json = FakeGitHub.Release(tag);
            var vm = NewViewModel();
            await vm.CheckAsync();
            Assert.Equal($"You have the latest version ({AppVersion.Text}).", vm.Status);
            Assert.True(vm.CanCheck);
        }
        Assert.Empty(_questions);
    }

    [Fact]
    public async Task No_DownloadsNothing()
    {
        _gitHub.Json = FakeGitHub.Release("v99.1.2");
        _answer = false;
        var vm = NewViewModel();

        await vm.CheckAsync();

        var question = Assert.Single(_questions);
        Assert.Contains("99.1.2", question);
        Assert.Contains("New thing", question);
        Assert.Contains("Not in flight", question);
        Assert.Single(_gitHub.Requests);
        Assert.False(vm.ReadyToInstall);
        Assert.True(vm.CanCheck);
    }

    [Fact]
    public async Task Yes_WithAWrongZip_ShowsWhyAndInstallsNothing()
    {
        _gitHub.Zip = FakeGitHub.AppZip(); // the release says 99.1.2, the app in it this version
        _gitHub.Json = FakeGitHub.Release("v99.1.2", _gitHub.Zip.Length);
        var vm = NewViewModel();

        await vm.CheckAsync();

        Assert.Equal(FakeGitHub.ZipUrl, _gitHub.Requests.Last());
        Assert.Contains("not version 99.1.2", vm.Status);
        Assert.False(vm.ReadyToInstall);
        Assert.Equal(0, _installRequests);
        Assert.True(vm.CanCheck);
    }

    [Fact]
    public async Task ClosingTheWindow_StopsIt()
    {
        _gitHub.Json = FakeGitHub.Release("v99.1.2");
        var vm = NewViewModel();
        vm.Ask = _ => { vm.Cancel(); return true; };

        await vm.CheckAsync();

        Assert.Single(_gitHub.Requests);
        Assert.False(vm.ReadyToInstall);
    }

    [Fact]
    public void SettingsWindow_ClosesForAnUpdate()
    {
        var closed = 0;
        var vm = new GlobalSettingsViewModel(new JsonSettingsService(Path.Combine(Path.GetTempPath(), "acl-sim-2-tests", "none")), SimulatorKind.ProSim)
        {
            CloseAction = () => closed++,
        };
        vm.Updates.InstallRequested!();
        Assert.Equal(1, closed);
    }
}
