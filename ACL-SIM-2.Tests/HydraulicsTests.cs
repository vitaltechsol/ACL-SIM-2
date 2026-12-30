using ACL_SIM_2.Models;

namespace ACL_SIM_2.Tests;

/// <summary>
/// Hydraulic power per axis (HYDRAULICS.md, Manual §11): which systems feed which control, the pressure → power level
/// curve, the hysteresis of "powered", the torque ramp, and which axes stop self-centering without power.
/// </summary>
public class HydraulicsTests
{
    private static HydraulicReadings Readings(double a, double b, int fltA = HydraulicsMath.FltControlOn, int fltB = HydraulicsMath.FltControlOn,
        bool stbyRud = false, bool stbyLow = false, bool nwsAlt = false)
        => new(a, b, fltA, fltB, stbyRud, stbyLow, nwsAlt);

    // ---- Which system feeds which control ----

    [Theory]
    [InlineData("Pitch")]
    [InlineData("Roll")]
    [InlineData("Rudder")]
    public void FlightControls_UseTheHigherOfAAndB(string axis)
    {
        Assert.Equal(3000, HydraulicsMath.SupplyPressure(axis, Readings(0, 3000)));
        Assert.Equal(3000, HydraulicsMath.SupplyPressure(axis, Readings(3000, 0)));
        Assert.Equal(0, HydraulicsMath.SupplyPressure(axis, Readings(0, 0)));
    }

    [Theory]
    [InlineData(HydraulicsMath.FltControlOff)]
    [InlineData(HydraulicsMath.FltControlStandbyRudder)]
    public void FltControlSwitchNotOn_TakesThatSystemOffTheFlightControls(int position)
    {
        Assert.Equal(2900, HydraulicsMath.SupplyPressure("Pitch", Readings(3000, 2900, fltA: position)));
        Assert.Equal(0, HydraulicsMath.SupplyPressure("Roll", Readings(3000, 2900, fltA: position, fltB: position)));
    }

    [Fact]
    public void Rudder_KeepsPower_FromTheStandbySystem()
    {
        var bothLost = Readings(0, 0, stbyRud: true);
        Assert.Equal(HydraulicsMath.StandbyPsi, HydraulicsMath.SupplyPressure("Rudder", bothLost));
        Assert.Equal(0, HydraulicsMath.SupplyPressure("Pitch", bothLost));   // no standby for the elevator
        Assert.Equal(0, HydraulicsMath.SupplyPressure("Roll", bothLost));    // nor the ailerons
    }

    [Fact]
    public void Rudder_StandbyWithLowPressure_GivesNoPower()
        => Assert.Equal(0, HydraulicsMath.SupplyPressure("Rudder", Readings(0, 0, stbyRud: true, stbyLow: true)));

    [Fact]
    public void Tiller_UsesSystemA_OrBWithAlternateSteering()
    {
        Assert.Equal(3000, HydraulicsMath.SupplyPressure("Tiller", Readings(3000, 0)));
        Assert.Equal(0, HydraulicsMath.SupplyPressure("Tiller", Readings(0, 3000)));
        Assert.Equal(3000, HydraulicsMath.SupplyPressure("Tiller", Readings(0, 3000, nwsAlt: true)));
        // The FLT CONTROL switches do not feed nose wheel steering.
        Assert.Equal(3000, HydraulicsMath.SupplyPressure("Tiller", Readings(3000, 0, fltA: HydraulicsMath.FltControlOff)));
    }

    [Fact]
    public void BeforeProSimSendsPressures_AxesArePowered()
    {
        Assert.Equal(1.0, HydraulicsMath.TargetLevel("Pitch", default));
        Assert.Equal(1.0, HydraulicsMath.TargetLevel("Pitch", new HydraulicReadings(3000, null)));
    }

    // ---- Pressure → power level ----

    [Theory]
    [InlineData(0, 0.0)]
    [InlineData(40, 0.0)]    // what ProSim leaves on a system with its pumps off
    [InlineData(100, 0.0)]
    [InlineData(1400, 0.5)]
    [InlineData(2050, 0.75)]
    [InlineData(2700, 1.0)]  // electric pumps only
    [InlineData(3000, 1.0)]
    [InlineData(double.NaN, 0.0)]
    public void PowerLevel_FollowsThePressureFrom100To2700Psi(double psi, double level)
        => Assert.Equal(level, HydraulicsMath.PowerLevel(psi), 6);

