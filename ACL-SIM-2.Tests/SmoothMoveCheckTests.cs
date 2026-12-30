using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Hardware;

namespace ACL_SIM_2.Tests;

/// <summary>The judgement of one test move (<see cref="SmoothMoveCheck"/>).</summary>
public class SmoothMoveCheckTests
{
    private static readonly MovingTorqueOptions Options = new();

    /// <summary>Readings every 20 ms of a move at <paramref name="unitsPerMs"/> with the given deviation at each.</summary>
    private static List<(double Ms, ServoPositionSnapshot At)> Move(double unitsPerMs, Func<int, double> deviation, int count = 40)
        => Enumerable.Range(0, count)
            .Select(i => ((double)i * 20, new ServoPositionSnapshot(i * 20 * unitsPerMs - deviation(i), deviation(i))))
            .ToList();

    [Fact]
    public void SteadyLag_IsSmooth()
    {
        var check = SmoothMoveCheck.Evaluate(Move(1.33, _ => 27), 0, 800, 1.33, 1, Options);

        Assert.True(check.Smooth);
        Assert.Equal(0, check.Spread);
        Assert.Equal(27, check.Lag);
        Assert.InRange(check.SpeedRatio, 0.99, 1.01);
    }

    [Fact]
    public void SawtoothDeviation_StickSlip_IsRough()
    {
        var check = SmoothMoveCheck.Evaluate(Move(1.33, i => 60 + i % 10 * 24), 0, 800, 1.33, 1, Options);

        Assert.False(check.Smooth);
        Assert.True(check.Spread > 200);
    }

    [Fact]
    public void FallingBehind_IsRough()
    {
        // The control at 60 % of the command speed: the deviation grows.
        var check = SmoothMoveCheck.Evaluate(Move(3.33, i => i * 20 * 3.33 * 0.4), 0, 800, 3.33, 1, Options);

        Assert.False(check.Smooth);
        Assert.InRange(check.SpeedRatio, 0.55, 0.65);
    }

    [Fact]
    public void LeftwardMove_JudgedInItsDirection()
    {
        var samples = Enumerable.Range(0, 40)
            .Select(i => ((double)i * 20, new ServoPositionSnapshot(-i * 20 * 1.33 + 27, -27.0)))
            .ToList();

        var check = SmoothMoveCheck.Evaluate(samples, 0, 800, 1.33, -1, Options);

        Assert.True(check.Smooth);
        Assert.Equal(27, check.Lag);
    }

    [Fact]
    public void TooFewReadings_CannotJudge_CountsAsSmooth()
    {
        var check = SmoothMoveCheck.Evaluate(Move(5, i => i * 100), 0, 40, 5, 1, Options);

        Assert.True(check.Smooth);
        Assert.True(double.IsNaN(check.SpeedRatio));
        Assert.Contains("too short to judge", check.Describe(20, 2000));
    }
}
