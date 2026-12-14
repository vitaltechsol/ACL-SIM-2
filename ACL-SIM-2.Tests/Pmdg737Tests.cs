using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.Tests;

/// <summary>
/// The PMDG 737's values as the axes expect them from ProSim (Pmdg737). Pressure sequences are from the probe
/// logs of 2026-12-13 (PMDG 737-800, MSFS 2024).
/// </summary>
public class Pmdg737Tests
{
    private readonly List<string> _log = [];
    private readonly Pmdg737 _737;

    public Pmdg737Tests() => _737 = new Pmdg737(_log.Add);

    private static AircraftValueChange Change(AircraftValue value, double newValue) => new(value, newValue);

    [Fact]
    public void AircraftDescription_MatchesTheSdk()
    {
        Assert.Equal("PMDG_NG3_Data", _737.DataAreaName);
        Assert.Equal(Enum.GetValues<Pmdg737Field>().Length, _737.Fields.Count);
        Assert.Equal(PmdgNg3.Layout[Pmdg737Field.PressureA], _737.Fields[(int)Pmdg737Field.PressureA]);
        Assert.Equal(PmdgNg3.EventYokeApDisconnect, _737.ApDisconnect.ButtonEvent);
        Assert.Equal(PmdgNg3.EventMcpDisengageBar, _737.ApDisconnect.FallbackEvent);
        Assert.Empty(_737.SetField(99, 1, 0)); // not a field
    }

    // ---- Autopilot ----

    [Fact]
    public void AutoflightControls_AreTheCmdFlags()
    {
        Assert.Equal([Change(AircraftValue.RollCmd, 1)], _737.SetField(Pmdg737Field.ControlsRoll, 1, 0));
        Assert.Equal([Change(AircraftValue.PitchCmd, 1)], _737.SetField(Pmdg737Field.ControlsPitch, 1, 0));
        Assert.True(_737.PitchCmd && _737.RollCmd);
        Assert.Equal([Change(AircraftValue.PitchCmd, 0)], _737.SetField(Pmdg737Field.ControlsPitch, 0, 0));
        Assert.Equal([Change(AircraftValue.McpApDisengage, 1)], _737.SetField(Pmdg737Field.DisengageBar, 1, 0));
    }

    [Fact]
    public void FieldNumber_IsTheFieldsPlace()
    {
        // MsfsPmdgManager passes the field's index in Fields.
        Assert.Equal([Change(AircraftValue.PitchCmd, 1)], _737.SetField((int)Pmdg737Field.ControlsPitch, 1, 0));
    }

    // ---- Hydraulics ----

    [Theory]
    [InlineData(PmdgNg3.FltControlStandbyRudder, HydraulicsMath.FltControlStandbyRudder)]
    [InlineData(PmdgNg3.FltControlOff, HydraulicsMath.FltControlOff)]
    [InlineData(PmdgNg3.FltControlOn, HydraulicsMath.FltControlOn)]
    public void FltControlSwitch_IsRecodedToProSim(int pmdg, int proSim)
    {
        _737.SetField(Pmdg737Field.FltControlA, pmdg == 2 ? 1 : 2, 0); // start elsewhere so the next is a change
        Assert.Equal(AircraftValue.Hydraulics, Assert.Single(_737.SetField(Pmdg737Field.FltControlA, pmdg, 0)).Value);
        Assert.Equal(proSim, _737.Hydraulics.FltControlA);
    }

    [Fact]
    public void Pressures_FullPowerUntilBothArrive_ThenFollowThem()
    {
        Assert.Equal(1.0, HydraulicsMath.TargetLevel("Pitch", _737.Hydraulics));
        _737.SetField(Pmdg737Field.PressureA, 87, 0);
        Assert.False(_737.Hydraulics.HasPressures);
        _737.SetField(Pmdg737Field.PressureB, 68, 0);

        Assert.True(_737.Hydraulics.HasPressures);
        Assert.Equal(0.0, HydraulicsMath.TargetLevel("Pitch", _737.Hydraulics)); // pumps off: 87 / 68 psi
        _737.SetField(Pmdg737Field.PressureA, 2975, 0);
        Assert.Equal(1.0, HydraulicsMath.TargetLevel("Pitch", _737.Hydraulics));
        Assert.Equal(1.0, HydraulicsMath.TargetLevel("Tiller", _737.Hydraulics));
        Assert.Empty(_log);
    }

    [Fact]
    public void StandbyLights_AndNoseWheelSteering()
    {
        _737.SetField(Pmdg737Field.PressureA, 2994, 0);
        _737.SetField(Pmdg737Field.PressureB, 60, 0);
        _737.SetField(Pmdg737Field.FltControlA, PmdgNg3.FltControlStandbyRudder, 0);
        _737.SetField(Pmdg737Field.StandbyRudderOn, 1, 0);
        _737.SetField(Pmdg737Field.StandbyLowPressure, 0, 0);

        Assert.True(_737.Hydraulics.StandbyRudderOn);
        Assert.Equal(1.0, HydraulicsMath.TargetLevel("Rudder", _737.Hydraulics)); // standby powers the rudder
        Assert.Equal(0.0, HydraulicsMath.TargetLevel("Pitch", _737.Hydraulics));  // A at STBY RUD, B without pressure

        Assert.False(_737.Hydraulics.NoseWheelSteeringAlternate);
        _737.SetField(Pmdg737Field.NoseWheelSteeringNormal, 0, 0);                    // ALT: system B
        Assert.True(_737.Hydraulics.NoseWheelSteeringAlternate);
        Assert.Equal(0.0, HydraulicsMath.TargetLevel("Tiller", _737.Hydraulics));
    }