    [Fact]
    public void Powered_HasHysteresis()
    {
        Assert.True(HydraulicsMath.Powered(wasPowered: true, HydraulicsMath.PowerLevel(1500)));
        Assert.False(HydraulicsMath.Powered(wasPowered: true, HydraulicsMath.PowerLevel(1400)));
        Assert.False(HydraulicsMath.Powered(wasPowered: false, HydraulicsMath.PowerLevel(1500)));
        Assert.True(HydraulicsMath.Powered(wasPowered: false, HydraulicsMath.PowerLevel(1600)));
    }

    [Theory]
    [InlineData("Pitch", true)]
    [InlineData("Rudder", true)]
    [InlineData("Roll", false)]
    [InlineData("Tiller", false)]
    public void OnlyPitchAndRudder_StopSelfCenteringWithoutPower(string axis, bool stops)
        => Assert.Equal(stops, HydraulicsMath.StopsSelfCenteringWhenUnpowered(axis));

    // ---- Axis: ramp and torque blend ----

    private static Axis Make(string name = "Roll")
        => new(name, new AxisSettings { FullLeftPosition = -1000, FullRightPosition = 1000, MinTorquePercent = 10, MaxTorquePercent = 50, HydraulicOffTorquePercent = 80 }, new FeelConfig()); // no curves: the same torque without power everywhere

    [Fact]
    public void LosingPower_RampsTheTorque_InsteadOfSteppingIt()
    {
        var a = Make();
        a.SetHydraulicPower(0.0, 1000);
        Assert.Equal(10.0, a.ComputeTorque(0, 1000).DisplayPercent, 6);  // the torque starts where it was
        Assert.Equal(45.0, a.ComputeTorque(0, 1000 + HydraulicsMath.FadeMsPerFullSwing / 2).DisplayPercent, 6);
        var done = a.ComputeTorque(0, 1000 + HydraulicsMath.FadeMsPerFullSwing);
        Assert.Equal(TorqueMode.HydraulicsOff, done.Mode);
        Assert.Equal(80.0, done.DisplayPercent, 6);
    }

    [Fact]
    public void FullSwing_TakesAsLongAsTheLowerDisplayGauge()
        => Assert.Equal(5200, HydraulicsMath.FadeMsPerFullSwing); // 2700 → 100 psi at 500 psi/s

    [Fact]
    public void PoweredState_FollowsTheRamp_NotProSimsValue()
    {
        var a = Make();
        var half = HydraulicsMath.FadeMsPerFullSwing / 2;
        a.SetHydraulicPower(0.0, 0);
        Assert.False(a.UpdateHydraulicsOn(0));
        Assert.True(a.HydraulicsOn);                        // the indicated pressure has not fallen yet
        Assert.False(a.UpdateHydraulicsOn(half - 100));
        Assert.True(a.HydraulicsOn);
        Assert.True(a.UpdateHydraulicsOn(half));            // indicated 1400 psi
        Assert.False(a.HydraulicsOn);
        Assert.False(a.HydraulicRampDone(half));
        Assert.True(a.HydraulicRampDone(2 * half));

        a.SetHydraulicPower(1.0, 10_000);                   // pumps back on
        Assert.False(a.UpdateHydraulicsOn(10_000));
        Assert.False(a.UpdateHydraulicsOn(10_000 + half));  // indicated 1400: not yet
        Assert.True(a.UpdateHydraulicsOn(10_000 + (long)(HydraulicsMath.PoweredOnLevel * HydraulicsMath.FadeMsPerFullSwing) + 1));
        Assert.True(a.HydraulicsOn);
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(0.5, 0.0)]     // 1400 psi: unpowered
    [InlineData(double.NaN, 0.0)]
    [InlineData(1.0, 1.0)]     // full power: the configured speed
    public void CenteringSpeed_FollowsThePowerLevel(double level, double fraction)
        => Assert.Equal(fraction, HydraulicsMath.CenteringSpeedFraction(level), 6);

    [Fact]
    public void CenteringSpeed_StartsGentlyWhenPowerReturns()
    {
        var on = HydraulicsMath.PoweredOnLevel;
        Assert.Equal(0.0, HydraulicsMath.CenteringSpeedFraction(on), 6);          // just back on: (almost) nothing
        Assert.Equal(0.25, HydraulicsMath.CenteringSpeedFraction((on + 1) / 2), 6); // halfway up: a quarter
        // Rising (and falling) without steps: ~2.2 s from the powered edge to full at the display's speed.
        var previous = 0.0;
        for (var level = on; level <= 1.0; level += 0.01)
        {
            var f = HydraulicsMath.CenteringSpeedFraction(level);
            Assert.True(f >= previous && f - previous < 0.06);
            previous = f;
        }
    }

