using ACL_SIM_2.Services.Hardware;

namespace ACL_SIM_2.Services.AxisControl;

/// <summary>
/// Whether one test move of <see cref="MovingTorqueFinder"/> was smooth (<see cref="MovingTorqueOptions.MinSpeedRatio"/>
/// and the deviation limits there), from the drive readings in the constant-speed part of the command. Pure.
/// </summary>
/// <param name="Smooth">Smooth, or too short to judge (<see cref="Samples"/> below the minimum).</param>
/// <param name="Samples">Readings in the constant-speed part.</param>
/// <param name="SpeedRatio">Control speed over command speed there.</param>
/// <param name="Spread">Max − min of the deviation (command − control, in the move direction).</param>
/// <param name="Lag">Mean of that deviation.</param>
/// <param name="StoppedEarly">The move was stopped as soon as the control fell behind (<see cref="LagLimit"/>):
/// <see cref="Lag"/> is the deviation then, <see cref="SpeedRatio"/> how far the control had followed the command.</param>
public readonly record struct SmoothMoveCheck(bool Smooth, int Samples, double SpeedRatio, double Spread, double Lag,
    bool StoppedEarly = false)
{
    /// <summary>
    /// The deviation a smooth move stays under at <paramref name="unitsPerMs"/> (smooth moves showed 34 at 8 RPM): its
    /// mean must, and a move whose deviation passes it is stopped at once.
    /// </summary>
    public static double LagLimit(double unitsPerMs, MovingTorqueOptions o) => Math.Max(o.MaxLagUnits, o.MaxLagMs * unitsPerMs);

    /// <summary>A move stopped as soon as the control fell <paramref name="lag"/> behind; rough.</summary>
    public static SmoothMoveCheck Stopped(int samples, double speedRatio, double lag)
        => new(false, samples, speedRatio, double.NaN, lag, StoppedEarly: true);

    /// <param name="samples">(ms since the move was issued, reading), in time order.</param>
    /// <param name="fromMs">Start of the constant-speed part.</param>
    /// <param name="toMs">End of it (the command starts slowing down).</param>
    /// <param name="unitsPerMs">The command speed.</param>
    /// <param name="direction">+1 or -1.</param>
    public static SmoothMoveCheck Evaluate(IReadOnlyList<(double Ms, ServoPositionSnapshot At)> samples,
        double fromMs, double toMs, double unitsPerMs, int direction, MovingTorqueOptions o)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(o);
        var window = samples.Where(s => s.Ms >= fromMs && s.Ms <= toMs).ToList();
        if (window.Count < o.MinWindowSamples)
            return new SmoothMoveCheck(true, window.Count, double.NaN, double.NaN, double.NaN);

        var deviations = window.Select(s => s.At.Deviation * direction).ToList();
        var spread = deviations.Max() - deviations.Min();
        var lag = deviations.Average();
        var first = window[0];
        var last = window[^1];
        var elapsed = last.Ms - first.Ms;
        var speedRatio = elapsed > 0 && unitsPerMs > 0
            ? (last.At.Feedback - first.At.Feedback) * direction / (elapsed * unitsPerMs)
            : 0;

        var smooth = speedRatio >= o.MinSpeedRatio
                  && spread <= Math.Max(o.MaxSpreadUnits, o.MaxSpreadMs * unitsPerMs)
                  && lag <= LagLimit(unitsPerMs, o);
        return new SmoothMoveCheck(smooth, window.Count, speedRatio, spread, lag);
    }

    /// <summary>One line for the log.</summary>
    public string Describe(int rpm, int units) => StoppedEarly
        ? $"{units:+0;-0} at {rpm} RPM ROUGH, stopped early (lag {Lag:F0}, the control followed {SpeedRatio:P0} of the move)"
        : double.IsNaN(SpeedRatio)
            ? $"{units:+0;-0} at {rpm} RPM too short to judge ({Samples} readings)"
            : $"{units:+0;-0} at {rpm} RPM {(Smooth ? "smooth" : "ROUGH")} (speed {SpeedRatio:P0}, deviation spread {Spread:F0}, lag {Lag:F0})";
}
