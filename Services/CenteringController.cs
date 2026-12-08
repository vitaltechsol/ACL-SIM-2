using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ACL_SIM_2.Models;

namespace ACL_SIM_2.Services
{
    public enum CenteringOutcome
    {
        /// <summary>Center found by the two-direction sweep fit.</summary>
        Centered,
        /// <summary>The sweep fit was not usable; center found with slow correction steps instead.</summary>
        CenteredFallback,
        /// <summary>Could not get ProSim near center.</summary>
        NotCentered,
        ServoUnavailable,
        Cancelled,
    }

    public sealed record CenteringResult(
        CenteringOutcome Outcome,
        double CenterEncoder,
        double Gain,
        double FinalProSim,
        int Moves,
        string Detail)
    {
        public bool Succeeded => Outcome is CenteringOutcome.Centered or CenteringOutcome.CenteredFallback;
    }

    public sealed class CenteringOptions
    {
        /// <summary>ProSim axis value at center (0..1024 scale).</summary>
        public double TargetProSim { get; init; } = 512;
        public double ProSimMax { get; init; } = 1024;
        /// <summary>ProSim within this distance of 0 or <see cref="ProSimMax"/> is treated as clamped at a rail.</summary>
        public double PeggedMargin { get; init; } = 20;

        /// <summary>Approach ends when ProSim is this close to the target; the slow sweep covers the rest.</summary>
        public double ApproachDoneProSim { get; init; } = 40;
        /// <summary>
        /// Each approach move aims to stop this far before center (on the side it comes from), or
        /// <see cref="ApproachStopShortFraction"/> of the distance if more, so a wrong distance or gain estimate
        /// ends short of center instead of overshooting it. Starting against an end stop is the usual cause: ProSim
        /// stops changing there (e.g. reads 25 while the control is really much further out).
        /// </summary>
        public double ApproachStopShortProSim { get; init; } = 25;
        public double ApproachStopShortFraction { get; init; } = 0.2;

        /// <summary>
        /// Drive acceleration/deceleration ramp (ms) used for every centering move, so moves start and stop gently.
        /// Applied with the drive's own filter (Pn109/Pn110) and restored afterwards. 0 = leave the drive as is.
        /// </summary>
        public int DriveRampMs { get; init; } = 300;
        /// <summary>Acceptable ProSim error when parked at the computed center.</summary>
        public double FinalToleranceProSim { get; init; } = 4;

        /// <summary>Slowest approach speed (short moves).</summary>
        public int ApproachRpm { get; init; } = 5;
        /// <summary>
        /// Fastest approach speed (long moves). In the app this is the axis's Motor Max Speed (see <see cref="ForAxis"/>).
        /// </summary>
        public int ApproachMaxRpm { get; init; } = 20;
        /// <summary>
        /// Each approach move is a single motor command whose speed is chosen so the move takes about this long,
        /// within [<see cref="ApproachRpm"/>, <see cref="ApproachMaxRpm"/>]. A move is never re-issued while it runs:
        /// the drive does not replace an in-flight move on a new trigger.
        /// </summary>
        public int ApproachTargetMs { get; init; } = 1000;
        public int ProbeRpm { get; init; } = 2;

        /// <summary>Size of a direction probe, in ProSim units (converted with the expected gain magnitude).</summary>
        public double ProbeProSim { get; init; } = 15;
        public double MinProbeUnits { get; init; } = 50;
        /// <summary>Largest single approach move, in ProSim units (converted with the gain).</summary>
        public double MaxMoveProSim { get; init; } = 1024;
        public int MaxApproachMoves { get; init; } = 20;

        /// <summary>Sweep extends this many ProSim units either side of the estimated center.</summary>
        public double SweepHalfWidthProSim { get; init; } = 20;
        public double MinSweepHalfWidthUnits { get; init; } = 40;
        /// <summary>Sweep speed in ProSim units per second (converted to RPM with the gain, at least 1 RPM).</summary>
        public double SweepProSimPerSecond { get; init; } = 20;
        public int SamplePeriodMs { get; init; } = 20;
        public int MinFitSamples { get; init; } = 8;
        public double MinFitR2 { get; init; } = 0.8;
        /// <summary>
        /// A fit below <see cref="MinFitR2"/> is still accepted when its center crossing is known to within this many
        /// ProSim units (standard error) and R² is at least <see cref="MinFitR2Precise"/>. A narrow sweep has a small
        /// ProSim range, so R² is low even when the crossing is precise.
        /// </summary>
        public double MaxCrossingErrorProSim { get; init; } = 1.0;
        public double MinFitR2Precise { get; init; } = 0.3;

