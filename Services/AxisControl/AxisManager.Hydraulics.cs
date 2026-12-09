using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Diagnostics;
using ACL_SIM_2.Services.Simulator;
using ACL_SIM_2.ViewModels;

namespace ACL_SIM_2.Services.AxisControl
{
    // Hydraulics (HYDRAULICS.md): the ramped power level, powered / unpowered changes and the centering speed (Pn051).
    public partial class AxisManager
    {
        // Hydraulics (HYDRAULICS.md): per-axis power from the ProSim pressures and switches (HydraulicsMath).
        private readonly object _hydraulicsLock = new object();
        private volatile bool _hydraulicTestActive;      // setup window "Test Hydraulics Off": no power whatever ProSim says
        private volatile bool _returnSkippedUnpowered;   // a return to trim was skipped while the control could not self-center

        /// <summary>How long a hydraulic power change is traced (the level ramp takes up to ~5 s, then the control settles).</summary>
        private const int HYDRAULICS_TRACE_MS = 12_000;

        /// <summary>
        /// True while the control does not self-center: Pitch or Rudder without hydraulic power
        /// (<see cref="HydraulicsMath.StopsSelfCenteringWhenUnpowered"/>), except while centering or the position test
        /// need the motor to move.
        /// </summary>
        private bool SelfCenteringStopped
            => HydraulicsMath.StopsSelfCenteringWhenUnpowered(_name) && !_axisVm.Underlying.HydraulicsOn
               && !_isCenteringActive && !_isPositionTestActive;

        // Pitch / Rudder after the hydraulic power came back: the centering speed rises with the power level
        // (HydraulicsMath.CenteringSpeedFraction) and never goes down again until the power is full (or lost again).
        // Guarded by _centeringSpeedLock with _lastCenteringSpeed.
        private readonly object _centeringSpeedLock = new object();
        private bool _centeringSpeedRising;
        private double _centeringSpeedFraction;
        private int _lastCenteringSpeed = -1;       // last value sent to the drive (-1: unknown, write again)
        private int _lastTracedCenteringSpeed = -1; // last value noted in the trace
        // The last centering speed write did not reach the drive (failed or disconnected): the speed loop poll applies it
        // again (RetryCenteringSpeedIfPending). Without it a lost write of 0 when the power went off was never repeated.
        private volatile bool _centeringSpeedWritePending;

        /// <summary>
        /// Writes the centering speed the axis needs now: 0 while <see cref="SelfCenteringStopped"/> (the drive's speed
        /// limit, Pn051, is then 0, so the control stays where the pilot leaves it instead of returning to center);
        /// while the speed rises after power came back (<see cref="_centeringSpeedRising"/>), the configured speed scaled
        /// by the power level, at least 1 r/min so the control still centers; otherwise the configured Self Centering
        /// Speed. <paramref name="onlyIfChanged"/>: skip the write when the drive already has that value (the hydraulic
        /// follow loop, every 50 ms).
        /// </summary>
        public void ApplyCenteringSpeed(bool onlyIfChanged = false)
        {
            var configured = AxisSettings.ConvertCenteringSpeedToActual(_axisVm.Underlying.Settings.SelfCenteringSpeed);
            int speed;
            lock (_centeringSpeedLock)
            {
                if (SelfCenteringStopped)
                    speed = 0;
                else if (_centeringSpeedRising && !_isCenteringActive && !_isPositionTestActive)
                {
                    _centeringSpeedFraction = Math.Max(_centeringSpeedFraction,
                        HydraulicsMath.CenteringSpeedFraction(_axisVm.Underlying.HydraulicPowerLevel(Environment.TickCount64)));
                    if (_centeringSpeedFraction >= 1.0) _centeringSpeedRising = false;
                    speed = Math.Min(configured, Math.Max(1, (int)Math.Round(configured * _centeringSpeedFraction)));
                }
                else
                    speed = configured;

                if (onlyIfChanged && speed == _lastCenteringSpeed) return;
                if (speed != _lastTracedCenteringSpeed) // not on every retry: no encoder readings prune the trace while disconnected
                    _trimTrace?.AddEvent(TrimTraceRecorder.Now, $"Centering speed (Pn051) {speed} r/min (configured {configured})");
                _lastTracedCenteringSpeed = speed;
                _lastCenteringSpeed = speed;
            }

            var wasPending = _centeringSpeedWritePending;
            if (SendCenteringSpeed(speed, logFailure: !wasPending))
            {
                _centeringSpeedWritePending = false;
                return;
            }

            // Not on the drive: forget it, so the next call (onlyIfChanged or not) writes again, and retry from the poll.
            lock (_centeringSpeedLock)
            {
                if (_lastCenteringSpeed == speed) _lastCenteringSpeed = -1;
            }
            _centeringSpeedWritePending = true;
        }

