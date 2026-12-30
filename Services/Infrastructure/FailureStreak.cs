namespace ACL_SIM_2.Services.Infrastructure;

/// <summary>
/// Something retried until it works again (a drive that is off fails about once a second): each different failure is
/// reported once, and the end of the failures if any were left out. One thread.
/// </summary>
internal sealed class FailureStreak(Func<long> nowMs)
{
    private readonly HashSet<string> _reported = new();
    private int _failures;
    private long _sinceMs;

    /// <summary>One failure: true when it is to be reported, the first of its kind since it last worked.</summary>
    public bool Failed(string message)
    {
        if (_failures++ == 0) _sinceMs = nowMs();
        return _reported.Add(message);
    }

    /// <summary>It works. After failures that were not all reported: how many there were and for how long; otherwise null.</summary>
    public (int Failures, TimeSpan Duration)? Worked()
    {
        if (_failures == 0) return null;
        var ended = (_failures, TimeSpan.FromMilliseconds(nowMs() - _sinceMs));
        var leftOut = _failures > _reported.Count;
        _failures = 0;
        _reported.Clear();
        return leftOut ? ended : null;
    }
}
