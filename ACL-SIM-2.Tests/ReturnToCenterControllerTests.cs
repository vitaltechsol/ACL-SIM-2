using ACL_SIM_2.Services.AxisControl;


namespace ACL_SIM_2.Tests;

/// <summary>
/// Autopilot disengage → return to trimmed center, against a simulated drive.
/// Covers the "Roll does not always return to calibrated center" report.
/// </summary>
public class ReturnToCenterControllerTests
{
    private static readonly ReturnToCenterOptions Options = new() { ToleranceUnits = 10, LoopExitTimeoutMs = 50 };

    private static ReturnToCenterController Make(SimulatedServo servo, ReturnToCenterOptions? options = null)
        => new(servo, options ?? Options, servo.Delay);

    [Fact]
    public async Task AlreadyAtTarget_IssuesNoMove()
    {
        var servo = new SimulatedServo { Command = 0, Feedback = 0 };
        var result = await Make(servo).RunAsync(0);

        Assert.Equal(ReturnToCenterOutcome.Centered, result.Outcome);
        Assert.Equal(0, result.MovesIssued);
    }

    [Fact]
    public async Task StopsTheDriveBeforeAnyMove()
    {
        var servo = new SimulatedServo { Command = 900, Feedback = 900 };
        await Make(servo).RunAsync(0);

        var firstStop = servo.Calls.IndexOf("Stop");
        var firstMove = servo.Calls.FindIndex(c => c.StartsWith("Move"));
        Assert.True(firstStop >= 0 && firstStop < firstMove);
    }

    [Theory]
    [InlineData(1500)]
    [InlineData(-1500)]
    [InlineData(37)]
    public async Task ReturnsFromDeflection_ToTarget(double start)
    {
        var servo = new SimulatedServo { Command = start, Feedback = start };
        var result = await Make(servo).RunAsync(0);

        Assert.Equal(ReturnToCenterOutcome.Centered, result.Outcome);
        Assert.InRange(servo.Feedback, -10, 10);
        Assert.InRange(servo.Command, -10, 10);
    }

    /// <summary>
    /// The override case: the pilot pushed the wheel to -600 while the tracking loop wound the command
    /// up to +800. A move computed from feedback alone would land 1400 units off; the command-based
    /// move must land on center once the hand lets go.
    /// </summary>
    [Fact]
    public async Task ManualOverride_WoundUpCommand_HandReleases_EndsCentered()
    {
        var servo = new SimulatedServo { Command = 800, Feedback = -600, HandHoldsAt = -600, HandReleaseAtMs = 250 };
        var result = await Make(servo).RunAsync(0);

        Assert.Equal(ReturnToCenterOutcome.Centered, result.Outcome);
        Assert.InRange(servo.Feedback, -10, 10);
    }

    /// <summary>
    /// Responsiveness: the first move goes out immediately after Stop, even while the hand is still
    /// dragging the wheel (it used to wait for the wheel to settle first, up to 1.5 s).
    /// </summary>
    [Fact]
    public async Task FirstMove_IsImmediate_EvenWhileHandStillMoving()
    {
        var servo = new SimulatedServo
        {
            Command = 800, Feedback = -600, HandHoldsAt = -600, HandVelocityUnitsPerMs = -2, HandReleaseAtMs = 400
        };
        var result = await Make(servo).RunAsync(0);

        Assert.Equal(0, servo.FirstMoveAtMs);
        Assert.Equal(ReturnToCenterOutcome.Centered, result.Outcome);
        Assert.InRange(servo.Feedback, -10, 10);
    }

    [Fact]
    public async Task FreeWheel_IsCenteredWellUnderASecond()
    {
        var servo = new SimulatedServo { Command = 1500, Feedback = 1500 };
        var result = await Make(servo).RunAsync(0);

        Assert.Equal(ReturnToCenterOutcome.Centered, result.Outcome);
        Assert.Equal(0, servo.FirstMoveAtMs);
        Assert.True(servo.NowMs < 600, $"took {servo.NowMs} simulated ms");
    }