        /// <summary>Speed loop poll (every 100 ms): writes the centering speed needed now if the last write did not reach the drive.</summary>
        private void RetryCenteringSpeedIfPending()
        {
            if (_centeringSpeedWritePending && !_isDisposed) ApplyCenteringSpeed();
        }

        private bool CenteringSpeedRising { get { lock (_centeringSpeedLock) return _centeringSpeedRising; } }

        /// <summary>Pitch / Rudder: the power came back (start the centering speed from 0) or went away (no rise pending).</summary>
        private void SetCenteringSpeedRising(bool rising)
        {
            if (!HydraulicsMath.StopsSelfCenteringWhenUnpowered(_name)) return;
            lock (_centeringSpeedLock)
            {
                _centeringSpeedRising = rising;
                _centeringSpeedFraction = 0.0;
            }
        }

        private void ProSimManager_OnHydraulicsChanged(object? sender, DataRefValueChangedEventArgs e) => RefreshHydraulics();

        /// <summary>
        /// Setup window "Test Hydraulics Off": the axis behaves as without hydraulic power (torque blends to Hydraulic
        /// Off Torque; Pitch and Rudder stop self-centering) until it is turned off again.
        /// </summary>
        public void SetHydraulicsTest(bool active)
        {
            _hydraulicTestActive = active;
            RefreshHydraulics();
        }

        /// <summary>
        /// Works out the hydraulic power reaching this axis's control from the ProSim values (HydraulicsMath) and starts
        /// the level toward it at the speed of the lower display's gauge (ProSim's own value moves much faster). The
        /// torque follows the level on every encoder reading; <see cref="FollowHydraulicRamp"/> switches the axis between
        /// powered and unpowered when the level crosses the edge. Ignored in calibration mode.
        /// </summary>
        public void RefreshHydraulics()
        {
            if (_isDisposed) return;
            var axis = _axisVm.Underlying;
            var readings = _proSimManager?.Hydraulics ?? default;
            var target = _hydraulicTestActive ? 0.0 : HydraulicsMath.TargetLevel(_name, readings);

            lock (_hydraulicsLock)
            {
                if (axis.CalibrationMode) return;
                // Pressure moves by a few psi all the time: only a real change restarts the ramp.
                var current = axis.HydraulicPowerTarget;
                if (current == target || (Math.Abs(current - target) < 0.02 && target > 0.0 && target < 1.0)) return;
                axis.SetHydraulicPower(target, Environment.TickCount64);
            }

            // The ramp starts from the level already applied, so the torque does not change now; the encoder thread carries
            // it on with every reading. Without an encoder nothing else would.
            if (_axisEncoder == null) _ = UpdateTorqueAsync();
            FollowHydraulicRamp();
        }

        private int _hydraulicFollowRunning;

