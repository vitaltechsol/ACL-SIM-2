namespace ACL_SIM_2.Services.Simulator;

/// <summary>
/// The PMDG 737 (NG3) values the axes use (<see cref="Pmdg737"/>), read from its SimConnect client data area "PMDG_NG3_Data"
/// (<see cref="PmdgNg3"/> has their offsets).
/// </summary>
internal enum Pmdg737Field
{
    /// <summary>AFS_ControlsPitch: the autoflight system is controlling pitch (ProSim B_PITCH_CMD).</summary>
    ControlsPitch,
    /// <summary>AFS_ControlsRoll: the autoflight system is controlling roll (ProSim B_ROLL_CMD).</summary>
    ControlsRoll,
    /// <summary>FCTL_FltControl_Sw[0]: FLT CONTROL A, PMDG coding 0 STBY RUD, 1 OFF, 2 ON.</summary>
    FltControlA,
    /// <summary>FCTL_FltControl_Sw[1]: FLT CONTROL B.</summary>
    FltControlB,
    /// <summary>FCTL_annunFC_LOW_PRESSURE[0]: FLT CONTROL A LOW PRESSURE light (pressure fallback only).</summary>
    FltControlLowPressureA,
    /// <summary>FCTL_annunFC_LOW_PRESSURE[1]: FLT CONTROL B LOW PRESSURE light (pressure fallback only).</summary>
    FltControlLowPressureB,
    /// <summary>FCTL_annunLOW_PRESSURE: standby hydraulic LOW PRESSURE light.</summary>
    StandbyLowPressure,
    /// <summary>FCTL_annunLOW_STBY_RUD_ON: STBY RUD ON light (standby rudder valve open).</summary>
    StandbyRudderOn,
    /// <summary>MAIN_NoseWheelSteeringSwNORM: NOSE WHEEL STEERING switch, true = NORM (system A), false = ALT (B).</summary>
    NoseWheelSteeringNormal,
    /// <summary>MCP_DisengageBar: the MCP autopilot disengage bar is down.</summary>
    DisengageBar,
    /// <summary>System A pressure (psi), undocumented (reserved bytes): matched the lower display (2026-12-13).</summary>
    PressureA,
    /// <summary>System B pressure (psi), undocumented, as <see cref="PressureA"/>.</summary>
    PressureB,
}
