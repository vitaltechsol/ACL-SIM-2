using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;

namespace ACL_SIM_2.Tests;

/// <summary>
/// One motor, one centering run: Center All could start a second one while the motor steps after calibration Done still
/// ran, and both sent moves to the same drive. The first run waits in its torque ramp here (no drive).
/// </summary>
public sealed class CenteringRunTests : IDisposable
{
    private readonly Axis _axis = new("Roll", new AxisSettings
    {
        FullLeftPosition = -2000, FullRightPosition = 2000, MovingTorquePercentage = 50,
        SendPositionToSimulator = true, MotorStopsMeasured = true, RS485Ip = "",
    });
    private readonly AxisManager _manager;
    private readonly CancellationTokenSource _cancel = new();

    public CenteringRunTests()
        => _manager = new AxisManager("Roll", _axis, observer: null, modbusClient: null, modbusLock: null, simulator: null, logger: null)
        {
            CenteringTorqueRampMs = 60_000,
        };

    public void Dispose()
    {
        _cancel.Cancel();
        _manager.Dispose();
        _cancel.Dispose();
    }

    private static Task<bool> Soon(Task<bool> run) => run.WaitAsync(TimeSpan.FromSeconds(10));

    [Fact]
    public async Task ASecondRun_IsRefused_AndTheFirstGoesOn()
    {
        var first = _manager.FindMovingTorqueAsync(_ => { }, _cancel.Token);
        Assert.True(_manager.IsCenteringActive);
        var trialTorque = _axis.Settings.MovingTorquePercentage;
        Assert.NotEqual(50, trialTorque);

        var log = new List<string>();
        Assert.False(await Soon(_manager.CenterAsync(() => 512.0, log.Add)));
        Assert.Contains("already centering", Assert.Single(log));
        Assert.False(await Soon(_manager.FindMovingTorqueAsync(log.Add)));

        Assert.False(first.IsCompleted);
        Assert.True(_manager.IsCenteringActive);                              // not ended under the first run
        Assert.Equal(trialTorque, _axis.Settings.MovingTorquePercentage);     // nor its torque changed

        _cancel.Cancel();
        Assert.False(await Soon(first));
        Assert.False(_manager.IsCenteringActive);
        Assert.Equal(50, _axis.Settings.MovingTorquePercentage);
    }

    [Fact]
    public async Task OnceTheFirstHasEnded_AnotherRuns()
    {
        var first = _manager.CenterAsync(() => 512.0, _ => { }, _cancel.Token);
        _cancel.Cancel();
        await Soon(first);

        _manager.CenteringTorqueRampMs = 0;
        _axis.Settings.MovingTorquePercentage = 20;
        var log = new List<string>();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel(); // the first run's long ramp may still count: this one only has to start
        await Soon(_manager.CenterAsync(() => 512.0, log.Add, cancelled.Token));
        Assert.DoesNotContain(log, m => m.Contains("already centering"));
        Assert.Contains(log, m => m.Contains("Centering on the left hard stop"));
    }
}
