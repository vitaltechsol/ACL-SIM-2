using ACL_SIM_2.Models;

namespace ACL_SIM_2.Tests;

public class TorqueMathTests
{
    private static AxisSettings Settings(Action<AxisSettings>? cfg = null)
    {
        var s = new AxisSettings { FullLeftPosition = -1000, FullRightPosition = 2000, MinTorquePercent = 10, MaxTorquePercent = 50 };
        cfg?.Invoke(s);
        return s;
    }

    // ---- Mode selection ----

    [Theory]
    //          calib  moving trim   hydOn  expected
    [InlineData(true,  true,  true,  false, TorqueMode.Calibration)]
    [InlineData(false, true,  false, false, TorqueMode.Moving)]
    [InlineData(false, true,  false, true,  TorqueMode.Moving)]
    [InlineData(false, true,  true,  true,  TorqueMode.Positional)]
    [InlineData(false, true,  true,  false, TorqueMode.HydraulicsOff)]
    [InlineData(false, false, false, false, TorqueMode.HydraulicsOff)]
    [InlineData(false, false, true,  true,  TorqueMode.Positional)]
    [InlineData(false, false, false, true,  TorqueMode.Positional)]
    public void SelectMode_FollowsPriority(bool calibration, bool moving, bool trimming, bool hydraulicsOn, TorqueMode expected)
        => Assert.Equal(expected, TorqueMath.SelectMode(calibration, moving, trimming, hydraulicsOn));

    // ---- Distance ----

    [Theory]
    [InlineData(0, 0.0)]
    [InlineData(1000, 0.5)]
    [InlineData(2000, 1.0)]
    [InlineData(5000, 1.0)]
    [InlineData(-500, 0.5)]
    [InlineData(-1000, 1.0)]
    [InlineData(-9000, 1.0)]
    public void NormalizedDistance_UsesTravelOnEachSide_AndClamps(double relative, double expected)
        => Assert.Equal(expected, TorqueMath.NormalizedDistance(relative, Settings()), 9);

    [Fact]
    public void NormalizedDistance_ZeroTravel_IsFiniteAndClamped()
    {
        var s = Settings(x => { x.FullLeftPosition = 0; x.FullRightPosition = 0; });
        Assert.Equal(1.0, TorqueMath.NormalizedDistance(10, s));
        Assert.Equal(1.0, TorqueMath.NormalizedDistance(-10, s));
        Assert.Equal(0.0, TorqueMath.NormalizedDistance(0, s));
    }

    // ---- Positional torque ----

    [Fact]
    public void Positional_InterpolatesMinToMax()
    {
        var s = Settings();
        Assert.Equal(10.0, TorqueMath.PositionalDisplayPercent(0, s, 0.0, 0, 0.0), 9);
        Assert.Equal(30.0, TorqueMath.PositionalDisplayPercent(1000, s, 0.0, 0, 0.0), 9);
        Assert.Equal(50.0, TorqueMath.PositionalDisplayPercent(-1000, s, 0.0, 0, 0.0), 9);
    }

    [Fact]
    public void Positional_TrimAssist_RaisesMinTorque_AndStillRisesWithDistance()
    {
        var s = Settings();
        Assert.Equal(40.0, TorqueMath.PositionalDisplayPercent(0, s, 1.0, 0, 0.0), 9);
        // No cut-off zone (it made the torque step): at 5 % of travel 40 + 0.05 * (50 - 40) = 40.5
        Assert.Equal(40.5, TorqueMath.PositionalDisplayPercent(100, s, 1.0, 0, 0.0), 9);
    }

    [Fact]
    public void Positional_TrimAssist_CappedAtMaxTorque()
    {
        var s = Settings(x => { x.MinTorquePercent = 20; x.MaxTorquePercent = 30; });
        Assert.Equal(30.0, TorqueMath.PositionalDisplayPercent(0, s, 1.0, 0, 0.0), 9);
    }

    [Fact]
    public void Positional_AddsAirspeedAndStall()
    {
        var s = Settings(x => x.StallAdditionalTorquePercent = 100);
        // half aft: base 30 + half of airspeed 5 + stall 100% × half × (Max 50 + airspeed 5)
        Assert.Equal(60.0, TorqueMath.PositionalDisplayPercent(1000, s, 0.0, 5, 1.0), 9);
    }

    [Fact]
    public void Stall_OnlyAftOfCenter_NoStepAtCenter()
    {
        // The 737's stall feel raises the force against pulling back: nothing pushing forward, nothing at center.
        var s = Settings(x => x.StallAdditionalTorquePercent = 100);
        Assert.Equal(32.5, TorqueMath.PositionalDisplayPercent(-500, s, 0.0, 5, 1.0), 9); // half forward: base 30 + half of airspeed 5
        Assert.Equal(10.0, TorqueMath.PositionalDisplayPercent(0, s, 0.0, 5, 1.0), 9);    // center: Min 10, no airspeed share
        Assert.Equal(0.0, TorqueMath.StallDisplayPercent(0, s, 5, 1.0), 9);
        Assert.Equal(0.0, TorqueMath.StallDisplayPercent(-2000, s, 5, 1.0), 9);
        Assert.True(TorqueMath.StallDisplayPercent(2, s, 5, 1.0) < 0.1); // just aft: barely any
    }

    [Fact]
    public void Stall_300Percent_IsFourTimesTheFeelAtFullAft()
    {
        var s = Settings(x => { x.MaxTorquePercent = 20; x.StallAdditionalTorquePercent = 300; });
        Assert.Equal(80.0, TorqueMath.PositionalDisplayPercent(2000, s, 0.0, 0, 1.0), 9);
    }

