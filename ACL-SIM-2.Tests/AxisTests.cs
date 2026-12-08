using ACL_SIM_2.Models;

namespace ACL_SIM_2.Tests;

/// <summary>
/// Torque model tests for <see cref="Axis"/> (Manual §8 Torque, §10 Moving Torque, §11 Hydraulics, §13 Pitch extras).
/// </summary>
public class AxisTests
{
    private static Axis Make(string name = "Roll", Action<AxisSettings>? cfg = null)
    {
        var s = new AxisSettings { FullLeftPosition = -1000, FullRightPosition = 2000, MinTorquePercent = 10, MaxTorquePercent = 50 };
        cfg?.Invoke(s);
        return new Axis(name, s);
    }

    [Fact]
    public void NewAxis_HydraulicsOnByDefault() => Assert.True(Make().HydraulicsOn);

    [Fact]
    public void Torque_AtCenter_IsMinTorque()
    {
        var a = Make();
        a.UpdateFromEncoder(0);
        Assert.Equal(AxisSettings.TorqueActualMax * 0.10, a.TorqueTarget, 6);
    }

    [Fact]
    public void Torque_AtFullRight_IsMaxTorque()
    {
        var a = Make();
        a.UpdateFromEncoder(2000);
        Assert.Equal(AxisSettings.TorqueActualMax * 0.50, a.TorqueTarget, 6);
    }

    [Fact]
    public void Torque_AtFullLeft_IsMaxTorque()
    {
        var a = Make();
        a.UpdateFromEncoder(-1000);
        Assert.Equal(AxisSettings.TorqueActualMax * 0.50, a.TorqueTarget, 6);
    }

    [Fact]
    public void Torque_UsesDirectionAwareRange_HalfLeftEqualsHalfRight()
    {
        var left = Make(); left.UpdateFromEncoder(-500);
        var right = Make(); right.UpdateFromEncoder(1000);
        Assert.Equal(right.TorqueTarget, left.TorqueTarget, 6);
    }

    [Fact]
    public void Torque_BeyondFullRange_IsClampedToMax()
    {
        var a = Make();
        a.UpdateFromEncoder(99999);
        Assert.Equal(AxisSettings.TorqueActualMax * 0.50, a.TorqueTarget, 6);
    }

    [Fact]
    public void Torque_IsRelativeToEncoderCenterOffset()
    {
        var a = Make();
        a.EncoderCenterOffset = 5000;
        a.UpdateFromEncoder(5000);
        Assert.Equal(AxisSettings.TorqueActualMax * 0.10, a.TorqueTarget, 6);
        a.UpdateFromEncoder(7000);
        Assert.Equal(AxisSettings.TorqueActualMax * 0.50, a.TorqueTarget, 6);
    }

    [Fact]
    public void CalibrationMode_ForcesZeroTorque()
    {
        var a = Make();
        a.CalibrationMode = true;
        a.UpdateFromEncoder(1500);
        Assert.Equal(0.0, a.TorqueTarget);
    }

    [Fact]
    public void CalibrationMode_WinsOverMovingAndHydraulicsOff()
    {
        var a = Make();
        a.CalibrationMode = true; a.MotorIsMoving = true; a.SetHydraulicPower(0.0, 0);
        a.RecalculateTorqueTarget();
        Assert.Equal(0.0, a.TorqueTarget);
    }

    [Fact]
    public void MotorMoving_UsesMovingTorque_NotPositionTorque()
    {
        var a = Make(cfg: s => s.MovingTorquePercentage = 20);
        a.MotorIsMoving = true;
        a.UpdateFromEncoder(2000);
        Assert.Equal(AxisSettings.TorqueActualMax * 0.20, a.TorqueTarget, 6);
    }

