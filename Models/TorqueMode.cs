namespace ACL_SIM_2.Models
{
    /// <summary>Which rule decides the torque sent to the drive.</summary>
    public enum TorqueMode
    {
        /// <summary>Calibration: no torque at all.</summary>
        Calibration,
        /// <summary>Motor is moving the control (centering, position test, autopilot, return to trim): fixed Moving Torque.</summary>
        Moving,
        /// <summary>Hydraulics off: fixed Hydraulic Off Torque.</summary>
        HydraulicsOff,
        /// <summary>Normal operation (including trimming): torque grows with distance from center.</summary>
        Positional
    }
}
