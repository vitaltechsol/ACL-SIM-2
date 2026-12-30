namespace ACL_SIM_2.Services.AxisControl;

/// <summary>What <see cref="HardStopFinder"/> found (encoder units, absolute; NaN when not found or not searched).</summary>
/// <param name="Succeeded">The stops were found and the control parked at the center.</param>
/// <param name="LeftStop">The encoder at the left stop.</param>
/// <param name="RightStop">The encoder at the right stop (calibration only).</param>
/// <param name="Center">The center the control was parked at.</param>
/// <param name="Detail">What was found, or why it failed.</param>
public sealed record HardStopResult(bool Succeeded, double LeftStop, double RightStop, double Center, string Detail);
