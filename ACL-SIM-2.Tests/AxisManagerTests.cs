using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Hardware;

namespace ACL_SIM_2.Tests;

/// <summary>
/// Unit tests for <see cref="AxisManager"/>.
/// All tests use null Modbus / ProSim dependencies so no hardware is required.
/// The <see cref="AxisTorqueControl"/> and movement commands are silently skipped
/// when the ModbusClient is null, so state-oriented behavior can still be verified.
/// </summary>
public class AxisManagerTests : IDisposable
{
    private readonly Axis _axis;
    private readonly AxisManager _manager;

    public AxisManagerTests()
    {
        var settings = new AxisSettings
        {
            FullLeftPosition = -2000,
            FullRightPosition = 2000,
            SelfCenteringSpeed = 50,
            MotorResponse = 10,
            RS485Ip = "" // empty so no torque control is created
        };
        var axis = new Axis("Pitch", settings);
        _axis = axis;
        _manager = new AxisManager("Pitch", _axis, observer: null, modbusClient: null, modbusLock: null,
                                   simulator: null, logger: null);
    }

    public void Dispose()
    {
        try { _manager.Dispose(); } catch { }
    }

    // ------------------------------------------------------------------
    // Send position to simulator: Center Controls on the left hard stop
    // ------------------------------------------------------------------

    [Theory]
    [InlineData(true)]  // on its left hard stop
    [InlineData(false)] // against the simulator
    public async Task CenterAsync_NotCalibrated_IsRefused_AndLeavesCentering(bool sendsPosition)
    {
        _axis.Settings.SendPositionToSimulator = sendsPosition;
        _axis.Settings.Calibrated = false; // a new system before its first calibration
        _manager.PrepareCentering();
        var log = new List<string>();

        Assert.False(await _manager.CenterAsync(() => 512.0, log.Add));

        Assert.Contains(log, m => m.Contains("axis is not calibrated"));
        Assert.False(_manager.IsCentered);
        Assert.False(_manager.IsCenteringActive);
    }

    [Fact]
    public async Task CenterAsync_SendingItsOwnPosition_WithoutCalibratedTravel_DoesNotCenter()
    {
        _axis.Settings.SendPositionToSimulator = true;
        _axis.Settings.FullLeftPosition = 0; // never calibrated: no left stop distance to take the center from
        var log = new List<string>();

        Assert.False(await _manager.CenterAsync(() => 512.0, log.Add));

        Assert.Contains(log, m => m.Contains("axis is not calibrated"));
        Assert.False(_manager.IsCentered);
    }

    [Fact]
    public async Task MeasureMotorStops_Failed_KeepsTheCenterSet_ButNotTheStops()
    {
        // Calibration Done with Set Center, on an axis that sends its own position; no drive here, so no stop is found,
        // but the center is known from Set Center.
        _axis.Settings.SendPositionToSimulator = true;
        _axis.EncoderCenterOffset = 1234;
        _manager.CenteringTorqueRampMs = 0;
        var log = new List<string>();

        Assert.False(await _manager.MeasureMotorStopsAsync(log.Add));

        Assert.True(_manager.IsCentered);
        Assert.Equal(1234, _axis.EncoderCenterOffset);
        Assert.False(_axis.Settings.MotorStopsMeasured);
        Assert.False(_manager.IsCenteringActive);
        Assert.Contains(log, m => m.Contains("Stops NOT measured"));
    }

    [Fact]
    public async Task Centered_IsInTheModelForTheUi_AndANewConnectionStartsWithout()
    {
        // The main window flags an axis NOT CENTERED until a centering finds its center.
        _axis.Settings.SendPositionToSimulator = true;
        _axis.EncoderCenterOffset = 1234;
        _manager.CenteringTorqueRampMs = 0;
        Assert.False(_axis.Centered);

        await _manager.MeasureMotorStopsAsync(_ => { }); // applies the center set at calibration

        Assert.True(_axis.Centered);
        using var reconnected = new AxisManager("Pitch", _axis, observer: null, modbusClient: null, modbusLock: null,
            simulator: null, logger: null);
        Assert.False(_axis.Centered);
    }

    [Fact]
    public void NeedsCentering_FlagsAnEnabledAxisUntilCentered_SaysNotCalibratedWhenCenterAllWouldSkipIt()
    {
        var vm = new ACL_SIM_2.ViewModels.AxisViewModel(_axis) { Enabled = true };
        Assert.True(vm.NeedsCentering);
        Assert.Equal("NOT CENTERED", vm.CenteringStatusText);

        _axis.Settings.Calibrated = false;
        Assert.Equal("NOT CALIBRATED", vm.CenteringStatusText);

        vm.IsCentering = true;
        Assert.False(vm.NeedsCentering); // the centering banner shows instead
        vm.IsCentering = false;
        _axis.Centered = true;
        Assert.False(vm.NeedsCentering);
        _axis.Centered = false;
        vm.Enabled = false;
        Assert.False(vm.NeedsCentering);
    }