    [Fact]
    public void PowerBack_RampsBackToTheNormalFeel()
    {
        var a = Make();
        a.SetHydraulicPower(0.0, 0);
        a.SetHydraulicPower(1.0, 10_000);
        Assert.Equal(80.0, a.ComputeTorque(0, 10_000).DisplayPercent, 6);
        Assert.Equal(10.0, a.ComputeTorque(0, 10_000 + HydraulicsMath.FadeMsPerFullSwing).DisplayPercent, 6);
    }

    [Fact]
    public void ReversalMidRamp_StartsFromWhereTheRampIs()
    {
        var a = Make();
        a.SetHydraulicPower(0.0, 0);
        var half = HydraulicsMath.FadeMsPerFullSwing / 2;
        a.SetHydraulicPower(1.0, half);                       // back up at level 0.5
        Assert.Equal(45.0, a.ComputeTorque(0, half).DisplayPercent, 6);
        Assert.Equal(10.0, a.ComputeTorque(0, half + half).DisplayPercent, 6); // half a swing to go
    }

    [Fact]
    public void PartialPower_BlendsBetweenNormalFeelAndHydraulicOffTorque()
    {
        var a = Make("Pitch");
        a.AirspeedIas = 500;
        a.Settings.AirspeedAdditionalTorquePercent = 10;
        a.SetHydraulicPower(0.5, 0); // 1400 psi
        var r = a.ComputeTorque(2000, 100_000); // full aft: Max 50 + airspeed 10
        Assert.Equal(TorqueMode.Positional, r.Mode);
        Assert.Equal(5.0, r.AirspeedAdditionalPercent, 6);          // half the airspeed share
        Assert.Equal(0.5 * (50 + 10) + 0.5 * 80, r.DisplayPercent, 6);
    }

    [Fact]
    public void PumpsOff_TorqueFollowsTheLowerDisplay_NotProSimsFastValue()
    {
        // System B pressure recorded from ProSim with the pumps switched off (ms, psi): 0.8 s to 1280 psi, 3 s to 54.
        (long t, double psi)[] recorded =
        {
            (0, 2990), (112, 2675), (212, 2413), (308, 2168), (427, 1946), (500, 1755), (618, 1560), (699, 1423),
            (811, 1279), (905, 1154), (1005, 1039), (1113, 932), (1513, 541), (2005, 291), (2505, 188), (3001, 102),
            (3504, 54),
        };
        var a = Make();
        var previous = 1.0;
        foreach (var (t, psi) in recorded)
        {
            a.SetHydraulicPower(HydraulicsMath.PowerLevel(psi), t);
            a.UpdateHydraulicsOn(t);
            var level = a.HydraulicPowerLevel(t);
            Assert.True(level >= 1.0 - (double)t / HydraulicsMath.FadeMsPerFullSwing - 1e-9); // never faster than the gauge
            Assert.True(level <= previous);
            previous = level;
            if (t < 2000) Assert.True(a.HydraulicsOn); // ProSim is below 1400 psi from 0.7 s; the display is not
        }
        Assert.True(previous > 0.3);                    // 3.5 s in, ProSim is at 54 psi; the display still shows ~1000
        Assert.Equal(80.0, a.ComputeTorque(0, 3504 + HydraulicsMath.FadeMsPerFullSwing).DisplayPercent, 6);
    }

    [Fact]
    public void SmallPressureDip_KeepsTheAxisPowered()
    {
        var a = Make();
        a.SetHydraulicPower(HydraulicsMath.PowerLevel(1500), 0, immediate: true);
        Assert.True(a.HydraulicsOn);
        a.SetHydraulicPower(HydraulicsMath.PowerLevel(1300), 0, immediate: true);
        Assert.False(a.HydraulicsOn);
        a.SetHydraulicPower(HydraulicsMath.PowerLevel(1500), 0, immediate: true);
        Assert.False(a.HydraulicsOn); // not back on until 1600 psi
        a.SetHydraulicPower(HydraulicsMath.PowerLevel(1600), 0, immediate: true);
        Assert.True(a.HydraulicsOn);
    }
}
