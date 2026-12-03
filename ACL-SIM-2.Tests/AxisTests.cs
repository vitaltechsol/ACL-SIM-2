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
        a.CalibrationMode = true; a.MotorIsMoving = true; a.HydraulicsOn = false;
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

    [Fact]
    public void Trimming_UsesMovingTorque()
    {
        var a = Make(cfg: s => s.MovingTorquePercentage = 40);
        a.IsTrimming = true;
        a.RecalculateTorqueTarget();
        Assert.Equal(AxisSettings.TorqueActualMax * 0.40, a.TorqueTarget, 6);
    }

    [Fact]
    public void HydraulicsOff_UsesFixedHydraulicOffTorque_InBothDirections()
    {
        var a = Make(cfg: s => s.HydraulicOffTorquePercent = 80);
        a.HydraulicsOn = false;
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
        a.HydraulicsOn = false; a.MotorIsMoving = true;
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
        var a = Make("Pitch"); a.AirspeedIas = 500; a.HydraulicsOn = false;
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
