namespace ACL_SIM_2.Services.AxisControl
{
    /// <summary>Startup state of one enabled axis, as seen by auto-center.</summary>
    /// <param name="Axis">Axis name.</param>
    /// <param name="HasManager">The axis manager (Modbus connection) has been created.</param>
    /// <param name="ServoReady">The motor driver is connected and has answered a register read.</param>
    /// <param name="ProSimValueReceived">ProSim has sent this axis's position at least once.</param>
    public readonly record struct AxisReadiness(string Axis, bool HasManager, bool ServoReady, bool ProSimValueReceived);
}
