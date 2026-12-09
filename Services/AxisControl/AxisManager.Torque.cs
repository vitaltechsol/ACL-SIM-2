using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Hardware;
using ACL_SIM_2.Services.Simulator;
using ACL_SIM_2.ViewModels;

namespace ACL_SIM_2.Services.AxisControl
{
    // Torque: ApplyTorque on the encoder thread, the Moving Torque ramp, airspeed and stall refreshes.
    public partial class AxisManager
    {
        private const int AIRSPEED_TORQUE_THROTTLE_MS = 50;
        private readonly object _airspeedUpdateLock = new object();
        private long _lastAirspeedTorqueUpdateTick;
        private bool _airspeedUpdateScheduled;
        private const int STALL_TORQUE_DURATION_MS = 2000;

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

        private void ProSimManager_OnSpeedIasChanged(object? sender, DataRefValueChangedEventArgs e)
        {
            if (_isDisposed) return;

            _axisVm.Underlying.AirspeedIas = e.Value;
            RequestAirspeedTorqueUpdate();
        }

        private void ProSimManager_OnIsStallingChanged(object? sender, DataRefValueChangedEventArgs e)
        {
            if (_isDisposed) return;

            var isStalling = e.Value != 0;
            if (!isStalling) return;

            _axisVm.Underlying.ActivateStallTorque(Environment.TickCount64 + STALL_TORQUE_DURATION_MS);
            _ = UpdateTorqueAsync();
            _ = Task.Delay(STALL_TORQUE_DURATION_MS).ContinueWith(_ => UpdateTorqueAsync());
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
        /// centering ramp before <see cref="CenterToProSimPositionAsync"/> runs).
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
        private async Task RunMovingTorqueRampAsync(CancellationToken cancellationToken = default)
        {
            const int RAMP_STEP_MS = 50;
            while (!_isDisposed)
            {
                long remaining;
                lock (_torqueLock) remaining = MovingTorqueRampRemainingMs(Environment.TickCount64);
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
                var result = _axisVm.Underlying.ComputeTorque(encoderPosition, Environment.TickCount64);
                var display = result.Mode == TorqueMode.Moving
                    ? ApplyMovingTorqueRamp(result.DisplayPercent)
                    : result.DisplayPercent;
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

        /// <summary>Latest raw encoder reading, or the view-model position before the first reading (or without an encoder).</summary>
        private double LatestEncoderPosition
        {
            get
            {
                var position = Volatile.Read(ref _latestEncoderPosition);
                return double.IsNaN(position) ? _axisVm.EncoderPosition : position;
            }
        }

        /// <summary>UI thread: shows the torque last applied to the drive.</summary>
        private void PublishTorqueDisplay()
        {
            var display = Volatile.Read(ref _appliedTorqueDisplay);
            if (!double.IsNaN(display))
                _axisVm.CurrentTorque = display; // raises PropertyChanged only when the value changed
        }

        /// <summary>
        /// Re-applies torque right away after a state change (hydraulics, calibration, moving, trim, airspeed, stall)
        /// instead of waiting for the next encoder reading, then refreshes the torque display on the UI thread.
        /// </summary>
        internal Task UpdateTorqueAsync()
        {
            if (_isDisposed) return Task.CompletedTask;

            return Task.Run(() =>
            {
                try { ApplyTorque(LatestEncoderPosition); }
                catch (Exception ex) { _logger?.Log($"[{_name}] Torque update failed: {ex.Message}"); } // write failures are handled inside

                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    _axisVm.Underlying.RecalculateTorqueTarget();
                    PublishTorqueDisplay();
                    _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.AirspeedAdditionalTorqueAppliedPercent));
                    _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.Torque));
                    _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.TorqueNormalized));
                    _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.IsActive));
                });
            });
        }
    }
}
