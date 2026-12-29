using ACL_SIM_2.Services.Hardware;

namespace ACL_SIM_2.Services.AxisControl;

/// <summary>
/// Closed-loop "return to center" used after the autopilot disengages (Manual §10, §14).
/// <list type="number">
/// <item>Waits for the autopilot tracking loop to exit so no stale move can land afterwards.</item>
/// <item>Stops the drive, reads feedback + deviation fresh and immediately moves the <b>command</b> to the target.</item>
/// <item>Waits for the control to settle, re-reads, and corrects until command and feedback are within tolerance or attempts run out.</item>
/// </list>
/// All timing goes through an injectable delay so the routine can be unit tested against a simulated drive.
/// </summary>
public sealed class ReturnToCenterController
{
    private readonly IServoAxis _servo;
    private readonly Func<int, CancellationToken, Task> _delay;
    private readonly ReturnToCenterOptions _options;

    public ReturnToCenterController(IServoAxis servo, ReturnToCenterOptions? options = null, Func<int, CancellationToken, Task>? delay = null)
    {
        _servo = servo ?? throw new ArgumentNullException(nameof(servo));
        _options = options ?? new ReturnToCenterOptions();
        _delay = delay ?? ((ms, ct) => Task.Delay(ms, ct));
    }

    /// <param name="target">Absolute target in encoder units (calibrated center plus trim offset).</param>
    /// <param name="trackingLoop">The autopilot tracking loop task (already cancelled), awaited before any command is sent.</param>
    /// <param name="gentle">The command moves to the target gradually (<see cref="ReturnToCenterOptions.GentleMoveMs"/>)
    /// instead of at once: the control follows it, so the pull never jumps.</param>
    /// <param name="onHand">Gentle only: called while the control does not follow the command (<see cref="IsHeld"/>), so a hand
    /// is on it, until it returns true.</param>
    /// <param name="onReading">Called with every position read after the first move (for the log).</param>
    public async Task<ReturnToCenterResult> RunAsync(double target, Task? trackingLoop = null, CancellationToken ct = default,
        bool gentle = false, Func<ServoPositionSnapshot, bool>? onHand = null, Action<ServoPositionSnapshot>? onReading = null)
    {
        var moves = 0;
        var gentleRpm = 1;
        var resent = 0;
        var lostReadings = 0;
        var previous = double.NaN; // control at the reading before

        // True: a lost move was sent again, so the reading is out of date.
        bool OnReading(ServoPositionSnapshot position)
        {
            onReading?.Invoke(position);
            if (gentle && onHand != null && IsHeld(position, gentleRpm) && onHand(position)) onHand = null;
            return !gentle && ResendIfLost(position);
        }

        // A move (not gentle) is over within one poll, so of two readings after it at most the first is taken during it.
        bool ResendIfLost(ServoPositionSnapshot position)
        {
            // Feedback and deviation are read one after the other: with the control moving, the command read is off by
            // less than it moved since the last reading.
            var moved = double.IsNaN(previous) ? 0 : Math.Abs(position.Feedback - previous);
            previous = position.Feedback;
            var error = target - position.Command;
            var lost = !position.DeviationSaturated && Math.Abs(error) > _options.LostMoveUnits + moved;
            lostReadings = lost ? lostReadings + 1 : 0;
            if (lostReadings < 2 || resent >= _options.MaxResends) return false;
            lostReadings = 0;
            resent++;
            _servo.MoveRelative((int)Math.Round(error), _options.Rpm);
            return true;
        }

        var last = new ServoPositionSnapshot(double.NaN, 0);

        try
        {
            if (trackingLoop != null)
            {
                try { await trackingLoop.WaitAsync(TimeSpan.FromMilliseconds(_options.LoopExitTimeoutMs), ct).ConfigureAwait(false); }
                catch (TimeoutException) { /* proceed; Stop() below aborts whatever it issued */ }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { /* loop was cancelled: expected */ }
            }

            ct.ThrowIfCancellationRequested();
            if (!_servo.IsAvailable)
                return new ReturnToCenterResult(ReturnToCenterOutcome.ServoUnavailable, target, double.NaN, double.NaN, 0);

            _servo.Stop();

            // No settle wait before the first move: the move is computed from the command position,
            // which a hand on the control does not change, so it is valid immediately.
            // Settling is only awaited afterwards, to verify where the control ended up.
            last = _servo.ReadPosition();

            for (var attempt = 0; attempt < _options.MaxAttempts; attempt++)
            {
                var commandError = target - last.Command;
                var feedbackError = target - last.Feedback;

                if (Math.Abs(commandError) <= _options.ToleranceUnits && Math.Abs(feedbackError) <= _options.ToleranceUnits)
                    return Result(ReturnToCenterOutcome.Centered);

                if (Math.Abs(commandError) > _options.ToleranceUnits)
                {
                    var units = (int)Math.Round(commandError);
                    moves++;
                    lostReadings = 0;
                    if (gentle)
                    {
                        gentleRpm = TrimMoveController.RpmFor(units, _options.GentleMoveMs, _options.Rpm);
                        await MoveGentlyAsync(units, gentleRpm, OnReading, ct).ConfigureAwait(false);
                    }
                    else
                        _servo.MoveRelative(units, _options.Rpm);
                }

                last = await WaitForSettleAsync(OnReading, ct).ConfigureAwait(false);
            }

            var cmdOk = Math.Abs(target - last.Command) <= _options.ToleranceUnits;
            var fbOk = Math.Abs(target - last.Feedback) <= _options.ToleranceUnits;
            return Result(cmdOk && fbOk ? ReturnToCenterOutcome.Centered
                        : cmdOk ? ReturnToCenterOutcome.WheelHeld
                        : ReturnToCenterOutcome.NotReached);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Result(ReturnToCenterOutcome.Cancelled);
        }
        catch (Exception)
        {
            return Result(ReturnToCenterOutcome.ServoUnavailable);
        }

        ReturnToCenterResult Result(ReturnToCenterOutcome outcome)
            => new ReturnToCenterResult(outcome, target, last.Feedback, last.Command, moves, resent);
    }

