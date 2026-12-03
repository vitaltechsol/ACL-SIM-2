using System;
using System.Threading;
using System.Threading.Tasks;

namespace ACL_SIM_2.Services
{
    public enum ReturnToCenterOutcome
    {
        /// <summary>Command and physical position are both within tolerance of the target.</summary>
        Centered,
        /// <summary>The command is at the target but the control is being held away (the drive will pull it back when released).</summary>
        WheelHeld,
        /// <summary>Attempts exhausted without the command reaching the target.</summary>
        NotReached,
        /// <summary>The drive could not be read or commanded.</summary>
        ServoUnavailable,
        Cancelled,
    }

    public sealed record ReturnToCenterResult(
        ReturnToCenterOutcome Outcome,
        double Target,
        double FinalFeedback,
        double FinalCommand,
        int MovesIssued)
    {
        public double FeedbackError => FinalFeedback - Target;
        public double CommandError => FinalCommand - Target;
    }

    public sealed class ReturnToCenterOptions
    {
        /// <summary>RPM used for the return move.</summary>
        public int Rpm { get; init; } = 1500;
        /// <summary>Acceptable error (encoder units) for both command and feedback.</summary>
        public double ToleranceUnits { get; init; } = 10;
        /// <summary>Maximum correction cycles (each: read, move if needed, wait to settle).</summary>
        public int MaxAttempts { get; init; } = 6;
        /// <summary>Poll period while waiting for the motor to settle.</summary>
        public int SettlePollMs { get; init; } = 50;
        /// <summary>Feedback change below which a sample counts as "not moving".</summary>
        public double SettleStableUnits { get; init; } = 3;
        /// <summary>Consecutive "not moving" samples required to consider the motor settled.</summary>
        public int SettleStableSamples { get; init; } = 3;
        /// <summary>Give up waiting for the motor to settle after this long (per wait).</summary>
        public int MaxSettleMs { get; init; } = 1500;
        /// <summary>How long to wait for the autopilot tracking loop to exit before stopping the motor.</summary>
        public int LoopExitTimeoutMs { get; init; } = 1000;
    }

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
        public async Task<ReturnToCenterResult> RunAsync(double target, Task? trackingLoop = null, CancellationToken ct = default)
        {
            var moves = 0;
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
                        _servo.MoveRelative((int)Math.Round(commandError), _options.Rpm);
                        moves++;
                    }

                    last = await WaitForSettleAsync(ct).ConfigureAwait(false);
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
                => new ReturnToCenterResult(outcome, target, last.Feedback, last.Command, moves);
        }

        /// <summary>
        /// Polls fresh positions until feedback stops changing for <see cref="ReturnToCenterOptions.SettleStableSamples"/>
        /// consecutive samples, or <see cref="ReturnToCenterOptions.MaxSettleMs"/> elapses. Returns the last snapshot.
        /// </summary>
        private async Task<ServoPositionSnapshot> WaitForSettleAsync(CancellationToken ct)
        {
            var snapshot = _servo.ReadPosition();
            var stable = 0;
            var waited = 0;

            while (stable < _options.SettleStableSamples && waited < _options.MaxSettleMs)
            {
                await _delay(_options.SettlePollMs, ct).ConfigureAwait(false);
                waited += _options.SettlePollMs;

                var next = _servo.ReadPosition();
                stable = Math.Abs(next.Feedback - snapshot.Feedback) <= _options.SettleStableUnits ? stable + 1 : 0;
                snapshot = next;
            }

            return snapshot;
        }
    }
}
