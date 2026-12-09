namespace ACL_SIM_2.Services.AxisControl
{
    public enum ReturnToCenterOutcome
    {
        /// <summary>Command and physical position are both within tolerance of the target.</summary>
        Centered,
        /// <summary>The command is at the target but the control is being held away (the drive will pull it back when released).</summary>
        WheelHeld,
        /// <summary>Attempts exhausted without the command reaching the target.</summary>
        NotReached,
        /// <summary>The drive could not be read or commanded.</summary>
        ServoUnavailable,
        Cancelled,
    }
}
