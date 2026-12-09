using System.Diagnostics;
using ACL_SIM_2.Services.Infrastructure;

namespace ACL_SIM_2.Services.AxisControl
{
    // Center Controls: PrepareCentering, CenterToProSimPositionAsync (CenteringController) and the saved gain.
    public partial class AxisManager
    {
        /// <summary>
        /// Pre-activates the centering state before the async centering task begins executing.
        /// Sets <c>_isCenteringActive</c> to <c>true</c> and immediately sends the configured centering speed
        /// (<see cref="ApplyCenteringSpeed"/>), so that a hydraulics-off event arriving in the small window between
        /// <see cref="CenterAllControls"/> setup and the task start cannot set the speed to 0.
        /// </summary>
        public void PrepareCentering()
        {
            StartMovingTorqueRamp(CenteringTorqueRampMs); // before the caller sets MotorIsMoving (Moving Torque)
            _isCenteringActive = true;
            RequestSpeedLoopUpdate(); // PI for positioning
            ApplyCenteringSpeed();
        }

        /// <summary>
        /// Centers the axis so ProSim reads it at 512 (Center Controls), using <see cref="CenteringController"/>:
        /// smooth approach, a slow two-direction sweep through center with a line fit (cancels ProSim lag and
        /// backlash), then park at the computed center. The learned encoder-per-ProSim gain is saved so the next
        /// centering skips the direction probe.
        /// </summary>
        /// <param name="getProSimValue">Function to get the current ProSim axis value (0-1024 range, 512 = center)</param>
        /// <param name="log">Action to log status messages</param>
        /// <param name="cancellationToken">Token to cancel centering early</param>
        /// <returns>True when a center was found and applied; false when centering failed or was cancelled.</returns>
        public async Task<bool> CenterToProSimPositionAsync(Func<double> getProSimValue, Action<string> log, CancellationToken cancellationToken = default)
        {
            if (_isDisposed)
            {
                log($"[{_name}] ERROR: AxisManager is disposed");
                return false;
            }

            var settings = _axisVm.Underlying.Settings;
            var magnitude = CenteringController.EstimateGainMagnitude(settings);
            var savedGain = CenteringController.UsableSavedGain(settings, magnitude);
            log($"[{_name}] Centering started - EncoderCenterOffset = {_axisVm.Underlying.EncoderCenterOffset:F2}" +
                (savedGain != 0 ? $", saved gain {savedGain:F3}" : settings.CenteringGain != 0 ? ", saved gain ignored (Motor Reversed changed or out of range)" : ""));

            StartMovingTorqueRamp(CenteringTorqueRampMs, unlessRunning: true);
            _isCenteringActive = true;
            ApplyCenteringSpeed(); // the configured speed while centering, even without hydraulic power
            // PI before the first centering move (centering needs the integral to land exactly).
            await Task.Run(UpdateSpeedLoopMode);

            var stopwatch = Stopwatch.StartNew();
            try
            {
                // Raise the torque gradually before the first move: a step to Moving Torque made the controls jump.
                await RunMovingTorqueRampAsync(cancellationToken);
                log($"[{_name}] Torque raised to {AppliedTorqueDisplay:F0}% over {CenteringTorqueRampMs} ms (waited {stopwatch.ElapsedMilliseconds} ms)");

                var options = CenteringOptions.ForAxis(settings);
                log($"[{_name}] Approach cruise speed {options.ApproachMaxRpm} RPM (Motor Max Speed)");
                var controller = new CenteringController(_axisMovement, getProSimValue, options, log: m => log($"[{_name}] {m}"));
                // Run entirely on the thread pool: every step does blocking Modbus I/O (and sleeps), which must not
                // run on the UI thread.
                var result = await Task.Run(() => controller.RunAsync(magnitude, savedGain, cancellationToken));

                log($"[{_name}] Centering {result.Outcome} in {stopwatch.ElapsedMilliseconds} ms: center={result.CenterEncoder:F1}, " +
                    $"ProSim={result.FinalProSim:F1}, gain={result.Gain:F3}, moves={result.Moves} ({result.Detail})");

                if (!result.Succeeded)
                    return false;

                var center = result.CenterEncoder;
                _trimBaseCenterOffset = center;
                _axisVm.Underlying.ResetTrimAssist();
                _centeringPerformed = true;
                _axisVm.Underlying.EncoderCenterOffsetAtHome = center;
                ApplyRuntimeCenterOffset(center);

                SaveCenteringGain(result.Gain, log);

                if (_lastRawTrimValue != 0.0)
                    ScheduleTrimMove(ScaleTrimToPercent(_lastRawTrimValue));

                return true;
            }
            catch (Exception ex)
            {
                log($"[{_name}] Error: {ex.Message}");
                return false;
            }
            finally
            {
                _isCenteringActive = false;
                RequestSpeedLoopUpdate(); // P only again once centered
                ApplyCenteringSpeed();    // back to 0 if Pitch / Rudder have no hydraulic power
            }
        }

        /// <summary>
        /// Stores the learned centering gain in memory and in the axis settings file. Only the gain fields are
        /// written to the file, so unsaved edits in an open Axis Setup window are not persisted by this.
        /// </summary>
        private void SaveCenteringGain(double gain, Action<string> log)
        {
            if (gain == 0 || double.IsNaN(gain) || double.IsInfinity(gain)) return;

            var settings = _axisVm.Underlying.Settings;
            settings.CenteringGain = gain;
            settings.CenteringGainReversedMotor = settings.ReversedMotor;

            if (_settingsService == null) return; // in memory only
            try
            {
                var onDisk = _settingsService.LoadAxisSettings(_name);
                if (onDisk == null) return;
                onDisk.CenteringGain = gain;
                onDisk.CenteringGainReversedMotor = settings.ReversedMotor;
                _settingsService.SaveAxisSettings(_name, onDisk);
            }
            catch (Exception ex)
            {
                log($"[{_name}] Could not save centering gain: {ex.Message}");
            }
        }
    }
}
