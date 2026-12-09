using ACL_SIM_2.Services.AxisControl;


namespace ACL_SIM_2.Tests;

/// <summary>Manual §10 Autopilot Override %: threshold = Moving Torque + Override.</summary>
public class AutopilotOverrideDetectorTests
{
    private const double Moving = 20, Override = 5; // threshold 25

    [Fact]
    public void Threshold_IsMovingPlusOverride() => Assert.Equal(25, AutopilotOverrideDetector.Threshold(Moving, Override));

    [Fact]
    public void NotArmed_NeverTriggers()
    {
        var d = new AutopilotOverrideDetector();
        Assert.False(d.Evaluate(10_000, 99, Moving, Override));
    }

    [Fact]
    public void WithinGracePeriod_DoesNotTrigger()
    {
        var d = new AutopilotOverrideDetector(gracePeriodMs: 1000);
        d.Arm(0);
        Assert.False(d.Evaluate(999, 99, Moving, Override));
        Assert.True(d.Evaluate(1000, 99, Moving, Override));
    }

    [Theory]
    [InlineData(25, false)]   // at threshold: no
    [InlineData(26, true)]
    [InlineData(-26, true)]   // either direction
    [InlineData(-25, false)]
    public void TriggersOnlyAboveThreshold(double torque, bool expected)
    {
        var d = new AutopilotOverrideDetector(gracePeriodMs: 0);
        d.Arm(0);
        Assert.Equal(expected, d.Evaluate(1, torque, Moving, Override));
    }

    [Fact]
    public void TriggersOnce_ThenLatches()
    {
        var d = new AutopilotOverrideDetector(gracePeriodMs: 0);
        d.Arm(0);
        Assert.True(d.Evaluate(1, 50, Moving, Override));
        Assert.False(d.Evaluate(2, 80, Moving, Override));
        Assert.True(d.IsTriggered);
        Assert.Equal(50, d.TriggerTorque);
    }

    [Fact]
    public void Rearm_ClearsTrigger()
    {
        var d = new AutopilotOverrideDetector(gracePeriodMs: 0);
        d.Arm(0);
        d.Evaluate(1, 50, Moving, Override);
        d.Arm(100);
        Assert.False(d.IsTriggered);
        Assert.True(d.Evaluate(101, 50, Moving, Override));
    }

    [Fact]
    public void Disarm_ClearsTriggerAndStopsEvaluating()
    {
        var d = new AutopilotOverrideDetector(gracePeriodMs: 0);
        d.Arm(0);
        d.Evaluate(1, 50, Moving, Override);
        d.Disarm();
        Assert.False(d.IsTriggered);
        Assert.False(d.Evaluate(2, 50, Moving, Override));
    }

    [Fact]
    public void RetryDisengage_OnlyAfterInterval_AndOnlyWhileTriggered()
    {
        var d = new AutopilotOverrideDetector(gracePeriodMs: 0, disengageRetryMs: 1000);
        d.Arm(0);
        Assert.False(d.ShouldRetryDisengage(5000)); // not triggered

        d.Evaluate(100, 50, Moving, Override);
        Assert.False(d.ShouldRetryDisengage(1099));
        Assert.True(d.ShouldRetryDisengage(1100));
        Assert.False(d.ShouldRetryDisengage(1500));
        Assert.True(d.ShouldRetryDisengage(2100));
    }
}
