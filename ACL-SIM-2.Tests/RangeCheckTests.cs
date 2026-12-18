using ACL_SIM_2.Models;

namespace ACL_SIM_2.Tests;

/// <summary>
/// Calibration's last step for an axis that sends its own position (Manual §7): the range reached by hand at the
/// normal torque moves in the ends it fell short of, keeping the stops as the motor found them.
/// </summary>
public class RangeCheckTests
{
    // Roll after the motor step (log 2026-12-16): Full Left / Right by hand, the motor stops 202 / 203 beyond.
    private static AxisSettings Roll() => new()
    {
        FullLeftPosition = -10474, FullRightPosition = 10002,
        MotorStopLeftOffset = -202, MotorStopRightOffset = 203, MotorStopsMeasured = true,
    };

    private static RangeCheck Reached(params double[] positions)
    {
        var r = new RangeCheck();
        r.Begin();
        foreach (var p in positions) r.Note(p);
        return r;
    }

    [Fact]
    public void EndsNotReached_AreMovedIn_TheMotorStopsKept()
    {
        var s = Roll();
        var motorLeft = s.MotorFullLeftPosition;
        var motorRight = s.MotorFullRightPosition;

        var changed = Reached(0, -5000, -10380, 3000, 9900, 0).Apply(s);

        Assert.Equal(-10380, s.FullLeftPosition);
        Assert.Equal(9900, s.FullRightPosition);
        Assert.Equal(motorLeft, s.MotorFullLeftPosition);   // Center Controls finds the same center
        Assert.Equal(motorRight, s.MotorFullRightPosition);
        Assert.Equal(0.0, SimInputMath.ToSimAxis(-10380, s)); // full deflection where the hand gets
        Assert.Equal(1024.0, SimInputMath.ToSimAxis(9900, s));
        Assert.Contains("Full Left -10474 → -10380", changed);
    }

    [Fact]
    public void EndReachedOrPassed_IsKept()
    {
        var s = Roll();

        Reached(-10600, 10002).Apply(s);

        Assert.Equal(-10474, s.FullLeftPosition);
        Assert.Equal(10002, s.FullRightPosition);
    }

    [Fact]
    public void SideNotMovedTo_IsKept()
    {
        // Moved only right: the left end is not changed (less than 95 % of it reached).
        var s = Roll();

        Reached(-3000, 9900).Apply(s);

        Assert.Equal(-10474, s.FullLeftPosition);
        Assert.Equal(9900, s.FullRightPosition);
    }

    [Fact]
    public void AcceptedBeforeMoving_SaysNeitherEndWasChecked_NotThatBothWereReached()
    {
        var s = Roll();

        var changed = Reached(0).Apply(s);

        Assert.Equal(-10474, s.FullLeftPosition);
        Assert.Equal(10002, s.FullRightPosition);
        Assert.Equal("Full Left not reached, kept, Full Right not reached, kept", changed);
    }

    [Fact]
    public void AnEndCounts_From95PercentOfTheEndSetByHand()
    {
        // At half of it the lamp lit far too soon (2026-12-18); an end is now moved in by at most 5 %.
        var s = Roll(); // Full Left -10474: 95 % is -9950.3
        Assert.False(Reached(-9950).LeftCounts(s));
        Assert.True(Reached(-9951).LeftCounts(s));

        Reached(-9900, 9900).Apply(s);
        Assert.Equal(-10474, s.FullLeftPosition); // 94.5 %: not reached, kept
    }

    [Fact]
    public void Apply_SaysWhatHappenedToEachEnd()
    {
        var s = Roll();

        var changed = Reached(-10600, 9900).Apply(s);

        Assert.Equal("Full Left reached, Full Right +10002 → +9900", changed);
    }

    [Fact]
    public void Note_TracksTheFurthestEachWay()
    {
        var r = Reached(-100, -800, -300, 500, 200);

        Assert.Equal(-800, r.ReachedLeft);
        Assert.Equal(500, r.ReachedRight);
        Assert.False(r.Note(-700));
        Assert.True(r.Note(600));
    }
}