        /// <summary>
        /// Starting near center with a trusted saved gain (no approach move needed), the center estimate is already
        /// good: sweep this narrower range, more slowly, so the control does not swing far off center.
        /// </summary>
        public double NearCenterSweepHalfWidthProSim { get; init; } = 10;
        public double NearCenterSweepProSimPerSecond { get; init; } = 10;
        /// <summary>Largest acceptable gap (ProSim units) between the two sweep directions' center estimates (lag + backlash).</summary>
        public double MaxDirectionDisagreementProSim { get; init; } = 20;

        public int ProSimAverageSamples { get; init; } = 5;
        public int ProSimAverageIntervalMs { get; init; } = 10;

        public int SettlePollMs { get; init; } = 30;
        public double SettleStableUnits { get; init; } = 3;
        public int SettleStableSamples { get; init; } = 3;

        /// <summary>Command pulses per motor revolution (used only to estimate move durations).</summary>
        public double CountsPerRev { get; init; } = AxisMovement.CountsPerRev;
        public int MaxFallbackCorrections { get; init; } = 6;

        /// <summary>
        /// Options for an axis: long approach moves may run up to the axis's Motor Max Speed
        /// (never below <see cref="ApproachRpm"/>). All other values are the defaults.
        /// </summary>
        public static CenteringOptions ForAxis(AxisSettings settings)
        {
            var defaults = new CenteringOptions();
            return new CenteringOptions { ApproachMaxRpm = Math.Max(defaults.ApproachRpm, settings.MotorSpeedRpm) };
        }
    }

    /// <summary>
    /// Finds the encoder position at which ProSim reads the axis as centered (Center Controls).
    /// <list type="number">
    /// <item><b>Approach</b>: one or two moves to the estimated center, each a single motor command run to completion
    ///       and then measured at rest; long moves run faster (up to Motor Max Speed). The gain sign comes from the
    ///       saved gain, or from one slow probe the first time.</item>
    /// <item><b>Sweep</b>: a slow continuous pass through center in each direction, sampling encoder and ProSim.
    ///       A line fit per direction gives where ProSim crosses the target; averaging the two directions cancels
    ///       ProSim lag and mechanical backlash.</item>
    /// <item><b>Park</b>: move to the computed center and check ProSim at rest.</item>
    /// </list>
    /// Falls back to slow correction steps if the fit is not usable. All timing goes through an injectable delay.
    /// </summary>
    public sealed class CenteringController
    {
        private readonly IServoAxis _servo;
        private readonly Func<double> _readProSim;
        private readonly CenteringOptions _o;
        private readonly Func<int, CancellationToken, Task> _delay;
        private readonly Action<string>? _log;
        private int _moves;
        /// <summary>Drive ramp in effect (ms): every move takes about this much longer to start and to finish.</summary>
        private int _rampMs;

        public CenteringController(IServoAxis servo, Func<double> readProSim, CenteringOptions? options = null,
            Func<int, CancellationToken, Task>? delay = null, Action<string>? log = null)
        {
            _servo = servo ?? throw new ArgumentNullException(nameof(servo));
            _readProSim = readProSim ?? throw new ArgumentNullException(nameof(readProSim));
            _o = options ?? new CenteringOptions();
            _delay = delay ?? ((ms, ct) => Task.Delay(ms, ct));
            _log = log;
        }

        /// <summary>Gain magnitude estimate from the calibrated travel (full encoder range ≈ full ProSim range).</summary>
        public static double EstimateGainMagnitude(AxisSettings settings, double proSimRange = 1024)
        {
            var range = Math.Abs(settings.FullRightPosition) + Math.Abs(settings.FullLeftPosition);
            return range > 0 ? range / proSimRange : 4.0;
        }