    [Fact]
    public async Task FindMovingTorque_NotFound_KeepsTheMovingTorqueSetBefore()
    {
        // No drive here, so no torque moves the control: the Moving Torque set before stays, and centering ends.
        _axis.Settings.MovingTorquePercentage = 37;
        _manager.CenteringTorqueRampMs = 0;
        var log = new List<string>();

        Assert.False(await _manager.FindMovingTorqueAsync(log.Add));

        Assert.Equal(37, _axis.Settings.MovingTorquePercentage);
        Assert.False(_manager.IsCenteringActive);
        Assert.Contains(log, m => m.Contains("Moving torque NOT found"));
    }

    [Fact]
    public async Task FindMovingTorque_RampsStraightToTheFirstTorqueTried_NotToTheOldMovingTorque()
    {
        // The torque rose to the Moving Torque set before (37 % here) over 3 s, then fell to the search's
        // 5 % in 0.5 s, and the axis bounced. The centering ramp now heads straight for 5 %.
        _axis.Settings.MovingTorquePercentage = 37;
        _manager.CenteringTorqueRampMs = 400;
        _manager.PrepareCentering(); // as the setup window does, before the motor moves the control
        _axis.MotorIsMoving = true;
        var log = new List<string>();

        await _manager.FindMovingTorqueAsync(log.Add);

        Assert.Contains(log, m => m.Contains("Torque raised to 5%"));
    }

    [Fact]
    public async Task CenterAsync_SendingItsOwnPosition_StopsNotMeasuredByTheMotor_DoesNotCenter()
    {
        // Calibrated by hand, but the motor has not found the stops since: their slack is unknown.
        _axis.Settings.SendPositionToSimulator = true;
        _axis.Settings.MotorStopsMeasured = false;
        var log = new List<string>();

        Assert.False(await _manager.CenterAsync(() => 512.0, log.Add));

        Assert.Contains(log, m => m.Contains("not been measured by the motor"));
        Assert.False(_manager.IsCentered);
    }

    // ------------------------------------------------------------------
    // Constructor argument validation
    // ------------------------------------------------------------------

    [Fact]
    public void Constructor_NullName_ThrowsArgumentNullException()
    {
        var axis = new Axis("Roll", new AxisSettings());
        Assert.Throws<ArgumentNullException>(() =>
            new AxisManager(null!, axis, null, null, null, null, null));
    }

