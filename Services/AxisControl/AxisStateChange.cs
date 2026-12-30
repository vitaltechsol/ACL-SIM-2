namespace ACL_SIM_2.Services.AxisControl;

/// <summary>Which part of the axis state changed (<see cref="IAxisObserver.StateChanged"/>).</summary>
public enum AxisStateChange
{
    /// <summary>EncoderCenterOffset moved (centering, trim, return to trim): positions and torque relative to center.</summary>
    CenterOffset,
    /// <summary>The autopilot engaged or disengaged (MotorIsMoving changes with it).</summary>
    Autopilot,
    /// <summary>The motor stopped or started positioning the control.</summary>
    MotorIsMoving,
    /// <summary>The axis switched between powered and unpowered.</summary>
    Hydraulics,
    /// <summary>A centering found the axis's center, or a new connection starts without one (<see cref="Models.Axis.Centered"/>).</summary>
    Centered,
}