        /// <summary>
        /// The saved gain if it can be trusted: learned with the current Motor Reversed setting and within 3x of the
        /// magnitude expected from calibration. Otherwise 0 (unknown: the direction probe runs).
        /// </summary>
        public static double UsableSavedGain(AxisSettings settings, double expectedMagnitude)
        {
            var g = settings.CenteringGain;
            if (g == 0 || double.IsNaN(g) || double.IsInfinity(g)) return 0;
            if (settings.CenteringGainReversedMotor != settings.ReversedMotor) return 0;
            var ratio = Math.Abs(g) / Math.Max(1e-9, expectedMagnitude);
            return ratio is >= 1.0 / 3.0 and <= 3.0 ? g : 0;
        }

        /// <param name="gainMagnitude">Expected |encoder units per ProSim unit| (see <see cref="EstimateGainMagnitude"/>).</param>
        /// <param name="savedGain">Signed gain from a previous centering, or 0 if unknown.</param>
        public async Task<CenteringResult> RunAsync(double gainMagnitude, double savedGain, CancellationToken ct = default)
        {
            _moves = 0;
            _rampMs = 0;
            var gain = savedGain;
            var magnitude = savedGain != 0 ? Math.Abs(savedGain) : Math.Max(0.1, gainMagnitude);
            // The gain we trust before any measurement (saved, or from calibration). A gain measured during the
            // approach can be inflated (start against an end stop: the motor moves but ProSim barely changes), so
            // approach moves are sized with the smaller of the two: too small only costs one more short move,
            // too large overshoots.
            var referenceMagnitude = magnitude;
            double SizingGain() => Math.Sign(gain) * Math.Min(Math.Abs(gain), referenceMagnitude);
            var p = double.NaN;
            IDisposable? ramp = null;

            try
            {
                if (!_servo.IsAvailable)
                    return Result(CenteringOutcome.ServoUnavailable, double.NaN, "servo unavailable");

                _servo.Stop();
                if (_o.DriveRampMs > 0)
                {
                    ramp = _servo.UseAccelRamp(_o.DriveRampMs);
                    _rampMs = _o.DriveRampMs;
                }
                var snap = await WaitForStillAsync(1000, ct).ConfigureAwait(false);
                p = await ReadProSimAverageAsync(_o.ProSimAverageSamples, ct).ConfigureAwait(false);
                Log($"Start: ProSim={p:F1}, encoder={snap.Feedback:F0}, gain={(gain != 0 ? $"{gain:F2} (saved)" : $"±{magnitude:F2} (sign unknown)")}");

                // ---------------- Approach ----------------
                var signKnown = gain != 0;
                var probeDir = 1;
                var noMotion = 0;
                var stuck = 0;
                var lastDir = 0;

                var approachMoves = 0;
                for (var i = 0; i < _o.MaxApproachMoves; i++, approachMoves++)
                {
                    ct.ThrowIfCancellationRequested();
                    var error = _o.TargetProSim - p;
                    if (Math.Abs(error) <= _o.ApproachDoneProSim && !IsPegged(p)) break;

                    var probeUnits = Math.Max(_o.MinProbeUnits, magnitude * _o.ProbeProSim);
                    double units;
                    int rpm;
                    if (!signKnown)
                    {
                        units = probeDir * probeUnits * (1 + noMotion + stuck);
                        // After running into an end stop the drive command is wound up past it (feedback stopped, command
                        // kept going). Unwind it, or the reverse probe only takes up the wind-up and the axis never moves.
                        if (noMotion > 0) units -= snap.Command - snap.Feedback;
                        rpm = _o.ProbeRpm;
                        Log($"Probe {units:F0} units @ {rpm} RPM (direction unknown)");
                    }
                    else
                    {
                        // Stop short of center on the near side; the slow sweep crosses center.
                        var stopShort = Math.Max(_o.ApproachStopShortProSim, Math.Abs(error) * _o.ApproachStopShortFraction);
                        var travel = Math.Sign(error) * Math.Max(0, Math.Abs(error) - stopShort);
                        var sizing = SizingGain();
                        var maxMove = Math.Abs(sizing) * _o.MaxMoveProSim;
                        units = Math.Clamp(sizing * travel, -maxMove, maxMove);
                        if (IsPegged(p) && Math.Abs(units) < probeUnits)
                            units = Math.Sign(units == 0 ? gain * error : units) * probeUnits; // escape the clamped zone
                        rpm = ApproachRpmFor(units);
                        Log($"Approach move {units:F0} units @ {rpm} RPM (ProSim error {error:F1})");
                    }

                    var before = snap;
                    var pBefore = p;
                    snap = await MoveAndWaitAsync(units, rpm, ct).ConfigureAwait(false);
                    p = await ReadProSimAverageAsync(_o.ProSimAverageSamples, ct).ConfigureAwait(false);

                    var dEnc = snap.Feedback - before.Feedback;
                    var dP = p - pBefore;
                    if (Math.Abs(dEnc) >= 5) lastDir = Math.Sign(dEnc);

                    if (Math.Abs(dEnc) < 5)
                    {
                        // Blocked (end stop) or not moving: try the other way.
                        noMotion++;
                        signKnown = false;
                        probeDir = -Math.Sign(units == 0 ? probeDir : units);
                        Log($"No movement detected, reversing (attempt {noMotion})");
                        continue;
                    }
                    noMotion = 0;

                    // A move that starts or ends with ProSim clamped at a rail gives a wrong ProSim distance (it jumps from
                    // the rail value to the real one), so it only tells the direction, not the gain magnitude.
                    var railMove = IsPegged(pBefore) || IsPegged(p);
                    if (Math.Abs(dP) >= 3)
                    {
                        var measured = dEnc / dP;
                        var ratio = Math.Abs(measured) / magnitude;
                        if (!railMove && (!signKnown || ratio is >= 0.2 and <= 5.0))
                        {
                            if (signKnown && Math.Sign(measured) != Math.Sign(gain))
                                Log($"Saved/learned direction was wrong, corrected (gain {gain:F2} -> {measured:F2})");
                            gain = measured;
                            magnitude = Math.Abs(measured);
                        }
                        else if (Math.Sign(measured) != Math.Sign(gain))
                        {
                            gain = Math.Sign(measured) * magnitude;
                        }
                        signKnown = true;
                        stuck = 0;
                    }
                    else
                    {
                        // Moved but ProSim did not follow (clamped at a rail / dead zone): keep going the same way,
                        // further. If this is the wrong way the end stop is reached and "no movement" reverses it;
                        // a count-based reversal would oscillate without converging.
                        stuck++;
                        if (!signKnown) probeDir = Math.Sign(units);
                        Log($"ProSim did not follow ({p:F0}), continuing (attempt {stuck})");
                    }
                }

                if (Math.Abs(_o.TargetProSim - p) > _o.ApproachDoneProSim || IsPegged(p))
                    return Result(CenteringOutcome.NotCentered, double.NaN, $"approach did not reach center (ProSim={p:F1})");

                // ---------------- Sweep ----------------
                // The sweep does not need the gain sign (the fit measures it): if we started near center with the
                // sign unknown, sweep around the current position.
                var nearCenter = approachMoves == 0 && savedGain != 0 && signKnown;
                var halfWidthProSim = nearCenter ? _o.NearCenterSweepHalfWidthProSim : _o.SweepHalfWidthProSim;
                var halfWidth = Math.Max(_o.MinSweepHalfWidthUnits, magnitude * halfWidthProSim);
                halfWidthProSim = halfWidth / magnitude;
                var sweepRpm = SweepRpmFor(magnitude, nearCenter ? _o.NearCenterSweepProSimPerSecond : _o.SweepProSimPerSecond);
                var estimate = signKnown ? snap.Feedback + SizingGain() * (_o.TargetProSim - p) : snap.Feedback;

                // Start on the near side (the approach stopped short of center), so center is only ever crossed at
                // sweep speed: near side -> far side -> back to near side, then park.
                var startSide = lastDir != 0 ? -lastDir : (snap.Feedback <= estimate ? -1 : 1);
                var a = estimate + startSide * halfWidth;
                var b = estimate - startSide * halfWidth;

                Log($"Sweep ±{halfWidth:F0} units (±{halfWidthProSim:F0} ProSim{(nearCenter ? ", started near center" : "")}) around {estimate:F0} @ {sweepRpm} RPM");
                var toStart = a - _servo.ReadPosition().Command;
                await MoveAndWaitAsync(toStart, ApproachRpmFor(toStart), ct).ConfigureAwait(false);

                var fit1 = Fit(await SweepAsync(b, sweepRpm, ct).ConfigureAwait(false), halfWidthProSim);
                var fit2 = Fit(await SweepAsync(a, sweepRpm, ct).ConfigureAwait(false), halfWidthProSim);

                double center;
                string detail;
                var fitOk = fit1.Ok && fit2.Ok && Math.Sign(fit1.Slope) == Math.Sign(fit2.Slope)
                            && Math.Abs(fit1.Crossing - fit2.Crossing) * Math.Abs((fit1.Slope + fit2.Slope) / 2) <= _o.MaxDirectionDisagreementProSim;

                if (fitOk)
                {
                    center = (fit1.Crossing + fit2.Crossing) / 2;
                    gain = 2.0 / (fit1.Slope + fit2.Slope);
                    detail = $"sweep fit: {fit1.Crossing:F1} / {fit2.Crossing:F1} (n={fit1.Samples}/{fit2.Samples}, R²={fit1.R2:F3}/{fit2.R2:F3})";
                    Log($"Center {center:F1} from {detail}, gain {gain:F3}");

                    // ---------------- Park ----------------
                    var toCenter = center - _servo.ReadPosition().Command;
                    await MoveAndWaitAsync(toCenter, ApproachRpmFor(toCenter), ct).ConfigureAwait(false);
                    p = await ReadProSimAverageAsync(_o.ProSimAverageSamples * 2, ct).ConfigureAwait(false);

                    if (Math.Abs(p - _o.TargetProSim) <= _o.FinalToleranceProSim * 3)
                        return Result(CenteringOutcome.Centered, center, detail);

                    Log($"Parked ProSim={p:F1} is off target; refining with correction steps");
                }
                else
                {
                    Log($"Sweep fit not usable (fit1 ok={fit1.Ok} n={fit1.Samples} R²={fit1.R2:F2}, fit2 ok={fit2.Ok} n={fit2.Samples} R²={fit2.R2:F2}); using correction steps");
                }

                // ---------------- Fallback: slow correction steps ----------------
                // Prefer a gain measured by the sweep (it also covers starting near center with the sign unknown).
                if (!fitOk)
                {
                    if (fit1.Ok) gain = 1.0 / fit1.Slope;
                    else if (fit2.Ok) gain = 1.0 / fit2.Slope;
                    else if (!signKnown)
                        return Result(CenteringOutcome.NotCentered, double.NaN, "direction unknown and sweep fit not usable");
                }

                return await FallbackAsync(gain, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                try { _servo.Stop(); } catch { }
                return Result(CenteringOutcome.Cancelled, double.NaN, "cancelled");
            }
            catch (Exception ex)
            {
                try { _servo.Stop(); } catch { }
                return Result(CenteringOutcome.ServoUnavailable, double.NaN, ex.Message);
            }
            finally
            {
                // After any Stop above, so the drive setting never changes under a running move.
                try { ramp?.Dispose(); } catch { }
                _rampMs = 0;
            }

            CenteringResult Result(CenteringOutcome outcome, double center, string detail)
                => new CenteringResult(outcome, center, gain, p, _moves, detail);

            async Task<CenteringResult> FallbackAsync(double g, CancellationToken token)
            {
                ServoPositionSnapshot s = _servo.ReadPosition();
                for (var i = 0; i < _o.MaxFallbackCorrections; i++)
                {
                    p = await ReadProSimAverageAsync(_o.ProSimAverageSamples * 2, token).ConfigureAwait(false);
                    var err = _o.TargetProSim - p;
                    if (Math.Abs(err) <= _o.FinalToleranceProSim)
                        return Result(CenteringOutcome.CenteredFallback, s.Feedback, $"correction steps ({i})");

                    var units = g * err * 0.7;
                    if (Math.Abs(units) < 3) units = Math.Sign(units == 0 ? err * g : units) * 3;
                    s = await MoveAndWaitAsync(units, _o.ProbeRpm, token).ConfigureAwait(false);
                }

                p = await ReadProSimAverageAsync(_o.ProSimAverageSamples * 2, token).ConfigureAwait(false);
                return Result(CenteringOutcome.CenteredFallback, s.Feedback, $"best effort (ProSim={p:F1})");
            }
        }

        // ---------------------------------------------------------------- helpers

        /// <summary>The drive's command position is an integer pulse count: a finished move ends on its target.</summary>
        private const double CommandArrivedUnits = 1.5;

        private bool IsPegged(double p) => p < _o.PeggedMargin || p > _o.ProSimMax - _o.PeggedMargin;

        private double UnitsPerMs(int rpm) => Math.Max(1, rpm) * _o.CountsPerRev / 60000.0;

        private void Log(string message) => _log?.Invoke(message);

        /// <summary>Issues one relative move and waits until it has finished and the control is at rest.</summary>
        private async Task<ServoPositionSnapshot> MoveAndWaitAsync(double units, int rpm, CancellationToken ct)
        {
            var u = (int)Math.Round(units);
            if (u == 0) return _servo.ReadPosition();

            var end = _servo.ReadPosition().Command + u;
            _servo.MoveRelative(u, rpm);
            _moves++;

            // With the drive ramp a move starts slowly and finishes about one ramp time later than at full speed:
            // wait that out before checking for "still", or a short move could look finished while it is creeping.
            var expectedMs = Math.Abs(u) / UnitsPerMs(rpm) + _rampMs;
            var minWait = (int)Math.Min(expectedMs * 0.8 + _rampMs * 0.2, 5000 + _rampMs);
            if (minWait > 0) await _delay(minWait, ct).ConfigureAwait(false);
            return await WaitForStillAsync((int)(expectedMs * 1.5) + 1500, ct, end).ConfigureAwait(false);
        }

        /// <summary>
        /// Speed for a single approach move: fast enough to take about <see cref="CenteringOptions.ApproachTargetMs"/>,
        /// within [ApproachRpm, ApproachMaxRpm]. Short moves stay slow; long moves run up to Motor Max Speed.
        /// </summary>
        public int ApproachRpmFor(double units)
        {
            var maxRpm = Math.Max(_o.ApproachRpm, _o.ApproachMaxRpm);
            var needed = Math.Abs(units) / (UnitsPerMs(1) * Math.Max(1, _o.ApproachTargetMs));
            return (int)Math.Clamp(Math.Ceiling(needed), _o.ApproachRpm, maxRpm);
        }

        /// <summary>
        /// Sweep speed: <see cref="CenteringOptions.SweepProSimPerSecond"/> converted to RPM with the gain,
        /// between 1 RPM and <see cref="CenteringOptions.ApproachRpm"/>.
        /// </summary>
        public int SweepRpmFor(double gainMagnitude) => SweepRpmFor(gainMagnitude, _o.SweepProSimPerSecond);

        private int SweepRpmFor(double gainMagnitude, double proSimPerSecond)
        {
            var unitsPerSecond = proSimPerSecond * Math.Abs(gainMagnitude);
            var rpm = unitsPerSecond / (UnitsPerMs(1) * 1000);
            return (int)Math.Clamp(Math.Round(rpm), 1, Math.Max(1, _o.ApproachRpm));
        }

        /// <summary>
        /// Polls until command and feedback stop changing for several samples (and, when given, the command has
        /// reached <paramref name="commandEnd"/>: with the drive ramp a move's tail creeps slowly and can look still),
        /// or <paramref name="maxMs"/> passes.
        /// </summary>
        private async Task<ServoPositionSnapshot> WaitForStillAsync(int maxMs, CancellationToken ct, double? commandEnd = null)
        {
            var snap = _servo.ReadPosition();
            var stable = 0;
            var waited = 0;
            while (stable < _o.SettleStableSamples && waited < maxMs)
            {
                await _delay(_o.SettlePollMs, ct).ConfigureAwait(false);
                waited += _o.SettlePollMs;
                var next = _servo.ReadPosition();
                var still = Math.Abs(next.Feedback - snap.Feedback) <= _o.SettleStableUnits
                         && Math.Abs(next.Command - snap.Command) <= _o.SettleStableUnits
                         && (commandEnd is not double e || Math.Abs(next.Command - e) <= CommandArrivedUnits);
                stable = still ? stable + 1 : 0;
                snap = next;
            }
            await RampTailAsync(ct).ConfigureAwait(false);
            return commandEnd.HasValue && _rampMs > 0 ? _servo.ReadPosition() : snap;
        }

        /// <summary>
        /// With the drive ramp the last pulse or so of a move trickles out slowly after the command looks arrived;
        /// give it time to finish so the next move never reaches the drive while this one is still running.
        /// </summary>
        private Task RampTailAsync(CancellationToken ct)
            => _rampMs > 0 ? _delay(Math.Max(1, _rampMs / 4), ct) : Task.CompletedTask;

        private async Task<double> ReadProSimAverageAsync(int samples, CancellationToken ct)
        {
            var sum = 0.0;
            for (var i = 0; i < samples; i++)
            {
                sum += _readProSim();
                if (i < samples - 1) await _delay(_o.ProSimAverageIntervalMs, ct).ConfigureAwait(false);
            }
            return sum / samples;
        }

        /// <summary>One slow continuous move to <paramref name="targetEncoder"/>, sampling (encoder, ProSim) pairs on the way.</summary>
        private async Task<List<(double Encoder, double ProSim)>> SweepAsync(double targetEncoder, int rpm, CancellationToken ct)
        {
            var samples = new List<(double, double)>();
            var start = _servo.ReadPosition();
            var u = (int)Math.Round(targetEncoder - start.Command);
            if (u == 0) return samples;

            _servo.MoveRelative(u, rpm);
            _moves++;

            var end = start.Command + u;
            var maxMs = Math.Abs(u) / UnitsPerMs(rpm) * 1.5 + _rampMs + 1500;
            var prev = start;
            var stable = 0;
            for (var waited = 0; waited < maxMs && stable < _o.SettleStableSamples; waited += _o.SamplePeriodMs)
            {
                await _delay(_o.SamplePeriodMs, ct).ConfigureAwait(false);
                var snap = _servo.ReadPosition();
                samples.Add((snap.Feedback, _readProSim()));

                var arrived = Math.Abs(snap.Command - end) <= CommandArrivedUnits
                           && Math.Abs(snap.Feedback - prev.Feedback) <= _o.SettleStableUnits;
                stable = arrived ? stable + 1 : 0;
                prev = snap;
            }
            await RampTailAsync(ct).ConfigureAwait(false);
            return samples;
        }

        private readonly record struct LineFit(bool Ok, double Crossing, double Slope, double R2, int Samples);

        /// <summary>
        /// Least-squares fit ProSim = a + slope·encoder over samples near the target (ProSim is the noisy, quantized
        /// variable, so it is regressed on the precise encoder). Returns the encoder where the line crosses the target.
        /// </summary>
        private LineFit Fit(List<(double Encoder, double ProSim)> samples, double sweepHalfWidthProSim)
        {
            var window = sweepHalfWidthProSim * 0.8;
            double n = 0, sx = 0, sy = 0, sxx = 0, sxy = 0, syy = 0;
            foreach (var (x, y) in samples)
            {
                if (IsPegged(y) || Math.Abs(y - _o.TargetProSim) > window) continue;
                n++; sx += x; sy += y; sxx += x * x; sxy += x * y; syy += y * y;
            }

            if (n < _o.MinFitSamples) return new LineFit(false, double.NaN, double.NaN, 0, (int)n);

            var varX = n * sxx - sx * sx;
            var varY = n * syy - sy * sy;
            if (varX <= 1e-9 || varY <= 1e-9) return new LineFit(false, double.NaN, double.NaN, 0, (int)n);

            var slope = (n * sxy - sx * sy) / varX;
            var intercept = (sy - slope * sx) / n;
            var r = (n * sxy - sx * sy) / Math.Sqrt(varX * varY);
            var r2 = r * r;
            if (Math.Abs(slope) < 1e-9) return new LineFit(false, double.NaN, slope, r2, (int)n);

            var crossing = (_o.TargetProSim - intercept) / slope;

            // Standard error of the crossing, in ProSim units: s·sqrt(1/n + (x0 − x̄)²/Sxx).
            var sxxC = varX / n;
            var sse = Math.Max(0, (varY / n) * (1 - r2));
            var s = n > 2 ? Math.Sqrt(sse / (n - 2)) : double.PositiveInfinity;
            var meanX = sx / n;
            var crossingError = s * Math.Sqrt(1 / n + (crossing - meanX) * (crossing - meanX) / sxxC);

            var ok = r2 >= _o.MinFitR2 || (r2 >= _o.MinFitR2Precise && crossingError <= _o.MaxCrossingErrorProSim);
            return new LineFit(ok, crossing, slope, r2, (int)n);
        }
    }
}
