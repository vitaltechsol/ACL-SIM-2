namespace ACL_SIM_2.Models;

/// <summary>
/// "Limit max angle" of one steering control (rudder pedals, tiller): the nose wheel angle at its full travel.
/// Works without the axis's motor (axis disabled).
/// </summary>
public class SteeringLimitSettings
{
    public const double MinDegrees = 5.0, HighestDegrees = 90.0;
    public const double DefaultRudderDegrees = 7.5, DefaultTillerDegrees = 78.0;

    public bool Enabled { get; set; }

    /// <summary>Kept within its range, whatever a settings file says.</summary>
    public double MaxDegrees
    {
        get;
        set { if (!double.IsNaN(value)) field = Math.Clamp(value, MinDegrees, HighestDegrees); }
    } = HighestDegrees;

    /// <summary>The limit to apply, or null when it is off.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double? ActiveDegrees => Enabled ? MaxDegrees : null;
}
