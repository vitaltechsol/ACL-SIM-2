using ACL_SIM_2.Models;

namespace ACL_SIM_2.Services.Simulator;

/// <summary>
/// The PMDG 737 (NG3) for <see cref="MsfsPmdgManager"/>: its values (<see cref="Pmdg737Field"/>, offsets in
/// <see cref="PmdgNg3"/>) in ProSim's codes.
/// <list type="bullet">
/// <item>Autopilot: AFS_ControlsPitch / Roll (MSFS AUTOPILOT MASTER stays 0 with the PMDG), the MCP disengage bar.</item>
/// <item>Hydraulics: the system pressures, FLT CONTROL switches (recoded to ProSim's 0 OFF, 1 STBY RUD, 2 ON),
/// standby lights and NOSE WHEEL STEERING switch. The pressures are undocumented: an implausible value, or one that
/// disagrees with the FLT CONTROL LOW PRESSURE light for <see cref="InconsistentForMs"/>, switches to pressures
/// made from the lights (logged once).</item>
/// </list>
/// </summary>
internal sealed class Pmdg737(Action<string>? log = null) : IPmdgAircraft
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

    private static readonly (int Offset, int Size)[] FieldLayout =
        Enum.GetValues<Pmdg737Field>().Select(f => PmdgNg3.Layout[f]).ToArray();

    private readonly int[] _fields = Enumerable.Repeat(-1, FieldLayout.Length).ToArray();
    private readonly Lock _hydraulicsLock = new();
    private HydraulicReadings _hydraulics;
    private bool _pressuresFromLights;
    private long _inconsistentSinceMs = -1;

    public string Name => "PMDG 737";
    public string DataAreaName => PmdgNg3.DataAreaName;
    public string DataBroadcastHint => "EnableDataBroadcast=1 under [SDK] in 737NG3_Options.ini";
    public IReadOnlyList<(int Offset, int Size)> Fields => FieldLayout;

    public PmdgApDisconnect ApDisconnect { get; } = new(PmdgNg3.EventYokeApDisconnect, PmdgNg3.EventMcpDisengageBar,
        "used the MCP disengage bar (raise it before engaging the autopilot again)");

    public bool PitchCmd => Field(Pmdg737Field.ControlsPitch) == 1;
    public bool RollCmd => Field(Pmdg737Field.ControlsRoll) == 1;
    public bool McpApDisengage => Field(Pmdg737Field.DisengageBar) == 1;
    /// <summary>True once the pressures are made from the lights (<see cref="Pmdg737"/>).</summary>
    public bool PressuresFromLights => _pressuresFromLights;

    public HydraulicReadings Hydraulics
    {
        get { lock (_hydraulicsLock) return _hydraulics; }
    }

    /// <summary>PMDG FLT CONTROL coding (0 STBY RUD, 1 OFF, 2 ON) as ProSim's (0 OFF, 1 STBY RUD, 2 ON).</summary>
    public static int ToProSimFltControl(int pmdg) => pmdg switch
    {
        PmdgNg3.FltControlStandbyRudder => HydraulicsMath.FltControlStandbyRudder,
        PmdgNg3.FltControlOff => HydraulicsMath.FltControlOff,
        _ => HydraulicsMath.FltControlOn,
    };

    public IReadOnlyList<AircraftValueChange> SetField(int field, int value, long nowMs)
        => (uint)field < (uint)_fields.Length ? SetField((Pmdg737Field)field, value, nowMs) : [];

    public IReadOnlyList<AircraftValueChange> SetField(Pmdg737Field field, int value, long nowMs)
    {
        var old = _fields[(int)field];
        if (old == value) return [];
        _fields[(int)field] = value;
        return field switch
        {
            Pmdg737Field.ControlsPitch => [new(AircraftValue.PitchCmd, value == 1 ? 1 : 0)],
            Pmdg737Field.ControlsRoll => [new(AircraftValue.RollCmd, value == 1 ? 1 : 0)],
            Pmdg737Field.DisengageBar => [new(AircraftValue.McpApDisengage, value == 1 ? 1 : 0)],
            _ => Tick(nowMs) is { Count: > 0 } changes ? changes : RefreshHydraulics(),
        };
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
            UsePressuresFromLights($"PMDG hydraulic pressures A {Field(Pmdg737Field.PressureA)} / B {Field(Pmdg737Field.PressureB)} psi " +
                                   "disagree with the FLT CONTROL LOW PRESSURE lights");
            return RefreshHydraulics();
        }
        _inconsistentSinceMs = -1;
        return [];
    }

    public void Clear()
    {
        Array.Fill(_fields, -1);
        lock (_hydraulicsLock) _hydraulics = default;
        _inconsistentSinceMs = -1;
    }

    private IReadOnlyList<AircraftValueChange> RefreshHydraulics()
    {
        // Decided before reading either pressure, so both come from the same source.
        foreach (var (field, name) in new[] { (Pmdg737Field.PressureA, "A"), (Pmdg737Field.PressureB, "B") })
        {
            if (!_pressuresFromLights && Field(field) is { } psi && psi > MaxPlausiblePsi)
                UsePressuresFromLights($"PMDG hydraulic pressure {name} reads {psi} psi");
        }

        var readings = new HydraulicReadings(
            PressureA: Pressure(Pmdg737Field.PressureA, Pmdg737Field.FltControlLowPressureA, Pmdg737Field.FltControlA),
            PressureB: Pressure(Pmdg737Field.PressureB, Pmdg737Field.FltControlLowPressureB, Pmdg737Field.FltControlB),
            FltControlA: Field(Pmdg737Field.FltControlA) is { } a ? ToProSimFltControl(a) : HydraulicsMath.FltControlOn,
            FltControlB: Field(Pmdg737Field.FltControlB) is { } b ? ToProSimFltControl(b) : HydraulicsMath.FltControlOn,
            StandbyRudderOn: Field(Pmdg737Field.StandbyRudderOn) == 1,
            StandbyLowPressure: Field(Pmdg737Field.StandbyLowPressure) == 1,
            NoseWheelSteeringAlternate: Field(Pmdg737Field.NoseWheelSteeringNormal) == 0);
        lock (_hydraulicsLock)
        {
            if (readings == _hydraulics) return [];
            _hydraulics = readings;
        }
        return [new(AircraftValue.Hydraulics, 0)];
    }

    /// <summary>The system pressure, or from the lights once the pressures are not trusted; null until received.</summary>
    private double? Pressure(Pmdg737Field pressure, Pmdg737Field light, Pmdg737Field fltControl)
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
            ? (Pmdg737Field.PressureA, Pmdg737Field.FltControlLowPressureA, Pmdg737Field.FltControlA)
            : (Pmdg737Field.PressureB, Pmdg737Field.FltControlLowPressureB, Pmdg737Field.FltControlB);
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

    private int? Field(Pmdg737Field f) => _fields[(int)f] is var v and >= 0 ? v : null;
}
