namespace ACL_SIM_2.ViewModels;

// The position test (the motor follows the test slider, AxisManager.StartPositionTest) and the hydraulics test.
public partial class AxisSetupViewModel
{
    /// <summary>Time the motor gets to move before the position test checks that the encoder changed.</summary>
    private const int VerificationDelayMs = 3000;

    private bool _isPositionTestEnabled;
    private bool _isHydraulicTestEnabled;
    private double _targetPosition;
    private double _testStartEncoder;
    private CancellationTokenSource? _verificationCts;

    public bool IsPositionTestEnabled
    {
        get => _isPositionTestEnabled;
        set
        {
            if (!SetProperty(ref _isPositionTestEnabled, value)) return;

            // Moving Torque while the test runs
            _axisVm.Underlying.MotorIsMoving = value;
            _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.MotorIsMoving));
            _axisVm.Underlying.RecalculateTorqueTarget();
            _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.EncoderPosition));

            if (value)
            {
                if (CurrentManager == null)
                {
                    _logger?.Log($"[{AxisName}] Position test: the axis is not connected (it must be enabled, with a valid RS485 IP)");
                    ShowToastNotification("⚠ Cannot test position control. Axis must be enabled with valid RS485 IP.");
                    return;
                }

                // The autopilot loop is suspended so it cannot fight the slider; the configured centering speed lets
                // the motor move even with hydraulics off.
                CurrentManager.StartPositionTest(() => Volatile.Read(ref _targetPosition));
                ShowToastNotification("↯ Position test active – motor connected");

                if (Math.Abs(_targetPosition) > 0.01)
                    StartAutomaticVerification();
            }
            else
            {
                CurrentManager?.StopPositionTest(); // stops the motor; back to the hydraulics-correct centering speed
                _verificationCts?.Cancel();
                TargetPosition = 0.0; // for next time
            }
        }
    }

    /// <summary>Position test target, -100..+100 %: the motor follows it while the test runs.</summary>
    public double TargetPosition
    {
        get => _targetPosition;
        set
        {
            if (Math.Abs(_targetPosition - value) < 0.01) return;
            Volatile.Write(ref _targetPosition, value);
            OnPropertyChanged();

            if (IsPositionTestEnabled && Math.Abs(_targetPosition) > 0.01)
                StartAutomaticVerification();
        }
    }

    public bool IsHydraulicTestEnabled
    {
        get => _isHydraulicTestEnabled;
        set
        {
            if (!SetProperty(ref _isHydraulicTestEnabled, value)) return;

            // The axis behaves as without hydraulic power while the test runs: the torque blends to Hydraulic Off
            // Torque and Pitch / Rudder stop self-centering. Off again: back to what ProSim reports.
            if (CurrentManager != null)
                CurrentManager.SetHydraulicsTest(value);
            else
                _axisVm.Underlying.SetHydraulicPower(value ? 0.0 : 1.0, Environment.TickCount64, immediate: true); // no drive to protect

            _axisVm.Underlying.RecalculateTorqueTarget();
            _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.HydraulicsOn));
        }
    }

    /// <summary>After a new target, warns when the encoder did not move at all (Moving Torque may be too low).</summary>
    private async void StartAutomaticVerification()
    {
        _verificationCts?.Cancel();
        _verificationCts = new CancellationTokenSource();
        var token = _verificationCts.Token;

        _testStartEncoder = _axisVm.EncoderPosition;

        try
        {
            await Task.Delay(VerificationDelayMs, token);

            if (IsPositionTestEnabled && !token.IsCancellationRequested &&
                Math.Abs(_axisVm.EncoderPosition - _testStartEncoder) < 1e-3)
            {
                ShowToastNotification("⚠ Encoder did not change. The moving torque may be too low.");
            }
        }
        catch (TaskCanceledException)
        {
            // A new target or the end of the test
        }
        catch (Exception ex)
        {
            // async void: an exception here would crash the app.
            _logger?.Log($"[{AxisName}] Position test verification failed: {ex.Message}");
        }
    }
}
