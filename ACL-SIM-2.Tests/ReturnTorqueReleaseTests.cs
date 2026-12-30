using System.Collections.Concurrent;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.Tests;

/// <summary>
/// Autopilot off without an override: when the return to trim ends, the torque goes from Moving Torque to the normal torque
/// on a ramp. With the column held aft and the stick shaker running that is a large rise (20 % to over 50 %).
/// </summary>
[Collection(RealTimeCollection.RealTime)]
public sealed class ReturnTorqueReleaseTests : IDisposable
{
    private readonly ConcurrentQueue<double> _torques = new();
    private readonly Axis _axis = new("Pitch", new AxisSettings
    {
        FullLeftPosition = -1000, FullRightPosition = 1000,
        MinTorquePercent = 5, MaxTorquePercent = 30, MovingTorquePercentage = 20, StallAdditionalTorquePercent = 200,
        RS485Ip = "",
    });
    private readonly FakeSimulator _control;
    private readonly AxisManager _manager;

    public ReturnTorqueReleaseTests()
    {
        (var simulator, _control) = FakeSimulator.Create();
        _manager = new AxisManager("Pitch", _axis, new Observer(_torques), modbusClient: null, modbusLock: null, simulator, logger: null);
    }

    public void Dispose() => _manager.Dispose();

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // return skipped: the torque is released the same way
    public async Task AutopilotOff_InAStall_ColumnHeldAft_TorqueRisesWithoutAStep(bool centered)
    {
        if (centered) _manager.SetCenteredForTests(0);
        _axis.SetStallWarning(true, Environment.TickCount64 - 10_000); // at full strength, hidden by Moving Torque
        _axis.EncoderPosition = 500;
        _axis.AutopilotOn = true;
        _axis.MotorIsMoving = true;
        await _manager.UpdateTorqueAsync();
        Assert.Equal(20, _manager.AppliedTorqueDisplay, 3);
        _torques.Clear();

        _control.Raise(nameof(IAircraftManager.OnPitchCmdChanged), new DataRefValueChangedEventArgs("", 0));

        var end = Environment.TickCount64 + 10_000;
        double normal;
        do
        {
            await Task.Delay(10);
            normal = _axis.ComputeTorque(500, Environment.TickCount64).DisplayPercent;
        } while (Environment.TickCount64 < end && (_axis.MotorIsMoving || Math.Abs(_manager.AppliedTorqueDisplay - normal) > 1e-6));

        Assert.False(_axis.MotorIsMoving);
        Assert.True(normal > 50, $"normal torque {normal:F1} %");
        Assert.Equal(normal, _manager.AppliedTorqueDisplay, 6);
        Assert.True(_torques.Count(t => t > 21 && t < normal - 1) >= 2, "stepped: " + string.Join(", ", _torques.Select(t => t.ToString("F1"))));
    }

    private sealed class Observer(ConcurrentQueue<double> torques) : IAxisObserver
    {
        public void EncoderReading(int position, double appliedTorque) { }
        public void TorqueChanged(double appliedTorque) => torques.Enqueue(appliedTorque);
        public void StateChanged(AxisStateChange change) { }
    }
}
