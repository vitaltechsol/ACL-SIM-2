using System.IO;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Infrastructure;
using ACL_SIM_2.ViewModels;

namespace ACL_SIM_2.Tests;

public class GlobalSettingsViewModelTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "acl-sim-2-tests", Guid.NewGuid().ToString("N"));
    private readonly JsonSettingsService _service;
    private readonly List<string> _messages = new();
    private int _closed;

    public GlobalSettingsViewModelTests()
    {
        _service = new JsonSettingsService(_folder);
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private GlobalSettingsViewModel NewViewModel(SimulatorKind running)
    {
        var vm = new GlobalSettingsViewModel(_service, running);
        vm.ShowMessage = (text, _) => _messages.Add(text);
        vm.CloseAction = () => _closed++;
        return vm;
    }

    [Fact]
    public void Save_WithAnotherSimulator_SavesClosesTheWindowAndAsksForARestart()
    {
        var vm = NewViewModel(SimulatorKind.ProSim);
        vm.Simulator = SimulatorKind.MsfsPmdg;

        vm.SaveCommand.Execute(null);

        Assert.Equal(SimulatorKind.MsfsPmdg, _service.LoadGlobalSettings()!.Simulator);
        Assert.True(vm.RestartRequested);
        Assert.Equal(1, _closed);
        Assert.Contains("restarts now to use MSFS + PMDG 737", Assert.Single(_messages));
    }

    [Fact]
    public void Save_WithTheRunningSimulator_SavesAndStaysOpen()
    {
        var vm = NewViewModel(SimulatorKind.ProSim);
        vm.ProsimIp = "10.0.0.5";

        vm.SaveCommand.Execute(null);

        Assert.Equal("10.0.0.5", _service.LoadGlobalSettings()!.ProsimIp);
        Assert.False(vm.RestartRequested);
        Assert.Equal(0, _closed);
        Assert.Equal("Global settings saved.", Assert.Single(_messages));
    }

    [Fact]
    public void Save_BackToTheRunningSimulator_NeedsNoRestart()
    {
        // The file names another simulator than the one running (a restart that did not happen): choosing the
        // running one again just saves.
        _service.SaveGlobalSettings(new GlobalSettings { Simulator = SimulatorKind.MsfsPmdg });
        var vm = NewViewModel(SimulatorKind.ProSim);
        vm.Simulator = SimulatorKind.ProSim;

        vm.SaveCommand.Execute(null);

        Assert.Equal(SimulatorKind.ProSim, _service.LoadGlobalSettings()!.Simulator);
        Assert.False(vm.RestartRequested);
        Assert.Equal(0, _closed);
    }
}
