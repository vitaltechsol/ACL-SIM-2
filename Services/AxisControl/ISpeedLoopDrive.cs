namespace ACL_SIM_2.Services.AxisControl;

/// <summary>
/// The drive operations <see cref="SpeedLoopController"/> needs. <see cref="AxisManager"/> adapts its
/// <c>AxisMovement</c> and <c>AxisTorqueControl</c>; tests use a fake drive.
/// </summary>
public interface ISpeedLoopDrive
{
    /// <summary>The drive connection is available for commands and reads.</summary>
    bool IsAvailable { get; }

    /// <summary>Turns the speed loop P only (true) or PI (false). False when the write failed (retried later).</summary>
    bool SetProportionalControl(bool proportionalOnly);

    /// <summary>Switches the motor on or off (servo enable). False when the write failed.</summary>
    bool SetServoEnabled(bool enabled);

    /// <summary>The drive torque and deviation can be read at all. Without them the switch to P does not wait.</summary>
    bool HasMonitors { get; }

    /// <summary>
    /// One read of the drive torque (Dn02, raw signed %, the torque register scale) and position deviation (Dn03,
    /// command minus control in app sign). False when the read failed.
    /// </summary>
    bool TryReadMonitors(out int driveTorque, out int deviation);
}
