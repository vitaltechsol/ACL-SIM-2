using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.Tests;

/// <summary>A lost simulator sends no "autopilot off" and no "unpaused": the axis must not stay in either.</summary>
public sealed class SimulatorLostTests : IDisposable
{
    private readonly List<AxisManager> _managers = new();

    public void Dispose() => _managers.ForEach(m => m.Dispose());

    private (Axis Axis, AxisManager Manager, FakeSimulator Control) Create(string name)
    {
        var (simulator, control) = FakeSimulator.Create();
        var axis = new Axis(name, new AxisSettings { FullLeftPosition = -10000, FullRightPosition = 10000, RS485Ip = "" });
        var manager = new AxisManager(name, axis, observer: null, modbusClient: null, modbusLock: null, simulator, logger: null);
        manager.SetCenteredForTests(0);
        _managers.Add(manager);
        return (axis, manager, control);
    }

    private static void Connection(FakeSimulator control, ConnectionState state)
        => control.Raise(nameof(IAircraftManager.OnConnectionStateChanged), new ConnectionStateEventArgs(state, ""));

    private static void Value(FakeSimulator control, string eventName, double value)
        => control.Raise(eventName, new DataRefValueChangedEventArgs("", value));

    private static async Task<bool> WaitForAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var end = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < end)
        {
            if (condition()) return true;
            await Task.Delay(10);
        }
        return condition();
    }

    [Theory]
    [InlineData("Pitch", nameof(IAircraftManager.OnPitchCmdChanged), ConnectionState.Disconnected)]
    [InlineData("Roll", nameof(IAircraftManager.OnRollCmdChanged), ConnectionState.Failed)]
    public async Task LostWithTheAutopilotOn_EndsTheAutopilotAndMovingTorque(string name, string autopilotEvent, ConnectionState state)
    {
        var (axis, _, control) = Create(name);
        Value(control, autopilotEvent, 1);
        Assert.True(axis.AutopilotOn);
        Assert.True(axis.MotorIsMoving);

        Connection(control, state);

        Assert.False(axis.AutopilotOn);
        Assert.True(await WaitForAsync(() => !axis.MotorIsMoving), "still at Moving Torque");

        // Connected again with the autopilot flying: followed again.
        Connection(control, ConnectionState.Connected);
        Value(control, autopilotEvent, 1);
        Assert.True(axis.AutopilotOn);
    }

    [Fact]
    public void ConnectingAndConnected_LeaveTheAutopilotOn()
    {
        var (axis, _, control) = Create("Roll");
        Value(control, nameof(IAircraftManager.OnRollCmdChanged), 1);
        Connection(control, ConnectionState.Connected);
        Assert.True(axis.AutopilotOn);
    }

    [Fact]
    public void LostWhileCalibrationCentersTheAxis_LeavesThatRunAlone()
    {
        var (axis, _, control) = Create("Roll");
        axis.AutopilotOn = true; // set by the centering after calibration Done, not by the simulator
        axis.MotorIsMoving = true;
        Connection(control, ConnectionState.Disconnected);
        Assert.True(axis.AutopilotOn);
        Assert.True(axis.MotorIsMoving);
    }

    [Fact]
    public async Task LostWhilePaused_TrimWorksAfterReconnecting()
    {
        var (axis, manager, control) = Create("Roll");
        Value(control, nameof(IAircraftManager.OnPauseChanged), 1);
        Connection(control, ConnectionState.Disconnected);
        Connection(control, ConnectionState.Connected); // not paused: reads "not paused" from the start, no event

        Value(control, nameof(IAircraftManager.OnTrimAileronChanged), 4.5);

        Assert.True(await WaitForAsync(() => Math.Abs(axis.EncoderCenterOffset) > 1000), "the trim was ignored");
        manager.Dispose();
    }
}
