using ACL_SIM_2.Models;

namespace ACL_SIM_2.Services.Simulator;

/// <summary>
/// The decisions of <see cref="NoseWheelLimiter"/>, without SimConnect or a clock of its own (unit tested on simulated
/// time): when to connect, which limit to set, when the link is dead, whether another program sets the limit too, and
/// giving the aircraft its full angle back. A limit left behind holds the wheel where it was last, straight ahead with
/// the controls at rest, so it is owed (<see cref="ConnectTo"/>) until MSFS has answered after getting the full angle,
/// also over a lost connection. Used by the limiter's thread only.
/// </summary>
internal sealed class NoseWheelLimitLogic
{
    /// <summary>MSFS is asked for an answer this often: readings only come while something changes.</summary>
    internal const int AskMs = 2_000;
    /// <summary>Nothing from MSFS for this long: the link is dead. Long, as MSFS can hang while it loads a flight.</summary>
    internal const int SilentMs = 20_000;
    /// <summary>How long to wait for the answer that proves the full angle arrived.</summary>
    internal const int GiveBackMs = 1_500;
    /// <summary>A limit read back different from the one set for this long was changed by something else: set again.</summary>
    internal const int ResendMs = 500;
    /// <summary>Changed by something else this many times, each soon after the last: another program (a new flight does it once).</summary>
    internal const int OtherProgramCount = 5;
    internal const int OtherProgramGapMs = 5_000;
    /// <summary>Smaller changes are not sent (the event's own step is 0.011°).</summary>
    private const double SendStepDegrees = 0.02;
    private const double ReadBackTolerance = 0.05;
    /// <summary>The aircraft's full angle is taken from the wheel's angle and percentage once it is turned this far.</summary>
    private const double FullAngleMinPct = 0.001;

    /// <summary>The PC whose MSFS may still have a limit of ours.</summary>
    private SimConnectAddress? _owed;
    private bool _triedAtExit;

    // This connection.
    private SimConnectAddress _address;
    private SteeringReading? _reading;
    private long _readingMs, _receivedMs, _askedMs, _changedByOtherMs, _givenBackMs;
    /// <summary>When the limit was set, or the pause changed: only later readings show the limit in use.</summary>
    private long _settleFromMs;
    private double _fullDegrees;
    private double? _sentDegrees;
    private int _changedByOther;
    private bool _paused;
    private uint _lastAsk, _lastAnswer;
    /// <summary>The question asked right after giving the full angle back.</summary>
    private uint? _giveBackAsk;

    /// <summary>The PC to connect to now, or null: nothing to limit and nothing owed. Exiting, an owed one is tried once.</summary>
    public SimConnectAddress? ConnectTo(NoseWheelConfig config, bool exiting)
    {
        if (!exiting) return config.Active ? config.Address : _owed;
        if (_triedAtExit) return null;
        _triedAtExit = true;
        return _owed;
    }

    /// <summary>A new connection.</summary>
    public void Opened(SimConnectAddress address, long nowMs)
    {
        _owed = _address = address; // from now on a limit may be set, also one left by a run that was ended by force
        _reading = null;
        _sentDegrees = null;
        _giveBackAsk = null;
        _changedByOther = 0;
        _paused = false;
        _fullDegrees = SteeringMath.DefaultFullDegrees;
        _receivedMs = nowMs;
        _askedMs = nowMs - AskMs;
    }

    /// <summary>MSFS was closed: its limit is gone with it.</summary>
    public void SimulatorClosed() => _owed = null;

    public void Read(SteeringReading reading, long nowMs)
    {
        _receivedMs = _readingMs = nowMs;
        _reading = reading;
        if (Math.Abs(reading.WheelPct) >= FullAngleMinPct && reading.WheelDegrees / reading.WheelPct is >= 1 and <= 180 and var full)
            _fullDegrees = full;
    }

    public void Answered(uint id, long nowMs)
    {
        _receivedMs = nowMs;
        _lastAnswer = Math.Max(_lastAnswer, id);
    }

    /// <summary>Paused, MSFS does not update what is read: the limit read back says nothing about who set it.</summary>
    public void SetPaused(bool paused, long nowMs)
    {
        _receivedMs = nowMs;
        _paused = paused;
        _settleFromMs = nowMs; // a reading from while it was paused says nothing either
    }

    public NoseWheelStep Next(NoseWheelConfig config, bool exiting, long nowMs)
    {
        if (exiting || !config.Active || config.Address != _address) return GiveBack(nowMs);
        _giveBackAsk = null; // turned on again meanwhile
        if (nowMs - _receivedMs >= SilentMs) return new(End: NoseWheelEnd.NoAnswer);

        uint? ask = nowMs - _askedMs >= AskMs ? Ask(nowMs) : null;
        if (_reading is not { } reading) return new(Ask: ask);

        var limit = SteeringMath.WheelLimit(reading.Rudder, reading.Tiller, config.RudderLimit, config.TillerLimit, _fullDegrees);
        if (_sentDegrees is not { } sent || Math.Abs(limit - sent) >= SendStepDegrees || (limit == 0 && sent != 0))
            return new(Send(limit, nowMs), ask);
        if (!ChangedByOther(reading, sent, nowMs)) return new(Ask: ask);

        _changedByOther = nowMs - _changedByOtherMs <= OtherProgramGapMs ? _changedByOther + 1 : 1;
        _changedByOtherMs = nowMs;
        return new(Send(limit, nowMs), ask, OtherProgram: _changedByOther == OtherProgramCount);
    }

    /// <summary>Only a reading from after the limit was set (and had time to arrive) can tell.</summary>
    private bool ChangedByOther(SteeringReading reading, double sent, long nowMs)
        => !_paused && nowMs - _settleFromMs >= ResendMs && _readingMs - _settleFromMs >= ResendMs / 2
            && Math.Abs(reading.LimitDegrees - sent) > ReadBackTolerance;

    private NoseWheelStep GiveBack(long nowMs)
    {
        if (_giveBackAsk is not { } asked)
        {
            _giveBackAsk = Ask(nowMs);
            _givenBackMs = nowMs;
            _sentDegrees = null; // turned on again before the end: the limit is set again
            return new(SteeringMath.NoLimitDegrees, _giveBackAsk);
        }
        if (_lastAnswer >= asked)
        {
            _owed = null;
            return new(End: NoseWheelEnd.Done);
        }
        return new(End: nowMs - _givenBackMs >= GiveBackMs ? NoseWheelEnd.NoAnswer : NoseWheelEnd.None);
    }

    private double Send(double degrees, long nowMs)
    {
        _sentDegrees = degrees;
        _settleFromMs = nowMs;
        return degrees;
    }

    private uint Ask(long nowMs)
    {
        _askedMs = nowMs;
        return ++_lastAsk; // never starts again: an answer cannot be taken for a later question's
    }
}