    [Fact]
    public void Constructor_NullAxis_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new AxisManager("Pitch", null!, null, null, null, null, null));
    }

    // ------------------------------------------------------------------
    // UpdateEncoderPosition
    // ------------------------------------------------------------------

    [Fact]
    public void UpdateEncoderPosition_SetsEncoderPositionOnAxis()
    {
        _manager.UpdateEncoderPosition(1500.0);
        Assert.Equal(1500.0, _axis.EncoderPosition);
    }

    [Fact]
    public void UpdateEncoderPosition_NegativeValue_Accepted()
    {
        _manager.UpdateEncoderPosition(-800.0);
        Assert.Equal(-800.0, _axis.EncoderPosition);
    }

    [Fact]
    public void UpdateEncoderPosition_Zero_Accepted()
    {
        _manager.UpdateEncoderPosition(42.0);
        _manager.UpdateEncoderPosition(0.0);
        Assert.Equal(0.0, _axis.EncoderPosition);
    }

    // ------------------------------------------------------------------
    // SetSimPaused
    // ------------------------------------------------------------------

    [Fact]
    public void SetSimPaused_TrueAndFalse_DoesNotThrow()
    {
        // With null ModbusClient the Stop() inside SetSimPaused is a no-op.
        _manager.SetSimPaused(true);
        _manager.SetSimPaused(false);
    }

    // ------------------------------------------------------------------
    // PrepareCentering
    // ------------------------------------------------------------------

    [Fact]
    public void PrepareCentering_DoesNotThrow()
    {
        // SendCenteringSpeed is a no-op when torqueControl is null; just verify no crash.
        _manager.PrepareCentering();
    }

    // ------------------------------------------------------------------
    // ApplyCenteringSpeed / SendMotorResponse (no-ops without torque control)
    // ------------------------------------------------------------------

    [Fact]
    public void ApplyCenteringSpeed_WithoutTorqueControl_DoesNotThrow()
    {
        _manager.ApplyCenteringSpeed();
    }

    [Fact]
    public void SendMotorResponse_WithoutTorqueControl_DoesNotThrow()
    {
        _manager.SendMotorResponse(500);
    }

    // ------------------------------------------------------------------
    // Dispose
    // ------------------------------------------------------------------

    [Fact]
    public void Dispose_CanBeCalledTwice_DoesNotThrow()
    {
        var axis = new Axis("Rudder", new AxisSettings());
        var mgr = new AxisManager("Rudder", axis, null, null, null, null, null);
        mgr.Dispose();
        mgr.Dispose(); // second call must be safe
    }

    // ------------------------------------------------------------------
    // Centering torque ramp: Moving Torque is reached gradually, never in one step
    // ------------------------------------------------------------------

    [Fact]
    public async Task LeavingCalibration_TheTorqueComesBackGradually_AndTheMotorStepRampsOnFromThere()
    {
        // Calibration Done wrote Min Torque (30 % here) in one step as calibration mode ended, and the
        // moving torque search then ramped from there: the torque jumped as the search started.
        _axis.Settings.MinTorquePercent = 30;
        _axis.Settings.MovingTorquePercentage = 5;
        _axis.CalibrationMode = true;
        await _manager.UpdateTorqueAsync();
        Assert.Equal(0, _manager.AppliedTorqueDisplay, 3);

        _manager.RampTorqueFromApplied(10_000); // the setup window, before calibration mode ends
        _axis.CalibrationMode = false;
        await _manager.UpdateTorqueAsync();
        Assert.InRange(_manager.AppliedTorqueDisplay, 0, 3); // just started rising, not 30

        _manager.CenteringTorqueRampMs = 10_000;
        _manager.PrepareCentering(); // the motor step after Done
        _axis.MotorIsMoving = true;
        await _manager.UpdateTorqueAsync();
        Assert.InRange(_manager.AppliedTorqueDisplay, 0, 3); // rising from there toward 5 %, never via 30
    }

    [Fact]
    public async Task ACenteringRun_WithMovingTorqueAlreadyApplied_DoesNotWaitForARamp()
    {
        // After the moving torque search, the stop search waited 3 s for a ramp from 20 % to 20 %.
        _axis.Settings.MovingTorquePercentage = 40;
        _manager.CenteringTorqueRampMs = 400;
        _axis.MotorIsMoving = true;
        await _manager.CenterToSimPositionAsync(() => 512.0, _ => { }); // ramps up to 40 %, as the search leaves it
        Assert.Equal(40, _manager.AppliedTorqueDisplay, 3);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await _manager.CenterToSimPositionAsync(() => 512.0, _ => { });

        Assert.True(stopwatch.ElapsedMilliseconds < 300, $"waited {stopwatch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task PrepareCentering_MovingTorqueRisesFromTheTorqueFeltBefore()
    {
        _axis.Settings.MinTorquePercent = 10;
        _axis.Settings.MovingTorquePercentage = 40;
        _manager.CenteringTorqueRampMs = 10_000;
        await _manager.UpdateTorqueAsync();
        Assert.Equal(10, _manager.AppliedTorqueDisplay, 3); // Min Torque at center

        _manager.PrepareCentering();
        _axis.MotorIsMoving = true; // Moving Torque
        await _manager.UpdateTorqueAsync();

        Assert.InRange(_manager.AppliedTorqueDisplay, 10, 15); // just started rising, not 40
    }

    [Fact]
    public async Task CenterToSimPositionAsync_WaitsForTheTorqueRampBeforeMoving()
    {
        _axis.Settings.MovingTorquePercentage = 40;
        _manager.CenteringTorqueRampMs = 400;
        _axis.MotorIsMoving = true;
        var messages = new List<string>();

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await _manager.CenterToSimPositionAsync(() => 512.0, messages.Add);

        Assert.True(stopwatch.ElapsedMilliseconds >= 350, $"centering started after {stopwatch.ElapsedMilliseconds} ms");
        Assert.Equal(40, _manager.AppliedTorqueDisplay, 3);
        // The centering itself (servo unavailable here) only starts once the ramp is done.
        var rampLine = messages.FindIndex(m => m.Contains("Torque raised to"));
        var approachLine = messages.FindIndex(m => m.Contains("Approach cruise speed"));
        Assert.True(rampLine >= 0 && rampLine < approachLine, string.Join("\n", messages));
    }

    // ------------------------------------------------------------------
    // CenterToSimPositionAsync — cancellation path
    // ------------------------------------------------------------------

    [Fact]
    public async Task CenterToSimPositionAsync_ImmediateCancellation_CompletesWithoutThrowing()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var messages = new List<string>();
        // With null ModbusClient the method should exit very quickly (no movement possible).
        await _manager.CenterToSimPositionAsync(
            getSimValue: () => 512.0,
            log: m => messages.Add(m),
            cancellationToken: cts.Token
        );
    }
}
