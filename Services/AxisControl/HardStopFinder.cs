using ACL_SIM_2.Services.Hardware;

namespace ACL_SIM_2.Services.AxisControl;

/// <summary>
/// The mechanical end stops of an axis that sends its own position to the simulator
/// (<see cref="Models.AxisSettings.SendPositionToSimulator"/>), whose center the simulator cannot show; no limit
/// switches. The motor drives the control into a stop (at Moving Torque, <see cref="HardStopOptions.Rpm"/>), found when
/// the drive command runs on while the control stays; the command is then moved back onto the control, so the motor
/// stops pushing.
/// <list type="bullet">
/// <item><see cref="MeasureAsync"/> (calibration Done): both stops around the center set by hand. The motor pushes
/// them further than the hand that set Full Left / Full Right (the axis has slack), so the difference is kept.</item>
/// <item><see cref="CenterAsync"/> (Center Controls): the left stop, pushed the same way; the center is that stop less
/// its distance from center as the motor found it at calibration (Full Left + the difference).</item>
/// </list>
/// The control is parked at center after both. All timing goes through an injectable delay.
/// </summary>
public sealed class HardStopFinder
{
    /// <summary>The drive's command position is an integer pulse count: a finished move ends on its target.</summary>
    private const double CommandArrivedUnits = 1.5;

    private readonly IServoAxis _servo;
    private readonly HardStopOptions _o;
    private readonly Func<int, CancellationToken, Task> _delay;
    private readonly Action<string>? _log;
    private int _rampMs;

    public HardStopFinder(IServoAxis servo, HardStopOptions? options = null,
        Func<int, CancellationToken, Task>? delay = null, Action<string>? log = null)
    {
        _servo = servo ?? throw new ArgumentNullException(nameof(servo));
        _o = options ?? new HardStopOptions();
        _delay = delay ?? ((ms, ct) => Task.Delay(ms, ct));
        _log = log;
    }

    /// <summary>How far beyond the <paramref name="travel"/> the control may have started from the stop.</summary>
    public static double TravelTolerance(double travel, HardStopOptions options)
        => Math.Max(options.MinTravelToleranceUnits, Math.Abs(travel) * options.TravelToleranceFraction);

    /// <summary>
    /// Center Controls: finds the left stop, takes the center from it and parks the control there.
    /// </summary>
    /// <param name="motorLeft">Distance of the left stop from center as the motor found it at calibration (negative).</param>
    /// <param name="motorRight">Distance of the right stop from center as the motor found it (positive): with
    /// <paramref name="motorLeft"/>, the travel that sizes the search.</param>
    public Task<HardStopResult> CenterAsync(double motorLeft, double motorRight, CancellationToken ct = default)
    {
        var travel = motorRight - motorLeft;
        if (!(motorLeft < 0 && motorRight > 0))
            return Task.FromResult(new HardStopResult(false, double.NaN, double.NaN, double.NaN, "the stops are not calibrated"));

        return RunAsync(travel * _o.SearchTravelFactor, findRight: false, (start, left, _) =>
        {
            var fromStart = start - left;
            var tolerance = TravelTolerance(travel, _o);
            if (fromStart > travel + tolerance)
                return (false, double.NaN, $"the control started {fromStart:F0} units right of the left stop, beyond the " +
                                           $"travel of {travel:F0} (±{tolerance:F0}): calibrate again");
            return (true, left - motorLeft, $"left stop at {left:F0}, center {-motorLeft:F0} units right of it");
        }, ct);
    }

    /// <summary>
    /// Calibration Done: finds both stops around the <paramref name="center"/> set by hand, checks each lies near the
    /// end set by hand (<paramref name="fullLeft"/> / <paramref name="fullRight"/>), and parks the control at center.
    /// </summary>
    public Task<HardStopResult> MeasureAsync(double center, double fullLeft, double fullRight, CancellationToken ct = default)
    {
        var travel = fullRight - fullLeft;
        if (!(fullLeft < 0 && fullRight > 0))
            return Task.FromResult(new HardStopResult(false, double.NaN, double.NaN, double.NaN, "Full Left / Right are not set"));

        // The motor stops lie beyond the ends set by hand (up to StopMatchFraction each): room for that.
        return RunAsync(travel * (1 + _o.StopMatchFraction) * _o.SearchTravelFactor, findRight: true, (_, left, right) =>
        {
            var leftFromCenter = left - center;
            var rightFromCenter = right - center;
            var leftOk = Math.Abs(leftFromCenter - fullLeft) <= Math.Abs(fullLeft) * _o.StopMatchFraction;
            var rightOk = Math.Abs(rightFromCenter - fullRight) <= Math.Abs(fullRight) * _o.StopMatchFraction;
            var found = $"stops at {leftFromCenter:F0} / +{rightFromCenter:F0} from center, Full Left / Right " +
                        $"{fullLeft:F0} / +{fullRight:F0} (differences {leftFromCenter - fullLeft:+0;-0;0} / {rightFromCenter - fullRight:+0;-0;0})";
            return leftOk && rightOk
                ? (true, center, found)
                : (false, double.NaN, $"{found}: more than {_o.StopMatchFraction:P0} apart, the control was held, or an end " +
                                      "was not set at its stop (calibrate again)");
        }, ct);
    }

