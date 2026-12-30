namespace ACL_SIM_2.Services.Simulator;

/// <summary>SimConnect name, units and change threshold of each <see cref="MsfsVar"/>.</summary>
internal static class MsfsVars
{
    /// <summary>
    /// Positions are -1..1; a threshold of 0.0005 is a quarter of one ProSim axis unit (0..1024), and keeps the
    /// frame-rate updates of a resting control (noise) from reaching the axes and the UI.
    /// </summary>
    public static readonly IReadOnlyDictionary<MsfsVar, (string Name, string Units, float Epsilon)> Spec =
        new Dictionary<MsfsVar, (string, string, float)>
        {
            [MsfsVar.YokeYIndicator] = ("YOKE Y INDICATOR", "position", 0.0005f),
            [MsfsVar.YokeXIndicator] = ("YOKE X INDICATOR", "position", 0.0005f),
            [MsfsVar.YokeYPosition] = ("YOKE Y POSITION", "position", 0.0005f),
            [MsfsVar.YokeXPosition] = ("YOKE X POSITION", "position", 0.0005f),
            [MsfsVar.RudderPedalPosition] = ("RUDDER PEDAL POSITION", "position", 0.0005f),
            [MsfsVar.SteerInputControl] = ("STEER INPUT CONTROL", "percent over 100", 0.0005f),
            [MsfsVar.StallWarning] = ("STALL WARNING", "bool", 0f),
            [MsfsVar.AirspeedIndicated] = ("AIRSPEED INDICATED", "knots", 0.1f),
            [MsfsVar.GroundVelocity] = ("GROUND VELOCITY", "knots", 0.1f),
        };
}
