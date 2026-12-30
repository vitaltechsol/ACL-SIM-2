using System.Collections.Concurrent;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Infrastructure;
using ACL_SIM_2.ViewModels;

namespace ACL_SIM_2.Tests;

/// <summary>
/// Calibration Done in the setup window: what is saved when, which axis manager runs the motor, and stopping it. No drive:
/// the motor steps end at "servo unavailable", or wait in their torque ramp when it is long.
/// </summary>
public sealed class AxisSetupViewModelTests : IDisposable
{
    private readonly FakeSettings _files = new();
    private readonly FakeLog _log = new();
    private readonly Axis _axis;
    private readonly AxisViewModel _axisVm;
    private readonly List<AxisManager> _managers = new();

    public AxisSetupViewModelTests()
    {
        var settings = AxisSettings.ForNewSystem(2);
        settings.MovingTorquePercentage = 50;
        _files.SaveAxisSettings("Roll", settings);
        _axis = new Axis("Roll", settings);
        _axisVm = new AxisViewModel(_axis);
    }

    public void Dispose() => _managers.ForEach(m => m.Dispose());

    private AxisManager NewManager(int rampMs = 0)
    {
        var manager = new AxisManager("Roll", _axis, observer: null, modbusClient: null, modbusLock: null, simulator: null, _log)
        {
            CenteringTorqueRampMs = rampMs,
        };
        _managers.Add(manager);
        return manager;
    }

    private AxisSetupViewModel Open(Func<AxisManager?> manager) => new(_axisVm, _files, _log, manager);

    /// <summary>The steps up to where Done is offered: ends at -3000 / 4000, control back at center.</summary>
    private void CalibrateUpToDone(AxisSetupViewModel vm)
    {
        vm.ToggleCalibrateCommand.Execute(null);
        _axisVm.EncoderPosition = 0;
        vm.SetCenterCommand.Execute(null);
        _axisVm.EncoderPosition = -3000;
        vm.SetFullLeftCommand.Execute(null);
        _axisVm.EncoderPosition = 4000;
        vm.SetFullRightCommand.Execute(null);
        _axisVm.EncoderPosition = 0;
        Assert.True(vm.ToggleCalibrateCommand.CanExecute(null), "Done is not offered");
    }

