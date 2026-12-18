using ACL_SIM_2.Services.AxisControl;

namespace ACL_SIM_2.Tests;

/// <summary>The moves and waits shared by the motor routines (<see cref="ServoMotion"/>).</summary>
public class ServoMotionTests
{
    [Fact]
    public async Task SyncCommandToControl_MovesOnlyTheCommand_EvenBeyondTheDeviationReadingLimit()
    {
        // Calibration end (2026-12-18): the control was moved by hand at torque 0, 25000 units from the drive command,
        // which then pulled it back as the torque returned. The command is moved onto the control instead; the hand
        // (torque 0) keeps the control where it is.
        var servo = new SimulatedServo { UseRpmSpeed = true, ClampDeviationReading = true };
        servo.Command = 30000;
        servo.Feedback = 5000;
        servo.HandHoldsAt = 5000;
        var motion = new ServoMotion(servo, servo.Delay, settlePollMs: 30, settleStableUnits: 3, settleStableSamples: 2, countsPerRev: 10000);

        var off = await motion.SyncCommandToControlAsync(60, CancellationToken.None);

        Assert.Equal(9999, off); // as read: the drive reports at most ±9999
        Assert.InRange(servo.Command, 4998, 5002);
        Assert.Equal(5000, servo.Feedback);
    }

    [Fact]
    public async Task SyncCommandToControl_AlreadyThere_DoesNotMove()
    {
        var servo = new SimulatedServo { Command = 1000, Feedback = 1000 };
        var motion = new ServoMotion(servo, servo.Delay, 30, 3, 2, 10000);

        Assert.Equal(0, await motion.SyncCommandToControlAsync(60, CancellationToken.None));
        Assert.Equal(0, servo.CountMoves());
    }
}