    [Fact]
    public void UnchangedHydraulics_RaiseNothing()
    {
        _737.SetField(Pmdg737Field.PressureA, 2975, 0);
        _737.SetField(Pmdg737Field.PressureB, 2972, 0);
        // The FLT CONTROL LOW PRESSURE light only feeds the fallback: the readings stay the same.
        Assert.Empty(_737.SetField(Pmdg737Field.FltControlLowPressureA, 0, 0));
    }

    // ---- Undocumented pressures: checks and fallback to the lights ----

    [Fact]
    public void ImplausiblePressure_SwitchesToLights_AndLogsOnce()
    {
        _737.SetField(Pmdg737Field.FltControlA, PmdgNg3.FltControlOn, 0);
        _737.SetField(Pmdg737Field.FltControlLowPressureA, 1, 0);
        _737.SetField(Pmdg737Field.PressureB, 2972, 0);
        _737.SetField(Pmdg737Field.PressureA, 41234, 0); // PMDG moved its data

        Assert.True(_737.PressuresFromLights);
        Assert.Equal(0.0, _737.Hydraulics.PressureA);                     // A's light is on
        Assert.Equal(Pmdg737.FallbackPsi, _737.Hydraulics.PressureB);     // B's light never came on
        Assert.Contains("41234", Assert.Single(_log));

        _737.SetField(Pmdg737Field.FltControlLowPressureA, 0, 0);
        Assert.Equal(Pmdg737.FallbackPsi, _737.Hydraulics.PressureA);
        Assert.Single(_log);
    }

    [Fact]
    public void PressureDisagreeingWithLight_ForThreeSeconds_SwitchesToLights()
    {
        _737.SetField(Pmdg737Field.FltControlA, PmdgNg3.FltControlOn, 0);
        _737.SetField(Pmdg737Field.PressureB, 2972, 0);
        _737.SetField(Pmdg737Field.PressureA, 2990, 0);
        _737.SetField(Pmdg737Field.FltControlLowPressureA, 1, 1000); // light on at full pressure: these bytes are not the pressure

        Assert.Empty(_737.Tick(3999));
        Assert.False(_737.PressuresFromLights);
        Assert.Equal(AircraftValue.Hydraulics, Assert.Single(_737.Tick(4000)).Value);
        Assert.True(_737.PressuresFromLights);
        Assert.Equal(0.0, _737.Hydraulics.PressureA);
        Assert.Single(_log);
    }

    [Fact]
    public void PumpStart_LightOutBeforePressureRises_IsNotADisagreement()
    {
        // 09:14 log: A pumps on at 151.9 s, light out at 152.0 s, pressure 67 -> 2597 psi within 0.6 s.
        _737.SetField(Pmdg737Field.FltControlA, PmdgNg3.FltControlOn, 0);
        _737.SetField(Pmdg737Field.PressureB, 60, 0);
        _737.SetField(Pmdg737Field.PressureA, 67, 0);
        _737.SetField(Pmdg737Field.FltControlLowPressureA, 1, 0);

        _737.SetField(Pmdg737Field.FltControlLowPressureA, 0, 152_000);
        _737.Tick(152_300);
        _737.SetField(Pmdg737Field.PressureA, 2597, 152_500);
        _737.Tick(160_000);

        Assert.False(_737.PressuresFromLights);
        Assert.Equal(2597.0, _737.Hydraulics.PressureA);
    }

    [Fact]
    public void FltControlOff_LightOnWithSystemPressure_IsNotADisagreement()
    {
        // 09:31 log: FLT CONTROL A OFF lights FLT CONTROL A LOW PRESSURE while system A stays at 2994 psi.
        _737.SetField(Pmdg737Field.PressureA, 2994, 0);
        _737.SetField(Pmdg737Field.PressureB, 2999, 0);
        _737.SetField(Pmdg737Field.FltControlA, PmdgNg3.FltControlOff, 174_200);
        _737.SetField(Pmdg737Field.FltControlLowPressureA, 1, 182_000);
        _737.Tick(200_000);

        Assert.False(_737.PressuresFromLights);
        Assert.Equal(HydraulicsMath.FltControlOff, _737.Hydraulics.FltControlA);
        Assert.Equal(1.0, HydraulicsMath.TargetLevel("Pitch", _737.Hydraulics)); // B still powers it
    }

    [Fact]
    public void Clear_ForgetsEverything()
    {
        _737.SetField(Pmdg737Field.PressureA, 2975, 0);
        _737.SetField(Pmdg737Field.PressureB, 2972, 0);
        _737.SetField(Pmdg737Field.ControlsPitch, 1, 0);

        _737.Clear();

        Assert.False(_737.Hydraulics.HasPressures);
        Assert.False(_737.PitchCmd);
        // After a reconnect the first values are changes again.
        Assert.Single(_737.SetField(Pmdg737Field.ControlsPitch, 1, 0));
    }
}
