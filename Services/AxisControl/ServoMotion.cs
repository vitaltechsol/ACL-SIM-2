using ACL_SIM_2.Services.Hardware;

namespace ACL_SIM_2.Services.AxisControl;

/// <summary>
/// Moves and waits shared by the routines that drive an axis on their own (<see cref="HardStopFinder"/>,
/// <see cref="MovingTorqueFinder"/>): a move and its wait until the drive is still, and moving the drive command back
/// onto the control. All timing goes through the injected delay.
/// </summary>
internal sealed class ServoMotion(IServoAxis servo, Func<int, CancellationToken, Task> delay,
    int settlePollMs, double settleStableUnits, int settleStableSamples, double countsPerRev)
{
    /// <summary>The drive's command position is an integer pulse count: a finished move ends on its target.</summary>
    public const double CommandArrivedUnits = 1.5;

    /// <summary>The drive acceleration ramp turned on by the caller (0 = none): moves take that much longer.</summary>
    public int RampMs { get; set; }

    public double UnitsPerMs(int rpm) => Math.Max(1, rpm) * countsPerRev / 60000.0;

    /// <summary>
    /// A finder's whole motor run: stops the drive, turns its acceleration ramp on (<paramref name="rampMs"/>, 0 = none:
    /// moves start and stop gently), waits for the control to rest, runs <paramref name="run"/>, and puts the ramp back.
    /// On cancellation or an error the drive is stopped and <paramref name="failed"/> gives the result.
    /// </summary>
    public async Task<T> RunWithDriveRampAsync<T>(int rampMs, Func<string, T> failed, Func<Task<T>> run, CancellationToken ct)
    {
        if (!servo.IsAvailable) return failed("servo unavailable");

        IDisposable? ramp = null;
        try
        {
            servo.Stop();
            if (rampMs > 0)
            {
                ramp = servo.UseAccelRamp(rampMs);
                RampMs = rampMs;
            }
            await WaitForStillAsync(1000, ct).ConfigureAwait(false);
            return await run().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            try { servo.Stop(); } catch { }
            return failed("cancelled");
        }
        catch (Exception ex)
        {
            try { servo.Stop(); } catch { }
            return failed(ex.Message);
        }
        finally
        {
            // After any Stop above, so the drive setting never changes under a running move.
            try { ramp?.Dispose(); } catch { }
            RampMs = 0;
        }
    }

    /// <summary>
    /// Polls until command and feedback stop changing for several samples (and, when given, the command has reached
    /// <paramref name="commandEnd"/>, or <paramref name="arrivedAfterMs"/> have passed: a command that stops a few units
    /// off its computed end otherwise waited out <paramref name="maxMs"/>, ~10 s still at a time, 2026-12-18), or
    /// <paramref name="maxMs"/> passes.
    /// </summary>
    public async Task WaitForStillAsync(int maxMs, CancellationToken ct, double? commandEnd = null, int arrivedAfterMs = int.MaxValue)
    {
        var snap = servo.ReadPosition();
        var stable = 0;
        for (var waited = 0; stable < settleStableSamples && waited < maxMs; waited += settlePollMs)
        {
            await delay(settlePollMs, ct).ConfigureAwait(false);
            var next = servo.ReadPosition();
            var still = Math.Abs(next.Feedback - snap.Feedback) <= settleStableUnits
                     && Math.Abs(next.Command - snap.Command) <= settleStableUnits
                     && (commandEnd is not double e || Math.Abs(next.Command - e) <= CommandArrivedUnits
                         || waited >= arrivedAfterMs);
            stable = still ? stable + 1 : 0;
            snap = next;
        }
        // With the drive ramp the last pulse or so trickles out after the command looks arrived.
        if (RampMs > 0) await delay(Math.Max(1, RampMs / 4), ct).ConfigureAwait(false);
    }

    /// <summary>Moves the drive command back onto the control (after a stop or a stall it is beyond it, pushing).</summary>
    public async Task UnwindAsync(int rpm, CancellationToken ct)
    {
        var s = servo.ReadPosition();
        var units = -(int)Math.Round(s.Deviation);
        if (Math.Abs(units) < 2) return;
        servo.MoveRelative(units, Math.Max(1, rpm));
        var expectedMs = Math.Abs(units) / UnitsPerMs(rpm) + RampMs;
        await WaitForStillAsync((int)(expectedMs * 1.5) + 1500, ct, s.Command + units, arrivedAfterMs: (int)expectedMs)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Moves the drive command onto the control however far off it is: a Dn03 reading stops at ±9999
    /// (<see cref="ServoPositionSnapshot.DeviationLimit"/>), so a larger gap takes several moves.
    /// </summary>
    /// <returns>How far the command was from the control (command − control).</returns>
    public async Task<double> SyncCommandToControlAsync(int rpm, CancellationToken ct, int maxMoves = 10)
    {
        var first = servo.ReadPosition().Deviation;
        for (var i = 0; i < maxMoves && Math.Abs(servo.ReadPosition().Deviation) >= 2; i++)
            await UnwindAsync(rpm, ct).ConfigureAwait(false);
        return first;
    }

    /// <summary>Moves the command by <paramref name="units"/> and waits until the drive is still there.</summary>
    public async Task MoveAndWaitAsync(double units, int rpm, CancellationToken ct)
    {
        var u = (int)Math.Round(units);
        if (u == 0) return;
        var end = servo.ReadPosition().Command + u;
        servo.MoveRelative(u, rpm);
        var expectedMs = Math.Abs(u) / UnitsPerMs(rpm) + RampMs;
        var waitedMs = (int)Math.Min(expectedMs * 0.8, 5000);
        await delay(waitedMs, ct).ConfigureAwait(false);
        await WaitForStillAsync((int)(expectedMs * 1.5) + 1500, ct, end, arrivedAfterMs: (int)Math.Max(0, expectedMs - waitedMs))
            .ConfigureAwait(false);
    }
}
