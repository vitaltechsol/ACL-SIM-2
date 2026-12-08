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
        Assert.Equal(10.0, TorqueMath.PositionalDisplayPercent(0, s, 0.0, 0, false), 9);
        Assert.Equal(30.0, TorqueMath.PositionalDisplayPercent(1000, s, 0.0, 0, false), 9);
        Assert.Equal(50.0, TorqueMath.PositionalDisplayPercent(-1000, s, 0.0, 0, false), 9);
    }

    [Fact]
    public void Positional_TrimAssist_RaisesMinTorque_AndStillRisesWithDistance()
    {
        var s = Settings();
        Assert.Equal(40.0, TorqueMath.PositionalDisplayPercent(0, s, 1.0, 0, false), 9);
        // No cut-off zone (it made the torque step): at 5 % of travel 40 + 0.05 * (50 - 40) = 40.5
        Assert.Equal(40.5, TorqueMath.PositionalDisplayPercent(100, s, 1.0, 0, false), 9);
    }

    [Fact]
    public void Positional_TrimAssist_CappedAtMaxTorque()
    {
        var s = Settings(x => { x.MinTorquePercent = 20; x.MaxTorquePercent = 30; });
        Assert.Equal(30.0, TorqueMath.PositionalDisplayPercent(0, s, 1.0, 0, false), 9);
    }

    [Fact]
    public void Positional_AddsAirspeedAndStall()
    {
        var s = Settings(x => x.StallAdditionalTorquePercent = 100);
        // base 30 + airspeed 5 + stall 100% of base 30
        Assert.Equal(65.0, TorqueMath.PositionalDisplayPercent(1000, s, 0.0, 5, true), 9);
    }

    [Fact]
    public void Positional_ClampsTo100()
    {
        var s = Settings(x => { x.MaxTorquePercent = 100; x.StallAdditionalTorquePercent = 120; });
        Assert.Equal(100.0, TorqueMath.PositionalDisplayPercent(2000, s, 0.0, 50, true), 9);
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
}
