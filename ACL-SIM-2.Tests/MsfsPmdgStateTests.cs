using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.Tests;

/// <summary>
/// MSFS / PMDG values as the axes expect them from ProSim (MsfsPmdgState). Pressure sequences are from the probe
/// logs of 2026-12-13 (PMDG 737-800, MSFS 2024).
/// </summary>
public class MsfsPmdgStateTests
{
    private readonly List<string> _log = [];
    private readonly MsfsPmdgState _state;

    public MsfsPmdgStateTests() => _state = new MsfsPmdgState(_log.Add);

    private static AircraftValueChange Change(AircraftValue value, double newValue) => new(value, newValue);

    // ---- Controls ----

    [Theory]
    [InlineData(-1.0, 0.0)]
    [InlineData(0.0, 512.0)]
    [InlineData(1.0, 1024.0)]
    [InlineData(-0.5, 256.0)]
    [InlineData(1.2, 1024.0)] // clamped
    public void PilotInput_IsProSimAxisRange(double position, double expected)
    {
        Assert.Equal([Change(AircraftValue.AileronCaptain, expected)], _state.SetVar(MsfsVar.YokeXPosition, position));
        Assert.Equal(expected, _state.AileronCaptain);
    }

    [Fact]
    public void EachPilotInput_RaisesItsAxis()
    {
        Assert.Equal(AircraftValue.ElevatorCaptain, Assert.Single(_state.SetVar(MsfsVar.YokeYPosition, 0.1)).Value);
        Assert.Equal(AircraftValue.RudderCaptain, Assert.Single(_state.SetVar(MsfsVar.RudderPedalPosition, 0.1)).Value);
        Assert.Equal(AircraftValue.TillerCaptain, Assert.Single(_state.SetVar(MsfsVar.SteerInputControl, 0.1)).Value);
    }

    [Fact]
    public void AutopilotTargets_AreTheControlsAsDrawn()
    {
        // ProSim's elevator / rightAileron are -1..1 (the axis multiplies by 100 for its -100..100 % target).
        Assert.Equal([Change(AircraftValue.Elevator, 0.15)], _state.SetVar(MsfsVar.YokeYIndicator, 0.15));
        Assert.Equal([Change(AircraftValue.AileronRight, -0.27), Change(AircraftValue.AileronLeft, -0.27)],
            _state.SetVar(MsfsVar.YokeXIndicator, -0.27));
        Assert.Equal(0.15, _state.Elevator);
        Assert.Equal(-0.27, _state.Aileron);
    }

    [Fact]
    public void SameValueAgain_RaisesNothing()
    {
        _state.SetVar(MsfsVar.AirspeedIndicated, 250);
        Assert.Empty(_state.SetVar(MsfsVar.AirspeedIndicated, 250));
    }

    [Fact]
    public void StallWarning_RaisedOnlyWhenItChanges()
    {
        Assert.Equal([Change(AircraftValue.IsStalling, 0)], _state.SetVar(MsfsVar.StallWarning, 0));
        Assert.Equal([Change(AircraftValue.IsStalling, 1)], _state.SetVar(MsfsVar.StallWarning, 1));
        Assert.True(_state.IsStalling);
        Assert.Equal([Change(AircraftValue.IsStalling, 0)], _state.SetVar(MsfsVar.StallWarning, 0));
    }

    // ---- Autopilot, pause ----

    [Fact]
    public void AutoflightControls_AreTheCmdFlags()
    {
        Assert.Equal([Change(AircraftValue.RollCmd, 1)], _state.SetField(PmdgField.ControlsRoll, 1, 0));
        Assert.Equal([Change(AircraftValue.PitchCmd, 1)], _state.SetField(PmdgField.ControlsPitch, 1, 0));
        Assert.True(_state.PitchCmd && _state.RollCmd);
        Assert.Equal([Change(AircraftValue.PitchCmd, 0)], _state.SetField(PmdgField.ControlsPitch, 0, 0));
        Assert.Equal([Change(AircraftValue.McpApDisengage, 1)], _state.SetField(PmdgField.DisengageBar, 1, 0));
    }

