using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;

namespace ACL_SIM_2.Tests;

/// <summary>Trim move speed sizing and the trim assist ramp.</summary>
public class TrimMotionTests
{
    private const int Fade = TorqueMath.TrimAssistFadeMs;

    [Theory]
    [InlineData(37, 220, 20, 1)]    // field case: ~37 units per ~220 ms ≈ 1 RPM, not the old fixed 8
    [InlineData(80, 220, 20, 2)]
    [InlineData(5, 220, 20, 1)]     // never below 1 RPM
    [InlineData(5000, 220, 20, 20)] // capped at Motor Max Speed
    [InlineData(-37, 220, 20, 1)]
    public void TrimRpm_LastsAboutOneInterval(int units, double intervalMs, int maxRpm, int expected)
        => Assert.Equal(expected, TrimMoveController.RpmFor(units, intervalMs, maxRpm));

    [Fact]
    public void Ramp_MovesAtOneFullFadePerFadeTime_AndStopsAtTheTarget()
    {
        Assert.Equal(0.0, TorqueMath.TrimAssistRamp(0, 1, 1000, 1000), 9);
        Assert.Equal(0.5, TorqueMath.TrimAssistRamp(0, 1, 1000, 1000 + Fade / 2), 9);
        Assert.Equal(1.0, TorqueMath.TrimAssistRamp(0, 1, 1000, 1000 + 10 * Fade), 9);

        Assert.Equal(0.5, TorqueMath.TrimAssistRamp(1, 0, 1000, 1000 + Fade / 2), 9);
        Assert.Equal(0.0, TorqueMath.TrimAssistRamp(1, 0, 1000, 1000 + 10 * Fade), 9);

        // A small change takes the full fade time too (a quick rise releases the drive's built-up effort).
        Assert.Equal(0.8, TorqueMath.TrimAssistRamp(0.6, 1.0, 1000, 1000 + Fade / 2), 9);
        Assert.Equal(1.0, TorqueMath.TrimAssistRamp(0.6, 1.0, 1000, 1000 + Fade), 9);
    }

    [Fact]
    public void PartialAssist_BlendsMinTorque()
    {
        var s = new AxisSettings { FullLeftPosition = -2000, FullRightPosition = 2000, MinTorquePercent = 10, MaxTorquePercent = 50 };
        Assert.Equal(10.0, TorqueMath.PositionalDisplayPercent(0, s, 0.0, 0, 0.0), 9);
        Assert.Equal(25.0, TorqueMath.PositionalDisplayPercent(0, s, 0.5, 0, 0.0), 9); // halfway from 10 to 40
        Assert.Equal(40.0, TorqueMath.PositionalDisplayPercent(0, s, 1.0, 0, 0.0), 9);
    }

    [Fact]
    public void Axis_TrimAssist_RampsFromWhereItIs_AndHoldsItsLevel()
    {
        var a = new Axis("Roll", feel: new FeelConfig());
        Assert.Equal(0.0, a.TrimAssistLevel(0), 9);

        a.SetTrimAssist(1.0, 10_000);                 // trim starts: fade in
        Assert.Equal(0.5, a.TrimAssistLevel(10_000 + Fade / 2), 9);
        Assert.Equal(1.0, a.TrimAssistLevel(10_000 + Fade), 9);

        a.SetTrimAssist(0.0, 20_000);                 // trim ends: fade out...
        a.SetTrimAssist(0.6, 20_000 + Fade / 2);      // ...control sags at 0.5: hold a bit above
        Assert.Equal(0.6, a.TrimAssistLevel(30_000), 9); // held after trimming, until the next change

        a.SetTrimAssist(1.0, 40_000);                 // next trim fades in from the held level (no drop)
        Assert.Equal(0.6, a.TrimAssistLevel(40_000), 9);
        Assert.Equal(1.0, a.TrimAssistLevel(40_000 + Fade), 9);

        a.ResetTrimAssist();                          // Center Controls
        Assert.Equal(0.0, a.TrimAssistLevel(50_000), 9);
    }