    private static readonly MovingTorqueOptions SmoothMove = new();

    /// <summary>
    /// Whether the control is held or turned by hand while the command moves at <paramref name="rpm"/>: it is further from
    /// the command, on either side, than a control the motor moves freely (<see cref="SmoothMoveCheck.LagLimit"/>).
    /// </summary>
    public static bool IsHeld(ServoPositionSnapshot position, int rpm)
        => Math.Abs(position.Deviation) > SmoothMoveCheck.LagLimit(rpm * AxisMovement.UnitsPerMsAtOneRpm, SmoothMove);

    /// <summary>One gradual move of the command, waited for to its end (a new move while one runs is not defined for the drive).</summary>
    private async Task MoveGentlyAsync(int units, int rpm, Func<ServoPositionSnapshot, bool> onReading, CancellationToken ct)
    {
        var ramp = _servo.UseAccelRamp(_options.GentleRampMs);
        try
        {
            _servo.MoveRelative(units, rpm);
            // The last pulses trickle out of the drive filter after the computed end.
            var durationMs = Math.Abs(units) / (rpm * AxisMovement.UnitsPerMsAtOneRpm) + 1.25 * _options.GentleRampMs;
            for (var waited = 0; waited < durationMs; waited += _options.SettlePollMs)
            {
                await _delay(_options.SettlePollMs, ct).ConfigureAwait(false);
                onReading(_servo.ReadPosition());
            }
        }
        catch
        {
            _servo.Stop(); // cancelled (autopilot on again) or failed: the drive filter must not change under a running move
            throw;
        }
        finally
        {
            ramp.Dispose();
        }
    }

    /// <summary>
    /// Polls fresh positions until feedback stops changing for <see cref="ReturnToCenterOptions.SettleStableSamples"/>
    /// consecutive samples (counted anew when <paramref name="onReading"/> returns true: it moved the command), or <see cref="ReturnToCenterOptions.MaxSettleMs"/> elapses. Returns the last snapshot.
    /// </summary>
    private async Task<ServoPositionSnapshot> WaitForSettleAsync(Func<ServoPositionSnapshot, bool> onReading, CancellationToken ct)
    {
        var snapshot = _servo.ReadPosition();
        onReading(snapshot);
        var stable = 0;
        var waited = 0;

        while (stable < _options.SettleStableSamples && waited < _options.MaxSettleMs)
        {
            await _delay(_options.SettlePollMs, ct).ConfigureAwait(false);
            waited += _options.SettlePollMs;

            var next = _servo.ReadPosition();
            stable = onReading(next) ? 0 : Math.Abs(next.Feedback - snapshot.Feedback) <= _options.SettleStableUnits ? stable + 1 : 0;
            snapshot = next;
        }

        return snapshot;
    }
}
