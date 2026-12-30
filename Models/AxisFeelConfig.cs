namespace ACL_SIM_2.Models;

/// <summary>The feel curves of one axis. A missing curve means no measured data: see each property.</summary>
public sealed record AxisFeelConfig
{
    /// <summary>With hydraulic power: the shape of the rise from Min to Max Torque. Null = an even rise.</summary>
    public FeelCurveConfig? Normal { get; init; }

    /// <summary>Without hydraulic power: the shape of Hydraulic Off Torque, reached at full travel. Null = the same torque everywhere.</summary>
    public FeelCurveConfig? HydraulicsOff { get; init; }
}