    [Fact]
    public void TrimTorque_DefaultsTo4xMinTorque_CappedAtMax()
    {
        Assert.Equal(6.8, new AxisSettings { MinTorquePercent = 1.7, MaxTorquePercent = 44 }.EffectiveTrimTorquePercent, 9);
        Assert.Equal(30, new AxisSettings { MinTorquePercent = 10, MaxTorquePercent = 30 }.EffectiveTrimTorquePercent, 9);
        Assert.Equal(7, new AxisSettings { MinTorquePercent = 1, TrimTorquePercent = 7 }.EffectiveTrimTorquePercent, 9);
    }

    [Fact]
    public void TrimTorque_IsWhatTheFullAssistApplies_IndependentOfMinTorque()
    {
        // The field case: Min Torque 1 % gave only 4 % while trimming and the wheel stalled; Trim Torque sets it directly.
        var s = new AxisSettings { FullLeftPosition = -2000, FullRightPosition = 2000, MinTorquePercent = 1, MaxTorquePercent = 44, TrimTorquePercent = 7 };
        Assert.Equal(1.0, TorqueMath.PositionalDisplayPercent(0, s, 0.0, 0, 0.0), 9);
        Assert.Equal(7.0, TorqueMath.PositionalDisplayPercent(0, s, 1.0, 0, 0.0), 9);
        Assert.Equal(4.0, TorqueMath.PositionalDisplayPercent(0, s, 0.5, 0, 0.0), 9);

        // Never below Min Torque.
        s.TrimTorquePercent = 0.5;
        Assert.Equal(1.0, TorqueMath.PositionalDisplayPercent(0, s, 1.0, 0, 0.0), 9);
    }

