namespace ACL_SIM_2.Services.AxisControl;

// Speed loop mode (SpeedLoopController): what decides it here, the 100 ms poll and the updates at transitions.
public partial class AxisManager
{
    // Every axis with a drive (encoder): applied right away at the transitions that change who owns the motor
    // (RequestSpeedLoopUpdate) and checked every SPEED_LOOP_POLL_MS for any other change (e.g. a reconnect).
    private CancellationTokenSource? _speedLoopCts;
    private SpeedLoopController? _speedLoop;
    private const int SPEED_LOOP_POLL_MS = 100;
    private const int SPEED_LOOP_WATCH_POLL_MS = 50; // while watching for a push left after an override

    /// <summary>
    /// Keeps the speed loop mode up to date (<see cref="UpdateSpeedLoopMode"/>) for changes that do not request it
    /// themselves (e.g. a drive reconnect, the setup window's hydraulics test), and retries a centering speed write
    /// that did not reach the drive. Writes to the drive only on a change.
    /// </summary>
    private async Task RunSpeedLoopModeLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !_isDisposed)
        {
            try { await Task.Delay(_speedLoop?.IsWatchingForPush == true ? SPEED_LOOP_WATCH_POLL_MS : SPEED_LOOP_POLL_MS, ct); }
            catch (OperationCanceledException) { break; }

            try { UpdateSpeedLoopMode(); }
            catch (Exception ex) { _logger?.Log($"[{_name}] Speed loop update failed: {ex.Message}"); }

            try { RetryCenteringSpeedIfPending(); }
            catch (Exception ex) { _logger?.Log($"[{_name}] Centering speed retry failed: {ex.Message}"); }
        }
    }

    /// <summary>P only wanted now (<see cref="SpeedLoopController.WantsProportional"/>) from this axis's state.</summary>
    private bool WantsProportionalSpeedLoop()
    {
        // After a manual override that cleared the stored push the pilot flies the control: P only right away, although the
        // return still runs and the simulator may not have reported the autopilot off yet.
        var flying = _overrideReleased && _overridePushCleared;
        return SpeedLoopController.WantsProportional(_centeringPerformed, _isCenteringActive, _isPositionTestActive,
            _isReturningToCenter && !flying, _axis.AutopilotOn && !flying, _axis.MotorIsMoving, _axis.IsTrimming, _axis.HydraulicsOn);
    }

    /// <summary>Writes the speed loop mode to the drive when it changed (<see cref="SpeedLoopController.Update"/>).</summary>
    private void UpdateSpeedLoopMode()
    {
        if (_speedLoop == null || _isDisposed) return; // axes with a drive only
        _speedLoop.Update();
    }

    /// <summary>A transition that changes who owns the motor: switch the speed loop now instead of at the next poll.</summary>
    private void RequestSpeedLoopUpdate()
    {
        if (_speedLoop == null) return;
        _ = Task.Run(() =>
        {
            try { UpdateSpeedLoopMode(); }
            catch (Exception ex) { _logger?.Log($"[{_name}] Speed loop update failed: {ex.Message}"); }
        });
    }

    /// <summary>
    /// One read of the drive's torque (Dn02, raw signed %) and position deviation (Dn03) in app sign (command minus
    /// control, like <see cref="AxisMovement.ReadPosition"/>). False without a drive or when the read failed.
    /// </summary>
    private bool TryReadDriveMonitors(out int driveTorque, out int deviation)
    {
        deviation = 0;
        driveTorque = 0;
        if (_torqueControl == null || !_torqueControl.TryReadDriveTorqueAndDeviation(out driveTorque, out var raw)) return false;
        deviation = _axis.Settings.ReversedMotor ? -raw : raw;
        return true;
    }

    /// <summary>This axis's drive as <see cref="SpeedLoopController"/> sees it.</summary>
    private sealed class SpeedLoopDrive(AxisManager manager) : ISpeedLoopDrive
    {
        public bool IsAvailable => manager._axisMovement.IsAvailable;
        public bool SetProportionalControl(bool proportionalOnly) => manager._axisMovement.SetProportionalControl(proportionalOnly);
        public bool SetServoEnabled(bool enabled) => manager._axisMovement.SetServoEnabled(enabled);
        public bool HasMonitors => manager._torqueControl != null;
        public bool TryReadMonitors(out int driveTorque, out int deviation) => manager.TryReadDriveMonitors(out driveTorque, out deviation);
    }
}
