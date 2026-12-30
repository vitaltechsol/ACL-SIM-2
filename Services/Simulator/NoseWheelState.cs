namespace ACL_SIM_2.Services.Simulator;

/// <summary>What <see cref="NoseWheelLimiter"/> is doing, for the main window.</summary>
/// <param name="Connection">Connected once MSFS sends the steering values.</param>
/// <param name="WheelDegrees">The nose wheel's angle, read back from MSFS (degrees, negative = left).</param>
public sealed record NoseWheelState(ConnectionState Connection, string Message, double WheelDegrees = 0);
