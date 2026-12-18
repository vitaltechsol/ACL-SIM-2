using ACL_SIM_2.Services.Hardware;


namespace ACL_SIM_2.Tests;

public enum RetriggerMode
{
    /// <summary>The new move replaces the running one (target = current command + units).</summary>
    Replace,
    /// <summary>The new move is added to the running one's target (queued distance).</summary>
    Add,
    /// <summary>Triggers are ignored until the running move finishes.</summary>
    Ignore,
}

/// <summary>
/// Deterministic model of an AASD drive in internal position mode, driven by simulated time.
/// <list type="bullet">
/// <item><b>Command</b> moves toward the last relative move target at <see cref="CommandSpeedUnitsPerMs"/>.
///       A new move replaces the in-flight one (target = current command + units). Stop abandons it.</item>
/// <item><b>Feedback</b> follows the command (position loop) unless a hand holds the control.</item>
/// </list>
/// Time only advances through <see cref="Delay"/> / <see cref="Advance"/>, so tests are fast and repeatable.
/// </summary>
internal sealed class SimulatedServo : IServoAxis
{
    private readonly object _sync = new();
    private double _moveTarget = double.NaN;

    /// <summary>
    /// The drive's command position (after its accel filter). Setting it places the axis there with no move running.
    /// </summary>
    public double Command
    {
        get => _command;
        set { _command = value; _raw = value; ResetRampHistory(); }
    }
    private double _command;
    /// <summary>Command before the drive's accel/decel filter (what the pulse generator has issued so far).</summary>
    private double _raw;
    private readonly Queue<double> _rampHistory = new();
    private double _rampSum;

    /// <summary>Drive accel/decel filter time (ms) currently set; 0 = off.</summary>
    public int RampMs { get; private set; }
    /// <summary>Every ramp time requested through <see cref="UseAccelRamp"/>.</summary>
    public List<int> RampRequests { get; } = new();
    /// <summary>Fills the filter as if the command had been at rest at its current value.</summary>
    private void ResetRampHistory()
    {
        _rampHistory.Clear();
        _rampSum = 0;
        for (var i = 0; i < RampMs; i++) { _rampHistory.Enqueue(_raw); _rampSum += _raw; }
    }

    /// <summary>True when a move issued at this moment would arrive while the drive is still executing one.</summary>
    private bool IsMoving => !double.IsNaN(_moveTarget) || Math.Abs(_command - _raw) > 1e-6;

    public IDisposable UseAccelRamp(int rampMs)
    {
        lock (_sync)
        {
            RampRequests.Add(rampMs);
            Calls.Add($"Ramp {rampMs}");
            RampMs = rampMs;
            ResetRampHistory();
        }
        return new RampHandle(this);
    }

