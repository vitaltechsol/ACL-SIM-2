using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Hardware;
using ACL_SIM_2.Services.Simulator;
using ACL_SIM_2.ViewModels;
using EasyModbus;

namespace ACL_SIM_2.Tests;

/// <summary>
/// An axis that sends its own position and could not be centered sends it anyway (a control that may be off is better
/// than a dead one), and keeps its NOT CENTERED flag. No drive here, so every centering fails; encoder readings are
/// given to the encoder's read handler directly.
/// </summary>
public class SendUncenteredTests : IDisposable
{
    private readonly Axis _axis = new("Roll", new AxisSettings
    {
        FullLeftPosition = -2000, FullRightPosition = 1000, SendPositionToSimulator = true, MotorStopsMeasured = true,
    });
    private readonly FakeSimulator _control;
    private readonly AxisEncoder _encoder;
    private readonly AxisManager _manager;
    private readonly List<string> _log = new();

    public SendUncenteredTests()
    {
        (var simulator, _control) = FakeSimulator.Create();
        var modbusLock = new object();
        _encoder = new AxisEncoder(new ModbusClient(), "Roll", () => false, modbusLock, pollIntervalMs: 10000);
        _manager = new AxisManager("Roll", _axis, observer: null, modbusClient: null, modbusLock, simulator, logger: null, _encoder)
        {
            CenteringTorqueRampMs = 0,
        };
    }

    public void Dispose()
    {
        _manager.Dispose();
        _encoder.Dispose();
    }

    /// <summary>One encoder reading: the value sent to the simulator for it, null when nothing was sent.</summary>
    private double? SentFor(int encoder)
    {
        _control.SentInputs.Clear();
        _encoder.ReadHandler!(encoder);
        return _control.SentInputs.Count == 0 ? null : Assert.Single(_control.SentInputs).Value;
    }

    [Fact]
    public async Task NothingIsSentBeforeACentering_AFailedOneSendsThePositionAsItIs_AndTheWarningStays()
    {
        var vm = new AxisViewModel(_axis) { Enabled = true };
        Assert.Null(SentFor(500));

        Assert.False(await _manager.CenterAsync(() => 512.0, _log.Add));

        Assert.Equal(768.0, SentFor(500)); // half of Full Right, from the encoder's own zero
        Assert.Equal(ControlInput.Aileron, _control.SentInputs[0].Input);
        Assert.Contains(_log, m => m.Contains("NOT centered: sending the control position"));
        Assert.False(_axis.Centered);
        Assert.True(vm.NeedsCentering);
        Assert.Equal("NOT CENTERED", vm.CenteringStatusText);
    }

    [Fact]
    public async Task NothingIsSentWhileCenteringAgainOrCalibrating()
    {
        await _manager.CenterAsync(() => 512.0, _log.Add);

        _manager.PrepareCentering();
        Assert.Null(SentFor(500));
        await _manager.CenterAsync(() => 512.0, _log.Add);
        Assert.NotNull(SentFor(500));

        _axis.CalibrationMode = true;
        Assert.Null(SentFor(500));
    }

    [Fact]
    public async Task ARefusedCentering_AlsoSends()
    {
        _axis.Settings.MotorStopsMeasured = false; // Center Controls refuses the axis; its travel is calibrated
        Assert.False(await _manager.CenterAsync(() => 512.0, _log.Add));
        Assert.Equal(768.0, SentFor(500));
    }

    [Fact]
    public void CenterAllRefusedByTheSimulator_AlsoSends()
    {
        // MSFS paused, no axis centered: every axis stayed dead.
        _manager.NoteCenteringFailed(_log.Add);
        Assert.Equal(768.0, SentFor(500));
    }

    [Fact]
    public async Task AnUncalibratedAxis_SendsNothing()
    {
        _axis.Settings.Calibrated = false; // the range would be a guess
        Assert.False(await _manager.CenterAsync(() => 512.0, _log.Add));
        Assert.Null(SentFor(500));
        Assert.DoesNotContain(_log, m => m.Contains("sending the control position"));
    }

    [Fact]
    public async Task AnAxisThatDoesNotSendItsPosition_StillDoesNot()
    {
        _axis.Settings.SendPositionToSimulator = false; // the simulator reads the control itself
        Assert.False(await _manager.CenterAsync(() => 512.0, _log.Add));
        Assert.Null(SentFor(500));
        Assert.DoesNotContain(_log, m => m.Contains("sending the control position"));
    }

    [Fact]
    public async Task ACenterFoundLater_TakesOver_AndALaterFailureKeepsIt()
    {
        await _manager.CenterAsync(() => 512.0, _log.Add);

        _axis.EncoderCenterOffset = 300; // Set Center: applied whatever the motor finds
        await _manager.MeasureMotorStopsAsync(_log.Add);
        Assert.True(_axis.Centered);
        Assert.Equal(512.0, SentFor(300));

        _axis.Settings.MotorStopsMeasured = true;
        Assert.False(await _manager.CenterAsync(() => 512.0, _log.Add));
        Assert.Equal(512.0, SentFor(300));
    }
}
