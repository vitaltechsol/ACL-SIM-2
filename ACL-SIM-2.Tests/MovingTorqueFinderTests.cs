using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Hardware;

namespace ACL_SIM_2.Tests;

/// <summary>
/// Calibration Done finds the Moving Torque (Manual §7): the lowest torque that moves the control smoothly both ways at
/// 8 RPM, near center and then over the full travel, plus 15 %. Run on simulated time against a drive whose control
/// sticks and slips, or cannot keep up, below a torque.
/// </summary>
public class MovingTorqueFinderTests
{
    private const double MoveUnits = 2000;  // near center
    private const double EndUnits = 4000;   // full travel check: out to ±this and back

    private readonly SimulatedServo _servo = new() { UseRpmSpeed = true };
    private readonly List<double> _torques = new();

    /// <summary>Runs the search; <paramref name="feel"/> sets the drive's behaviour for each torque tried.</summary>
    private Task<MovingTorqueResult> FindAsync(Action<double> feel, List<string>? log = null)
    {
        var finder = new MovingTorqueFinder(_servo, (torque, _) =>
            {
                _torques.Add(torque);
                feel(torque);
                return Task.CompletedTask;
            },
            delay: _servo.Delay, nowMs: () => _servo.NowMs, log: log == null ? null : log.Add);
        return finder.FindAsync(MoveUnits, -EndUnits, EndUnits);
    }

    [Fact]
    public async Task StickSlipBelowATorque_TheFirstSmoothOne_PlusFifteenPercent()
    {
        var log = new List<string>();

        var result = await FindAsync(t => _servo.StickUnits = t < 20 ? 300 : 0, log);

        Assert.True(result.Succeeded, result.Detail);
        Assert.Equal(20, result.SmoothTorque);
        Assert.Equal(23, result.MovingTorque);
        Assert.Equal([5, 8, 11, 14, 17, 20], _torques); // up from the start, step by step; 20 not ramped in twice
        Assert.Contains(log, m => m.StartsWith("17 % near center: not smooth") && m.Contains("ROUGH"));
        Assert.Contains(log, m => m.StartsWith("20 % full travel: smooth") && m.Contains("at 8 RPM smooth"));
    }

    [Fact]
    public async Task ACommandEndingAFewUnitsOff_DoesNotStallTheSearch()
    {
        // 2026-12-18: the motion stopped ~10 s at a time: a move counted as done only with the drive command within
        // 1.5 units of its computed end, so a command a few units off waited out the timeout.
        await FindAsync(t => _servo.StickUnits = t < 20 ? 300 : 0);
        var exactMs = _servo.NowMs;

        var offServo = new SimulatedServo { UseRpmSpeed = true, MoveShortfallUnits = 5 };
        var finder = new MovingTorqueFinder(offServo, (t, _) => { offServo.StickUnits = t < 20 ? 300 : 0; return Task.CompletedTask; },
            delay: offServo.Delay, nowMs: () => offServo.NowMs);
        var result = await finder.FindAsync(MoveUnits, -EndUnits, EndUnits);

        Assert.True(result.Succeeded, result.Detail);
        Assert.Equal(20, result.SmoothTorque);
        Assert.True(offServo.NowMs < exactMs * 1.1, $"{offServo.NowMs} ms with the command 5 units off, {exactMs} ms exact");
    }

    [Fact]
    public async Task OneMovePerTorque_OnTheLongerSideOnly()
    {
        // 2026-12-18: both directions doubled the search; the other direction moves the same. Right is the longer side
        // here: the control never goes left of center, reaches the right end's stretch, and ends at center.
        double min = 0, max = 0;
        _servo.OnTick = () => { min = Math.Min(min, _servo.Feedback); max = Math.Max(max, _servo.Feedback); };
        var finder = new MovingTorqueFinder(_servo, (t, _) => { _servo.StickUnits = t < 14 ? 300 : 0; return Task.CompletedTask; },
            delay: _servo.Delay, nowMs: () => _servo.NowMs);

        var result = await finder.FindAsync(MoveUnits, -3000, 5000);

        Assert.True(result.Succeeded, result.Detail);
        Assert.Equal(14, result.SmoothTorque);
        Assert.InRange(min, -5, 0);
        Assert.InRange(max, 4950, 5005);
        Assert.InRange(_servo.Command, -2, 2);
    }

