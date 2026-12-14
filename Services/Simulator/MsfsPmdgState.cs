using ACL_SIM_2.Models;

namespace ACL_SIM_2.Services.Simulator;

/// <summary>
/// What <see cref="MsfsPmdgManager"/> knows of MSFS and the PMDG aircraft flown, in the units and codes the axes
/// expect from ProSim, and which change events a new value raises. No SimConnect here (unit tested).
/// <list type="bullet">
/// <item>Autopilot targets: the column / wheel as the aircraft draws them (YOKE Y / X INDICATOR, -1..1, the autopilot
/// moves them); positive = back (nose up) / right, as ProSim's elevator and aileron.</item>
/// <item>The pilot's control inputs, 0..1024 with 512 at center (ProSim's A_FC_*_CAPT range).</item>
/// <item>Autopilot flags and hydraulics: from the PMDG aircraft whose data arrives (<see cref="IPmdgAircraft"/>;
/// MSFS's own do not follow a PMDG aircraft). Data from another one makes that one the aircraft flown.</item>
/// </list>
/// Written on the SimConnect thread; read from any thread.
/// </summary>
internal sealed class MsfsPmdgState(IReadOnlyList<IPmdgAircraft> aircraft, Action<string>? log = null)
{
    private readonly double[] _vars = Enumerable.Repeat(double.NaN, Enum.GetValues<MsfsVar>().Length).ToArray();
    private volatile IPmdgAircraft? _active;
    private volatile bool _paused;

    /// <summary>The PMDG aircraft whose data area is requested; <see cref="SetField"/> takes an index into it.</summary>
    public IReadOnlyList<IPmdgAircraft> Aircraft { get; } = aircraft;

    /// <summary>The aircraft flown: the one whose data last arrived (null until any has).</summary>
    public IPmdgAircraft? Active => _active;

    public double Elevator => VarOrZero(MsfsVar.YokeYIndicator);
    public double Aileron => VarOrZero(MsfsVar.YokeXIndicator);
    public double ElevatorCaptain => Captain(MsfsVar.YokeYPosition);
    public double AileronCaptain => Captain(MsfsVar.YokeXPosition);
    public double RudderCaptain => Captain(MsfsVar.RudderPedalPosition);
    public double TillerCaptain => Captain(MsfsVar.SteerInputControl);
    public bool IsStalling => VarOrZero(MsfsVar.StallWarning) != 0;
    public double SpeedIas => VarOrZero(MsfsVar.AirspeedIndicated);
    public double SpeedGround => VarOrZero(MsfsVar.GroundVelocity);
    public bool PitchCmd => _active?.PitchCmd ?? false;
    public bool RollCmd => _active?.RollCmd ?? false;
    public bool McpApDisengage => _active?.McpApDisengage ?? false;
    /// <summary>The aircraft's, or none received yet (full power, as before ProSim sends pressures).</summary>
    public HydraulicReadings Hydraulics => _active?.Hydraulics ?? default;
    public bool Paused => _paused;
    /// <summary>True once PMDG data has arrived (an aircraft's data broadcast is on).</summary>
    public bool HasPmdgData => _active != null;

    /// <summary>The pilot's input -1..1 as ProSim's axis value 0..1024 (512 = center).</summary>
    public static double ToProSimAxis(double position) => Math.Clamp(512.0 + position * 512.0, 0.0, 1024.0);

    public IReadOnlyList<AircraftValueChange> SetVar(MsfsVar v, double value)
    {
        var old = _vars[(int)v];
        if (old.Equals(value)) return [];
        _vars[(int)v] = value;
        return v switch
        {
            MsfsVar.YokeYIndicator => [new(AircraftValue.Elevator, value)],
            MsfsVar.YokeXIndicator => [new(AircraftValue.AileronRight, value), new(AircraftValue.AileronLeft, value)],
            MsfsVar.YokeYPosition => [new(AircraftValue.ElevatorCaptain, ToProSimAxis(value))],
            MsfsVar.YokeXPosition => [new(AircraftValue.AileronCaptain, ToProSimAxis(value))],
            MsfsVar.RudderPedalPosition => [new(AircraftValue.RudderCaptain, ToProSimAxis(value))],
            MsfsVar.SteerInputControl => [new(AircraftValue.TillerCaptain, ToProSimAxis(value))],
            MsfsVar.StallWarning => (old != 0) == (value != 0) && !double.IsNaN(old) ? [] : [new(AircraftValue.IsStalling, value != 0 ? 1 : 0)],
            MsfsVar.AirspeedIndicated => [new(AircraftValue.SpeedIas, value)],
            MsfsVar.GroundVelocity => [new(AircraftValue.SpeedGround, value)],
            _ => [],
        };
    }

    /// <summary>
    /// A data field of <see cref="Aircraft"/>[<paramref name="aircraftIndex"/>]. The first from an aircraft that is
    /// not <see cref="Active"/> makes it the one flown: the changes are then every value that differs from before.
    /// </summary>
    public IReadOnlyList<AircraftValueChange> SetField(int aircraftIndex, int field, int value, long nowMs)
    {
        if ((uint)aircraftIndex >= (uint)Aircraft.Count) return [];
        var from = Aircraft[aircraftIndex];
        if (ReferenceEquals(from, _active)) return from.SetField(field, value, nowMs);

        var before = Snapshot();
        from.SetField(field, value, nowMs);
        _active = from;
        log?.Invoke($"[MSFS] {from.Name} data received: following the {from.Name}");
        var after = Snapshot();

        var changes = new List<AircraftValueChange>();
        if (after.PitchCmd != before.PitchCmd) changes.Add(new(AircraftValue.PitchCmd, after.PitchCmd ? 1 : 0));
        if (after.RollCmd != before.RollCmd) changes.Add(new(AircraftValue.RollCmd, after.RollCmd ? 1 : 0));
        if (after.Disengage != before.Disengage) changes.Add(new(AircraftValue.McpApDisengage, after.Disengage ? 1 : 0));
        if (after.Hydraulics != before.Hydraulics) changes.Add(new(AircraftValue.Hydraulics, 0));
        return changes;
    }

    /// <summary>Pause_EX1 flags: any pause (full, active, sim) counts as paused.</summary>
    public IReadOnlyList<AircraftValueChange> SetPause(uint pauseFlags)
    {
        var paused = pauseFlags != 0;
        if (paused == _paused) return [];
        _paused = paused;
        return [new(AircraftValue.Pause, paused ? 1 : 0)];
    }

    /// <summary>Every 100 ms: the aircraft's checks that take time.</summary>
    public IReadOnlyList<AircraftValueChange> Tick(long nowMs) => _active?.Tick(nowMs) ?? [];

    /// <summary>Forgets everything (disconnected): values are stale until MSFS sends them again.</summary>
    public void Clear()
    {
        Array.Fill(_vars, double.NaN);
        foreach (var a in Aircraft) a.Clear();
        _active = null;
        _paused = false;
    }

    private (bool PitchCmd, bool RollCmd, bool Disengage, HydraulicReadings Hydraulics) Snapshot()
        => (PitchCmd, RollCmd, McpApDisengage, Hydraulics);

    private double VarOrZero(MsfsVar v) => _vars[(int)v] is var d && double.IsNaN(d) ? 0 : d;
    private double Captain(MsfsVar v) => _vars[(int)v] is var d && double.IsNaN(d) ? 0 : ToProSimAxis(d);
}
