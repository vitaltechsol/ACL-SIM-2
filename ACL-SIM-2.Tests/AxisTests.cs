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
        return new Axis(name, s, new FeelConfig { Pitch = FeelConfig.Boeing737.Pitch }); // Roll: even rise (its curves: FeelCurveTests)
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
    public void StallFeel_RampsIn_HeldWhileTheShakerRuns_FadesOut()
    {
        // Airspeed 0: full aft is Max 50, the stall share 50% of it.
        var a = Make("Pitch", s => s.StallAdditionalTorquePercent = 50);
        const long t0 = 1_000_000;

        Assert.Equal(500, a.SetStallWarning(true, t0));
        Assert.Equal(0, a.SetStallWarning(true, t0 + 100)); // already heading there: the ramp does not restart
        Assert.Equal(50.0, a.ComputeTorque(2000, t0).DisplayPercent, 6);         // never steps
        Assert.Equal(62.5, a.ComputeTorque(2000, t0 + 250).DisplayPercent, 6);
        Assert.Equal(75.0, a.ComputeTorque(2000, t0 + 500).DisplayPercent, 6);
        Assert.Equal(75.0, a.ComputeTorque(2000, t0 + 60_000).DisplayPercent, 6); // held, however long
        Assert.Equal(50.0, a.ComputeTorque(-1000, t0 + 60_000).DisplayPercent, 6); // forward: normal feel

        Assert.Equal(1000, a.SetStallWarning(false, t0 + 60_000));
        Assert.Equal(62.5, a.ComputeTorque(2000, t0 + 60_500).DisplayPercent, 6);
        Assert.Equal(50.0, a.ComputeTorque(2000, t0 + 61_000).DisplayPercent, 6);
    }

    [Fact]
    public void StallFeel_ShakerStoppingMidRise_FadesFromWhereItGot()
    {
        var a = Make("Pitch", s => s.StallAdditionalTorquePercent = 50);
        const long t0 = 1_000_000;
        a.SetStallWarning(true, t0);
        Assert.Equal(500, a.SetStallWarning(false, t0 + 250)); // at 0.5: half the fall time
        Assert.Equal(0.5, a.StallFeelLevel(t0 + 250), 6);
        Assert.Equal(0.25, a.StallFeelLevel(t0 + 500), 6);
        Assert.Equal(0.0, a.StallFeelLevel(t0 + 750), 6);
    }

    // ---- Turn damping (control speed from encoder readings) ----

    private const double T0 = 1_000_000; // Stopwatch ms of the first reading in these tests

    // Feeds readings every 10 ms from `from` at `unitsPerMs`, starting at `startMs`; returns the last position.
    // A reading at the same time as the previous one is ignored, so a move can continue where the last one ended.
    private static double Move(Axis a, double from, double unitsPerMs, double startMs, double durationMs)
    {
        var position = from;
        for (var t = 0.0; t <= durationMs; t += 10)
        {
            position = from + unitsPerMs * t;
            a.NoteEncoderReading(position, startMs + t);
        }
        return position;
    }

    [Fact]
    public void TurnDamping_AddsToPositionalTorque_WhileMovingAway()
    {
        var a = Make("Tiller", s => s.TurnDampingPercent = 10); // sides 1000 / 2000: 1.5 units/ms = one travel per second
        var position = Move(a, 0, 1.5, T0, 300);              // ends at +450
        var r = a.ComputeTorque(position, Environment.TickCount64);
        var positional = 10 + 40 * (position / 2000.0);
        Assert.Equal(positional + 10 * AxisSettings.TurnDampingScale * positional / 50.0, r.DisplayPercent, 1); // turn damping scaled by position torque / Max
    }

    [Fact]
    public void TurnDamping_FallsSlowly_WhenTheControlStops()
    {
        // A slow push never has a steady speed: turn damping that followed every dip pumped the torque limit (vibration).
        var a = Make("Tiller", s => s.TurnDampingPercent = 10);
        var position = Move(a, 0, 1.5, T0, 300);
        var moving = a.TurnDampingDisplayPercent;
        Assert.True(moving > 1.0);

        Move(a, position, 0.0, T0 + 300, 150); // stopped, still pushed away (no movement toward center)
        Assert.InRange(a.TurnDampingDisplayPercent, 0.5 * moving, 0.7 * moving); // ~exp(-150 / 300) = 0.61
    }

    [Fact]
    public void TurnDamping_FallsQuickly_WhenTheControlReturnsTowardCenter()
    {
        var a = Make("Tiller", s => s.TurnDampingPercent = 10);
        var position = Move(a, 0, 1.5, T0, 300);
        var moving = a.TurnDampingDisplayPercent;

        Move(a, position, -0.2, T0 + 300, 150); // back toward center, slower than the self-centering speed
        Assert.True(a.TurnDampingDisplayPercent < 0.15 * moving);
    }

    [Fact]
    public void TurnDamping_IsZero_WhileTheMotorMovesTheControl()
    {
        var a = Make("Tiller", s => s.TurnDampingPercent = 10);
        a.MotorIsMoving = true;
        Move(a, 0, 1.5, T0, 300);
        a.MotorIsMoving = false;
        Assert.Equal(0.0, a.TurnDampingDisplayPercent);
    }

    [Fact]
    public void TurnDamping_IsZero_AtOnce_WhenTheSettingIsSetToZero()
    {
        var a = Make("Tiller", s => s.TurnDampingPercent = 10);
        Move(a, 0, 1.5, T0, 300);
        a.Settings.TurnDampingPercent = 0;
        Assert.Equal(0.0, a.TurnDampingDisplayPercent);
    }

    [Fact]
    public void TurnDamping_NotApplied_WhileMotorMovesOrWithoutHydraulics()
    {
        var a = Make("Tiller", s => { s.TurnDampingPercent = 10; s.MovingTorquePercentage = 20; s.HydraulicOffTorquePercent = 30; });
        var position = Move(a, 0, 1.5, T0, 300);

        a.MotorIsMoving = true;
        Assert.Equal(20.0, a.ComputeTorque(position, Environment.TickCount64).DisplayPercent, 6);

        a.MotorIsMoving = false;
        a.SetHydraulicPower(0.0, 0, immediate: true);
        Assert.Equal(30.0, a.ComputeTorque(position, Environment.TickCount64).DisplayPercent, 6);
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
    public void AirspeedTorque_Pitch_GrowsWithTheSquareOfTheSpeed_FullAt340Kts()
    {
        var a = Make("Pitch", s => s.AirspeedAdditionalTorquePercent = 20);
        a.AirspeedIas = 0;   Assert.Equal(0.0, a.CalculateAirspeedAdditionalTorqueDisplayPercent(), 6);
        a.AirspeedIas = 170; Assert.Equal(5.0, a.CalculateAirspeedAdditionalTorqueDisplayPercent(), 6);
        a.AirspeedIas = 340; Assert.Equal(20.0, a.CalculateAirspeedAdditionalTorqueDisplayPercent(), 6);
    }

    [Fact]
    public void AirspeedTorque_Pitch_ClampsSpeedAbove340AndBelowZero()
    {
        var a = Make("Pitch", s => s.AirspeedAdditionalTorquePercent = 20);
        a.AirspeedIas = 900; Assert.Equal(20.0, a.CalculateAirspeedAdditionalTorqueDisplayPercent(), 6);
        a.AirspeedIas = -50; Assert.Equal(0.0, a.CalculateAirspeedAdditionalTorqueDisplayPercent(), 6);
        a.AirspeedIas = double.NaN; Assert.Equal(0.0, a.CalculateAirspeedAdditionalTorqueDisplayPercent(), 6);
    }

    [Theory]
    [InlineData(0, 0.0)]        // center: the breakout force does not change with the speed
    [InlineData(2000, 20.0)]    // full aft
    [InlineData(-1000, 20.0)]   // full forward
    [InlineData(1000, 10.0)]    // half aft: half, whatever the feel curve
    public void AirspeedTorque_Pitch_RisesEvenlyFromCenter(double position, double expected)
    {
        var a = Make("Pitch", s => s.AirspeedAdditionalTorquePercent = 20);
        var still = a.ComputeTorque(position, 0).DisplayPercent;
        a.AirspeedIas = 340;
        var fast = a.ComputeTorque(position, 0);
        Assert.Equal(expected, fast.DisplayPercent - still, 0.01);
        Assert.Equal(expected, fast.AirspeedAdditionalPercent, 0.01); // what the main window shows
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
        a.UpdateFromEncoder(2000);
        Assert.Equal(100.0, a.CalculateTotalEncoderTorqueDisplayPercent());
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