    // Trimming keeps position-based torque around the trim-shifted center (what is written to the drive),
    // with Min Torque x4 (capped at Max) near the trim target so the motor can finish the trim move.
    [Fact]
    public void Trimming_NearCenter_UsesTrimAssistMinTorque()
    {
        var a = Make(cfg: s => s.MovingTorquePercentage = 40);
        a.IsTrimming = true;
        a.SetTrimAssist(1.0, 0); // the trim move ramps the assist in; long done by now
        a.UpdateFromEncoder(0);
        Assert.Equal(AxisSettings.TorqueActualMax * 0.40, a.TorqueTarget, 6); // min 10% x4
    }

    [Fact]
    public void Trimming_WhileMotorMoving_StillUsesPositionTorque()
    {
        var a = Make(cfg: s => s.MovingTorquePercentage = 20);
        a.IsTrimming = true; a.MotorIsMoving = true;
        a.UpdateFromEncoder(2000);
        Assert.Equal(AxisSettings.TorqueActualMax * 0.50, a.TorqueTarget, 6);
    }

    [Fact]
    public void Trimming_AwayFromCenter_UsesNormalPositionTorque()
    {
        var a = Make();
        a.IsTrimming = true;
        a.UpdateFromEncoder(1000); // half of right travel
        Assert.Equal(AxisSettings.TorqueActualMax * 0.30, a.TorqueTarget, 6);
    }

    [Fact]
    public void Trimming_HydraulicsOff_UsesHydraulicOffTorque()
    {
        var a = Make(cfg: s => s.HydraulicOffTorquePercent = 80);
        a.IsTrimming = true; a.SetHydraulicPower(0.0, 0);
        a.UpdateFromEncoder(0);
        Assert.Equal(AxisSettings.TorqueActualMax * 0.80, a.TorqueTarget, 6);
    }

    [Fact]
    public void StallTorque_AddsShareOfPositionTorque_UntilExpiry()
    {
        var a = Make("Pitch", s => { s.StallAdditionalTorquePercent = 50; s.AirspeedAdditionalTorquePercent = 1; });
        var now = Environment.TickCount64;
        a.ActivateStallTorque(now + 2000);

        var active = a.ComputeTorque(0, now);
        Assert.Equal(15.0, active.DisplayPercent, 6); // 10% min + 50% of it

        var expired = a.ComputeTorque(0, now + 2000);
        Assert.Equal(10.0, expired.DisplayPercent, 6);
    }

    [Fact]
    public void ComputeTorque_UsesGivenPosition_NotStoredEncoderPosition()
    {
        var a = Make();
        a.UpdateFromEncoder(0);
        var r = a.ComputeTorque(2000, Environment.TickCount64);
        Assert.Equal(TorqueMode.Positional, r.Mode);
        Assert.Equal(50.0, r.DisplayPercent, 6);
    }

    [Fact]
    public void ComputeTorque_MatchesTorqueTarget()
    {
        var a = Make("Pitch"); a.AirspeedIas = 300;
        a.UpdateFromEncoder(-400);
        var r = a.ComputeTorque(-400, Environment.TickCount64);
        Assert.Equal(a.TorqueTarget, a.Settings.ConvertTorqueDisplayToActual(r.DisplayPercent), 6);
        Assert.Equal(a.AirspeedAdditionalTorqueAppliedPercent, r.AirspeedAdditionalPercent, 6);
    }

    [Fact]
    public void HydraulicsOff_UsesFixedHydraulicOffTorque_InBothDirections()
    {
        var a = Make(cfg: s => s.HydraulicOffTorquePercent = 80);
        a.SetHydraulicPower(0.0, 0);
        a.UpdateFromEncoder(-1000);
        var left = a.TorqueTarget;
        a.UpdateFromEncoder(2000);
        Assert.Equal(left, a.TorqueTarget);
        Assert.Equal(AxisSettings.TorqueActualMax * 0.80, a.TorqueTarget, 6);
    }

    [Fact]
    public void MovingTorque_TakesPriorityOverHydraulicsOff()
    {
        var a = Make(cfg: s => { s.MovingTorquePercentage = 20; s.HydraulicOffTorquePercent = 80; });
        a.SetHydraulicPower(0.0, 0); a.MotorIsMoving = true;
        a.RecalculateTorqueTarget();
        Assert.Equal(AxisSettings.TorqueActualMax * 0.20, a.TorqueTarget, 6);
    }

