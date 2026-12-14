using ACL_SIM_2.Models;

namespace ACL_SIM_2.Services.Simulator;

/// <summary>
/// What <see cref="MsfsPmdgManager"/> knows of MSFS and the PMDG 737, in the units and codes the axes expect from
/// ProSim, and which change events a new value raises. No SimConnect here (unit tested).
/// <list type="bullet">
/// <item>Autopilot targets: the column / wheel as the PMDG draws them (YOKE Y / X INDICATOR, -1..1, the autopilot
/// moves them); positive = back (nose up) / right, as ProSim's elevator and aileron.</item>
/// <item>The pilot's control inputs, 0..1024 with 512 at center (ProSim's A_FC_*_CAPT range).</item>
/// <item>Hydraulics: PMDG's system pressures, FLT CONTROL switches (recoded to ProSim's 0 OFF, 1 STBY RUD, 2 ON),
/// standby lights and NOSE WHEEL STEERING switch. The pressures are undocumented: an implausible value, or one that
/// disagrees with the FLT CONTROL LOW PRESSURE light for <see cref="InconsistentForMs"/>, switches to pressures
/// made from the lights (logged once).</item>
/// </list>
/// Written on the SimConnect thread; read from any thread.
/// </summary>
internal sealed class MsfsPmdgState(Action<string>? log = null)
{
    /// <summary>A pressure above this (psi) cannot be real (normal ~3000): the PMDG data has moved.</summary>
    public const double MaxPlausiblePsi = 3500;
    /// <summary>Pressure assumed from the lights when a system's LOW PRESSURE light is off.</summary>
    public const double FallbackPsi = 3000;
    /// <summary>With the FLT CONTROL switch ON, the light off below this pressure (psi) disagrees with it ...</summary>
    public const double LightOffBelowPsi = 500;
    /// <summary>... and the light on above this. (The light changes near 1200 psi, measured 2026-12-13.)</summary>
    public const double LightOnAbovePsi = 2500;
    /// <summary>How long the pressure and the light may disagree (ms) before the lights are used: they do for a moment when a pump starts.</summary>
    public const long InconsistentForMs = 3000;

    private readonly double[] _vars = Enumerable.Repeat(double.NaN, Enum.GetValues<MsfsVar>().Length).ToArray();
    private readonly int[] _fields = Enumerable.Repeat(-1, Enum.GetValues<PmdgField>().Length).ToArray();
    private readonly Lock _hydraulicsLock = new();
    private HydraulicReadings _hydraulics;
    private bool _pressuresFromLights;
    private long _inconsistentSinceMs = -1;
    private volatile bool _paused;

    public double Elevator => VarOrZero(MsfsVar.YokeYIndicator);
    public double Aileron => VarOrZero(MsfsVar.YokeXIndicator);
    public double ElevatorCaptain => Captain(MsfsVar.YokeYPosition);
    public double AileronCaptain => Captain(MsfsVar.YokeXPosition);
    public double RudderCaptain => Captain(MsfsVar.RudderPedalPosition);
    public double TillerCaptain => Captain(MsfsVar.SteerInputControl);
    public bool IsStalling => VarOrZero(MsfsVar.StallWarning) != 0;
    public double SpeedIas => VarOrZero(MsfsVar.AirspeedIndicated);
    public double SpeedGround => VarOrZero(MsfsVar.GroundVelocity);
    public bool PitchCmd => Field(PmdgField.ControlsPitch) == 1;
    public bool RollCmd => Field(PmdgField.ControlsRoll) == 1;
    public bool McpApDisengage => Field(PmdgField.DisengageBar) == 1;
    public bool Paused => _paused;
    /// <summary>True once any PMDG value has arrived (the data broadcast is on).</summary>
    public bool HasPmdgData => _fields.Any(v => v >= 0);
    /// <summary>True once the pressures are made from the lights (<see cref="MsfsPmdgState"/>).</summary>
    public bool PressuresFromLights => _pressuresFromLights;

    public HydraulicReadings Hydraulics
    {
        get { lock (_hydraulicsLock) return _hydraulics; }
    }

    /// <summary>The pilot's input -1..1 as ProSim's axis value 0..1024 (512 = center).</summary>
    public static double ToProSimAxis(double position) => Math.Clamp(512.0 + position * 512.0, 0.0, 1024.0);

    /// <summary>PMDG FLT CONTROL coding (0 STBY RUD, 1 OFF, 2 ON) as ProSim's (0 OFF, 1 STBY RUD, 2 ON).</summary>
    public static int ToProSimFltControl(int pmdg) => pmdg switch
    {
        PmdgNg3.FltControlStandbyRudder => HydraulicsMath.FltControlStandbyRudder,
        PmdgNg3.FltControlOff => HydraulicsMath.FltControlOff,
        _ => HydraulicsMath.FltControlOn,
    };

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

    public IReadOnlyList<AircraftValueChange> SetField(PmdgField field, int value, long nowMs)
    {
        var old = _fields[(int)field];
        if (old == value) return [];
        _fields[(int)field] = value;
        return field switch
        {
            PmdgField.ControlsPitch => [new(AircraftValue.PitchCmd, value == 1 ? 1 : 0)],
            PmdgField.ControlsRoll => [new(AircraftValue.RollCmd, value == 1 ? 1 : 0)],
            PmdgField.DisengageBar => [new(AircraftValue.McpApDisengage, value == 1 ? 1 : 0)],
            _ => Tick(nowMs) is { Count: > 0 } changes ? changes : RefreshHydraulics(),
        };
    }