    [Fact]
    public void Stall_ScalesWithLevel()
    {
        var s = Settings(x => x.StallAdditionalTorquePercent = 100);
        Assert.Equal(75.0, TorqueMath.PositionalDisplayPercent(2000, s, 0.0, 0, 0.5), 9); // Max 50 + half of 50
        Assert.Equal(50.0, TorqueMath.PositionalDisplayPercent(2000, s, 0.0, 0, 0.0), 9);
    }

    [Fact]
    public void StallFeelRamp_RisesInHalfASecond_FallsInOne()
    {
        Assert.Equal(0.5, TorqueMath.StallFeelRamp(0, 1, 0, TorqueMath.StallFeelRiseMs / 2), 9);
        Assert.Equal(1.0, TorqueMath.StallFeelRamp(0, 1, 0, TorqueMath.StallFeelRiseMs), 9);
        Assert.Equal(0.5, TorqueMath.StallFeelRamp(1, 0, 0, TorqueMath.StallFeelFallMs / 2), 9);
        Assert.Equal(0.0, TorqueMath.StallFeelRamp(1, 0, 0, TorqueMath.StallFeelFallMs), 9);
        Assert.Equal(500, TorqueMath.StallFeelRiseMs);
        Assert.Equal(1000, TorqueMath.StallFeelFallMs);
    }

    [Fact]
    public void Positional_ClampsTo100()
    {
        var s = Settings(x => { x.MaxTorquePercent = 100; x.StallAdditionalTorquePercent = 120; });
        Assert.Equal(100.0, TorqueMath.PositionalDisplayPercent(2000, s, 0.0, 50, 1.0), 9);
    }

    // ---- Register conversion ----

    [Theory]
    [InlineData(0.0, 0)]
    [InlineData(10.0, 30)]
    [InlineData(33.4, 100)]
    [InlineData(33.6, 101)]
    [InlineData(100.0, 300)]
    [InlineData(150.0, 300)]
    [InlineData(-5.0, 0)]
    [InlineData(double.NaN, 0)]
    public void ToRegisterValue_ScalesRoundsAndClamps(double display, int expected)
        => Assert.Equal(expected, TorqueMath.ToRegisterValue(display));

    // ---- Turn damping ----

    // Settings(): sides 1000 and 2000 -> average side travel 1500 units, so 1.5 units/ms = one side's travel per second.
    // Min Torque = Max Torque in these cases, so the position factor is 1 everywhere. Turn Damping 10 × TurnDampingScale 1.6 = 16.

    [Theory]
    //          position  velocity  centering  expected
    [InlineData(500.0,    1.5,      0.5,       16.0)] // away (right), whole speed counts
    [InlineData(-200.0,   -0.75,    0.5,       8.0)]  // away (left), half the speed
    [InlineData(0.0,      -1.5,     0.5,       16.0)] // at center: counts as away
    [InlineData(500.0,    -0.4,     0.5,       0.0)]  // toward center slower than self-centering: drive assists, no turn damping
    [InlineData(500.0,    -2.0,     0.5,       16.0)] // toward center faster: only the 1.5 above self-centering speed
    [InlineData(-300.0,   2.0,      0.5,       16.0)] // same from the left
    public void TurnDamping_ResistsSpeedAwayFromCenter_AndAboveSelfCenteringSpeedTowardIt(
        double position, double velocity, double centering, double expected)
        => Assert.Equal(expected, TorqueMath.TurnDampingDisplayPercent(position, velocity,
            Settings(s => { s.TurnDampingPercent = 10; s.MinTorquePercent = 50; }), centering), 6);

    [Theory]
    //          position  factor (Min 10, Max 50; right side 2000, left side 1000)
    [InlineData(0.0,      0.2)]  // center: Min / Max
    [InlineData(1000.0,   0.6)]  // half right
    [InlineData(-500.0,   0.6)]  // half left
    [InlineData(2000.0,   1.0)]  // full right
    [InlineData(-3000.0,  1.0)]  // beyond full left
    public void TurnDampingPositionFactor_FollowsPositionTorque(double position, double expected)
        => Assert.Equal(expected, TorqueMath.TurnDampingPositionFactor(position, Settings()), 6);

    [Fact]
    public void TurnDamping_IsLowerNearCenter()
    {
        var s = Settings(s => s.TurnDampingPercent = 10);
        Assert.Equal(3.2, TorqueMath.TurnDampingDisplayPercent(0, 1.5, s, 0.5), 6); // 10 × 1.6 scale × 0.2 at center
        Assert.Equal(16.0, TorqueMath.TurnDampingDisplayPercent(2000, 1.5, s, 0.5), 6);
    }

    [Fact]
    public void TurnDampingPositionFactor_IsOne_WithoutMaxTorque()
        => Assert.Equal(1.0, TorqueMath.TurnDampingPositionFactor(0, Settings(s => { s.MinTorquePercent = 0; s.MaxTorquePercent = 0; })));

    [Theory]
    [InlineData(0.0, 1.5)]
    [InlineData(10.0, 0.0)]
    [InlineData(10.0, double.NaN)]
    public void TurnDamping_IsZero_WhenOffOrNotMoving(double turnDamping, double velocity)
        => Assert.Equal(0.0, TorqueMath.TurnDampingDisplayPercent(500, velocity, Settings(s => s.TurnDampingPercent = turnDamping), 0.5));
}
