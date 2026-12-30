using ACL_SIM_2.Services.AxisControl;


namespace ACL_SIM_2.Tests;

/// <summary>Manual §4 "Auto center axis on startup": center only once ProSim, motors and axis positions are ready.</summary>
public class AutoCenterGateTests
{
    private static AxisReadiness Ready(string axis) => new(axis, true, true, true);

    [Fact]
    public void AllReady_NothingToWaitFor()
        => Assert.Empty(AutoCenterGate.WaitingFor(true, new[] { Ready("Pitch"), Ready("Roll") }));

    [Fact]
    public void NoEnabledAxes_OnlyNeedsProSim()
    {
        Assert.Empty(AutoCenterGate.WaitingFor(true, Array.Empty<AxisReadiness>()));
        Assert.Equal(new[] { "simulator connection" }, AutoCenterGate.WaitingFor(false, Array.Empty<AxisReadiness>()));
    }

    /// <summary>The startup race: ProSim connected before the axis managers were created.</summary>
    [Fact]
    public void MotorsNotSetUpYet_Waits()
    {
        var pending = AutoCenterGate.WaitingFor(true, new[] { new AxisReadiness("Pitch", false, false, true) });
        Assert.Equal(new[] { "Pitch motor setup" }, pending);
    }

    [Fact]
    public void DriverNotAnsweringYet_Waits()
    {
        var pending = AutoCenterGate.WaitingFor(true, new[] { new AxisReadiness("Roll", true, false, true) });
        Assert.Equal(new[] { "Roll motor driver" }, pending);
    }

    /// <summary>ProSim reports Connected before it has sent the axis positions (they would read 0).</summary>
    [Fact]
    public void ProSimPositionNotReceivedYet_Waits()
    {
        var pending = AutoCenterGate.WaitingFor(true, new[] { new AxisReadiness("Rudder", true, true, false) });
        Assert.Equal(new[] { "Rudder simulator position" }, pending);
    }

    [Fact]
    public void ReportsEverythingPending()
    {
        var pending = AutoCenterGate.WaitingFor(false, new[]
        {
            new AxisReadiness("Pitch", false, false, false),
            new AxisReadiness("Roll", true, false, true),
            Ready("Tiller"),
        });
        Assert.Equal(new[] { "simulator connection", "Pitch motor setup", "Pitch simulator position", "Roll motor driver" }, pending);
    }

    // ------------------------------------------------------------------ waiting

    private sealed class FakeTime
    {
        public int NowMs;
        public int Delays;
        public Task Delay(int ms, CancellationToken ct) { NowMs += ms; Delays++; return Task.CompletedTask; }
    }

    [Fact]
    public async Task AlreadyReady_ProceedsWithoutWaiting()
    {
        var time = new FakeTime();
        var ok = await AutoCenterGate.WaitUntilReadyAsync(() => Array.Empty<string>(), delay: time.Delay);

        Assert.True(ok);
        Assert.Equal(0, time.Delays);
    }

    [Fact]
    public async Task BecomesReady_ProceedsAsSoonAsReady()
    {
        var time = new FakeTime();
        IReadOnlyList<string> Check() => time.NowMs < 2000 ? new[] { "Pitch motor driver" } : Array.Empty<string>();

        var ok = await AutoCenterGate.WaitUntilReadyAsync(Check, pollMs: 250, delay: time.Delay);

        Assert.True(ok);
        Assert.Equal(2000, time.NowMs);
    }

    [Fact]
    public async Task NeverReady_GivesUpAtTimeout_AndSaysWhy()
    {
        var time = new FakeTime();
        var log = new List<string>();

        var ok = await AutoCenterGate.WaitUntilReadyAsync(() => new[] { "Roll motor driver" }, log.Add,
            timeoutMs: 30000, pollMs: 250, delay: time.Delay);

        Assert.False(ok);
        Assert.Equal(30000, time.NowMs);
        Assert.Contains(log, l => l.Contains("gave up") && l.Contains("Roll motor driver"));
    }

    [Fact]
    public async Task LogsPendingItems_EveryFewSeconds_NotEveryPoll()
    {
        var time = new FakeTime();
        var log = new List<string>();

        await AutoCenterGate.WaitUntilReadyAsync(() => time.NowMs < 10000 ? new[] { "simulator connection" } : Array.Empty<string>(),
            log.Add, pollMs: 250, delay: time.Delay);

        var waitingLines = log.Count(l => l.Contains("waiting for simulator connection"));
        Assert.InRange(waitingLines, 3, 5); // at 0, 3, 6, 9 s — not 40 lines
    }

    [Fact]
    public async Task Cancellation_Propagates()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AutoCenterGate.WaitUntilReadyAsync(() => new[] { "x" }, ct: cts.Token));
    }
}