        /// <summary>
        /// While the hydraulic level ramps, checks every 50 ms whether the axis changes between powered and unpowered
        /// (<see cref="Axis.UpdateHydraulicsOn"/>) and, for Pitch / Rudder after the power came back, raises the centering
        /// speed with the level. One loop
        /// per axis; it ends with the ramp.
        /// </summary>
        private void FollowHydraulicRamp()
        {
            if (Interlocked.Exchange(ref _hydraulicFollowRunning, 1) == 1) return;
            var axis = _axisVm.Underlying;
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!_isDisposed)
                    {
                        var now = Environment.TickCount64;
                        UpdateHydraulicState(now);
                        if (CenteringSpeedRising) // only Pitch / Rudder (SetCenteringSpeedRising)
                            ApplyCenteringSpeed(onlyIfChanged: true); // rises with the level (CenteringSpeedFraction)
                        if (axis.HydraulicRampDone(now)) break;
                        await Task.Delay(50).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    _logger?.Log($"[{_name}] Hydraulics follow error: {ex.Message}");
                }
                finally
                {
                    Volatile.Write(ref _hydraulicFollowRunning, 0);
                }
                // A new target set just as the loop ended: follow that one too.
                if (!_isDisposed && !axis.HydraulicRampDone(Environment.TickCount64)) FollowHydraulicRamp();
            });
        }

        /// <summary>
        /// Applies a change between powered and unpowered: the status dot, the centering speed (Pitch, Rudder), the
        /// speed loop, and on power back the return to trim or the trim catch-up.
        /// </summary>
        private void UpdateHydraulicState(long nowTick)
        {
            var axis = _axisVm.Underlying;
            bool isOn;
            lock (_hydraulicsLock)
            {
                if (!axis.UpdateHydraulicsOn(nowTick)) return;
                isOn = axis.HydraulicsOn;
            }

            var readings = _proSimManager?.Hydraulics ?? default;
            var indicatedPsi = HydraulicsMath.IndicatedPsi(axis.HydraulicPowerLevel(nowTick));
            var stateMessage = $"Hydraulics {(isOn ? "ON" : "OFF")}" + (_hydraulicTestActive ? " (test)" :
                readings.HasPressures
                    ? $" (indicated {indicatedPsi:F0} psi; ProSim supply {HydraulicsMath.SupplyPressure(_name, readings):F0} psi: A {readings.PressureA:F0}, B {readings.PressureB:F0}, " +
                      $"FLT CTRL A/B {readings.FltControlA}/{readings.FltControlB}, STBY RUD {(readings.StandbyRudderOn ? "on" : "off")}" +
                      $"{(readings.StandbyLowPressure ? " low press" : "")}, NWS {(readings.NoseWheelSteeringAlternate ? "ALT" : "NORM")})"
                    : "");
            // Trace the control through the change (the speed loop switch, the return to center or trim, the drive's effort).
            _trimTrace?.Hold(TrimTraceRecorder.Now, TrimTraceRecorder.Now + HYDRAULICS_TRACE_MS, "hydraulics");
            TraceLog(stateMessage);

            // BeginInvoke: never block on the UI.
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.HydraulicsOn)));

            SetCenteringSpeedRising(isOn); // Pitch, Rudder: back on, the centering speed rises from 0 with the pressure
            ApplyCenteringSpeed();         // Pitch, Rudder: 0 without power (the control stays where it is left)
            RequestSpeedLoopUpdate(); // PI while unpowered, P only again when powered

            if (isOn)
            {
                if (_returnSkippedUnpowered && !axis.AutopilotOn)
                {
                    // The autopilot let go while the control could not self-center: center it now that it can.
                    _returnSkippedUnpowered = false;
                    StartReturnToCenter(fromOverride: false);
                }
                else if (_centeringPerformed && TrimMath.HasTrim(_name))
                {
                    // Trim was ignored without power: catch up with the current ProSim trim.
                    ScheduleTrimMove(ScaleTrimToPercent(_lastRawTrimValue));
                }
            }
        }

        /// <summary>
        /// Sends a centering speed value to the motor via Modbus register 51.
        /// </summary>
        /// <param name="speed">Speed value (0-3000)</param>
        /// <returns>False when the value did not reach the drive (write failed or drive disconnected).</returns>
        private bool SendCenteringSpeed(int speed, bool logFailure = true)
        {
            if (_isDisposed || _torqueControl == null) return true; // no drive: nothing to write
            try
            {
                return _torqueControl.SetCenteringSpeed(speed);
            }
            catch (Exception ex)
            {
                // Logged once per run of failures: the poll retries every 100 ms.
                if (logFailure)
                    _logger?.Log($"[{_name}] Could not write the centering speed (Pn051 = {speed}) to the drive, retrying: {ex.Message}");
                return false;
            }
        }
    }
}
