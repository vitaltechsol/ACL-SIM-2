namespace MsfsProbe;

/// <summary>A simulation variable to watch, and the ProSim value it could replace.</summary>
internal sealed record SimVarSpec(string Name, string Units, string Replaces = "")
{
    public bool Discrete => Units.Equals("bool", StringComparison.OrdinalIgnoreCase);
}

/// <summary>The standard MSFS variables that could stand in for what ACL-SIM-2 reads from ProSim.</summary>
internal static class WatchedVars
{
    public static readonly IReadOnlyList<SimVarSpec> Defaults =
    [
        // Surfaces: the autopilot moves the column / wheel to follow them.
        new("ELEVATOR POSITION", "position", "aircraft.flightControls.elevator"),
        new("ELEVATOR DEFLECTION PCT", "percent over 100", "aircraft.flightControls.elevator"),
        new("AILERON POSITION", "position", "aileron"),
        new("AILERON LEFT DEFLECTION PCT", "percent over 100", "aircraft.flightControls.leftAileron"),
        new("AILERON RIGHT DEFLECTION PCT", "percent over 100", "aircraft.flightControls.rightAileron"),
        new("RUDDER POSITION", "position"),

        // Pilot's controls (Center Controls compares them with the encoders; ProSim range 0..1024).
        new("YOKE Y POSITION", "position", "A_FC_ELEVATOR_CAPT"),
        new("YOKE X POSITION", "position", "A_FC_AILERON_CAPT"),
        new("YOKE Y INDICATOR", "position", "column as drawn"),
        new("YOKE X INDICATOR", "position", "wheel as drawn"),
        new("RUDDER PEDAL POSITION", "position", "A_FC_RUDDER_CAPT"),
        new("RUDDER PEDAL INDICATOR", "position", "pedals as drawn"),
        new("STEER INPUT CONTROL", "percent over 100", "A_FC_TILLER_CAPT ?"),
        new("GEAR STEER ANGLE PCT", "percent over 100", "nose wheel angle"),

        // Trim.
        new("ELEVATOR TRIM PCT", "percent over 100", "trim.elevator"),
        new("AILERON TRIM PCT", "percent over 100", "trim.aileron.units (+-9)"),
        new("RUDDER TRIM PCT", "percent over 100", "trim.rudder.units (+-15)"),
        // The PCT trims stayed 0 while trimming the PMDG 737 (log 2026-12-13 09:21): try the angles too.
        new("AILERON TRIM", "radians", "trim.aileron.units (+-9)"),
        new("RUDDER TRIM", "radians", "trim.rudder.units (+-15)"),
        new("AILERON TRIM DISABLED", "bool"),
        new("RUDDER TRIM DISABLED", "bool"),
        // Those stayed 0 too: the trim may only show in what it moves (hands off the controls while trimming).
        new("RUDDER DEFLECTION PCT", "percent over 100", "rudder surface (moves with rudder trim?)"),
        new("AILERON AVERAGE DEFLECTION", "radians", "ailerons (move with aileron trim?)"),

        // Flight state.
        new("STALL WARNING", "bool", "B_STICKSHAKER"),
        new("AIRSPEED INDICATED", "knots", "aircraft.speed.ias"),
        new("GROUND VELOCITY", "knots", "aircraft.speed.ground"),
        new("SIM ON GROUND", "bool"),

        // Autopilot.
        new("AUTOPILOT MASTER", "bool", "B_PITCH_CMD / B_ROLL_CMD ?"),
        new("AUTOPILOT DISENGAGED", "bool", "S_MCP_AP_DISENGAGE ?"),

        // Hydraulics.
        new("HYDRAULIC PRESSURE:1", "psi", "aircraft.hydraulics.sysA.pressure"),
        new("HYDRAULIC PRESSURE:2", "psi", "aircraft.hydraulics.sysB.pressure"),
    ];
}
