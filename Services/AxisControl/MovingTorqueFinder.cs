using ACL_SIM_2.Services.Hardware;

namespace ACL_SIM_2.Services.AxisControl;

/// <summary>
/// Calibration Done, before the motor moves the control on its own: the lowest torque that moves it smoothly, plus a
/// safety margin, becomes Moving Torque. From <see cref="MovingTorqueOptions.StartPercent"/> up by
/// <see cref="MovingTorqueOptions.StepPercent"/> (each new torque ramped in by the caller, never stepped), each trial is
/// one move at <see cref="MovingTorqueOptions.Rpm"/> (<see cref="SmoothMoveCheck"/>) along a stretch of the longer side:
/// first a short one from center, until a move is smooth, then from center to near that side's end
/// (<see cref="MovingTorqueOptions.EndTravelFraction"/>: the ends need more torque); the first torque smooth there wins.
/// One direction per trial, alternating: each move goes to the far end of the stretch from where the control is, so no
/// move is spent only on getting back (the other direction moves the same, 2026-12-18). After a rough trial the drive
/// command is moved back onto the control (no stored push released by the next, higher torque). The control ends where
/// it started. All timing goes through injectable delay and clock.
/// </summary>
public sealed class MovingTorqueFinder
{
    private readonly IServoAxis _servo;
    private readonly Func<double, CancellationToken, Task> _setTorque;
    private readonly MovingTorqueOptions _o;
    private readonly Func<int, CancellationToken, Task> _delay;
    private readonly Func<double> _nowMs;
    private readonly Action<string>? _log;
    private readonly ServoMotion _motion;

