namespace ACL_SIM_2.Services.Simulator;

/// <summary>An <see cref="IAircraftManager"/> value whose change event is raised (MSFS / PMDG manager).</summary>
internal enum AircraftValue
{
    AileronLeft,
    AileronRight,
    Elevator,
    IsStalling,
    SpeedIas,
    SpeedGround,
    AileronCaptain,
    ElevatorCaptain,
    RudderCaptain,
    TillerCaptain,
    PitchCmd,
    RollCmd,
    Hydraulics,
    McpApDisengage,
    Pause,
}
