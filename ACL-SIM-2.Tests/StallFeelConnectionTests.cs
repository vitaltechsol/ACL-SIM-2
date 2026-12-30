using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.Tests;

/// <summary>The stall feel follows the simulator's stick shaker only while the simulator is connected.</summary>
public sealed class StallFeelConnectionTests : IDisposable
{
    private readonly Axis _axis = new("Pitch");
    private readonly FakeSimulator _control;
    private readonly AxisManager _manager;

    public StallFeelConnectionTests()
    {
        (var simulator, _control) = FakeSimulator.Create();
        _manager = new AxisManager("Pitch", _axis, observer: null, modbusClient: null, modbusLock: null, simulator, logger: null);
    }

    public void Dispose() => _manager.Dispose();

    private void Shaker(bool on)
    {
        _control.Set(nameof(IAircraftManager.IsStalling), on);
        _control.Raise(nameof(IAircraftManager.OnIsStallingChanged), new DataRefValueChangedEventArgs("", on ? 1 : 0));
    }

    private void Connection(ConnectionState state)
        => _control.Raise(nameof(IAircraftManager.OnConnectionStateChanged), new ConnectionStateEventArgs(state, ""));

    // Long after any ramp has ended.
    private double SettledLevel => _axis.StallFeelLevel(Environment.TickCount64 + 60_000);

    [Theory]
    [InlineData(ConnectionState.Disconnected)]
    [InlineData(ConnectionState.Failed)]
    public void SimulatorLostWhileTheShakerRuns_FadesTheStallFeel(ConnectionState state)
    {
        Shaker(true);
        Assert.Equal(1.0, SettledLevel);

        Connection(state); // no "shaker stopped" event comes, and IsStalling still reads true at this moment
        Assert.Equal(0.0, SettledLevel);
    }

    [Fact]
    public void ConnectedAgain_FollowsTheShaker()
    {
        Shaker(true);
        Connection(ConnectionState.Disconnected);
        Connection(ConnectionState.Connected); // the shaker still runs
        Assert.Equal(1.0, SettledLevel);

        Shaker(false);
        Assert.Equal(0.0, SettledLevel);
    }

    [Fact]
    public void DisposedManager_IgnoresTheSimulator()
    {
        Shaker(true);
        _manager.Dispose();
        Connection(ConnectionState.Disconnected);
        Assert.Equal(1.0, SettledLevel);
    }
}