    /// <summary>
    /// After an override the drive sometimes resets its command to where the control is, just after the motor was switched
    /// on again: the move to center is gone. It was only sent again 1.6 to 2.6 s later, and the pull then jumped to center.
    /// </summary>
    [Theory]
    [InlineData(new[] { 30 })]
    [InlineData(new[] { 30, 180 })]  // still switching on: the second one is lost too
    [InlineData(new[] { 70 })]
    [InlineData(new[] { 120 })]      // after readings that looked fine
    [InlineData(new[] { 220 })]
    public async Task Override_CommandResetToTheControl_IsSentAgainAtOnce(int[] resetAtMs)
    {
        var servo = new SimulatedServo { Command = 800, Feedback = 3000, HandHoldsAt = 3000, HandReleaseAtMs = 700, UseRpmSpeed = true };
        long lastOffMs = 0;
        double furthestBeyond = 0;
        servo.OnTick += () =>
        {
            if (resetAtMs.Contains((int)servo.NowMs)) { servo.Stop(); servo.Command = servo.Feedback; }
            if (Math.Abs(servo.Command) > 10) lastOffMs = servo.NowMs;
            furthestBeyond = Math.Min(furthestBeyond, servo.Command);
        };
        var result = await Make(servo).RunAsync(0);

        // Once for the reset, by the check or by the next attempt, never by both (twice the distance).
        Assert.Equal(1 + resetAtMs.Length, result.MovesIssued + result.Resent);
        Assert.InRange(furthestBeyond, -10, 0);
        Assert.InRange(lastOffMs, resetAtMs[^1], resetAtMs[^1] + 160);
        Assert.Equal(ReturnToCenterOutcome.Centered, result.Outcome);
    }

    [Fact]
    public async Task Override_WheelTurnedFastByHand_SendsNothingAgain()
    {
        // As on hardware: the deviation is read a little after the position, so the command looks off while the control moves.
        var servo = new SimulatedServo { Command = 800, Feedback = 3000, HandHoldsAt = 3000, HandVelocityUnitsPerMs = -8, HandReleaseAtMs = 700, UseRpmSpeed = true };
        var result = await new ReturnToCenterController(new LateDeviation(servo), Options, servo.Delay).RunAsync(0);
        Assert.Equal(0, result.Resent);
    }

    /// <summary>Reads the deviation 20 ms after the position.</summary>
    private sealed class LateDeviation(SimulatedServo servo) : ACL_SIM_2.Services.Hardware.IServoAxis
    {
        public bool IsAvailable => true;
        public ACL_SIM_2.Services.Hardware.ServoPositionSnapshot ReadPosition()
        {
            var feedback = servo.Feedback;
            servo.Advance(20);
            return new(feedback, servo.Command - servo.Feedback);
        }
        public void MoveRelative(int encoderUnits, int rpm) => servo.MoveRelative(encoderUnits, rpm);
        public void Stop() => servo.Stop();
        public IDisposable UseAccelRamp(int rampMs) => servo.UseAccelRamp(rampMs);
    }

    [Fact]
    public async Task HandNeverReleases_ReportsWheelHeld_WithCommandOnTarget()
    {
        var servo = new SimulatedServo { Command = 800, Feedback = -600, HandHoldsAt = -600 };
        var result = await Make(servo).RunAsync(0);

        Assert.Equal(ReturnToCenterOutcome.WheelHeld, result.Outcome);
        Assert.InRange(result.CommandError, -10, 10);   // the drive's spring is centered…
        Assert.Equal(-600, result.FinalFeedback);       // …the hand is what keeps it off
    }

    [Fact]
    public async Task ReturnsToTrimmedCenter_NotCalibratedCenter()
    {
        var servo = new SimulatedServo { Command = -1200, Feedback = -1200 };
        var trimmedCenter = 450.0;
        var result = await Make(servo).RunAsync(trimmedCenter);

        Assert.Equal(ReturnToCenterOutcome.Centered, result.Outcome);
        Assert.InRange(servo.Feedback, trimmedCenter - 10, trimmedCenter + 10);
    }