    [Theory]
    [InlineData(1u)] // full pause
    [InlineData(4u)] // active pause
    [InlineData(8u)] // sim paused
    public void AnyPauseFlag_IsPaused(uint flags)
    {
        Assert.Equal([Change(AircraftValue.Pause, 1)], _state.SetPause(flags));
        Assert.True(_state.Paused);
        Assert.Equal([Change(AircraftValue.Pause, 0)], _state.SetPause(0));
    }

    // ---- Hydraulics ----

    [Theory]
    [InlineData(PmdgNg3.FltControlStandbyRudder, HydraulicsMath.FltControlStandbyRudder)]
    [InlineData(PmdgNg3.FltControlOff, HydraulicsMath.FltControlOff)]
    [InlineData(PmdgNg3.FltControlOn, HydraulicsMath.FltControlOn)]
    public void FltControlSwitch_IsRecodedToProSim(int pmdg, int proSim)
    {
        _state.SetField(PmdgField.FltControlA, pmdg == 2 ? 1 : 2, 0); // start elsewhere so the next is a change
        Assert.Equal(AircraftValue.Hydraulics, Assert.Single(_state.SetField(PmdgField.FltControlA, pmdg, 0)).Value);
        Assert.Equal(proSim, _state.Hydraulics.FltControlA);
    }

    [Fact]
    public void Pressures_FullPowerUntilBothArrive_ThenFollowThem()
    {
        Assert.Equal(1.0, HydraulicsMath.TargetLevel("Pitch", _state.Hydraulics));
        _state.SetField(PmdgField.PressureA, 87, 0);
        Assert.False(_state.Hydraulics.HasPressures);
        _state.SetField(PmdgField.PressureB, 68, 0);

        Assert.True(_state.Hydraulics.HasPressures);
        Assert.Equal(0.0, HydraulicsMath.TargetLevel("Pitch", _state.Hydraulics)); // pumps off: 87 / 68 psi
        _state.SetField(PmdgField.PressureA, 2975, 0);
        Assert.Equal(1.0, HydraulicsMath.TargetLevel("Pitch", _state.Hydraulics));
        Assert.Equal(1.0, HydraulicsMath.TargetLevel("Tiller", _state.Hydraulics));
        Assert.Empty(_log);
    }

    [Fact]
    public void StandbyLights_AndNoseWheelSteering()
    {
        _state.SetField(PmdgField.PressureA, 2994, 0);
        _state.SetField(PmdgField.PressureB, 60, 0);
        _state.SetField(PmdgField.FltControlA, PmdgNg3.FltControlStandbyRudder, 0);
        _state.SetField(PmdgField.StandbyRudderOn, 1, 0);
        _state.SetField(PmdgField.StandbyLowPressure, 0, 0);

        Assert.True(_state.Hydraulics.StandbyRudderOn);
        Assert.Equal(1.0, HydraulicsMath.TargetLevel("Rudder", _state.Hydraulics)); // standby powers the rudder
        Assert.Equal(0.0, HydraulicsMath.TargetLevel("Pitch", _state.Hydraulics));  // A at STBY RUD, B without pressure

        Assert.False(_state.Hydraulics.NoseWheelSteeringAlternate);
        _state.SetField(PmdgField.NoseWheelSteeringNormal, 0, 0);                    // ALT: system B
        Assert.True(_state.Hydraulics.NoseWheelSteeringAlternate);
        Assert.Equal(0.0, HydraulicsMath.TargetLevel("Tiller", _state.Hydraulics));
    }

    [Fact]
    public void UnchangedHydraulics_RaiseNothing()
    {
        _state.SetField(PmdgField.PressureA, 2975, 0);
        _state.SetField(PmdgField.PressureB, 2972, 0);
        // The FLT CONTROL LOW PRESSURE light only feeds the fallback: the readings stay the same.
        Assert.Empty(_state.SetField(PmdgField.FltControlLowPressureA, 0, 0));
    }

    // ---- Undocumented pressures: checks and fallback to the lights ----