    private static async Task<bool> WaitForAsync(Func<bool> condition, int timeoutMs = 10_000)
    {
        var end = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < end)
        {
            if (condition()) return true;
            await Task.Delay(10);
        }
        return condition();
    }

    private void AssertCalibrated(AxisSettings s)
    {
        Assert.True(s.Calibrated);
        Assert.Equal(-3000, s.FullLeftPosition);
        Assert.Equal(4000, s.FullRightPosition);
    }

    [Fact]
    public void ClosingTheWindowRightAfterDone_KeepsTheCalibration()
    {
        // As on the UI thread: what follows an await runs only after the window has closed.
        var ui = new QueuedContext();
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            var manager = NewManager();
            var vm = Open(() => manager);
            CalibrateUpToDone(vm);

            vm.ToggleCalibrateCommand.Execute(null); // Done
            vm.Cleanup();
            AssertCalibrated(_axis.Settings);
            AssertCalibrated(_files.Axis("Roll"));

            Assert.True(ui.RunUntil(() => _log.Contains("Moving torque NOT found") && !_axisVm.IsCentering), _log.Text);
            AssertCalibrated(_axis.Settings);
            AssertCalibrated(_files.Axis("Roll"));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }
    }

    [Fact]
    public async Task ConnectedWhileTheWindowIsOpen_DoneRunsTheMotorStepsOnTheNewManager()
    {
        // A first setup: no manager until the RS485 IP is entered in this window.
        AxisManager? manager = null;
        var vm = Open(() => manager);
        manager = NewManager();
        CalibrateUpToDone(vm);

        vm.ToggleCalibrateCommand.Execute(null);

        Assert.True(await WaitForAsync(() => _log.Contains("Finding the moving torque")), _log.Text);
        Assert.True(await WaitForAsync(() => !_axisVm.IsCentering));
    }

    [Fact]
    public async Task NotConnected_DoneSavesTheCalibration_AndMovesNothing()
    {
        var vm = Open(() => null);
        CalibrateUpToDone(vm);
        vm.ToggleCalibrateCommand.Execute(null);

        Assert.True(await WaitForAsync(() => vm.ToastMessage.Contains("not connected")), vm.ToastMessage);
        AssertCalibrated(_files.Axis("Roll"));
        Assert.False(_axisVm.IsCentering);
    }

    [Fact]
    public async Task CancelFromTheMainWindow_StopsTheMotorSteps_AlsoWithTheWindowClosed()
    {
        var manager = NewManager(rampMs: 60_000);
        var vm = Open(() => manager);
        CalibrateUpToDone(vm);
        Assert.False(_axisVm.CancelCenteringRun()); // nothing runs yet

        vm.ToggleCalibrateCommand.Execute(null);
        Assert.True(await WaitForAsync(() => _log.Contains("Finding the moving torque")), _log.Text);
        vm.Cleanup();
        Assert.True(_axisVm.IsCentering);
        Assert.False(vm.ToggleCalibrateCommand.CanExecute(null));

        Assert.True(_axisVm.CancelCenteringRun());

        Assert.True(await WaitForAsync(() => !_axisVm.IsCentering), "still running");
        Assert.Null(_axisVm.CenteringRun);
        Assert.False(manager.IsCenteringActive);
        Assert.False(_axis.MotorIsMoving);
        Assert.Equal(50, _axis.Settings.MovingTorquePercentage);
        Assert.DoesNotContain("Finding the stops", _log.Text); // the next motor step did not start
    }

    [Fact]
    public void OpenedWhileTheMotorSearchesItsTorque_KeepsTheTorqueBeingTried()
    {
        _axisVm.IsCentering = true;
        _axis.Settings.MovingTorquePercentage = 8; // the file says 50
        var seen = new ConcurrentQueue<double>();
        _files.Loading = () => seen.Enqueue(_axis.Settings.MovingTorquePercentage);

        _ = Open(() => null);

        Assert.Single(seen); // the file was read
        Assert.Equal(8, _axis.Settings.MovingTorquePercentage);
    }

    [Fact]
    public async Task TheStatusLights_AreNotified_WithoutAnEncoderReading()
    {
        var lights = new ConcurrentQueue<(string? Name, bool On)>();
        _axisVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AxisViewModel.AutopilotOn)) lights.Enqueue((e.PropertyName, _axisVm.AutopilotOn));
            if (e.PropertyName == nameof(AxisViewModel.MotorIsMoving)) lights.Enqueue((e.PropertyName, _axisVm.MotorIsMoving));
        };
        var manager = NewManager();
        var vm = Open(() => manager);

        vm.IsPositionTestEnabled = true;
        Assert.Contains((nameof(AxisViewModel.MotorIsMoving), true), lights);
        vm.IsPositionTestEnabled = false;
        Assert.Equal((nameof(AxisViewModel.MotorIsMoving), false), lights.Last());

        lights.Clear();
        CalibrateUpToDone(vm);
        vm.ToggleCalibrateCommand.Execute(null);
        Assert.True(await WaitForAsync(() => lights.Contains((nameof(AxisViewModel.AutopilotOn), false)) && !_axisVm.IsCentering));
        Assert.Contains((nameof(AxisViewModel.AutopilotOn), true), lights);
        Assert.Contains((nameof(AxisViewModel.MotorIsMoving), true), lights);
        Assert.Contains((nameof(AxisViewModel.MotorIsMoving), false), lights);
    }

    [Fact]
    public void OpenedAtRest_LoadsTheSavedMovingTorque()
    {
        _axis.Settings.MovingTorquePercentage = 8;
        _ = Open(() => null);
        Assert.Equal(50, _axis.Settings.MovingTorquePercentage);
    }

    /// <summary>Continuations wait until they are run, as the UI thread's do.</summary>
    private sealed class QueuedContext : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Call, object? State)> _queue = new();
        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public bool RunUntil(Func<bool> done, int timeoutMs = 10_000)
        {
            var end = Environment.TickCount64 + timeoutMs;
            while (Environment.TickCount64 < end)
            {
                if (done()) return true;
                if (_queue.TryTake(out var item, 20)) item.Call(item.State);
            }
            return done();
        }
    }

    private sealed class FakeSettings : ISettingsService
    {
        private readonly ConcurrentDictionary<string, AxisSettings> _axes = new();
        public Action? Loading { get; set; }
        public AxisSettings Axis(string name) => _axes[name];

        public AxisSettings? LoadAxisSettings(string axisName)
        {
            Loading?.Invoke();
            return _axes.GetValueOrDefault(axisName)?.Clone();
        }

        public void SaveAxisSettings(string axisName, AxisSettings settings) => _axes[axisName] = settings.Clone();
        public GlobalSettings? LoadGlobalSettings() => null;
        public void SaveGlobalSettings(GlobalSettings settings) { }
        public void UpdateGlobalSettings(Action<GlobalSettings> change) { }
    }

    private sealed class FakeLog : IAppLogger
    {
        private readonly ConcurrentQueue<string> _lines = new();
        public void Log(string message) => _lines.Enqueue(message);
        public bool Contains(string text) => _lines.Any(l => l.Contains(text));
        public string Text => string.Join("\n", _lines);
    }
}