    private sealed class RampHandle(SimulatedServo servo) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (servo._sync)
            {
                servo.Calls.Add("Ramp off");
                servo.RampMs = 0;
                servo._command = servo._raw;
                servo._rampHistory.Clear();
                servo._rampSum = 0;
            }
        }
    }
    public double Feedback { get; set; }
    public long NowMs { get; private set; }

    public double CommandSpeedUnitsPerMs { get; set; } = 20;
    /// <summary>When true, each move runs at its requested RPM (10000 counts/rev) instead of <see cref="CommandSpeedUnitsPerMs"/>.</summary>
    public bool UseRpmSpeed { get; set; }
    private double _moveSpeed;

    /// <summary>Every relative move issued: (units, rpm).</summary>
    public List<(int Units, int Rpm)> MoveLog { get; } = new();

    /// <summary>Called once per simulated millisecond, after the drive has been updated.</summary>
    public Action? OnTick { get; set; }
    /// <summary>Fraction of the remaining deviation the feedback closes per ms when free.</summary>
    public double FollowPerMs { get; set; } = 0.05;

    /// <summary>When set, the pilot's hand pins the control at this feedback position.</summary>
    public double? HandHoldsAt { get; set; }
    /// <summary>Simulated time at which the hand lets go.</summary>
    public long HandReleaseAtMs { get; set; } = long.MaxValue;
    /// <summary>While held, the hand keeps dragging the control at this rate (units/ms).</summary>
    public double HandVelocityUnitsPerMs { get; set; }

    /// <summary>Simulated time of the first relative move, or null if none was issued.</summary>
    public long? FirstMoveAtMs { get; private set; }

    /// <summary>
    /// Stick-slip (too little torque for the friction): the control stays put until the deviation reaches this, then
    /// slips until it is below a fifth of it, and sticks again. 0 = none.
    /// </summary>
    public double StickUnits { get; set; }
    private bool _slipping;
    /// <summary>The fastest the control can follow (too little torque to keep up at speed). Infinity = no limit.</summary>
    public double MaxFeedbackUnitsPerMs { get; set; } = double.PositiveInfinity;

    /// <summary>
    /// Each move's command ends this many units short of its target, as a drive whose command does not land exactly
    /// where the app computed it (a few units off: the moving torque search waited out its timeouts, 2026-12-18).
    /// </summary>
    public double MoveShortfallUnits { get; set; }

    /// <summary>Mechanical end stops: feedback cannot go beyond these (the command can, building deviation).</summary>
    public double MinStop { get; set; } = double.NegativeInfinity;
    public double MaxStop { get; set; } = double.PositiveInfinity;

    public bool IsAvailable { get; set; } = true;
    public bool ThrowOnRead { get; set; }
    /// <summary>Reports the deviation as the drive does: at most ±9999 (Dn03), however far the command really is.</summary>
    public bool ClampDeviationReading { get; set; }

    public List<string> Calls { get; } = new();

    public ServoPositionSnapshot ReadPosition()
    {
        lock (_sync)
        {
            if (ThrowOnRead) throw new InvalidOperationException("Modbus read failed");
            Calls.Add("Read");
            var deviation = Command - Feedback;
            if (ClampDeviationReading)
                deviation = Math.Clamp(deviation, -ServoPositionSnapshot.DeviationLimit, ServoPositionSnapshot.DeviationLimit);
            return new ServoPositionSnapshot(Feedback, deviation);
        }
    }

    public void MoveRelative(int encoderUnits, int rpm)
    {
        lock (_sync)
        {
            Calls.Add($"Move {encoderUnits}");
            MoveLog.Add((encoderUnits, rpm));
            FirstMoveAtMs ??= NowMs;

            var moving = IsMoving;
            if (moving) MovesWhileMoving++;
            var pulsing = !double.IsNaN(_moveTarget);

            switch (Retrigger)
            {
                case RetriggerMode.Replace:
                    _moveTarget = _raw + encoderUnits;
                    break;
                case RetriggerMode.Add:
                    _moveTarget = (pulsing ? _moveTarget : _raw) + encoderUnits;
                    break;
                case RetriggerMode.Ignore:
                    if (moving) return;
                    _moveTarget = _raw + encoderUnits;
                    break;
            }
            _moveSpeed = UseRpmSpeed ? Math.Max(1, rpm) * 10000.0 / 60000.0 : CommandSpeedUnitsPerMs;
            if (Math.Abs(encoderUnits) > MoveShortfallUnits)
                _moveTarget -= Math.Sign(encoderUnits) * MoveShortfallUnits;
        }
    }

    /// <summary>
    /// What the drive does with a new trigger while a move is still running. The real AASD behaviour is not
    /// documented; code must work with all three, i.e. never re-trigger mid-move (see <see cref="MovesWhileMoving"/>).
    /// </summary>
    public RetriggerMode Retrigger { get; set; } = RetriggerMode.Replace;

    /// <summary>Number of moves issued while a previous move was still running.</summary>
    public int MovesWhileMoving { get; private set; }

    public void Stop()
    {
        lock (_sync)
        {
            Calls.Add("Stop");
            _moveTarget = double.NaN;
        }
    }

    public Task Delay(int ms, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Advance(ms);
        return Task.CompletedTask;
    }

    public void Advance(int ms)
    {
        lock (_sync)
        {
            for (var i = 0; i < ms; i++)
            {
                NowMs++;

                if (!double.IsNaN(_moveTarget))
                {
                    var remaining = _moveTarget - _raw;
                    if (Math.Abs(remaining) <= _moveSpeed) { _raw = _moveTarget; _moveTarget = double.NaN; }
                    else _raw += Math.Sign(remaining) * _moveSpeed;
                }

                // Drive linear accel/decel filter: the command is the moving average of the raw command over RampMs.
                if (RampMs > 0)
                {
                    _rampHistory.Enqueue(_raw);
                    _rampSum += _raw;
                    while (_rampHistory.Count > RampMs) _rampSum -= _rampHistory.Dequeue();
                    _command = _rampSum / _rampHistory.Count;
                    if (Math.Abs(_command - _raw) < 1e-6) _command = _raw;
                }
                else
                {
                    _command = _raw;
                }

                if (HandHoldsAt.HasValue && NowMs >= HandReleaseAtMs)
                    HandHoldsAt = null;

                if (HandHoldsAt.HasValue)
                {
                    HandHoldsAt += HandVelocityUnitsPerMs;
                    Feedback = HandHoldsAt.Value;
                }
                else
                {
                    var deviation = Command - Feedback;
                    if (StickUnits > 0)
                    {
                        if (!_slipping && Math.Abs(deviation) >= StickUnits) _slipping = true;
                        else if (_slipping && Math.Abs(deviation) < StickUnits / 5) _slipping = false;
                    }
                    if (StickUnits <= 0 || _slipping)
                    {
                        var step = Math.Clamp(deviation * FollowPerMs, -MaxFeedbackUnitsPerMs, MaxFeedbackUnitsPerMs);
                        Feedback += step;
                        if (Math.Abs(Command - Feedback) < 0.5) Feedback = Command;
                    }
                    Feedback = Math.Clamp(Feedback, MinStop, MaxStop);
                }

                OnTick?.Invoke();
            }
        }
    }

    public int CountMoves() { lock (_sync) return Calls.Count(c => c.StartsWith("Move")); }
}
