namespace ACL_SIM_2.Services.Simulator;

/// <summary>One step of <see cref="AircraftHold"/>, sent to MSFS as events.</summary>
internal enum HoldAction
{
    Unpause,
    Freeze,
    Unfreeze,
    Pause,
}
