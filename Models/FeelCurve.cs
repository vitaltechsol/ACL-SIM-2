namespace ACL_SIM_2.Models;

/// <summary>
/// The shape of a torque over the travel, from a <see cref="FeelCurveConfig"/>. Only the shape is used, never the pounds:
/// each side is scaled to its calibrated travel. <see cref="Share"/> shapes the rise from Min to Max Torque (both sides
/// reach Max Torque at their end); <see cref="Fraction"/> shapes a torque set at full travel. Immutable and
/// allocation-free to read.
/// </summary>
public sealed class FeelCurve
{
    private readonly (double Travel, double Share)[] _left;
    private readonly (double Travel, double Share)[] _right;
    private readonly double _leftCenter;
    private readonly double _rightCenter;

    /// <exception cref="ArgumentException">A side does not start at 0 degrees, its degrees do not rise, or its force falls or never rises.</exception>
    public FeelCurve(FeelCurveConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _left = Normalize(config.Left, nameof(config.Left));
        _right = Normalize(config.Right, nameof(config.Right));
        _leftCenter = config.Left[0].Pounds / config.Left[^1].Pounds;
        _rightCenter = config.Right[0].Pounds / config.Right[^1].Pounds;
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

    /// <summary>
    /// Force at <paramref name="normalizedDistance"/> (0 center .. 1 full travel) as a fraction of the force at full travel:
    /// the breakout force over it at center, 1 at full travel.
    /// </summary>
    public double Fraction(bool left, double normalizedDistance)
    {
        var center = left ? _leftCenter : _rightCenter;
        return center + (1.0 - center) * Share(left, normalizedDistance);
    }

    private static (double, double)[] Normalize(FeelPoint[]? points, string side)
    {
        if (points is not { Length: >= 2 } || points[0].Degrees != 0.0)
            throw new ArgumentException("A feel curve side needs at least two points, the first at 0 degrees.", side);
        for (var i = 0; i < points.Length; i++)
        {
            if (!double.IsFinite(points[i].Degrees) || !double.IsFinite(points[i].Pounds) ||
                points[i].Pounds < 0.0 || (i > 0 && (points[i].Degrees <= points[i - 1].Degrees || points[i].Pounds < points[i - 1].Pounds)))
                throw new ArgumentException("The degrees of a feel curve side must rise from point to point and its force must not fall.", side);
        }

        var center = points[0].Pounds;
        var end = points[^1];
        if (end.Pounds <= center)
            throw new ArgumentException("The force of a feel curve side must be higher at its end than at center.", side);
        return Array.ConvertAll(points, p => (p.Degrees / end.Degrees, (p.Pounds - center) / (end.Pounds - center)));
    }
}
