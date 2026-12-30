using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Hardware;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.Services.AxisControl;

// Torque: ApplyTorque on the encoder thread, the Moving Torque ramp, airspeed and stall refreshes.
public partial class AxisManager
{
    private const int AIRSPEED_TORQUE_THROTTLE_MS = 50;
    private readonly object _airspeedUpdateLock = new object();
    private long _lastAirspeedTorqueUpdateTick;
    private bool _airspeedUpdateScheduled;

    // Torque pipeline. _torqueLock is the axis Modbus lock when there is one, so computing and writing torque is one
    // step relative to every other torque update (an older value can never be written after a newer one), and the
    // encoder thread, which already holds that lock, enters it again without waiting.
    private readonly object _torqueLock;
    private double _latestEncoderPosition = double.NaN; // latest raw reading from the encoder thread
    private double _appliedTorqueDisplay = double.NaN;  // last torque decided (display scale), for the UI

    // Moving Torque ramp (StartMovingTorqueRamp): Moving Torque is reached from the torque applied before over a set
    // time, never in one step. Guarded by _torqueLock; start 0 = none; an expired ramp has no effect.
    private const int AUTOPILOT_TORQUE_RAMP_MS = 2000; // when the autopilot engages
    /// <summary>Before the first centering move (a step made the controls jump at startup and on Center Controls).</summary>
    internal int CenteringTorqueRampMs { get; set; } = 3000;
    private long _movingTorqueRampStartTick;
    private double _movingTorqueRampFrom;
    private int _movingTorqueRampMs;

    // Release ramp (StartTorqueReleaseRamp): leaving Moving Torque, the torque falls from the torque applied until then
    // to the normal torque over a set time instead of in one step. Guarded by _torqueLock; start 0 = none.
    private const int OVERRIDE_TORQUE_RELEASE_MS = 300; // after a manual autopilot override
    private const int RETURN_TORQUE_RELEASE_MS = 500;   // when a return to trim ends (autopilot off without override)
    private long _releaseRampStartTick;
    private double _releaseRampFrom;
    private int _releaseRampMs;

    private void Simulator_OnSpeedIasChanged(object? sender, DataRefValueChangedEventArgs e)
    {
        if (_isDisposed) return;

        _axis.AirspeedIas = e.Value;
        RequestAirspeedTorqueUpdate();
    }

    private void Simulator_OnIsStallingChanged(object? sender, DataRefValueChangedEventArgs e) => RefreshStallFeel(connected: true);

    // A lost simulator sends no "shaker stopped", so the stall feel would stay on. It reports the lost connection before
    // it clears its values: IsStalling may still read true then.
    private void Simulator_OnConnectionStateChanged(object? sender, ConnectionStateEventArgs e)
        => RefreshStallFeel(connected: e.State == ConnectionState.Connected);

    private readonly object _stallRefreshLock = new object();

    /// <summary>
    /// The stall feel is held while the stick shaker runs (the 737's Elevator Feel Shift stays on until the angle of attack
    /// is back below the shaker's), ramped in and out. The encoder thread applies the ramp; the updates here also refresh
    /// the torque shown. The simulator's value is read and applied under one lock, so an older value never replaces a newer one.
    /// </summary>
    private void RefreshStallFeel(bool connected)
    {
        if (_isDisposed || _simulator == null) return;

        int rampMs;
        lock (_stallRefreshLock)
            rampMs = _axis.SetStallWarning(connected && _simulator.IsStalling, Environment.TickCount64);
        if (rampMs == 0) return;
        _ = UpdateTorqueAsync();
        _ = Task.Delay(rampMs).ContinueWith(_ => UpdateTorqueAsync());
    }

