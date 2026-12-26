namespace ACL_SIM_2.Models;

/// <summary>
/// Shape of the position-based torque between Min Torque (center) and Max Torque (full travel), from a
/// <see cref="FeelCurveConfig"/>. Only the shape is used: each side is scaled to its calibrated travel and to
/// Min / Max Torque, so both sides reach Max Torque at their end. Immutable and allocation-free to read.
/// </summary>
public sealed class FeelCurve
{
    /// <summary>The curve used on Pitch.</summary>
    public static FeelCurve Elevator { get; } = new(FeelCurveConfig.Elevator737);

    private readonly (double Travel, double Share)[] _left;
    private readonly (double Travel, double Share)[] _right;

    /// <exception cref="ArgumentException">A side does not start at 0 degrees, or its degrees or force do not rise.</exception>
    public FeelCurve(FeelCurveConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _left = Normalize(config.Left, nameof(config.Left));
        _right = Normalize(config.Right, nameof(config.Right));
    }

    /// <summary>
    /// Share 0..1 of the way from Min to Max Torque at <paramref name="normalizedDistance"/> (0 center .. 1 full travel).
    /// </summary>
    public double Share(bool left, double normalizedDistance)
    {
        if (!(normalizedDistance > 0.0)) return 0.0; // also maps NaN to 0
        var points = left ? _left : _right;
        for (var i = 1; i < points.Length; i++)
        {
            var (travel, share) = points[i];
            if (normalizedDistance > travel) continue;
            var (fromTravel, fromShare) = points[i - 1];
            return fromShare + (normalizedDistance - fromTravel) / (travel - fromTravel) * (share - fromShare);
        }
        return 1.0;
    }

    private static (double, double)[] Normalize(FeelPoint[]? points, string side)
    {
        if (points is not { Length: >= 2 } || points[0].Degrees != 0.0)
            throw new ArgumentException("A feel curve side needs at least two points, the first at 0 degrees.", side);
        for (var i = 0; i < points.Length; i++)
        {
            if (!double.IsFinite(points[i].Degrees) || !double.IsFinite(points[i].Pounds) ||
                (i > 0 && (points[i].Degrees <= points[i - 1].Degrees || points[i].Pounds <= points[i - 1].Pounds)))
                throw new ArgumentException("The degrees and the force of a feel curve side must rise from point to point.", side);
        }

        var center = points[0].Pounds;
        var end = points[^1];
        return Array.ConvertAll(points, p => (p.Degrees / end.Degrees, (p.Pounds - center) / (end.Pounds - center)));
    }
}
