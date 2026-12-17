using ACL_SIM_2.Services.AxisControl;

namespace ACL_SIM_2.Tests;

/// <summary>
/// The hard stops of an axis that sends its own position (Manual §7, "Send position to simulator"): found by the motor
/// at calibration Done (the difference from Full Left / Right set by hand is kept), then the left one again at Center
/// Controls, against a simulated drive whose control stops at <see cref="SimulatedServo.MinStop"/> /
/// <see cref="SimulatedServo.MaxStop"/>.
/// </summary>
public class HardStopFinderTests
{
    private const double TrueCenter = 1234;
    private const double StopLeft = -2100;  // where the motor finds the stops, from the true center
    private const double StopRight = 2050;
    // Where the hand set Full Left / Right: short of the stops the motor pushes into (the axis has slack).
    private const double HandLeft = StopLeft + 300;
    private const double HandRight = StopRight - 200;

    /// <remarks>
    /// <see cref="RetriggerMode.Add"/>: a move issued while another runs is added to it, as the real drive did when an
    /// earlier centering re-triggered mid-move; <see cref="SimulatedServo.MovesWhileMoving"/> shows any such move.
    /// </remarks>
    private static (SimulatedServo Servo, HardStopFinder Finder, List<string> Log) Make(double start,
        double minStop = TrueCenter + StopLeft, double maxStop = TrueCenter + StopRight)
    {
        var servo = new SimulatedServo
        {
            Command = start, Feedback = start, UseRpmSpeed = true, MinStop = minStop, MaxStop = maxStop,
            Retrigger = RetriggerMode.Add,
        };
        var log = new List<string>();
        return (servo, new HardStopFinder(servo, new HardStopOptions(), servo.Delay, log.Add), log);
    }

    [Fact]
    public void Speed_Is8Rpm()
        => Assert.Equal(8, new HardStopOptions().Rpm);

    // ---- Calibration Done: both stops with the motor ----

    [Theory]
    [InlineData(TrueCenter)]
    [InlineData(TrueCenter + 600)] // released off center
    public async Task Measure_FindsBothStops_TheDifferenceFromTheHand_AndParksAtCenter(double start)
    {
        var (servo, finder, log) = Make(start);

        var result = await finder.MeasureAsync(TrueCenter, HandLeft, HandRight);

        Assert.True(result.Succeeded, result.Detail + "\n" + string.Join("\n", log));
        Assert.Equal(StopLeft, result.LeftStop - TrueCenter, 1.0);
        Assert.Equal(StopRight, result.RightStop - TrueCenter, 1.0);
        Assert.Contains("differences -300 / +200", result.Detail);
        Assert.Equal(TrueCenter, servo.Feedback, 2.0);
        Assert.True(Math.Abs(servo.Command - servo.Feedback) < 2, "parked without pushing");
        Assert.Equal(0, servo.MovesWhileMoving);
    }

    [Fact]
    public async Task Measure_StopFarFromTheEndSetByHand_Fails()
    {
        // Full Left set halfway: the stop the motor finds is 1100 units beyond it (more than 25 %).
        var (_, finder, _) = Make(TrueCenter);

        var result = await finder.MeasureAsync(TrueCenter, -1000, HandRight);

        Assert.False(result.Succeeded);
        Assert.Contains("apart", result.Detail);
    }

    [Fact]
    public async Task Measure_ControlHeld_Fails()
    {
        var (servo, finder, _) = Make(TrueCenter);
        servo.HandHoldsAt = TrueCenter;

        var result = await finder.MeasureAsync(TrueCenter, HandLeft, HandRight);

        Assert.False(result.Succeeded);
    }

    // ---- Center Controls: the left stop, as the motor found it at calibration ----

    [Theory]
    [InlineData(TrueCenter)]
    [InlineData(TrueCenter + 1500)]
    [InlineData(TrueCenter + StopLeft)]  // resting on the left stop
    [InlineData(TrueCenter + StopRight)] // resting on the right stop: the longest search
    public async Task MeasuredAtCalibration_ThenCentered_GivesTheCenterSetByHand(double start)
    {
        var (_, measurer, _) = Make(TrueCenter);
        var measured = await measurer.MeasureAsync(TrueCenter, HandLeft, HandRight);
        var leftOffset = measured.LeftStop - TrueCenter - HandLeft;    // saved at Done
        var rightOffset = measured.RightStop - TrueCenter - HandRight;
        var (servo, finder, log) = Make(start);

        var result = await finder.CenterAsync(HandLeft + leftOffset, HandRight + rightOffset);

        Assert.True(result.Succeeded, result.Detail + "\n" + string.Join("\n", log));
        Assert.Equal(TrueCenter, result.Center, 1.0);
        Assert.Equal(TrueCenter, servo.Feedback, 2.0);
        Assert.True(Math.Abs(servo.Command - servo.Feedback) < 2, "parked without pushing");
        Assert.Equal(0, servo.MovesWhileMoving);
    }

