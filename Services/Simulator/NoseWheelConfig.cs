namespace ACL_SIM_2.Services.Simulator;

/// <summary>Where MSFS runs and the nose wheel limits wanted (degrees at full travel, null = off).</summary>
internal sealed record NoseWheelConfig(SimConnectAddress Address, double? RudderLimit, double? TillerLimit)
{
    public bool Active => RudderLimit != null || TillerLimit != null;
}
