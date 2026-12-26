using System.Text.Json;
using ACL_SIM_2.Models;

namespace ACL_SIM_2.Tests;

/// <summary>The Pitch feel curve (Manual §8): the 737's column force at zero airspeed, scaled to Min / Max Torque.</summary>
public class FeelCurveTests
{
    // Travel in tenths of a degree, Min / Max Torque = the aircraft's aft breakout / full force: aft torque reads in pounds.
    private static AxisSettings AftInPounds() => new()
    {
        FullLeftPosition = -1682, FullRightPosition = 1400, MinTorquePercent = 5.0, MaxTorquePercent = 42.64,
        StallAdditionalTorquePercent = 30
    };

    [Theory] // labeled values of the graph, aft
    [InlineData(0, 5.0)]
    [InlineData(100, 11.74)]
    [InlineData(200, 18.14)]
    [InlineData(500, 24.06)]
    [InlineData(700, 28.19)]
    [InlineData(1000, 34.48)]
    [InlineData(1400, 42.64)]
    public void Pitch_Aft_FollowsTheAircraft(double position, double pounds)
        => Assert.InRange(new Axis("Pitch", AftInPounds()).ComputeTorque(position, 0).DisplayPercent, pounds - 0.25, pounds + 0.25);

    [Theory] // labeled values of the graph, forward
    [InlineData(0, 5.5)]
    [InlineData(-100, 11.33)]
    [InlineData(-300, 21.43)]
    [InlineData(-500, 27.86)]
    [InlineData(-1000, 36.71)]
    [InlineData(-1682, 45.59)]
    public void Pitch_Forward_FollowsTheAircraft(double position, double pounds)
    {
        var s = AftInPounds();
        s.MinTorquePercent = 5.5;
        s.MaxTorquePercent = 45.59;
        Assert.InRange(new Axis("Pitch", s).ComputeTorque(position, 0).DisplayPercent, pounds - 0.25, pounds + 0.25);
    }

    [Theory]
    [InlineData("Roll")]
    [InlineData("Rudder")]
    [InlineData("Tiller")]
    public void OtherAxes_RiseEvenly(string name)
        => Assert.Equal((5.0 + 42.64) / 2, new Axis(name, AftInPounds()).ComputeTorque(700, 0).DisplayPercent, 9);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Share_RisesFrom0To1_WithoutSteps(bool left)
    {
        var last = 0.0;
        Assert.Equal(0.0, FeelCurve.Elevator.Share(left, 0));
        for (var d = 0.001; d <= 1.0; d += 0.001)
        {
            var share = FeelCurve.Elevator.Share(left, d);
            Assert.InRange(share - last, 0.0, 0.004);
            last = share;
        }
        Assert.Equal(1.0, FeelCurve.Elevator.Share(left, 1.0), 9);
        Assert.Equal(1.0, FeelCurve.Elevator.Share(left, 2.0));
        Assert.Equal(0.0, FeelCurve.Elevator.Share(left, double.NaN));
    }

    [Fact]
    public void Config_CanBeStoredAsJson()
    {
        var back = JsonSerializer.Deserialize<FeelCurveConfig>(JsonSerializer.Serialize(FeelCurveConfig.Elevator737))!;
        Assert.Equal(FeelCurveConfig.Elevator737.Left, back.Left);
        Assert.Equal(FeelCurveConfig.Elevator737.Right, back.Right);
    }

    [Fact]
    public void BadConfig_IsRefused()
    {
        FeelPoint[] good = [new(0, 5), new(10, 20)];
        FeelPoint[][] bad =
        [
            [new(0, 5)],                            // one point
            [new(1, 5), new(10, 20)],               // does not start at center
            [new(0, 5), new(10, 20), new(10, 30)],  // same angle twice
            [new(0, 5), new(10, 5)],                // force does not rise
            [new(0, 5), new(10, double.NaN)],
        ];
        Assert.All(bad, side =>
        {
            Assert.Throws<ArgumentException>(() => new FeelCurve(new FeelCurveConfig { Left = side, Right = good }));
            Assert.Throws<ArgumentException>(() => new FeelCurve(new FeelCurveConfig { Left = good, Right = side }));
        });
    }
}
