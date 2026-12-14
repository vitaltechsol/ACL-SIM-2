using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.Tests;

/// <summary>
/// MSFS values as the axes expect them from ProSim, and which PMDG aircraft is followed (MsfsPmdgState). The
/// aircraft's own values are in <see cref="Pmdg737Tests"/>.
/// </summary>
public class MsfsPmdgStateTests
{
    private readonly List<string> _log = [];
    private readonly Pmdg737 _737;
    private readonly OtherAircraft _other = new();
    private readonly MsfsPmdgState _state;

    public MsfsPmdgStateTests()
    {
        _737 = new Pmdg737(_log.Add);
        _state = new MsfsPmdgState([_737, _other], _log.Add);
    }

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

    // ---- Which aircraft ----

    [Fact]
    public void BeforeAnyPmdgData_NoAircraft_FullHydraulicPower()
    {
        Assert.Null(_state.Active);
        Assert.False(_state.HasPmdgData);
        Assert.False(_state.PitchCmd);
        Assert.Equal(1.0, HydraulicsMath.TargetLevel("Pitch", _state.Hydraulics));
        Assert.Empty(_state.Tick(10_000));
    }

    [Fact]
    public void FirstData_MakesTheAircraftActive_AndRaisesOnlyWhatChanged()
    {
        // An autopilot-off value first: nothing changes for the axes (they would read an AP-off event as a disconnect).
        Assert.Empty(_state.SetField(0, (int)Pmdg737Field.ControlsPitch, 0, 0));
        Assert.Same(_737, _state.Active);
        Assert.True(_state.HasPmdgData);
        Assert.Contains("PMDG 737", Assert.Single(_log));

        Assert.Equal([Change(AircraftValue.RollCmd, 1)], _state.SetField(0, (int)Pmdg737Field.ControlsRoll, 1, 0));
        Assert.True(_state.RollCmd);
    }

    [Fact]
    public void DataFromAnotherAircraft_SwitchesToIt()
    {
        _state.SetField(0, (int)Pmdg737Field.ControlsPitch, 1, 0);
        Assert.True(_state.PitchCmd);

        // The other aircraft (autopilot off, no pressures) sends its first value: the 737's autopilot flag goes.
        Assert.Equal([Change(AircraftValue.PitchCmd, 0)], _state.SetField(1, 0, 1, 0));
        Assert.Same(_other, _state.Active);
        Assert.Equal(1, _other.LastValue);
        // Its values are its own: the 737's no longer count.
        _state.SetField(0, (int)Pmdg737Field.ControlsRoll, 1, 0); // the 737 again: switches back
        Assert.Same(_737, _state.Active);
    }

    [Fact]
    public void FieldOfAnUnknownAircraft_IsIgnored()
    {
        Assert.Empty(_state.SetField(5, 0, 1, 0));
        Assert.Null(_state.Active);
    }

    [Fact]
    public void Clear_ForgetsEverything()
    {
        _state.SetField(0, (int)Pmdg737Field.PressureA, 2975, 0);
        _state.SetField(0, (int)Pmdg737Field.ControlsPitch, 1, 0);
        _state.SetVar(MsfsVar.YokeYPosition, 0.5);
        _state.SetPause(1);

        _state.Clear();

        Assert.Null(_state.Active);
        Assert.False(_state.PitchCmd);
        Assert.False(_state.Paused);
        Assert.Equal(0.0, _state.ElevatorCaptain);
        Assert.False(_737.PitchCmd); // each aircraft forgets too
        // After a reconnect the first values are changes again.
        Assert.Single(_state.SetField(0, (int)Pmdg737Field.ControlsPitch, 1, 0));
    }

    /// <summary>A second aircraft: one field, autopilot always off, no pressures.</summary>
    private sealed class OtherAircraft : IPmdgAircraft
    {
        public int LastValue = -1;
        public string Name => "Other";
        public string DataAreaName => "Other_Data";
        public string DataBroadcastHint => "";
        public IReadOnlyList<(int Offset, int Size)> Fields => [(0, 1)];
        public PmdgApDisconnect ApDisconnect { get; } = new(1, null, "");
        public bool PitchCmd => false;
        public bool RollCmd => false;
        public bool McpApDisengage => false;
        public HydraulicReadings Hydraulics => default;
        public IReadOnlyList<AircraftValueChange> SetField(int field, int value, long nowMs) { LastValue = value; return []; }
        public IReadOnlyList<AircraftValueChange> Tick(long nowMs) => [];
        public void Clear() => LastValue = -1;
    }
}
