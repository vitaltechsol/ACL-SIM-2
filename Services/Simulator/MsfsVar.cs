namespace ACL_SIM_2.Services.Simulator;

/// <summary>The MSFS simulation variables the axes use (<see cref="MsfsVars"/> has their names and units).</summary>
internal enum MsfsVar
{
    /// <summary>YOKE Y INDICATOR: the column as the PMDG draws it, moved by the autopilot (ProSim elevator).</summary>
    YokeYIndicator,
    /// <summary>YOKE X INDICATOR: the wheel as the PMDG draws it, moved by the autopilot (ProSim rightAileron).</summary>
    YokeXIndicator,
    /// <summary>YOKE Y POSITION: the pilot's column input (ProSim A_FC_ELEVATOR_CAPT).</summary>
    YokeYPosition,
    /// <summary>YOKE X POSITION: the pilot's wheel input (ProSim A_FC_AILERON_CAPT).</summary>
    YokeXPosition,
    /// <summary>RUDDER PEDAL POSITION (ProSim A_FC_RUDDER_CAPT).</summary>
    RudderPedalPosition,
    /// <summary>STEER INPUT CONTROL: the tiller (ProSim A_FC_TILLER_CAPT).</summary>
    SteerInputControl,
    /// <summary>STALL WARNING (ProSim B_STICKSHAKER).</summary>
    StallWarning,
    /// <summary>AIRSPEED INDICATED, knots.</summary>
    AirspeedIndicated,
    /// <summary>GROUND VELOCITY, knots.</summary>
    GroundVelocity,
}
