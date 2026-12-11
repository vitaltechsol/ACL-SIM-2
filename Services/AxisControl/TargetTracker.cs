using ACL_SIM_2.Services.Hardware;

namespace ACL_SIM_2.Services.AxisControl;

/// <summary>
/// Follows a changing target (-100..+100 %) with <see cref="ITrackingAxis.MoveToward"/>, one <see cref="Step"/> per
/// loop pass: a new target after arriving starts a move (RPM ramp from its minimum), a new target during a move keeps
/// the ramp, motor commands are at least <c>minCommandIntervalMs</c> apart, and the motor is stopped on arrival. Used
/// by the autopilot tracking loop and the setup window's position test. Not thread-safe: one loop owns it.
/// </summary>
public sealed class TargetTracker
{
    /// <summary>A target closer than this (%) to the last one is not a new target.</summary>
    public const double TargetChangePercent = 0.01;

    private readonly ITrackingAxis _axis;
    private readonly Func<long> _clock;
    private double _lastTarget = double.NaN;
    private bool _arrived = true;
    private long _lastCommandTick;
    private bool _hasCommanded;

    /// <param name="axis">The motor.</param>
    /// <param name="clock">Milliseconds (default <see cref="Environment.TickCount64"/>; tests pass their own).</param>
    public TargetTracker(ITrackingAxis axis, Func<long>? clock = null)
    {
        _axis = axis ?? throw new ArgumentNullException(nameof(axis));
        _clock = clock ?? (() => Environment.TickCount64);
    }

    /// <summary>True when the last target was reached (and the motor stopped), or before the first target.</summary>
    public bool Arrived => _arrived;

    /// <summary>Moves toward <paramref name="target"/> if a motor command is due.</summary>
    public void Step(double target, int minCommandIntervalMs)
    {
        if (double.IsNaN(_lastTarget) || Math.Abs(target - _lastTarget) > TargetChangePercent)
        {
            if (_arrived)
                _axis.BeginMove();
            else
                _axis.RefreshMoveTimeout();
            _lastTarget = target;
            _arrived = false;
        }

        if (_arrived) return;

        var now = _clock();
        if (_hasCommanded && now - _lastCommandTick < minCommandIntervalMs) return;

        _arrived = _axis.MoveToward(target);
        if (_arrived) _axis.Stop();
        _lastCommandTick = now;
        _hasCommanded = true;
    }
}
