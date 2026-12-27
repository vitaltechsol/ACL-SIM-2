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
        Assert.Equal(SimulatorKind.ProSim, g.Simulator);
        Assert.Equal("127.0.0.1", g.ProsimIp);
        Assert.Equal("127.0.0.1", g.MsfsHost);
        Assert.Equal(500, g.MsfsPort);
        Assert.False(g.AutoConnectProsim);
        Assert.False(g.AutoCenterOnStartup);
        Assert.False(g.RecordTraces); // diagnostic traces cost torque update rate: off unless asked
    }

    // ---- Manual §8-§10 defaults that DO match ----
    [Fact]
    public void AxisSettings_Defaults_MatchingManual()
    {
        var s = new AxisSettings();
        Assert.Equal(5, s.MinTorquePercent);
        Assert.Equal(30, s.MaxTorquePercent);
        Assert.Equal(50, s.SelfCenteringSpeed);
        Assert.Equal(10, s.MotorResponse);
        Assert.Equal(8, s.MotorSpeedRpm);
        Assert.Equal(20, s.MovingTorquePercentage);
        Assert.Equal(100, s.MinMotorCommandIntervalMs);
        Assert.Equal(1000, s.MotorAccelParam1Ms);
        Assert.Equal(300, s.MotorAccelParam2Ms);
        Assert.Equal(10, s.AirspeedAdditionalTorquePercent);
        Assert.Equal(200, s.StallAdditionalTorquePercent);
        Assert.False(s.ReversedMotor);
        Assert.False(s.SendPositionToSimulator); // Manual §7: off unless set up new (below)
    }

    // ---- Manual §7 Send Position to Simulator ----
    [Fact]
    public void SendPosition_OnForANewSystem()
    {
        var s = AxisSettings.ForNewSystem(driverId: 3);
        Assert.True(s.SendPositionToSimulator);
        Assert.Equal(3, s.DriverId);
    }

    [Theory]
    [InlineData("{\"DriverId\":2}", false)] // saved before the setting existed: off
    [InlineData("{\"SendPositionToSimulator\":true}", true)]
    [InlineData("{\"SendPositionToSimulator\":false}", false)]
    public void SendPosition_ExistingSettings_KeepTheirValue_OrOff(string json, bool expected)
        => Assert.Equal(expected, JsonSerializer.Deserialize<AxisSettings>(json)!.SendPositionToSimulator);

    // Manual §7: no centering before the axis is calibrated; a new system starts uncalibrated, older settings files
    // (their axes were calibrated) load as calibrated.
    [Theory]
    [InlineData("{\"DriverId\":2}", true)]
    [InlineData("{\"Calibrated\":false}", false)]
    [InlineData("{\"Calibrated\":true}", true)]
    public void Calibrated_ExistingSettings_KeepTheirValue_OrCalibrated(string json, bool expected)
        => Assert.Equal(expected, JsonSerializer.Deserialize<AxisSettings>(json)!.Calibrated);

    [Fact]
    public void Calibrated_NotForANewSystem()
        => Assert.False(AxisSettings.ForNewSystem(driverId: 1).Calibrated);

    // Manual §7: the stops are measured by the motor at calibration Done; an older settings file has none (calibrate
    // again before Center All centers such an axis).
    [Fact]
    public void MotorStops_NotMeasured_InAnOlderSettingsFile()
        => Assert.False(JsonSerializer.Deserialize<AxisSettings>("{\"DriverId\":2}")!.MotorStopsMeasured);

    [Fact]
    public void SendPosition_Scale_FullLeftIs0_CenterIs512_FullRightIs1024_TwoDecimals()
    {
        var s = new AxisSettings { FullLeftPosition = -3000, FullRightPosition = 2000 };
        Assert.Equal(0.0, SimInputMath.ToSimAxis(-3000, s));
        Assert.Equal(512.0, SimInputMath.ToSimAxis(0, s));
        Assert.Equal(1024.0, SimInputMath.ToSimAxis(2000, s));
        Assert.Equal(512.26, SimInputMath.ToSimAxis(1, s)); // 512.256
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

    // ---- Manual §9: MotorResponse 0-100 -> 5-1000 ----
    [Fact]
    public void MotorResponse_Range_MatchesManual()
    {
        Assert.Equal(5, AxisSettings.ConvertMotorResponseToActual(0));
        Assert.Equal(1000, AxisSettings.ConvertMotorResponseToActual(100));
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
            DriverId = 3, MotorSpeedRpm = 12, TargetFilterAlpha = 0.35, Enabled = true, MotorResponse = 33,
            HydraulicOffTorquePercent = 66, AutopilotOverridePercent = 12, StallAdditionalTorquePercent = 90,
            TurnDampingPercent = 15
        };
        var back = JsonSerializer.Deserialize<AxisSettings>(JsonSerializer.Serialize(s))!;
        Assert.Equal(JsonSerializer.Serialize(s), JsonSerializer.Serialize(back));
        Assert.Equal("10.0.0.7", back.RS485Ip);
    }

    // ---- Manual §13 Airspeed Additional Torque ----
    [Theory]
    [InlineData(150, 0.19)] // about a fifth
    [InlineData(250, 0.54)] // half
    [InlineData(340, 1.0)]
    [InlineData(400, 1.0)]
    public void Airspeed_GrowsWithTheSquareOfTheSpeed(double knots, double share)
        => Assert.Equal(share, TorqueMath.AirspeedShare(knots), 0.01);

    // ---- Manual §13 Stall Additional Torque ----
    [Fact]
    public void Stall_AgainstPullingBack_WhileTheShakerRuns_UpTo300Percent()
    {
        // Manual: none at center, rising to the setting's share of the full-aft force at full aft, none pushing forward;
        // in over half a second, held while the shaker runs, out over one second. 300 % = four times the force.
        var a = new Axis("Pitch", new AxisSettings
        {
            FullLeftPosition = -1000, FullRightPosition = 1000, MinTorquePercent = 5, MaxTorquePercent = 20,
            StallAdditionalTorquePercent = 300
        });
        const long t0 = 1_000_000;
        a.SetStallWarning(true, t0);
        Assert.Equal(80.0, a.ComputeTorque(1000, t0 + 500).DisplayPercent, 6);  // full aft: 4 × 20
        Assert.Equal(80.0, a.ComputeTorque(1000, t0 + 30_000).DisplayPercent, 6);
        Assert.Equal(5.0, a.ComputeTorque(0, t0 + 30_000).DisplayPercent, 6);    // center
        Assert.Equal(20.0, a.ComputeTorque(-1000, t0 + 30_000).DisplayPercent, 6); // full forward
        a.SetStallWarning(false, t0 + 30_000);
        Assert.Equal(20.0, a.ComputeTorque(1000, t0 + 31_000).DisplayPercent, 6);
    }

    // ---- Manual §14 Tiller Turn Damping ----
    [Fact]
    public void TurnDamping_DefaultsToOff()
        => Assert.Equal(0, new AxisSettings().TurnDampingPercent);

    [Fact]
    public void TurnDamping_AddsSettingPerSideTravelPerSecond()
    {
        // Manual: Turn Damping 10, near full travel, at one center-to-full travel per second, adds 16% (× 1.6); twice as fast, 32%.
        // Toward center it only resists speed above the Self Centering Speed. Near center it is scaled by the
        // position-based torque: Min / Max Torque (here 10 / 30, a third) at center.
        var s = new AxisSettings
        {
            FullLeftPosition = -10000, FullRightPosition = 10000, TurnDampingPercent = 10, MinTorquePercent = 10, MaxTorquePercent = 30
        };
        Assert.Equal(16.0, TorqueMath.TurnDampingDisplayPercent(10000, 10.0, s, 5.0), 6);
        Assert.Equal(32.0, TorqueMath.TurnDampingDisplayPercent(10000, 20.0, s, 5.0), 6);
        Assert.Equal(0.0, TorqueMath.TurnDampingDisplayPercent(10000, -4.0, s, 5.0), 6);
        Assert.Equal(8.0, TorqueMath.TurnDampingDisplayPercent(10000, -10.0, s, 5.0), 6);
        Assert.Equal(16.0 / 3.0, TorqueMath.TurnDampingDisplayPercent(0, 10.0, s, 5.0), 6);
        Assert.Equal(32.0 / 3.0, TorqueMath.TurnDampingDisplayPercent(5000, 10.0, s, 5.0), 6); // halfway: 20 of 30 Max
    }

    // ---- Renamed settings: files saved with the old names keep their values ----
    [Fact]
    public void AxisSettings_Json_OldNames_AreMigrated()
    {
        var back = JsonSerializer.Deserialize<AxisSettings>("{\"Dampening\":33,\"FrictionPercent\":55}")!;
        Assert.Equal(33, back.MotorResponse);
        Assert.Equal(55, back.TurnDampingPercent);
    }

    [Fact]
    public void AxisSettings_Json_WritesOnlyTheNewNames()
    {
        var json = JsonSerializer.Serialize(new AxisSettings { MotorResponse = 33, TurnDampingPercent = 55 });
        Assert.Contains("\"MotorResponse\":33", json);
        Assert.Contains("\"TurnDampingPercent\":55", json);
        Assert.DoesNotContain("\"Dampening\"", json);
        Assert.DoesNotContain("FrictionPercent", json);
    }

    [Fact]
    public void AxisSettings_Json_NewNames_AreRead()
    {
        var back = JsonSerializer.Deserialize<AxisSettings>("{\"MotorResponse\":33,\"TurnDampingPercent\":55}")!;
        Assert.Equal(33, back.MotorResponse);
        Assert.Equal(55, back.TurnDampingPercent);
    }

    [Fact]
    public void AxisSettings_Json_MissingFieldsFallBackToDefaults()
    {
        var back = JsonSerializer.Deserialize<AxisSettings>("{\"DriverId\":4}")!;
        Assert.Equal(4, back.DriverId);
        Assert.Equal(new AxisSettings().MaxTorquePercent, back.MaxTorquePercent);
    }

    [Fact]
    public void AirspeedAdditionalTorque_GoesUpTo100Percent()
    {
        var axis = new Axis("Pitch", new AxisSettings { AirspeedAdditionalTorquePercent = 100 }) { AirspeedIas = 340 };
        Assert.Equal(100, axis.CalculateAirspeedAdditionalTorqueDisplayPercent(), 6);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(29, 29)]
    [InlineData(500, 100)]
    public void AirspeedAdditionalTorque_InASettingsFile_IsKeptInRange(double saved, double expected)
        => Assert.Equal(expected,
            System.Text.Json.JsonSerializer.Deserialize<AxisSettings>($"{{\"AirspeedAdditionalTorquePercent\":{saved}}}")!.AirspeedAdditionalTorquePercent);
}
