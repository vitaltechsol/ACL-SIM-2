using System.Text.Json;
using ACL_SIM_2.Models;

namespace ACL_SIM_2.Tests;

/// <summary>The feel curves (Manual §8, §11): the 737's measured column and wheel forces, scaled to the torque settings.</summary>
public class FeelCurveTests
{
    private static readonly FeelCurve Elevator = new(FeelCurveConfig.Elevator737);

    // Travel in tenths of a degree, Min / Max Torque = the aircraft's aft breakout / full force: aft torque reads in pounds.
    private static AxisSettings AftInPounds() => new()
    {
        FullLeftPosition = -1360, FullRightPosition = 1500, MinTorquePercent = 5.0, MaxTorquePercent = 44.68,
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
    [InlineData(1500, 44.68)]
    public void Pitch_Aft_FollowsTheAircraft(double position, double pounds)
        => Assert.InRange(new Axis("Pitch", AftInPounds()).ComputeTorque(position, 0).DisplayPercent, pounds - 0.25, pounds + 0.25);

    [Theory] // labeled values of the graph, forward
    [InlineData(0, 5.5)]
    [InlineData(-100, 11.33)]
    [InlineData(-300, 21.43)]
    [InlineData(-500, 27.86)]
    [InlineData(-1000, 36.71)]
    [InlineData(-1360, 41.27)]
    public void Pitch_Forward_FollowsTheAircraft(double position, double pounds)
    {
        var s = AftInPounds();
        s.MinTorquePercent = 5.5;
        s.MaxTorquePercent = 41.27;
        Assert.InRange(new Axis("Pitch", s).ComputeTorque(position, 0).DisplayPercent, pounds - 0.25, pounds + 0.25);
    }

    [Fact]
    public void Tiller_RisesEvenly()
        => Assert.Equal((5.0 + 44.68) / 2, new Axis("Tiller", AftInPounds()).ComputeTorque(750, 0).DisplayPercent, 9);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Share_RisesFrom0To1_WithoutSteps(bool left)
    {
        var last = 0.0;
        Assert.Equal(0.0, Elevator.Share(left, 0));
        for (var d = 0.001; d <= 1.0; d += 0.001)
        {
            var share = Elevator.Share(left, d);
            Assert.InRange(share - last, 0.0, 0.004);
            last = share;
        }
        Assert.Equal(1.0, Elevator.Share(left, 1.0), 9);
        Assert.Equal(1.0, Elevator.Share(left, 2.0));
        Assert.Equal(0.0, Elevator.Share(left, double.NaN));
    }

    // Travel in tenths of a degree, torque settings = the aircraft's forces: the torque reads in pounds.
    private static AxisSettings WheelInPounds() => new()
    {
        FullLeftPosition = -1050, FullRightPosition = 1050, MinTorquePercent = 4.5, MaxTorquePercent = 23.3, HydraulicOffTorquePercent = 58.3
    };

    [Theory] // labeled values of the graph: with hydraulics, in manual reversion
    [InlineData(0, 4.5, 33.1)]
    [InlineData(20, 4.5, 33.1)]
    [InlineData(200, 8.5, 37.4)]
    [InlineData(400, 14.0, 42.9)]
    [InlineData(750, 19.0, 51.2)]
    [InlineData(900, 21.1, 54.8)]
    [InlineData(1050, 23.3, 58.3)]
    public void Roll_BothWays_FollowsTheAircraft_WithAndWithoutHydraulics(double position, double powered, double reversion)
    {
        foreach (var side in new[] { position, -position })
        {
            var axis = new Axis("Roll", WheelInPounds());
            Assert.Equal(powered, axis.ComputeTorque(side, 0).DisplayPercent, 0.01);
            axis.SetHydraulicPower(0.0, 0);
            Assert.Equal(reversion, axis.ComputeTorque(side, 2 * HydraulicsMath.FadeMsPerFullSwing).DisplayPercent, 0.01);
        }
    }

    [Theory] // labeled values of the graph; travel in tenths of a degree, torque in pounds
    [InlineData(0, 18)]
    [InlineData(5, 23)]
    [InlineData(10, 33)]
    [InlineData(20, 46)]
    [InlineData(40, 60)]
    [InlineData(80, 77)]
    [InlineData(130, 86)]
    public void Rudder_BothWays_FollowsTheAircraft(double position, double pounds)
    {
        var s = new AxisSettings { FullLeftPosition = -130, FullRightPosition = 130, MinTorquePercent = 18, MaxTorquePercent = 86 };
        Assert.Equal(pounds, new Axis("Rudder", s).ComputeTorque(position, 0).DisplayPercent, 9);
        Assert.Equal(pounds, new Axis("Rudder", s).ComputeTorque(-position, 0).DisplayPercent, 9);
    }

    [Fact]
    public void Roll_LosingHydraulics_TorqueRisesWithoutSteps()
    {
        var axis = new Axis("Roll", WheelInPounds());
        axis.SetHydraulicPower(0.0, 0);
        var last = axis.ComputeTorque(400, 0).DisplayPercent;
        Assert.Equal(14.0, last, 0.01);
        for (var t = 50; t <= HydraulicsMath.FadeMsPerFullSwing; t += 50)
        {
            var torque = axis.ComputeTorque(400, t).DisplayPercent;
            Assert.InRange(torque - last, 0.0, 0.5);
            last = torque;
        }
        Assert.Equal(42.9, last, 0.01);
    }

    [Theory]
    [InlineData("Pitch")]
    [InlineData("Rudder")]
    [InlineData("Tiller")]
    public void OtherAxes_WithoutHydraulics_SameTorqueEverywhere(string name)
    {
        var axis = new Axis(name, WheelInPounds());
        axis.SetHydraulicPower(0.0, 0);
        foreach (var position in new[] { -1050, 0, 500 })
            Assert.Equal(58.3, axis.ComputeTorque(position, 2 * HydraulicsMath.FadeMsPerFullSwing).DisplayPercent, 9);
    }

    [Fact]
    public void WholeConfig_ComesBackFromJson_WithTheSameFeel()
    {
        var json = JsonSerializer.Serialize(FeelConfig.Boeing737);
        var back = JsonSerializer.Deserialize<FeelConfig>(json)!;
        Assert.Equal(json, JsonSerializer.Serialize(back));
        foreach (var name in new[] { "Pitch", "Roll", "Rudder", "Tiller" })
        foreach (var position in new[] { -900, -100, 0, 300, 1000 })
            Assert.Equal(new Axis(name, WheelInPounds()).ComputeTorque(position, 0).DisplayPercent,
                new Axis(name, WheelInPounds(), back).ComputeTorque(position, 0).DisplayPercent, 9);
    }

    [Fact]
    public void AnotherConfig_ChangesTheFeel()
    {
        var feel = JsonSerializer.Deserialize<FeelConfig>(
            """{"Rudder":{"Normal":{"Left":[{"Degrees":0,"Pounds":0},{"Degrees":5,"Pounds":8},{"Degrees":10,"Pounds":10}],"Right":[{"Degrees":0,"Pounds":0},{"Degrees":10,"Pounds":10}]}}}""")!;
        var axis = new Axis("Rudder", new AxisSettings { FullLeftPosition = -1000, FullRightPosition = 1000, MinTorquePercent = 0, MaxTorquePercent = 100 }, feel);
        Assert.Equal(80, axis.ComputeTorque(-500, 0).DisplayPercent, 9);
        Assert.Equal(50, axis.ComputeTorque(500, 0).DisplayPercent, 9);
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
            [new(0, 5), new(5, 9), new(10, 8)],     // force falls
            [new(0, -5), new(10, 5)],               // negative force
            [new(0, 5), new(10, double.NaN)],
        ];
        Assert.All(bad, side =>
        {
            Assert.Throws<ArgumentException>(() => new FeelCurve(new FeelCurveConfig { Left = side, Right = good }));
            Assert.Throws<ArgumentException>(() => new FeelCurve(new FeelCurveConfig { Left = good, Right = side }));
        });
    }
}
