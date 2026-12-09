namespace ACL_SIM_2.Services.AxisControl
{
    /// <summary>Speed loop mode last written to the drive (<see cref="SpeedLoopController"/>).</summary>
    public enum SpeedLoopMode
    {
        /// <summary>Not written yet, or the drive was unavailable (after a reconnect it may be back to its default): write again.</summary>
        Unknown,
        /// <summary>Proportional + integral: the motor positions the control, or no hydraulic power.</summary>
        PI,
        /// <summary>Proportional only: the torque limits set the feel (flying, trimming); no stored push.</summary>
        P,
    }
}
