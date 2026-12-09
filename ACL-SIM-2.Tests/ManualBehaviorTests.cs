using System.Text.Json;
using ACL_SIM_2.Models;

namespace ACL_SIM_2.Tests;

/// <summary>
/// Tests that pin the code to what MANUAL.md says. Tests marked Skip document KNOWN BUGS / doc mismatches:
/// remove the Skip once the code (or the manual) is corrected.
/// </summary>
public class ManualBehaviorTests
{
    // ---- Manual §4 Global settings defaults ----
    [Fact]
    public void GlobalSettings_Defaults_MatchManual()
    {
        var g = new GlobalSettings();
        Assert.Equal("127.0.0.1", g.ProsimIp);
        Assert.False(g.AutoConnectProsim);
        Assert.False(g.AutoCenterOnStartup);
    }

    // ---- Manual §8-§10 defaults that DO match ----
    [Fact]
    public void AxisSettings_Defaults_MatchingManual()
    {
        var s = new AxisSettings();
        Assert.Equal(5, s.MinTorquePercent);
        Assert.Equal(30, s.MaxTorquePercent);
        Assert.Equal(50, s.SelfCenteringSpeed);
        Assert.Equal(10, s.Dampening);
        Assert.Equal(8, s.MotorSpeedRpm);
        Assert.Equal(20, s.MovingTorquePercentage);
        Assert.Equal(100, s.MinMotorCommandIntervalMs);
        Assert.Equal(1000, s.MotorAccelParam1Ms);
        Assert.Equal(300, s.MotorAccelParam2Ms);
        Assert.Equal(10, s.AirspeedAdditionalTorquePercent);
        Assert.Equal(30, s.StallAdditionalTorquePercent);
        Assert.False(s.ReversedMotor);
    }

    [Fact]
    public void MotionSmoothing_DefaultAlpha_Is80PercentSmoothing()
    {
        // Manual §10: smoothing% = (1 - alpha) * 100, default ~80%.
        Assert.Equal(80.0, (1.0 - new AxisSettings().TargetFilterAlpha) * 100.0, 6);
    }

    // ---- BUG 1: Manual §11 says Hydraulic Off Torque default is 80% ----
    [Fact]
    public void HydraulicOffTorque_Default_Is80()
        => Assert.Equal(80, new AxisSettings().HydraulicOffTorquePercent);

    // ---- BUG 2: Manual §10 says Autopilot Override default is 5% ----
    [Fact]
    public void AutopilotOverride_Default_Is5()
        => Assert.Equal(5, new AxisSettings().AutopilotOverridePercent);

    // ---- BUG 3: Manual §9 says centering speed maps 1-100 -> 0-250 ----
    [Fact]
    public void CenteringSpeed_100_Maps_To_1000()
        => Assert.Equal(1000, AxisSettings.ConvertCenteringSpeedToActual(100));

    // ---- Manual §9: Dampening 0-100 -> 5-1000 ----
    [Fact]
    public void Dampening_Range_MatchesManual()
    {
        Assert.Equal(5, AxisSettings.ConvertDampeningToActual(0));
        Assert.Equal(1000, AxisSettings.ConvertDampeningToActual(100));
    }

    // ---- Manual §8: 0-100 display -> 0-300 actual ----
    [Fact]
    public void Torque_Scale_MatchesManual()
        => Assert.Equal(300, new AxisSettings().ConvertTorqueDisplayToActual(100));

    // ---- Manual §7: Left negative, right positive, centre always 0 ----
    [Fact]
    public void Calibration_Defaults_AreRelativeToZeroCenter()
    {
        var s = new AxisSettings();
        Assert.Equal(0, s.CenterPosition);
        Assert.True(s.FullLeftPosition < 0 && s.FullRightPosition > 0);
    }

    // ---- Manual §16: settings stored as JSON; round-trip must preserve every value ----
    [Fact]
    public void AxisSettings_JsonRoundTrip_PreservesAllValues()
    {
        var s = new AxisSettings
        {
            FullLeftPosition = -1234, FullRightPosition = 4321, ReversedMotor = true, RS485Ip = "10.0.0.7",
            DriverId = 3, MotorSpeedRpm = 12, TargetFilterAlpha = 0.35, Enabled = true, Dampening = 33,
            HydraulicOffTorquePercent = 66, AutopilotOverridePercent = 12, StallAdditionalTorquePercent = 90,
            FrictionPercent = 15
        };
        var back = JsonSerializer.Deserialize<AxisSettings>(JsonSerializer.Serialize(s))!;
        Assert.Equal(JsonSerializer.Serialize(s), JsonSerializer.Serialize(back));
        Assert.Equal("10.0.0.7", back.RS485Ip);
    }

    // ---- Manual §14 Tiller Friction ----
    [Fact]
    public void Friction_DefaultsToOff()
        => Assert.Equal(0, new AxisSettings().FrictionPercent);

    [Fact]
    public void Friction_AddsSettingPerSideTravelPerSecond()
    {
        // Manual: Friction 10, near full travel, at one center-to-full travel per second, adds 16% (× 1.6); twice as fast, 32%.
        // Toward center it only resists speed above the Self Centering Speed. Near center it is scaled by the
        // position-based torque: Min / Max Torque (here 10 / 30, a third) at center.
        var s = new AxisSettings
        {
            FullLeftPosition = -10000, FullRightPosition = 10000, FrictionPercent = 10, MinTorquePercent = 10, MaxTorquePercent = 30
        };
        Assert.Equal(16.0, TorqueMath.FrictionDisplayPercent(10000, 10.0, s, 5.0), 6);
        Assert.Equal(32.0, TorqueMath.FrictionDisplayPercent(10000, 20.0, s, 5.0), 6);
        Assert.Equal(0.0, TorqueMath.FrictionDisplayPercent(10000, -4.0, s, 5.0), 6);
        Assert.Equal(8.0, TorqueMath.FrictionDisplayPercent(10000, -10.0, s, 5.0), 6);
        Assert.Equal(16.0 / 3.0, TorqueMath.FrictionDisplayPercent(0, 10.0, s, 5.0), 6);
        Assert.Equal(32.0 / 3.0, TorqueMath.FrictionDisplayPercent(5000, 10.0, s, 5.0), 6); // halfway: 20 of 30 Max
    }

    [Fact]
    public void AxisSettings_Json_MissingFieldsFallBackToDefaults()
    {
        var back = JsonSerializer.Deserialize<AxisSettings>("{\"DriverId\":4}")!;
        Assert.Equal(4, back.DriverId);
        Assert.Equal(new AxisSettings().MaxTorquePercent, back.MaxTorquePercent);
    }
}
