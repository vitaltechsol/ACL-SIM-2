namespace ACL_SIM_2.Services.AxisControl;

/// <summary>What <see cref="MovingTorqueFinder"/> found (torques on the 0..100 display scale; NaN when not found).</summary>
/// <param name="Succeeded">A torque moved the control smoothly at both speeds, both ways.</param>
/// <param name="SmoothTorque">The lowest torque tried that did.</param>
/// <param name="MovingTorque">The Moving Torque to use: <paramref name="SmoothTorque"/> plus the safety margin.</param>
/// <param name="Detail">What was found, or why it failed.</param>
public sealed record MovingTorqueResult(bool Succeeded, double SmoothTorque, double MovingTorque, string Detail);