    private void RequestAirspeedTorqueUpdate()
    {
        int delayMs = 0;

        lock (_airspeedUpdateLock)
        {
            var now = Environment.TickCount64;
            var elapsedMs = _lastAirspeedTorqueUpdateTick == 0
                ? AIRSPEED_TORQUE_THROTTLE_MS
                : now - _lastAirspeedTorqueUpdateTick;

            if (elapsedMs >= AIRSPEED_TORQUE_THROTTLE_MS)
            {
                _lastAirspeedTorqueUpdateTick = now;
            }
            else
            {
                if (_airspeedUpdateScheduled)
                {
                    return;
                }

                _airspeedUpdateScheduled = true;
                delayMs = (int)Math.Max(1, AIRSPEED_TORQUE_THROTTLE_MS - elapsedMs);
            }
        }

        if (delayMs == 0)
        {
            _ = UpdateTorqueAsync();
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs);

                lock (_airspeedUpdateLock)
                {
                    _airspeedUpdateScheduled = false;
                    _lastAirspeedTorqueUpdateTick = Environment.TickCount64;
                }

                await UpdateTorqueAsync();
            }
            catch
            {
                lock (_airspeedUpdateLock)
                {
                    _airspeedUpdateScheduled = false;
                }
            }
        });
    }

    /// <summary>
    /// Starts the Moving Torque ramp (<see cref="ApplyMovingTorqueRamp"/>) from the torque applied now (0 before the
    /// first write) over <paramref name="durationMs"/>. Start it before setting MotorIsMoving.
    /// <paramref name="unlessRunning"/>: keep a ramp that is still running (<see cref="PrepareCentering"/> starts the
    /// centering ramp before <see cref="CenterToSimPositionAsync"/> runs).
    /// </summary>
    private void StartMovingTorqueRamp(int durationMs, bool unlessRunning = false)
    {
        lock (_torqueLock)
        {
            var now = Environment.TickCount64;
            if (unlessRunning && MovingTorqueRampRemainingMs(now) > 0) return;
            var applied = Volatile.Read(ref _appliedTorqueDisplay);
            _movingTorqueRampFrom = double.IsNaN(applied) ? 0.0 : applied;
            _movingTorqueRampMs = durationMs;
            _movingTorqueRampStartTick = Math.Max(1, now);
        }
    }

    // Caller holds _torqueLock.
    private long MovingTorqueRampRemainingMs(long nowTick)
        => _movingTorqueRampStartTick == 0 ? 0 : _movingTorqueRampStartTick + _movingTorqueRampMs - nowTick;

    /// <summary>
    /// Re-applies the torque every 50 ms until the Moving Torque ramp has finished, so it rises smoothly between
    /// encoder readings (and without an encoder). Completes once Moving Torque is applied.
    /// </summary>
    private Task RunMovingTorqueRampAsync(CancellationToken cancellationToken = default)
        => RunTorqueRampAsync(MovingTorqueRampRemainingMs, cancellationToken);

    /// <summary>
    /// Sets Moving Torque to <paramref name="percent"/>, reached from the torque applied now over
    /// <paramref name="durationMs"/> (never in one step); completes once applied. Nothing to do when already applied.
    /// </summary>
    private Task RampMovingTorqueToAsync(double percent, int durationMs, CancellationToken cancellationToken = default)
    {
        _axis.Settings.MovingTorquePercentage = percent;
        if (Math.Abs(AppliedTorqueDisplay - percent) < 0.01) return Task.CompletedTask;
        StartMovingTorqueRamp(durationMs);
        return RunMovingTorqueRampAsync(cancellationToken);
    }

    /// <summary>
    /// Leaves Moving Torque without a step: the torque falls from the torque applied now to the normal torque for the
    /// position over <paramref name="durationMs"/> (<see cref="ApplyReleaseRamp"/>). Clears MotorIsMoving.
    /// </summary>
    internal void ReleaseMovingTorque(int durationMs)
    {
        lock (_torqueLock)
        {
            StartReleaseRamp(durationMs);
            _axis.MotorIsMoving = false;
        }
        _observer?.StateChanged(AxisStateChange.MotorIsMoving);
        _ = Task.Run(() => RunTorqueRampAsync(ReleaseRampRemainingMs));
    }

    /// <summary>How long the torque takes to come back when calibration ends (<see cref="RampTorqueFromApplied"/>).</summary>
    public const int CalibrationExitTorqueRampMs = 1000;

    /// <summary>
    /// The next torque change happens over <paramref name="durationMs"/> from the torque applied now instead of in one
    /// step. Leaving calibration (torque 0): call it before turning calibration mode off, so the encoder thread never
    /// writes the normal torque in one step first (calibration Done jumped to Min Torque, then the moving torque search
    /// ramped from there). A Moving Torque ramp started after it takes over from where this one is.
    /// </summary>
    public void RampTorqueFromApplied(int durationMs)
    {
        lock (_torqueLock) StartReleaseRamp(durationMs);
        _ = Task.Run(() => RunTorqueRampAsync(ReleaseRampRemainingMs));
    }

    // Caller holds _torqueLock.
    private void StartReleaseRamp(int durationMs)
    {
        var applied = Volatile.Read(ref _appliedTorqueDisplay);
        _releaseRampFrom = double.IsNaN(applied) ? 0.0 : applied;
        _releaseRampMs = durationMs;
        _releaseRampStartTick = Math.Max(1, Environment.TickCount64);
    }

    // Caller holds _torqueLock.
    private long ReleaseRampRemainingMs(long nowTick)
        => _releaseRampStartTick == 0 ? 0 : _releaseRampStartTick + _releaseRampMs - nowTick;

    /// <summary>
    /// While a release ramp runs (<see cref="ReleaseMovingTorque"/>), moves linearly from the torque felt before to
    /// <paramref name="torque"/>. Caller holds _torqueLock (ApplyTorque).
    /// </summary>
    private double ApplyReleaseRamp(double torque)
    {
        if (_releaseRampStartTick == 0) return torque;
        var now = Environment.TickCount64;
        if (ReleaseRampRemainingMs(now) <= 0)
        {
            _releaseRampStartTick = 0;
            return torque;
        }
        return TorqueMath.LinearRamp(_releaseRampFrom, torque, _releaseRampStartTick, now, _releaseRampMs);
    }

    /// <summary>
    /// Re-applies the torque every 50 ms until a ramp has finished (<paramref name="remainingMs"/>, read under
    /// _torqueLock), so it changes smoothly between encoder readings (and without an encoder).
    /// </summary>
    private async Task RunTorqueRampAsync(Func<long, long> remainingMs, CancellationToken cancellationToken = default)
    {
        const int RAMP_STEP_MS = 50;
        while (!_isDisposed)
        {
            long remaining;
            lock (_torqueLock) remaining = remainingMs(Environment.TickCount64);
            await UpdateTorqueAsync();
            if (remaining <= 0) return;
            await Task.Delay((int)Math.Min(RAMP_STEP_MS, remaining), cancellationToken);
        }
    }

    /// <summary>
    /// Decides the torque for <paramref name="encoderPosition"/> (one rule set, <see cref="Axis.ComputeTorque"/>)
    /// and writes it to the drive. <see cref="AxisTorqueControl.SetTorqueBoth"/> skips the write when the drive
    /// already holds the value. Runs under the Modbus lock: called directly by the encoder thread after every
    /// read, and by <see cref="UpdateTorqueAsync"/> when the axis state changes between reads.
    /// </summary>
    private void ApplyTorque(double encoderPosition)
    {
        if (_isDisposed) return;

        lock (_torqueLock)
        {
            var result = _axis.ComputeTorque(encoderPosition, Environment.TickCount64);
            var display = result.Mode == TorqueMode.Moving
                ? ApplyMovingTorqueRamp(result.DisplayPercent)
                : ApplyReleaseRamp(result.DisplayPercent);
            Volatile.Write(ref _appliedTorqueDisplay, display);

            if (_torqueControl == null) return;

            // Same value in both registers: the drive applies the forward limit when pushed one way and the
            // backward limit the other way, so the position-based resistance acts in both directions.
            var registerValue = TorqueMath.ToRegisterValue(display);
            try
            {
                _torqueControl.SetTorqueBoth(registerValue, registerValue);
            }
            catch
            {
                // Write failed; the next encoder reading writes again.
            }
        }
    }

    /// <summary>
    /// While a Moving Torque ramp runs (<see cref="StartMovingTorqueRamp"/>: autopilot engaged, centering), moves
    /// linearly from the torque felt before to <paramref name="movingTorque"/>. Caller holds _torqueLock (ApplyTorque).
    /// </summary>
    private double ApplyMovingTorqueRamp(double movingTorque)
        => _movingTorqueRampStartTick == 0
            ? movingTorque
            : TorqueMath.LinearRamp(_movingTorqueRampFrom, movingTorque, _movingTorqueRampStartTick,
                Environment.TickCount64, _movingTorqueRampMs);

    /// <summary>Latest raw encoder reading, or the model position before the first reading (or without an encoder).</summary>
    private double LatestEncoderPosition
    {
        get
        {
            var position = Volatile.Read(ref _latestEncoderPosition);
            return double.IsNaN(position) ? _axis.EncoderPosition : position;
        }
    }

    /// <summary>
    /// Re-applies torque right away after a state change (hydraulics, calibration, moving, trim, airspeed, stall)
    /// instead of waiting for the next encoder reading, then has the UI refresh the torque display.
    /// </summary>
    internal Task UpdateTorqueAsync()
    {
        if (_isDisposed) return Task.CompletedTask;

        return Task.Run(() =>
        {
            try { ApplyTorque(LatestEncoderPosition); }
            catch (Exception ex) { _logger?.Log($"[{_name}] Torque update failed: {ex.Message}"); } // write failures are handled inside

            _observer?.TorqueChanged(AppliedTorqueDisplay);
        });
    }
}
