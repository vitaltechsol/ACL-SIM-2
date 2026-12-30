using System.Globalization;

namespace MsfsProbe;

/// <summary>
/// One watched value: logs its changes (a discrete value at once, a number at most every float interval, always
/// ending on its latest value) and keeps the statistics for the summary.
/// </summary>
internal sealed class TrackedValue(string name, bool discrete, Func<double, string>? format = null)
{
    /// <summary>Gaps shorter than this count as "while changing" for the update interval.</summary>
    private const long ChangingGapMs = 200;

    private readonly Func<double, string> _format = format ?? FormatNumber;
    private double? _logged;
    private long _lastLoggedMs;
    private bool _pending;
    private long _fastIntervalSumMs;
    private int _fastIntervals;

    public string Name { get; } = name;
    public bool Discrete { get; } = discrete;
    public int Updates { get; private set; }
    public int Changes { get; private set; }
    public double Min { get; private set; } = double.PositiveInfinity;
    public double Max { get; private set; } = double.NegativeInfinity;
    public double? Last { get; private set; }
    public long LastMs { get; private set; }

    /// <summary>Average time between updates while the value keeps changing (gaps under 200 ms), or null.</summary>
    public double? ChangingIntervalMs => _fastIntervals > 0 ? (double)_fastIntervalSumMs / _fastIntervals : null;

    public void Observe(double value, long nowMs, ProbeLog log, int floatIntervalMs, bool logInitial = true)
    {
        if (Updates > 0 && nowMs - LastMs < ChangingGapMs)
        {
            _fastIntervalSumMs += nowMs - LastMs;
            _fastIntervals++;
        }
        Updates++;
        LastMs = nowMs;
        if (Last.HasValue && !Last.Value.Equals(value))
            Changes++;
        Last = value;
        Min = Math.Min(Min, value);
        Max = Math.Max(Max, value);

        if (_logged is null)
        {
            if (logInitial)
                log.Write($"{Name} = {_format(value)}");
            _logged = value;
            _lastLoggedMs = nowMs;
            return;
        }
        // A change too small to show in the log is not logged (it read "-0.00704 -> -0.00704").
        if (_format(_logged.Value) == _format(value))
        {
            _pending = false;
            return;
        }
        if (Discrete || nowMs - _lastLoggedMs >= floatIntervalMs)
            LogNow(nowMs, log);
        else
            _pending = true;
    }

    /// <summary>Logs a change held back by the float interval once the interval has passed.</summary>
    public void Flush(long nowMs, ProbeLog log, int floatIntervalMs)
    {
        if (_pending && nowMs - _lastLoggedMs >= floatIntervalMs)
            LogNow(nowMs, log);
    }

    public string Format(double value) => _format(value);

    public string SummaryLine(string? extra = null)
    {
        if (Last is null)
            return $"{Name,-44} no data{(extra is null ? "" : "   " + extra)}";
        var interval = ChangingIntervalMs is { } ms ? $"{ms,6:F0} ms" : "      -";
        return $"{Name,-44} last {_format(Last.Value),-14} min {_format(Min),-14} max {_format(Max),-14} " +
               $"changes {Changes,6}  interval {interval}{(extra is null ? "" : "   " + extra)}";
    }

    private void LogNow(long nowMs, ProbeLog log)
    {
        log.Write($"{Name} {_format(_logged!.Value)} -> {_format(Last!.Value)}");
        _logged = Last;
        _lastLoggedMs = nowMs;
        _pending = false;
    }

    public static string FormatNumber(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture);
}
