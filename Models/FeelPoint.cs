namespace ACL_SIM_2.Models;

/// <summary>One point of a feel curve: the force (pounds) at a control deflection from center (degrees).</summary>
public sealed record FeelPoint(double Degrees, double Pounds);