    [Fact]
    public void TrimTorque_RoundTripsThroughJson_AndStaysUnsetWhenAbsent()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new AxisSettings { TrimTorquePercent = 7 });
        Assert.DoesNotContain("EffectiveTrimTorquePercent", json);
        Assert.Equal(7, System.Text.Json.JsonSerializer.Deserialize<AxisSettings>(json)!.TrimTorquePercent);
        Assert.Null(System.Text.Json.JsonSerializer.Deserialize<AxisSettings>("{\"MinTorquePercent\":2}")!.TrimTorquePercent);
        Assert.Equal(7, new AxisSettings().CopyFrom(new AxisSettings { TrimTorquePercent = 7 }).TrimTorquePercent);
    }

    [Theory]
    [InlineData(-10541, 9977, 0.0003, 3.08)] // this rig: the 3 units that were tuned on it
    [InlineData(-10541, 9977, 0.0005, 5.13)]
    [InlineData(-1000, 1000, 0.0003, 2.0)]   // a coarse encoder / short travel: never below 2 units
    public void TrimTolerances_ScaleWithTheCalibratedTravel(double left, double right, double fraction, double expected)
        => Assert.Equal(expected, TrimMath.TravelUnits(new AxisSettings { FullLeftPosition = left, FullRightPosition = right }, fraction), 2);

    // Trim assist gate (TrimMath.TrimAssistMayStart): not while the drive command is behind the control in the trim
    // direction, where more torque only pulls the control the wrong way (toward the command).
    [Theory]
    [InlineData(-1, -89, -93)]  // trim-tests run-3: wheel 4 units short of the command, trim going the other way
    [InlineData(-1, 1200, 1080)] // Wheel left 120+ units short by the last trim, trim now coming toward it
    public void AssistGate_CommandBehindTheControl_Waits(int direction, double command, double feedback)
        => Assert.False(TrimMath.TrimAssistMayStart(direction, command, feedback, 3));

    [Theory]
    [InlineData(-1, -93, -93)]  // command on the control: nothing to pull the wrong way
    [InlineData(-1, -91, -93)]  // within the 3-unit noise band
    [InlineData(-1, -97, -93)]  // command ahead in the trim direction
    [InlineData(+1, 104, 100)]
    public void AssistGate_CommandNotBehindTheControl_StartsTheAssist(int direction, double command, double feedback)
        => Assert.True(TrimMath.TrimAssistMayStart(direction, command, feedback, 3));

    [Fact]
    public void Axis_TrimAssist_RepeatingTheSameTarget_DoesNotRestartTheFade()
    {
        // The trim loop sets the target on every pass (~100 ms); the fade must still finish in one fade time.
        var a = new Axis("Roll", feel: new FeelConfig());
        a.SetTrimAssist(1.0, 0);
        for (var t = 100; t < Fade; t += 100) a.SetTrimAssist(1.0, t);
        Assert.Equal(1.0, a.TrimAssistLevel(Fade), 9);
    }

    [Theory]
    [InlineData(+1, -100, 100)]  // trim moving up, control 100 below the trim center: 100 behind
    [InlineData(+1, +200, -200)] // control 200 above it: 200 ahead (negative)
    [InlineData(-1, +100, 100)]  // trim moving down, control above: behind
    public void TrimLag_IsMeasuredAlongTheTrimDirection(int direction, double relative, double expected)
        => Assert.Equal(expected, TrimMath.TrimLag(relative, direction), 9);

    private static Axis TrimmingRoll()
    {
        var a = new Axis("Roll", new AxisSettings { FullLeftPosition = -10000, FullRightPosition = 10000, MinTorquePercent = 1, MaxTorquePercent = 44, TrimTorquePercent = 10 }, new FeelConfig());
        a.IsTrimming = true;
        a.TrimDirection = +1;
        a.SetTrimAssist(1.0, 0);
        return a;
    }

    [Fact]
    public void Regression_TrimCenterPassingAHeldControl_IsPlainPositionTorque_5_4_3_2_1_Met_1_2_3_4()
    {
        // The wheel is held by hand at 1000; the trim center moves up to it and on past it. Reported: 5,4,3,2,1,10,10,10.
        // Wanted: position torque all the way — falling to Min Torque where they meet, then rising again; never Trim Torque.
        var a = TrimmingRoll();
        const double held = 1000;

        var torques = new List<(double Center, double Torque)>();
        for (var center = 0.0; center <= 2000; center += 5)
        {
            a.EncoderCenterOffset = center;
            a.NoteTrimControlPosition(held); // what the trim loop does on every poll
            var torque = a.ComputeTorque(held, 10_000).DisplayPercent;
            var positional = TorqueMath.PositionalDisplayPercent(held - center, a.Settings, 0.0, 0, 0.0);
            Assert.Equal(positional, torque, 6);
            torques.Add((center, torque));
        }

        Assert.Equal(1.0, torques.Single(t => t.Center == held).Torque, 6);     // met: Min Torque
        Assert.True(torques.Take(200).Zip(torques.Skip(1)).All(p => p.Second.Torque <= p.First.Torque)); // falling before
        Assert.True(torques.Skip(200).Zip(torques.Skip(201)).All(p => p.Second.Torque >= p.First.Torque)); // rising after
        Assert.True(torques[^1].Torque < 10.0, $"{torques[^1].Torque:F2}");    // 10 % of travel past: 1 + 0.1 * 43 = 5.3, not Trim Torque
    }

    [Theory]
    [InlineData(0)]   // right on the moving trim center
    [InlineData(10)]  // following closely
    [InlineData(85)]  // typical lag of a held trim
    [InlineData(400)] // falling well behind (springs)
    public void Regression_HandsOff_ControlMovedByTheTrim_GetsFullTrimTorque(double lag)
    {
        // Reported: with the lag-phased assist, a control the motor moves hands-off (following closely) never got Trim Torque.
        var a = TrimmingRoll();
        for (var center = 0.0; center <= 1000; center += 50)
        {
            a.EncoderCenterOffset = center;
            a.NoteTrimControlPosition(center - lag); // the motor moves it: never ahead of the trim center
        }

        Assert.False(a.TrimControlHeld);
        Assert.Equal(10.0 + lag / 10000 * (44 - 10), a.ComputeTorque(1000 - lag, 10_000).DisplayPercent, 6);
    }

    [Fact]
    public void HeldControl_IsClearedWhenTheTrimChangesDirection()
    {
        var a = TrimmingRoll();
        a.EncoderCenterOffset = 0;
        a.NoteTrimControlPosition(500);   // ahead of a trim moving up: held
        Assert.True(a.TrimControlHeld);

        a.TrimDirection = -1;             // trim reverses
        Assert.False(a.TrimControlHeld);
        a.TrimDirection = -1;             // same direction again: no change
        a.NoteTrimControlPosition(500);   // now behind a trim moving down: not held
        Assert.False(a.TrimControlHeld);
    }

    [Fact]
    public void Regression_ControlLeftAheadByTheLastTrim_IsNotHeld_UntilTheTrimCenterHasReachedIt()
    {
        // Trim right left the wheel at 1083 (trim center 1256); the trim left found it 156 units "ahead",
        // counted it as held and ran the whole trim at Min Torque.
        var a = TrimmingRoll();
        a.TrimDirection = -1;
        a.TrimHeldDetectionArmed = false;  // left there by the last trim

        a.EncoderCenterOffset = 1239;
        a.NoteTrimControlPosition(1083);   // 156 ahead: not held
        Assert.False(a.TrimControlHeld);

        a.EncoderCenterOffset = 1080;
        a.NoteTrimControlPosition(1083);   // the trim center has reached it: armed from now on
        Assert.True(a.TrimHeldDetectionArmed);
        Assert.False(a.TrimControlHeld);

        a.EncoderCenterOffset = 900;
        a.NoteTrimControlPosition(1083);   // behind: dragged along by the motor, gets Trim Torque
        Assert.False(a.TrimControlHeld);
        a.NoteTrimControlPosition(800);    // a hand pushes it ahead now: held
        Assert.True(a.TrimControlHeld);
    }

    [Fact]
    public void SmallOvershootAhead_IsNotTreatedAsHeld()
    {
        var a = TrimmingRoll();
        a.EncoderCenterOffset = 1000;
        a.NoteTrimControlPosition(1000 + 30); // within the 50-unit ramp
        Assert.False(a.TrimControlHeld);
    }

    [Fact]
    public void ControlFollowingBehindTheTrim_GetsTrimTorque()
    {
        var a = new Axis("Roll", new AxisSettings { FullLeftPosition = -10000, FullRightPosition = 10000, MinTorquePercent = 1, MaxTorquePercent = 44, TrimTorquePercent = 10 }, new FeelConfig());
        a.IsTrimming = true;
        a.TrimDirection = +1;
        a.SetTrimAssist(1.0, 0);
        a.EncoderCenterOffset = 2000;

        // Normal held trim: the wheel lags ~85 units behind the moving trim center.
        Assert.Equal(10.0 + 0.0085 * (44 - 10), a.ComputeTorque(2000 - 85, 10_000).DisplayPercent, 6);
    }

    [Fact]
    public void Axis_TrimAssist_AppliesToTheTorqueNearTheTrimCenter()
    {
        var a = new Axis("Roll", new AxisSettings { FullLeftPosition = -2000, FullRightPosition = 2000, MinTorquePercent = 10, MaxTorquePercent = 50 }, new FeelConfig());
        a.SetTrimAssist(1.0, 0);
        a.UpdateFromEncoder(0);
        Assert.Equal(AxisSettings.TorqueActualMax * 0.40, a.TorqueTarget, 6);
    }
}
