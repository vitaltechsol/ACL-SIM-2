using System.Collections.Concurrent;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.Tests;

/// <summary>
/// Autopilot off without hydraulic power: the return to trim waits for the power and Moving Torque is released. When the
/// return then runs, Moving Torque came back in one step.
/// </summary>
[Collection(RealTimeCollection.RealTime)]
public sealed class PostponedReturnTorqueTests : IDisposable
{
    private readonly ConcurrentQueue<double> _torques = new();
    private readonly ConcurrentQueue<AxisStateChange> _changes = new();
    private readonly Axis _axis = new("Pitch", new AxisSettings
    {
        FullLeftPosition = -1000, FullRightPosition = 1000,
        MinTorquePercent = 5, MaxTorquePercent = 30, MovingTorquePercentage = 90, HydraulicOffTorquePercent = 10, RS485Ip = "",
    });
    private readonly FakeSimulator _control;
    private readonly AxisManager _manager;

    public PostponedReturnTorqueTests()
    {
        (var simulator, _control) = FakeSimulator.Create();
        _manager = new AxisManager("Pitch", _axis, new Observer(_torques, _changes), modbusClient: null, modbusLock: null, simulator, logger: null);
        _manager.SetCenteredForTests(0);
    }

    public void Dispose() => _manager.Dispose();

    private static async Task<bool> WaitForAsync(Func<bool> condition, int timeoutMs = 10_000)
    {
        var end = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < end)
        {
            if (condition()) return true;
            await Task.Delay(5);
        }
        return condition();
    }

    [Fact]
    public async Task WhenThePowerComesBack_MovingTorqueIsRampedIn()
    {
        _control.Raise(nameof(IAircraftManager.OnPitchCmdChanged), new DataRefValueChangedEventArgs("", 1));
        var now = Environment.TickCount64;
        _axis.SetHydraulicPower(0.0, now, immediate: true);
        _axis.UpdateHydraulicsOn(now);
        Assert.False(_axis.HydraulicsOn);
        _control.Raise(nameof(IAircraftManager.OnPitchCmdChanged), new DataRefValueChangedEventArgs("", 0));
        Assert.True(await WaitForAsync(() => !_axis.MotorIsMoving), "the return was not skipped");
        Assert.Null(_manager.LastReturnResult);
        Assert.True(await WaitForAsync(() => _manager.AppliedTorqueDisplay < 11));
        _torques.Clear();
        _changes.Clear();

        _manager.RefreshHydraulics(); // the simulator's pressures: full power
        Assert.True(await WaitForAsync(() => _manager.LastReturnResult != null), "the postponed return never ran");
        Assert.True(await WaitForAsync(() => !_axis.MotorIsMoving));

        Assert.Equal(2, _changes.Count(c => c == AxisStateChange.MotorIsMoving)); // the status light: on, then off

        // Without a drive the return ends at once, so a ramp gets nowhere near Moving Torque.
        Assert.True(_torques.Max() < 45, "stepped: " + string.Join(", ", _torques.Select(t => t.ToString("F1"))));
    }

    private sealed class Observer(ConcurrentQueue<double> torques, ConcurrentQueue<AxisStateChange> changes) : IAxisObserver
    {
        public void EncoderReading(int position, double appliedTorque) { }
        public void TorqueChanged(double appliedTorque) => torques.Enqueue(appliedTorque);
        public void StateChanged(AxisStateChange change) => changes.Enqueue(change);
    }
}