    /// <summary>Pause_EX1 flags: any pause (full, active, sim) counts as paused.</summary>
    public IReadOnlyList<AircraftValueChange> SetPause(uint pauseFlags)
    {
        var paused = pauseFlags != 0;
        if (paused == _paused) return [];
        _paused = paused;
        return [new(AircraftValue.Pause, paused ? 1 : 0)];
    }

    /// <summary>
    /// Checks the pressures against the lights (called on every PMDG value and every 100 ms, since unchanged values
    /// are not sent again). Returns the hydraulics change when it switches to the lights.
    /// </summary>
    public IReadOnlyList<AircraftValueChange> Tick(long nowMs)
    {
        if (_pressuresFromLights) return [];
        if (!PressureAgreesWithLight('A') || !PressureAgreesWithLight('B'))
        {
            if (_inconsistentSinceMs < 0) _inconsistentSinceMs = nowMs;
            if (nowMs - _inconsistentSinceMs < InconsistentForMs) return [];
            UsePressuresFromLights($"PMDG hydraulic pressures A {Field(PmdgField.PressureA)} / B {Field(PmdgField.PressureB)} psi " +
                                   "disagree with the FLT CONTROL LOW PRESSURE lights");
            return RefreshHydraulics();
        }
        _inconsistentSinceMs = -1;
        return [];
    }

    /// <summary>Forgets everything (disconnected): values are stale until MSFS sends them again.</summary>
    public void Clear()
    {
        Array.Fill(_vars, double.NaN);
        Array.Fill(_fields, -1);
        lock (_hydraulicsLock) _hydraulics = default;
        _inconsistentSinceMs = -1;
        _paused = false;
    }

    private IReadOnlyList<AircraftValueChange> RefreshHydraulics()
    {
        // Decided before reading either pressure, so both come from the same source.
        foreach (var (field, name) in new[] { (PmdgField.PressureA, "A"), (PmdgField.PressureB, "B") })
        {
            if (!_pressuresFromLights && Field(field) is { } psi && psi > MaxPlausiblePsi)
                UsePressuresFromLights($"PMDG hydraulic pressure {name} reads {psi} psi");
        }

        var readings = new HydraulicReadings(
            PressureA: Pressure(PmdgField.PressureA, PmdgField.FltControlLowPressureA, PmdgField.FltControlA),
            PressureB: Pressure(PmdgField.PressureB, PmdgField.FltControlLowPressureB, PmdgField.FltControlB),
            FltControlA: Field(PmdgField.FltControlA) is { } a ? ToProSimFltControl(a) : HydraulicsMath.FltControlOn,
            FltControlB: Field(PmdgField.FltControlB) is { } b ? ToProSimFltControl(b) : HydraulicsMath.FltControlOn,
            StandbyRudderOn: Field(PmdgField.StandbyRudderOn) == 1,
            StandbyLowPressure: Field(PmdgField.StandbyLowPressure) == 1,
            NoseWheelSteeringAlternate: Field(PmdgField.NoseWheelSteeringNormal) == 0);
        lock (_hydraulicsLock)
        {
            if (readings == _hydraulics) return [];
            _hydraulics = readings;
        }
        return [new(AircraftValue.Hydraulics, 0)];
    }

    /// <summary>The system pressure, or from the lights once the pressures are not trusted; null until received.</summary>
    private double? Pressure(PmdgField pressure, PmdgField light, PmdgField fltControl)
    {
        if (Field(pressure) is not { } psi) return null;
        if (!_pressuresFromLights) return psi;
        // FLT CONTROL LOW PRESSURE is only meaningful with the switch ON (OFF lights it, STBY RUD puts it out).
        var switchOn = Field(fltControl) is not { } s || s == PmdgNg3.FltControlOn;
        return switchOn && Field(light) == 1 ? 0 : FallbackPsi;
    }

    private bool PressureAgreesWithLight(char system)
    {
        var (pressure, light, fltControl) = system == 'A'
            ? (PmdgField.PressureA, PmdgField.FltControlLowPressureA, PmdgField.FltControlA)
            : (PmdgField.PressureB, PmdgField.FltControlLowPressureB, PmdgField.FltControlB);
        if (Field(pressure) is not { } psi || Field(light) is not { } lit) return true;
        if ((Field(fltControl) ?? PmdgNg3.FltControlOn) != PmdgNg3.FltControlOn) return true;
        return lit == 1 ? psi <= LightOnAbovePsi : psi >= LightOffBelowPsi;
    }

    private void UsePressuresFromLights(string why)
    {
        _pressuresFromLights = true;
        log?.Invoke($"[MSFS] {why}: not plausible (a PMDG update may have moved them). Hydraulic power now follows " +
                    "the FLT CONTROL LOW PRESSURE lights (full or none, still eased like the display).");
    }

    private int? Field(PmdgField f) => _fields[(int)f] is var v and >= 0 ? v : null;
    private double VarOrZero(MsfsVar v) => _vars[(int)v] is var d && double.IsNaN(d) ? 0 : d;
    private double Captain(MsfsVar v) => _vars[(int)v] is var d && double.IsNaN(d) ? 0 : ToProSimAxis(d);
}