    /// <summary>
    /// The tracking loop may be mid-Modbus-write when it is cancelled. Its final move must land
    /// before the controller stops and corrects, never after.
    /// </summary>
    [Fact]
    public async Task WaitsForTrackingLoopToExit_BeforeCommanding()
    {
        var servo = new SimulatedServo { Command = 0, Feedback = 0 };
        var gate = new TaskCompletionSource();
        var loop = Task.Run(async () =>
        {
            await gate.Task;
            servo.MoveRelative(700, 100); // stray final MoveToward from the loop
            servo.Advance(30);
        });

        var run = Make(servo, new ReturnToCenterOptions { LoopExitTimeoutMs = 5000 }).RunAsync(0, loop);
        await Task.Delay(50);
        Assert.DoesNotContain("Stop", servo.Calls); // still waiting for the loop

        gate.SetResult();
        var result = await run;

        Assert.True(servo.Calls.IndexOf("Move 700") < servo.Calls.IndexOf("Stop"));
        Assert.Equal(ReturnToCenterOutcome.Centered, result.Outcome);
        Assert.InRange(servo.Feedback, -10, 10);
    }

    [Fact]
    public async Task TrackingLoopThatNeverExits_TimesOutAndStillReturns()
    {
        var servo = new SimulatedServo { Command = 500, Feedback = 500 };
        var neverEnds = new TaskCompletionSource().Task;

        var result = await Make(servo).RunAsync(0, neverEnds);

        Assert.Equal(ReturnToCenterOutcome.Centered, result.Outcome);
    }

    [Fact]
    public async Task CancelledLoopTask_IsNotAnError()
    {
        var servo = new SimulatedServo { Command = 300, Feedback = 300 };
        var cancelled = Task.FromCanceled(new CancellationToken(true));

        var result = await Make(servo).RunAsync(0, cancelled);

        Assert.Equal(ReturnToCenterOutcome.Centered, result.Outcome);
    }

    [Fact]
    public async Task ServoUnavailable_DoesNothing()
    {
        var servo = new SimulatedServo { IsAvailable = false };
        var result = await Make(servo).RunAsync(0);

        Assert.Equal(ReturnToCenterOutcome.ServoUnavailable, result.Outcome);
        Assert.Empty(servo.Calls);
    }

    [Fact]
    public async Task ReadFailure_ReportsServoUnavailable_WithoutThrowing()
    {
        var servo = new SimulatedServo { ThrowOnRead = true };
        var result = await Make(servo).RunAsync(0);

        Assert.Equal(ReturnToCenterOutcome.ServoUnavailable, result.Outcome);
    }

    [Fact]
    public async Task Cancellation_ReportsCancelled()
    {
        var servo = new SimulatedServo { Command = 900, Feedback = 900 };
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await Make(servo).RunAsync(0, ct: cts.Token);

        Assert.Equal(ReturnToCenterOutcome.Cancelled, result.Outcome);
    }

    [Fact]
    public async Task SlowDrive_StillConvergesWithinAttempts()
    {
        var servo = new SimulatedServo { Command = 2000, Feedback = 2000, CommandSpeedUnitsPerMs = 1 };
        var result = await Make(servo).RunAsync(0);

        Assert.Equal(ReturnToCenterOutcome.Centered, result.Outcome);
    }

    /// <summary>Repeated engage/override/disengage cycles must not accumulate an offset.</summary>
    [Fact]
    public async Task FiftyOverrideCycles_NoAccumulatedOffset()
    {
        var rng = new Random(1234);
        var servo = new SimulatedServo();
        var controller = Make(servo);

        for (var cycle = 0; cycle < 50; cycle++)
        {
            // AP tracking + pilot overpowering: command wound one way, hand pushes the other.
            var hand = rng.Next(-1500, 1500);
            servo.Command = hand + rng.Next(-1200, 1200);
            servo.Feedback = hand;
            servo.HandHoldsAt = hand;
            servo.HandReleaseAtMs = servo.NowMs + rng.Next(0, 300);

            var result = await controller.RunAsync(0);

            Assert.True(result.Outcome == ReturnToCenterOutcome.Centered, $"cycle {cycle}: {result}");
            Assert.InRange(servo.Feedback, -10, 10);
        }
    }
}