    /// <param name="maxTravel">How far each search goes before giving up.</param>
    /// <param name="findRight">Also find the right stop, after the left one.</param>
    /// <param name="evaluate">From where the control started and the stops found (right NaN when not searched):
    /// whether to go on, the center to park at, and what to log.</param>
    private async Task<HardStopResult> RunAsync(double maxTravel, bool findRight,
        Func<double, double, double, (bool Ok, double Center, string Detail)> evaluate, CancellationToken ct)
    {
        double left = double.NaN, right = double.NaN;
        HardStopResult Failed(string detail) => new(false, left, right, double.NaN, detail);

        if (!_servo.IsAvailable) return Failed("servo unavailable");

        IDisposable? ramp = null;
        try
        {
            _servo.Stop();
            if (_o.DriveRampMs > 0)
            {
                ramp = _servo.UseAccelRamp(_o.DriveRampMs);
                _rampMs = _o.DriveRampMs;
            }
            await WaitForStillAsync(1000, ct).ConfigureAwait(false);

            var rpm = Math.Max(1, _o.Rpm);
            var start = _servo.ReadPosition().Feedback;
            Log($"Finding the {(findRight ? "left, then the right stop" : "left stop")} at {rpm} RPM");

            if (await FindStopAsync(-1, maxTravel, rpm, ct).ConfigureAwait(false) is not { } l)
                return Failed($"no stop found to the left within {maxTravel:F0} units");
            left = l;
            if (findRight)
            {
                if (await FindStopAsync(1, maxTravel, rpm, ct).ConfigureAwait(false) is not { } r)
                    return Failed($"no stop found to the right within {maxTravel:F0} units");
                right = r;
            }

            var (ok, center, detail) = evaluate(start, left, right);
            if (!ok) return Failed(detail);

            var toCenter = center - _servo.ReadPosition().Command;
            await MoveAndWaitAsync(toCenter, rpm, ct).ConfigureAwait(false);
            return new HardStopResult(true, left, right, center, detail);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            try { _servo.Stop(); } catch { }
            return Failed("cancelled");
        }
        catch (Exception ex)
        {
            try { _servo.Stop(); } catch { }
            return Failed(ex.Message);
        }
        finally
        {
            // After any Stop above, so the drive setting never changes under a running move.
            try { ramp?.Dispose(); } catch { }
            _rampMs = 0;
        }
    }

