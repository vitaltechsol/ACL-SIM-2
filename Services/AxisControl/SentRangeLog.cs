namespace ACL_SIM_2.Services.AxisControl;

/// <summary>
/// The range of the control position sent to the simulator since the last centering, and how far the control went
/// from center for it: logged as it grows (at most every <see cref="LogIntervalMs"/>), so a range cut short shows
/// which side, and by how much against Full Left / Full Right.
/// </summary>
internal sealed class SentRangeLog
{
    public const int LogIntervalMs = 2000;

    private readonly object _sync = new();
    private double _minFromCenter, _maxFromCenter, _minSent, _maxSent;
    private bool _any, _grown;
    private long _lastLogMs = long.MinValue;

    public void Reset()
    {
        lock (_sync)
        {
            _any = _grown = false;
            _lastLogMs = long.MinValue;
        }
    }

    /// <summary>One position sent: <paramref name="fromCenter"/> encoder units from center, <paramref name="sent"/> the value.</summary>
    /// <returns>The line to log now, or null (nothing allocated per reading: called at the encoder rate).</returns>
    public string? Note(double fromCenter, double sent, long nowMs)
    {
        string? message = null;
        lock (_sync)
        {
            if (!_any)
            {
                _minFromCenter = _maxFromCenter = fromCenter;
                _minSent = _maxSent = sent;
                _any = true;
            }
            else
            {
                if (fromCenter < _minFromCenter) { _minFromCenter = fromCenter; _grown = true; }
                if (fromCenter > _maxFromCenter) { _maxFromCenter = fromCenter; _grown = true; }
                _minSent = Math.Min(_minSent, sent);
                _maxSent = Math.Max(_maxSent, sent);
            }

            if (_grown && (_lastLogMs == long.MinValue || nowMs - _lastLogMs >= LogIntervalMs))
            {
                _grown = false;
                _lastLogMs = nowMs;
                message = $"Sent to the simulator since centering: {_minSent:F2} .. {_maxSent:F2} " +
                          $"(control {_minFromCenter:F0} / {_maxFromCenter:+0;-0;0} units from center)";
            }
        }
        return message;
    }
}