    [Fact]
    public async Task CenteredOnFullLeftSetByHand_IsOffByTheSlack()
    {
        // What went wrong: the motor pushes the stop 300 units past where the hand set Full Left.
        var (_, finder, _) = Make(TrueCenter + 900);

        var result = await finder.CenterAsync(HandLeft, HandRight);

        Assert.Equal(TrueCenter - 300, result.Center, 1.0);
    }

    [Fact]
    public async Task Center_RollOnHardware_FromOffCenter()
    {
        var (_, finder, log) = Make(3000, minStop: -10257, maxStop: 10050);

        var result = await finder.CenterAsync(-10257, 10050);

        Assert.True(result.Succeeded, result.Detail + "\n" + string.Join("\n", log));
        Assert.Equal(0, result.Center, 1.0);
    }

    [Fact]
    public async Task Center_StartedBeyondTheTravel_Fails()
    {
        var (_, finder, _) = Make(TrueCenter + StopRight);

        var result = await finder.CenterAsync(StopLeft, StopRight - 600);

        Assert.False(result.Succeeded);
        Assert.Contains("beyond the travel", result.Detail);
        Assert.True(double.IsNaN(result.Center));
    }

    [Fact]
    public async Task Center_NoStop_FailsAndStopsPushing()
    {
        var (servo, finder, _) = Make(TrueCenter, minStop: double.NegativeInfinity);

        var result = await finder.CenterAsync(StopLeft, StopRight);

        Assert.False(result.Succeeded);
        Assert.Contains("no stop found to the left", result.Detail);
        Assert.True(Math.Abs(servo.Command - servo.Feedback) < 2);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 2000)]
    [InlineData(-2000, 0)]
    public async Task Center_NotCalibrated_FailsWithoutMoving(double motorLeft, double motorRight)
    {
        var (servo, finder, _) = Make(TrueCenter);

        var result = await finder.CenterAsync(motorLeft, motorRight);

        Assert.False(result.Succeeded);
        Assert.Empty(servo.MoveLog);
    }

    [Fact]
    public async Task Center_Cancelled_StopsTheMotor()
    {
        var (servo, finder, _) = Make(TrueCenter);
        using var cts = new CancellationTokenSource();
        servo.OnTick = () => { if (servo.NowMs > 2000) cts.Cancel(); };

        var result = await finder.CenterAsync(StopLeft, StopRight, cts.Token);

        Assert.False(result.Succeeded);
        Assert.Equal("cancelled", result.Detail);
        Assert.Equal("Stop", servo.Calls.Last(c => c != "Read" && !c.StartsWith("Ramp")));
    }

    // ---- Calibration Done when the stops could not be measured: to the center set by hand ----

    [Theory]
    [InlineData(TrueCenter + 1500, 0)]
    [InlineData(TrueCenter - 1800, 0)]
    [InlineData(TrueCenter + 900, 400)]  // moved by hand with torque 0: the drive command was left 400 units off
    public async Task ParkAt_MovesTheControlToTheCenterSet(double start, double commandOffset)
    {
        var (servo, finder, log) = Make(start);
        servo.Command = start + commandOffset;

        var result = await finder.ParkAtAsync(TrueCenter);

        Assert.True(result.Succeeded, result.Detail + "\n" + string.Join("\n", log));
        Assert.Equal(TrueCenter, servo.Feedback, 2.0);
        Assert.True(Math.Abs(servo.Command - servo.Feedback) < 2, "parked without pushing");
    }

    [Fact]
    public async Task ParkAt_SaturatedDeviation_FailsWithoutMoving()
    {
        var (servo, finder, _) = Make(TrueCenter + 1500);
        servo.Command = TrueCenter + 1500 + 12000; // beyond what Dn03 can report

        var result = await finder.ParkAtAsync(TrueCenter);

        Assert.False(result.Succeeded);
        Assert.Contains("drive command is unknown", result.Detail);
        Assert.Empty(servo.MoveLog);
    }
}
