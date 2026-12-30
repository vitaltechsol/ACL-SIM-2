namespace ACL_SIM_2.Services.Simulator;

/// <summary>
/// A pilot control input the app can send to the simulator (<see cref="IAircraftManager.SendControlInput"/>): the
/// captain's column, wheel, pedals and tiller, as ProSim's A_FC_*_CAPT inputs.
/// </summary>
public enum ControlInput
{
    /// <summary>Column (Pitch axis): ProSim A_DOUBLE_FC_ELEVATOR_CAPT.</summary>
    Elevator,
    /// <summary>Wheel (Roll axis): ProSim A_DOUBLE_FC_AILERON_CAPT.</summary>
    Aileron,
    /// <summary>Pedals (Rudder axis): ProSim A_DOUBLE_FC_RUDDER_CAPT.</summary>
    Rudder,
    /// <summary>Tiller (Tiller axis): ProSim A_DOUBLE_FC_TILLER_CAPT.</summary>
    Tiller,
}