    /// <param name="setTorque">Applies a Moving Torque (display scale), ramped; completes once it is applied.</param>
    /// <param name="nowMs">Clock for the readings (default: a stopwatch); the Modbus reads do not come at fixed times.</param>
    public MovingTorqueFinder(IServoAxis servo, Func<double, CancellationToken, Task> setTorque, MovingTorqueOptions? options = null,
        Func<int, CancellationToken, Task>? delay = null, Func<double>? nowMs = null, Action<string>? log = null)
    {
        _servo = servo ?? throw new ArgumentNullException(nameof(servo));
        _setTorque = setTorque ?? throw new ArgumentNullException(nameof(setTorque));
        _o = options ?? new MovingTorqueOptions();
        _delay = delay ?? ((ms, ct) => Task.Delay(ms, ct));
        if (nowMs == null)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            nowMs = () => clock.Elapsed.TotalMilliseconds;
        }
        _nowMs = nowMs;
        _log = log;
        _motion = new ServoMotion(_servo, _delay, _o.SettlePollMs, _o.SettleStableUnits, _o.SettleStableSamples, _o.CountsPerRev);
    }

    /// <summary>The Moving Torque for <paramref name="smoothTorque"/>: plus the margin, rounded up to a whole percent, at most 100.</summary>
    public static double WithMargin(double smoothTorque, MovingTorqueOptions options)
        => Math.Min(100, Math.Ceiling(Math.Round(smoothTorque * (1 + options.MarginFraction), 6)));

    /// <param name="moveUnits">Near center: how long the short stretch from center is.</param>
    /// <param name="leftEnd">The full stretch, if the left side is the longer: from center to there (negative).</param>
    /// <param name="rightEnd">The full stretch, if the right side is the longer (positive).</param>
    public Task<MovingTorqueResult> FindAsync(double moveUnits, double leftEnd, double rightEnd, CancellationToken ct = default)
    {
        static MovingTorqueResult Failed(string detail) => new(false, double.NaN, double.NaN, detail);
        var units = (int)Math.Round(Math.Abs(moveUnits));
        var left = (int)Math.Round(Math.Min(0, leftEnd));
        var right = (int)Math.Round(Math.Max(0, rightEnd));
        if (units < 10 || left > -10 || right < 10)
            return Task.FromResult(Failed("no travel to move in (calibrate Full Left / Right first)"));
        // Only the longer side is tested: the other moves the same, and it halves the search.
        var end = right >= -left ? right : left;
        var nearEnd = Math.Sign(end) * Math.Min(units, Math.Abs(end));
        var rpm = Math.Max(1, _o.Rpm);

        return _motion.RunWithDriveRampAsync(_o.DriveRampMs, Failed, async () =>
        {
            var origin = _servo.ReadPosition().Command;
            Log($"Finding the moving torque: from {_o.StartPercent:F0} % up by {_o.StepPercent:F0}, one move per torque on " +
                $"the {(end < 0 ? "left" : "right")} side, between center and {nearEnd:+0;-0}, then {end:+0;-0}, at {rpm} RPM");

            // The short stretch finds a torque that moves the control; then the full one is checked at it (the ends
            // need more), going up until smooth there too.
            var fullCheck = false;
            var applied = double.NaN;
            var torque = _o.StartPercent;
            while (torque <= _o.MaxPercent + 1e-9)
            {
                if (torque != applied) await _setTorque(torque, ct).ConfigureAwait(false);
                applied = torque;

                // To the far end of the stretch from where the control is: out from center, or back to it.
                var at = _servo.ReadPosition().Command;
                var stretch = fullCheck ? end : nearEnd;
                var target = Math.Abs(origin + stretch - at) >= Math.Abs(origin - at) ? origin + stretch : origin;
                var move = (int)Math.Round(target - at);
                var check = await TestMoveAsync(move, rpm, ct).ConfigureAwait(false);
                // A move stopped early leaves the control part way: one from there may not cover the whole stretch (an
                // end that needs more torque could be missed), so smooth counts only for a move over all of it.
                var whole = Math.Abs(move) >= Math.Abs(stretch) * 0.9;
                Log($"{torque:F0} % {(fullCheck ? "full travel" : "near center")}: " +
                    $"{(check.Smooth ? whole ? "smooth" : "smooth so far, again over the whole stretch" : "not smooth")} " +
                    $"({check.Describe(rpm, move)})");

                if (check.Smooth && !whole) continue; // the same torque, from this end of the stretch to the other
                if (check.Smooth && !fullCheck)
                {
                    fullCheck = true; // the same torque again, out to the end
                    continue;
                }
                if (check.Smooth)
                {
                    var moving = WithMargin(torque, _o);
                    await _motion.MoveAndWaitAsync(origin - _servo.ReadPosition().Command, rpm, ct).ConfigureAwait(false);
                    return new MovingTorqueResult(true, torque, moving,
                        $"smooth over the full travel from {torque:F0} %, moving torque {moving:F0} % (+{_o.MarginFraction:P0})");
                }

                // Rough: let the drive settle and take its command back onto the control before more torque. (A rough
                // move is stopped within a smooth move's lag, so it is quick: no bigger steps needed to save time.)
                _servo.Stop();
                await _motion.WaitForStillAsync(_motion.RampMs + 1500, ct).ConfigureAwait(false);
                await _motion.UnwindAsync(rpm, ct).ConfigureAwait(false);
                torque += _o.StepPercent;
            }
            return Failed($"not smooth up to {_o.MaxPercent:F0} % (is something holding the control?)");
        }, ct);
    }

    /// <summary>
    /// One test move, read throughout and judged on its constant-speed part; ends with the drive still. Stopped as soon
    /// as the control falls behind more than a smooth move ever does (<see cref="SmoothMoveCheck.LagLimit"/>; the caller
    /// then takes the command back onto the control): run to its end, a stuck move let the drive build up a lag of 935-1791
    /// units, released as a lunge when the control broke free, and the axis jumped and oscillated (log 2026-12-18).
    /// </summary>
    private async Task<SmoothMoveCheck> TestMoveAsync(int units, int rpm, CancellationToken ct)
    {
        var unitsPerMs = _motion.UnitsPerMs(rpm);
        var commandMs = Math.Abs(units) / unitsPerMs; // the pulses; the drive ramp spreads them over RampMs more
        var direction = Math.Sign(units);
        var lagLimit = SmoothMoveCheck.LagLimit(unitsPerMs, _o);
        var start = _servo.ReadPosition();
        var end = start.Command + units;
        var samples = new List<(double Ms, ServoPositionSnapshot At)>();
        var t0 = _nowMs();
        _servo.MoveRelative(units, rpm);

        // Done once the command is at its end, or has stopped after the time the move takes: a command a few units off
        // its computed end waited out this limit, the motion still ~10 s at a time (2026-12-18).
        var limitMs = commandMs * 2 + _motion.RampMs + 1500;
        var previous = double.NaN;
        while (true)
        {
            await _delay(_o.PollMs, ct).ConfigureAwait(false);
            var at = _servo.ReadPosition();
            var ms = _nowMs() - t0;
            samples.Add((ms, at));

            var lag = at.Deviation * direction;
            if (lag > lagLimit)
            {
                _servo.Stop(); // the caller settles the drive and takes the command back onto the control (rough)
                var commandTravel = (at.Command - start.Command) * direction;
                var followed = commandTravel > 0 ? (at.Feedback - start.Feedback) * direction / commandTravel : 0;
                return SmoothMoveCheck.Stopped(samples.Count, followed, lag);
            }

            var arrived = Math.Abs(at.Command - end) <= ServoMotion.CommandArrivedUnits;
            var stopped = ms >= commandMs + _motion.RampMs && Math.Abs(at.Command - previous) <= _o.SettleStableUnits;
            if (arrived || stopped || ms > limitMs) break;
            previous = at.Command;
        }
        await _motion.WaitForStillAsync(_motion.RampMs + 1500, ct).ConfigureAwait(false);

        // At full command speed from the end of the drive ramp (plus a moment for the control to catch up) until the
        // pulses end and the command slows down.
        return SmoothMoveCheck.Evaluate(samples, _motion.RampMs + _o.SettleAfterRampMs, commandMs, unitsPerMs,
            direction, _o);
    }

    private void Log(string message) => _log?.Invoke(message);
}
