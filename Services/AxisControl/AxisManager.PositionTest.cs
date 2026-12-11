namespace ACL_SIM_2.Services.AxisControl;

// The setup window's position test: the motor follows the test slider (TargetTracker, like the autopilot loop).
public partial class AxisManager
{
    private const int POSITION_TEST_LOOP_INTERVAL_MS = 100;
    private CancellationTokenSource? _positionTestCts;

    /// <summary>
    /// Starts the position test: suspends the autopilot tracking loop (it cannot restart until
    /// <see cref="StopPositionTest"/>), switches to PI and the configured centering speed (the motor must move even
    /// without hydraulic power), and moves the motor toward <paramref name="getTargetPercent"/> (-100..+100 %), read
    /// every 100 ms.
    /// </summary>
    public void StartPositionTest(Func<double> getTargetPercent)
    {
        ArgumentNullException.ThrowIfNull(getTargetPercent);
        if (_isDisposed) return;

        _isPositionTestActive = true;
        StopAutopilotTrackingLoop();
        RequestSpeedLoopUpdate(); // PI for the test moves
        ApplyCenteringSpeed();

        CancelPositionTestLoop();
        var cts = new CancellationTokenSource();
        _positionTestCts = cts;
        _ = Task.Run(() => RunPositionTestLoopAsync(getTargetPercent, cts.Token));
    }

    /// <summary>
    /// Ends the position test: stops the loop and the motor, and lets the autopilot loop start again on the next
    /// ProSim autopilot-on event. Back to the speed loop mode and centering speed the axis needs now.
    /// </summary>
    public void StopPositionTest()
    {
        CancelPositionTestLoop(); // the loop stops the motor when it exits, after any move it was sending
        _isPositionTestActive = false;
        RequestSpeedLoopUpdate();
        ApplyCenteringSpeed(); // back to 0 if Pitch / Rudder have no hydraulic power
    }

    private void CancelPositionTestLoop()
    {
        var cts = Interlocked.Exchange(ref _positionTestCts, null);
        if (cts == null) return;
        cts.Cancel();
        cts.Dispose();
    }

    private async Task RunPositionTestLoopAsync(Func<double> getTargetPercent, CancellationToken token)
    {
        var tracker = new TargetTracker(_axisMovement);
        try
        {
            while (!token.IsCancellationRequested && !_isDisposed)
            {
                try
                {
                    tracker.Step(getTargetPercent(), _axis.Settings.MinMotorCommandIntervalMs);
                }
                catch (Exception ex)
                {
                    _logger?.Log($"[{_name}] Position test move failed: {ex.Message}");
                }
                await Task.Delay(POSITION_TEST_LOOP_INTERVAL_MS, token);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            try { _axisMovement.Stop(); }
            catch (Exception ex) { _logger?.Log($"[{_name}] Stopping the motor after the position test failed: {ex.Message}"); }
        }
    }
}