    [Fact]
    public void ImplausiblePressure_SwitchesToLights_AndLogsOnce()
    {
        _state.SetField(PmdgField.FltControlA, PmdgNg3.FltControlOn, 0);
        _state.SetField(PmdgField.FltControlLowPressureA, 1, 0);
        _state.SetField(PmdgField.PressureB, 2972, 0);
        _state.SetField(PmdgField.PressureA, 41234, 0); // PMDG moved its data

        Assert.True(_state.PressuresFromLights);
        Assert.Equal(0.0, _state.Hydraulics.PressureA);                          // A's light is on
        Assert.Equal(MsfsPmdgState.FallbackPsi, _state.Hydraulics.PressureB);    // B's light never came on
        Assert.Contains("41234", Assert.Single(_log));

        _state.SetField(PmdgField.FltControlLowPressureA, 0, 0);
        Assert.Equal(MsfsPmdgState.FallbackPsi, _state.Hydraulics.PressureA);
        Assert.Single(_log);
    }

    [Fact]
    public void PressureDisagreeingWithLight_ForThreeSeconds_SwitchesToLights()
    {
        _state.SetField(PmdgField.FltControlA, PmdgNg3.FltControlOn, 0);
        _state.SetField(PmdgField.PressureB, 2972, 0);
        _state.SetField(PmdgField.PressureA, 2990, 0);
        _state.SetField(PmdgField.FltControlLowPressureA, 1, 1000); // light on at full pressure: these bytes are not the pressure

        Assert.Empty(_state.Tick(3999));
        Assert.False(_state.PressuresFromLights);
        Assert.Equal(AircraftValue.Hydraulics, Assert.Single(_state.Tick(4000)).Value);
        Assert.True(_state.PressuresFromLights);
        Assert.Equal(0.0, _state.Hydraulics.PressureA);
        Assert.Single(_log);
    }

    [Fact]
    public void PumpStart_LightOutBeforePressureRises_IsNotADisagreement()
    {
        // 09:14 log: A pumps on at 151.9 s, light out at 152.0 s, pressure 67 -> 2597 psi within 0.6 s.
        _state.SetField(PmdgField.FltControlA, PmdgNg3.FltControlOn, 0);
        _state.SetField(PmdgField.PressureB, 60, 0);
        _state.SetField(PmdgField.PressureA, 67, 0);
        _state.SetField(PmdgField.FltControlLowPressureA, 1, 0);

        _state.SetField(PmdgField.FltControlLowPressureA, 0, 152_000);
        _state.Tick(152_300);
        _state.SetField(PmdgField.PressureA, 2597, 152_500);
        _state.Tick(160_000);

        Assert.False(_state.PressuresFromLights);
        Assert.Equal(2597.0, _state.Hydraulics.PressureA);
    }

    [Fact]
    public void FltControlOff_LightOnWithSystemPressure_IsNotADisagreement()
    {
        // 09:31 log: FLT CONTROL A OFF lights FLT CONTROL A LOW PRESSURE while system A stays at 2994 psi.
        _state.SetField(PmdgField.PressureA, 2994, 0);
        _state.SetField(PmdgField.PressureB, 2999, 0);
        _state.SetField(PmdgField.FltControlA, PmdgNg3.FltControlOff, 174_200);
        _state.SetField(PmdgField.FltControlLowPressureA, 1, 182_000);
        _state.Tick(200_000);

        Assert.False(_state.PressuresFromLights);
        Assert.Equal(HydraulicsMath.FltControlOff, _state.Hydraulics.FltControlA);
        Assert.Equal(1.0, HydraulicsMath.TargetLevel("Pitch", _state.Hydraulics)); // B still powers it
    }

    [Fact]
    public void Clear_ForgetsEverything()
    {
        _state.SetField(PmdgField.PressureA, 2975, 0);
        _state.SetField(PmdgField.PressureB, 2972, 0);
        _state.SetField(PmdgField.ControlsPitch, 1, 0);
        _state.SetVar(MsfsVar.YokeYPosition, 0.5);
        _state.SetPause(1);

        _state.Clear();

        Assert.False(_state.Hydraulics.HasPressures);
        Assert.False(_state.PitchCmd);
        Assert.False(_state.HasPmdgData);
        Assert.False(_state.Paused);
        Assert.Equal(0.0, _state.ElevatorCaptain);
        // After a reconnect the first values are changes again.
        Assert.Single(_state.SetField(PmdgField.ControlsPitch, 1, 0));
    }
}
