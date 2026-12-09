namespace ACL_SIM_2.Services.Diagnostics
{
    /// <summary>One encoder reading while a trim trace records (all positions in encoder units, app sign).</summary>
    /// <param name="Ms">Time (<see cref="TrimTraceRecorder.Now"/>, ms).</param>
    /// <param name="Encoder">Control position.</param>
    /// <param name="Deviation">Drive command minus control position (Dn03), or null when not read for this sample.</param>
    /// <param name="DriveTorque">Torque the drive is actually putting out (Dn002, raw signed %), or null when not read.</param>
    /// <param name="TrimCenter">Trim center (EncoderCenterOffset).</param>
    /// <param name="IsTrimming">The trim loop owns the motor.</param>
    /// <param name="Assist">Trim assist applied (0..1).</param>
    /// <param name="Held">The control counts as held by hand (no assist).</param>
    /// <param name="TorqueLimit">Torque limit last written to the drive (display %).</param>
    /// <param name="HydraulicLevel">Hydraulic power level reaching the control (0..1, ramped), NaN when not known.</param>
    /// <param name="SpeedLoop">Speed loop mode last written to the drive ("P", "PI"), null when not known.</param>
    public readonly record struct TrimTraceSample(
        double Ms, int Encoder, int? Deviation, int? DriveTorque, double TrimCenter, bool IsTrimming,
        double Assist, bool Held, double TorqueLimit, double HydraulicLevel = double.NaN, string? SpeedLoop = null);
}