    [Fact]
    public async Task OnlyTheSlowSpeedIsTested()
    {
        // Motor Max Speed was tested too at first: far too long for a speed the axis never needs (2026-12-18).
        await FindAsync(t => _servo.StickUnits = t < 20 ? 300 : 0);

        Assert.All(_servo.MoveLog, m => Assert.Equal(HardStopOptions.DefaultRpm, m.Rpm));
    }

    [Fact]
    public async Task TheEndsNeedMore_TheTorqueIsRaisedUntilSmoothOverTheFullTravel()
    {
        // Smooth near center from 5 %, but beyond 2500 units from it the control sticks below 26 % (2026-12-18: the
        // torque found near center was too low at the ends).
        var torque = 0.0;
        _servo.OnTick = () => _servo.StickUnits = Math.Abs(_servo.Feedback) > 2500 && torque < 26 ? 300 : 0;
        var log = new List<string>();

        var result = await FindAsync(t => torque = t, log);

        Assert.True(result.Succeeded, result.Detail);
        Assert.Equal(26, result.SmoothTorque);
        Assert.Equal(30, result.MovingTorque); // 29.9 rounded up
        Assert.Contains(log, m => m.StartsWith("5 % near center: smooth"));
        Assert.Contains(log, m => m.StartsWith("23 % full travel: not smooth"));
    }

    [Fact]
    public async Task AStuckMove_IsStoppedBeforeTheLagBuildsUp()
    {
        // Below 26 % the control follows 8 RPM (1.33 units/ms) at 0.3 units/ms. Run to its end, such a move let the
        // drive build up a lag of 935-1791 units, released as a lunge when the control broke free: the axis jumped and
        // oscillated (log 2026-12-18). Stopped once the lag passes a smooth move's limit (200 at 8 RPM) instead.
        var maxLag = 0.0;
        _servo.OnTick = () => maxLag = Math.Max(maxLag, Math.Abs(_servo.Command - _servo.Feedback));
        var log = new List<string>();

        var result = await FindAsync(t => _servo.MaxFeedbackUnitsPerMs = t < 26 ? 0.3 : double.PositiveInfinity, log);

        Assert.True(result.Succeeded, result.Detail);
        Assert.Equal(26, result.SmoothTorque);
        Assert.Equal(30, result.MovingTorque); // 29.9 rounded up
        Assert.InRange(maxLag, 0, 300); // 200, plus a poll and the drive ramp's stop (274 here)
        Assert.Contains(log, m => m.StartsWith("5 % near center: not smooth") && m.Contains("stopped early"));
    }

    [Fact]
    public async Task SmoothCountsOnlyForAMoveOverTheWholeStretch()
    {
        // A move stopped early leaves the control part way; the next one, from there, may not reach the end that needs
        // more torque. Here the control sticks beyond 2500 below 26 %: no torque under 26 may pass over the full travel.
        var torque = 0.0;
        _servo.OnTick = () => _servo.StickUnits = Math.Abs(_servo.Feedback) > 2500 && torque < 26 ? 300 : 0;
        var log = new List<string>();

        var result = await FindAsync(t => torque = t, log);

        Assert.Equal(26, result.SmoothTorque);
        Assert.DoesNotContain(log, m => m.Contains("full travel: smooth (") && !m.StartsWith("26 %"));
    }

    [Fact]
    public async Task TheControlEndsWhereItStarted()
    {
        _servo.Command = _servo.Feedback = 5000;

        await FindAsync(t => _servo.StickUnits = t < 14 ? 300 : 0);

        Assert.InRange(_servo.Command, 4998, 5002);
        Assert.InRange(_servo.Feedback, 4990, 5010);
    }

    [Fact]
    public async Task NeverSmooth_Fails_UpToTheMaximum()
    {
        var result = await FindAsync(_ => _servo.StickUnits = 300);

        Assert.False(result.Succeeded);
        Assert.Contains("not smooth up to 90", result.Detail);
        Assert.Equal(89, _torques[^1]); // 5 + 28 × 3
    }

    [Fact]
    public async Task NoDrive_Fails_WithoutTryingATorque()
    {
        _servo.IsAvailable = false;

        var result = await FindAsync(_ => { });

        Assert.False(result.Succeeded);
        Assert.Empty(_torques);
    }

    [Theory]
    [InlineData(30, 35)]  // 34.5 rounded up
    [InlineData(5, 6)]    // 5.75 rounded up
    [InlineData(20, 23)]
    [InlineData(95, 100)]
    public void WithMargin_FifteenPercentOfTheValue_RoundedUp_AtMost100(double smooth, double moving)
        => Assert.Equal(moving, MovingTorqueFinder.WithMargin(smooth, new MovingTorqueOptions()));
}
