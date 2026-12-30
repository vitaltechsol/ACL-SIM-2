namespace ACL_SIM_2.Services.AxisControl;

/// <summary>Which enabled axes Center All (and the auto-center on startup) centers.</summary>
public static class CenterAllRule
{
    /// <summary>The motor already moves the axis, or its calibration is under way: nothing about it may be touched.</summary>
    public const string Busy = "it is being centered or calibrated";

    /// <summary>Why the axis is not centered now, null to center it.</summary>
    /// <param name="busy">Centering already (also the motor steps after calibration Done, which go on when the setup
    /// window closes), or in calibration mode.</param>
    /// <param name="blockedReason">The axis settings' own reason (<see cref="Models.AxisSettings.CenteringBlockedReason"/>).</param>
    /// <param name="readsSimulator">Centered against the simulator's reading of the control (it does not send its own position).</param>
    /// <param name="simValueReceived">The simulator has sent that reading since it connected. Until then it reads 0, full
    /// deflection: centering on it drove the control to its stop.</param>
    public static string? SkipReason(bool busy, string? blockedReason, bool readsSimulator, bool simValueReceived)
        => busy ? Busy
            : blockedReason ?? (readsSimulator && !simValueReceived
                ? "the simulator has not sent this control's position yet"
                : null);
}