    /// <summary>
    /// Moves the control to <paramref name="center"/> (calibration Done when the stops could not be measured), at the
    /// torque the drive has (Moving Torque). No stop is searched.
    /// </summary>
    public async Task<HardStopResult> ParkAtAsync(double center, CancellationToken ct = default)
    {
        HardStopResult Failed(string detail) => new(false, double.NaN, double.NaN, double.NaN, detail);
        if (double.IsNaN(center)) return Failed("no center");
        if (!_servo.IsAvailable) return Failed("servo unavailable");

        IDisposable? ramp = null;
        try
        {
            _servo.Stop();
            if (_o.DriveRampMs > 0)
            {
                ramp = _servo.UseAccelRamp(_o.DriveRampMs);
                _rampMs = _o.DriveRampMs;
            }
            await WaitForStillAsync(1000, ct).ConfigureAwait(false);

            var at = _servo.ReadPosition();
            // The drive pulls the control to its command: the move is sized from it, never from a saturated reading.
            if (at.DeviationSaturated)
                return Failed($"the drive command is unknown (deviation {at.Deviation:F0} at its reporting limit)");
            var toCenter = center - at.Command;
            Log($"Moving to center {center:F0}: {toCenter:F0} units from the drive command");
            await MoveAndWaitAsync(toCenter, Math.Max(1, _o.Rpm), ct).ConfigureAwait(false);
            return new HardStopResult(true, double.NaN, double.NaN, center, $"parked at {_servo.ReadPosition().Feedback:F0}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            try { _servo.Stop(); } catch { }
            return Failed("cancelled");
        }
        catch (Exception ex)
        {
            try { _servo.Stop(); } catch { }
            return Failed(ex.Message);
        }
        finally
        {
            try { ramp?.Dispose(); } catch { }
            _rampMs = 0;
        }
    }

    /// <summary>
    /// Drives the control toward <paramref name="direction"/> until it stalls against a stop: the encoder there, or
    /// null if none was found within <paramref name="maxTravel"/>. Ends with the command back on the control.
    /// </summary>
    private async Task<double?> FindStopAsync(int direction, double maxTravel, int rpm, CancellationToken ct)
    {
        var side = direction < 0 ? "left" : "right";
        await UnwindAsync(ct).ConfigureAwait(false);

        var start = _servo.ReadPosition();
        var units = (int)Math.Round(direction * maxTravel);
        var end = start.Command + units;
        _servo.MoveRelative(units, rpm);

        var recent = new Queue<(int Ms, double Feedback)>();
        var maxMs = Math.Abs(units) / UnitsPerMs(rpm) * 1.5 + _rampMs + 2000;
        for (var ms = 0; ms <= maxMs;)
        {
            await _delay(_o.PollMs, ct).ConfigureAwait(false);
            ms += _o.PollMs;
            var s = _servo.ReadPosition();

            recent.Enqueue((ms, s.Feedback));
            while (ms - recent.Peek().Ms > _o.StallWindowMs) recent.Dequeue();
            var moved = recent.Max(x => x.Feedback) - recent.Min(x => x.Feedback);
            var watchedLongEnough = ms >= _o.StallWindowMs;

            if (watchedLongEnough && s.Deviation * direction >= _o.StallDeviationUnits && moved <= _o.StillUnits)
            {
                _servo.Stop();
                // With the drive ramp the command runs on briefly after the stop: let it settle before reading it
                // and moving it back (a move issued while it still runs could be added to it).
                await WaitForStillAsync(_rampMs + 1500, ct).ConfigureAwait(false);
                var at = _servo.ReadPosition();
                Log($"Stop {side} at {at.Feedback:F0} (drive command {at.Deviation * direction:F0} units beyond it)");
                await UnwindAsync(ct).ConfigureAwait(false);
                return at.Feedback;
            }
            if (watchedLongEnough && Math.Abs(s.Command - end) <= CommandArrivedUnits && moved <= _o.StillUnits)
            {
                Log($"No stop {side}: the move of {units} units ended at {s.Feedback:F0} without one");
                return null;
            }
        }

        _servo.Stop();
        Log($"No stop {side}: timed out after {maxMs:F0} ms");
        await WaitForStillAsync(_rampMs + 1500, ct).ConfigureAwait(false);
        await UnwindAsync(ct).ConfigureAwait(false);
        return null;
    }

    /// <summary>Moves the drive command back onto the control (after a stop, it is beyond it, pushing).</summary>
    private async Task UnwindAsync(CancellationToken ct)
    {
        var s = _servo.ReadPosition();
        var units = -(int)Math.Round(s.Deviation);
        if (Math.Abs(units) < 2) return;
        _servo.MoveRelative(units, Math.Max(1, _o.Rpm));
        var expectedMs = Math.Abs(units) / UnitsPerMs(_o.Rpm) + _rampMs;
        await WaitForStillAsync((int)(expectedMs * 1.5) + 1500, ct, s.Command + units).ConfigureAwait(false);
    }

    private async Task MoveAndWaitAsync(double units, int rpm, CancellationToken ct)
    {
        var u = (int)Math.Round(units);
        if (u == 0) return;
        var end = _servo.ReadPosition().Command + u;
        _servo.MoveRelative(u, rpm);
        var expectedMs = Math.Abs(u) / UnitsPerMs(rpm) + _rampMs;
        await _delay((int)Math.Min(expectedMs * 0.8, 5000), ct).ConfigureAwait(false);
        await WaitForStillAsync((int)(expectedMs * 1.5) + 1500, ct, end).ConfigureAwait(false);
    }

    /// <summary>
    /// Polls until command and feedback stop changing for several samples (and, when given, the command has reached
    /// <paramref name="commandEnd"/>), or <paramref name="maxMs"/> passes.
    /// </summary>
    private async Task WaitForStillAsync(int maxMs, CancellationToken ct, double? commandEnd = null)
    {
        var snap = _servo.ReadPosition();
        var stable = 0;
        for (var waited = 0; stable < _o.SettleStableSamples && waited < maxMs; waited += _o.SettlePollMs)
        {
            await _delay(_o.SettlePollMs, ct).ConfigureAwait(false);
            var next = _servo.ReadPosition();
            var still = Math.Abs(next.Feedback - snap.Feedback) <= _o.SettleStableUnits
                     && Math.Abs(next.Command - snap.Command) <= _o.SettleStableUnits
                     && (commandEnd is not double e || Math.Abs(next.Command - e) <= CommandArrivedUnits);
            stable = still ? stable + 1 : 0;
            snap = next;
        }
        // With the drive ramp the last pulse or so trickles out after the command looks arrived.
        if (_rampMs > 0) await _delay(Math.Max(1, _rampMs / 4), ct).ConfigureAwait(false);
    }

    private double UnitsPerMs(int rpm) => Math.Max(1, rpm) * _o.CountsPerRev / 60000.0;

    private void Log(string message) => _log?.Invoke(message);
}
