using System.IO;
using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Hardware;

namespace ACL_SIM_2.Tests;

/// <summary><see cref="TargetTracker"/>: the move logic shared by the autopilot tracking loop and the position test.</summary>
public class TargetTrackerTests
{
    private sealed class FakeAxis : ITrackingAxis
    {
        public readonly List<string> Calls = new();
        public Func<double, bool> Arrives { get; set; } = _ => false;

        public void BeginMove() => Calls.Add("begin");
        public void RefreshMoveTimeout() => Calls.Add("refresh");
        public bool MoveToward(double targetPercent) { Calls.Add($"move {targetPercent}"); return Arrives(targetPercent); }
        public void Stop() => Calls.Add("stop");
    }

    private long _now = 1000;
    private readonly FakeAxis _axis = new();
    private readonly TargetTracker _tracker;

    public TargetTrackerTests() => _tracker = new TargetTracker(_axis, () => _now);

    [Fact]
    public void FirstTarget_StartsAMove_AndCommandsAtOnce()
    {
        _tracker.Step(20, minCommandIntervalMs: 50);
        Assert.Equal(new[] { "begin", "move 20" }, _axis.Calls);
    }

    [Fact]
    public void FirstCommand_IsNotHeldBack_EvenWhenTheClockStartsAtZero()
    {
        _now = 0;
        _tracker.Step(20, minCommandIntervalMs: 50);
        Assert.Contains("move 20", _axis.Calls);
    }

    [Fact]
    public void Commands_AreAtLeastTheMinimumIntervalApart()
    {
        _tracker.Step(20, 50);
        _now += 30;
        _tracker.Step(20, 50);
        Assert.Single(_axis.Calls, c => c.StartsWith("move"));
        _now += 20;
        _tracker.Step(20, 50);
        Assert.Equal(2, _axis.Calls.Count(c => c.StartsWith("move")));
    }

    [Fact]
    public void Arrival_StopsTheMotor_AndSendsNothingMoreForTheSameTarget()
    {
        _axis.Arrives = _ => true;
        _tracker.Step(20, 0);
        Assert.Equal(new[] { "begin", "move 20", "stop" }, _axis.Calls);
        Assert.True(_tracker.Arrived);

        _axis.Calls.Clear();
        _now += 500;
        _tracker.Step(20, 0);
        Assert.Empty(_axis.Calls);
    }

    [Fact]
    public void NewTarget_DuringAMove_KeepsTheRamp()
    {
        _tracker.Step(20, 0);
        _axis.Calls.Clear();
        _now += 100;
        _tracker.Step(40, 0);
        Assert.Equal(new[] { "refresh", "move 40" }, _axis.Calls);
    }

    [Fact]
    public void NewTarget_AfterArriving_StartsANewMove()
    {
        _axis.Arrives = t => t == 20;
        _tracker.Step(20, 0);
        _axis.Calls.Clear();
        _now += 100;
        _tracker.Step(40, 0);
        Assert.Equal(new[] { "begin", "move 40" }, _axis.Calls);
    }

    [Fact]
    public void TinyTargetChange_IsNotANewTarget()
    {
        _axis.Arrives = _ => true;
        _tracker.Step(20, 0);
        _axis.Calls.Clear();
        _tracker.Step(20 + TargetTracker.TargetChangePercent / 2, 0);
        Assert.Empty(_axis.Calls);
    }

    [Fact]
    public void FailedCommand_IsSentAgainAtTheNextStep()
    {
        var fail = true;
        _axis.Arrives = _ => fail ? throw new IOException("timeout") : false;
        Assert.Throws<IOException>(() => _tracker.Step(20, 1000));
        fail = false;
        _axis.Calls.Clear();
        _tracker.Step(20, 1000); // not held back by the interval: nothing was sent
        Assert.Equal(new[] { "move 20" }, _axis.Calls);
    }
}
