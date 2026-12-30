using ACL_SIM_2.Services.Infrastructure;

namespace ACL_SIM_2.Tests;

/// <summary>What keeps the UI thread and the log from being flooded.</summary>
public class LogAndRefreshTests
{
    // ---- CoalescedRefresh ----

    [Fact]
    public void ManyRequestsBeforeTheUiRuns_AreOneRefresh_WithTheLatestValue()
    {
        var ui = new Queue<Action>();
        var value = 0;
        var shown = new List<int>();
        var refresh = new CoalescedRefresh(a => { ui.Enqueue(a); return true; }, () => shown.Add(value));

        for (value = 1; value < 50; value++) refresh.Request();
        Assert.Single(ui);
        ui.Dequeue()();
        Assert.Equal([50], shown);

        value = 60;
        refresh.Request(); // after it ran: another one
        ui.Dequeue()();
        Assert.Equal([50, 60], shown);
    }

    [Fact]
    public void AValueStoredWhileTheRefreshRuns_GetsAnother()
    {
        var ui = new Queue<Action>();
        CoalescedRefresh refresh = null!;
        var runs = 0;
        refresh = new CoalescedRefresh(a => { ui.Enqueue(a); return true; }, () => { if (runs++ == 0) refresh.Request(); });
        refresh.Request();
        ui.Dequeue()();
        ui.Dequeue()();
        Assert.Equal(2, runs);
        Assert.Empty(ui);
    }

    [Fact]
    public void WhenItCouldNotBeQueued_TheNextRequestTriesAgain()
    {
        var available = false;
        var runs = 0;
        var refresh = new CoalescedRefresh(a => { if (available) a(); return available; }, () => runs++);
        refresh.Request();
        Assert.Equal(0, runs);
        available = true;
        refresh.Request();
        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task FromManyThreads_TheLastValueIsAlwaysShown()
    {
        long value = 0, shown = 0;
        var refresh = new CoalescedRefresh(a => { ThreadPool.QueueUserWorkItem(_ => a()); return true; },
            () => Interlocked.Exchange(ref shown, Interlocked.Read(ref value)));
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 20_000; i++) { Interlocked.Increment(ref value); refresh.Request(); }
        })));
        Assert.True(SpinWait.SpinUntil(() => Interlocked.Read(ref shown) == 80_000, 5000), $"shown {shown}");
    }

    // ---- RecentLines ----

    [Fact]
    public void RecentLines_NewestFirst_OldestDropped()
    {
        var lines = new RecentLines(3);
        foreach (var l in new[] { "a", "b", "c", "d" }) lines.Add(l);
        Assert.Equal(string.Join(Environment.NewLine, "d", "c", "b"), lines.Text);
        lines.Clear();
        Assert.Equal("", lines.Text);
    }

    // ---- FailureStreak ----

    [Fact]
    public void AnOfflineDrive_IsReportedOnce_ThenHowLongItWasGone()
    {
        long now = 1000;
        var streak = new FailureStreak(() => now);
        Assert.Null(streak.Worked());

        Assert.True(streak.Failed("Connection failed"));
        Assert.True(streak.Failed("Connection lost")); // something else: also reported, once
        for (var i = 0; i < 10; i++)
        {
            now += 1000;
            Assert.False(streak.Failed("Connection failed"));
        }
        now += 2000;
        Assert.Equal((12, TimeSpan.FromSeconds(12)), streak.Worked());

        Assert.Null(streak.Worked());
        Assert.True(streak.Failed("Connection failed")); // offline again: reported again
    }

    [Fact]
    public void ASingleGlitch_IsReported_WithoutARecoveryLine()
    {
        var streak = new FailureStreak(() => 0);
        Assert.True(streak.Failed("Read error"));
        Assert.Null(streak.Worked());
    }
}