    // ---- Airspeed (Pitch only) ----

    [Theory]
    [InlineData("Roll")]
    [InlineData("Rudder")]
    [InlineData("Tiller")]
    public void AirspeedTorque_NonPitch_IsZero(string name)
    {
        var a = Make(name); a.AirspeedIas = 400;
        Assert.Equal(0.0, a.CalculateAirspeedAdditionalTorqueDisplayPercent());
    }

    [Fact]
    public void AirspeedTorque_Pitch_ScalesLinearlyTo500Kts()
    {
        var a = Make("Pitch", s => s.AirspeedAdditionalTorquePercent = 20);
        a.AirspeedIas = 0;   Assert.Equal(0.0, a.CalculateAirspeedAdditionalTorqueDisplayPercent(), 6);
        a.AirspeedIas = 250; Assert.Equal(10.0, a.CalculateAirspeedAdditionalTorqueDisplayPercent(), 6);
        a.AirspeedIas = 500; Assert.Equal(20.0, a.CalculateAirspeedAdditionalTorqueDisplayPercent(), 6);
    }

    [Fact]
    public void AirspeedTorque_Pitch_ClampsSpeedAbove500AndBelowZero()
    {
        var a = Make("Pitch", s => s.AirspeedAdditionalTorquePercent = 20);
        a.AirspeedIas = 900; Assert.Equal(20.0, a.CalculateAirspeedAdditionalTorqueDisplayPercent(), 6);
        a.AirspeedIas = -50; Assert.Equal(0.0, a.CalculateAirspeedAdditionalTorqueDisplayPercent(), 6);
    }

    [Fact]
    public void AirspeedTorque_Pitch_NameIsCaseInsensitive()
    {
        var a = Make("PITCH", s => s.AirspeedAdditionalTorquePercent = 10); a.AirspeedIas = 500;
        Assert.Equal(10.0, a.CalculateAirspeedAdditionalTorqueDisplayPercent(), 6);
    }

    [Fact]
    public void TotalTorque_IsCappedAt100Display()
    {
        var a = Make("Pitch", s => { s.MinTorquePercent = 90; s.MaxTorquePercent = 100; s.AirspeedAdditionalTorquePercent = 50; });
        a.AirspeedIas = 500;
        Assert.Equal(100.0, a.CalculateTotalEncoderTorqueDisplayPercent());
        a.UpdateFromEncoder(0);
        Assert.Equal(AxisSettings.TorqueActualMax, a.TorqueTarget, 6);
    }

    [Fact]
    public void AirspeedTorque_NotApplied_WhileMoving()
    {
        var a = Make("Pitch"); a.AirspeedIas = 500; a.MotorIsMoving = true;
        a.RecalculateTorqueTarget();
        Assert.Equal(0.0, a.AirspeedAdditionalTorqueAppliedPercent);
    }

    [Fact]
    public void AirspeedTorque_NotApplied_WhenHydraulicsOff()
    {
        var a = Make("Pitch"); a.AirspeedIas = 500; a.SetHydraulicPower(0.0, 0);
        a.RecalculateTorqueTarget();
        Assert.Equal(0.0, a.AirspeedAdditionalTorqueAppliedPercent);
    }

    [Fact]
    public void UpdateFromEncoder_StoresPosition()
    {
        var a = Make(); a.UpdateFromEncoder(123.5);
        Assert.Equal(123.5, a.EncoderPosition);
    }

    [Fact]
    public void Torque_ZeroCalibratedRange_DoesNotProduceNaNOrInfinity()
    {
        var a = Make(cfg: s => { s.FullLeftPosition = 0; s.FullRightPosition = 0; });
        a.UpdateFromEncoder(100);
        Assert.False(double.IsNaN(a.TorqueTarget) || double.IsInfinity(a.TorqueTarget));
    }
}
