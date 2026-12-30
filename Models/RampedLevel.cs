namespace ACL_SIM_2.Models;

/// <summary>
/// A strength that never steps: it moves linearly to each new target, over a time that depends on the change. Used for
/// what is blended into the torque (<see cref="Axis"/>: hydraulic power, trim assist, stall feel). The time is passed in
/// (Environment.TickCount64). Safe to use from any thread; reading it allocates nothing.
/// </summary>
/// <param name="level">The level it starts at.</param>
/// <param name="durationMs">Time (ms) a change takes, from the level it starts from and its target.</param>
public sealed class RampedLevel(double level, Func<double, double, double> durationMs)
{
    private readonly object _lock = new object();
    private double _from = level;
    private double _to = level;
    private long _startTick;
    private double _durationMs;

    /// <summary>The level it is heading to.</summary>
    public double Target
    {
        get { lock (_lock) return _to; }
    }

    /// <summary>
    /// Starts moving from the level reached at <paramref name="nowTick"/> to <paramref name="target"/>. Setting the
    /// target it already has changes nothing (the ramp does not restart). Returns the time (ms) the change takes, 0 for none.
    /// </summary>
    public int Set(double target, long nowTick)
    {
        lock (_lock)
        {
            if (target == _to) return 0;
            _from = LevelAt(nowTick);
            _to = target;
            _startTick = nowTick;
            _durationMs = durationMs(_from, _to);
            return (int)Math.Ceiling(_durationMs);
        }
    }

    /// <summary>Goes to <paramref name="target"/> at once.</summary>
    public void Jump(double target)
    {
        lock (_lock)
        {
            _from = _to = target;
            _durationMs = 0.0;
        }
    }

    /// <summary>The level at <paramref name="nowTick"/>.</summary>
    public double At(long nowTick)
    {
        lock (_lock) return LevelAt(nowTick);
    }

    /// <summary>True once the target is reached at <paramref name="nowTick"/>.</summary>
    public bool Done(long nowTick)
    {
        lock (_lock) return LevelAt(nowTick) == _to;
    }

    // Caller holds _lock. Exactly the target once the time is up: from + (to - from) can miss it by a rounding error.
    private double LevelAt(long nowTick)
        => nowTick - _startTick >= _durationMs ? _to : TorqueMath.LinearRamp(_from, _to, _startTick, nowTick, _durationMs);
}
