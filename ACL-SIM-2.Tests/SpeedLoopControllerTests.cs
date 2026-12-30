using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;

namespace ACL_SIM_2.Tests;

/// <summary>
/// <see cref="SpeedLoopController"/> against a fake drive and clock. Axis travel ±10000, so the control rests on the drive
/// command within 50 units (0.5 %), and "little effort" is a drive torque ≤ 15 (5 %, register scale) and ≤ half the torque
/// limit written to the drive.
/// </summary>
public class SpeedLoopControllerTests
{
    private sealed class FakeDrive : ISpeedLoopDrive
    {
        public bool IsAvailable { get; set; } = true;
        public bool HasMonitors { get; set; } = true;
        public bool MonitorsReadable { get; set; } = true;
        public bool FailWrites { get; set; }
        public int Torque { get; set; }
        public int Deviation { get; set; }
        public List<bool> Writes { get; } = new(); // true = P only

        public bool SetProportionalControl(bool proportionalOnly)
        {
            if (FailWrites) return false;
            Writes.Add(proportionalOnly);
            Calls.Add(proportionalOnly ? "P" : "PI");
            return true;
        }

        public List<string> Calls { get; } = new(); // motor on / off and mode writes, in order
        public bool MotorOn { get; private set; } = true;
        public int FailMotorOn { get; set; } // how many switch-on writes fail

        public bool SetServoEnabled(bool enabled)
        {
            if (enabled && FailMotorOn > 0) { FailMotorOn--; return false; }
            MotorOn = enabled;
            Calls.Add(enabled ? "on" : "off");
            return true;
        }

        public bool TryReadMonitors(out int driveTorque, out int deviation)
        {
            driveTorque = Torque;
            deviation = Deviation;
            return MonitorsReadable;
        }
    }

    private readonly FakeDrive _drive = new();
    private readonly List<string> _log = new();
    private readonly SpeedLoopController _controller;
    private readonly AxisSettings _settings = new() { FullLeftPosition = -10000, FullRightPosition = 10000, MinTorquePercent = 2 };
    private long _now = 10_000;
    private bool _wantsP;
    private double _encoder;
    private double _appliedTorque = 10; // display %: torque limit 30 on the register scale

    public SpeedLoopControllerTests()
    {
        var axis = new Axis("Roll", _settings);
        _controller = new SpeedLoopController(_drive, axis, () => _wantsP, () => _encoder, () => _appliedTorque, _log.Add,
            clock: () => _now, sleep: ms => _now += ms);
    }

    /// <summary>Updates every 100 ms (like the poll) for <paramref name="ms"/>.</summary>
    private void Poll(int ms)
    {
        for (var t = 0; t < ms; t += 100)
        {
            _now += 100;
            _controller.Update();
        }
    }

    private void StartInPI()
    {
        _wantsP = false;
        _controller.Update();
        Assert.Equal(SpeedLoopMode.PI, _controller.Mode);
        _drive.Writes.Clear();
        _log.Clear();
    }

    [Fact]
    public void FirstUpdate_WritesTheWantedMode()
    {
        _controller.Update();
        Assert.Equal(new[] { false }, _drive.Writes);
        Assert.Equal(SpeedLoopMode.PI, _controller.Mode);
    }

    [Fact]
    public void UnchangedMode_IsNotWrittenAgain()
    {
        StartInPI();
        Poll(1000);
        Assert.Empty(_drive.Writes);
    }

    [Fact]
    public void ToP_WaitsUntilTheControlHasRestedOnTheCommandForSettleMs()
    {
        StartInPI();
        _wantsP = true;
        _drive.Deviation = 3;
        _drive.Torque = 6;

        _controller.Update(); // the rest starts here
        _now += SpeedLoopController.SettleMs - 1;
        _controller.Update();
        Assert.Empty(_drive.Writes);

        _now += 1;
        _controller.Update();
        Assert.Equal(new[] { true }, _drive.Writes);
        Assert.Equal(SpeedLoopMode.P, _controller.Mode);
        Assert.Contains(_log, l => l.StartsWith("Speed loop: P only"));
    }

    [Fact]
    public void ToP_ControlHeldAwayFromTheCommand_StaysPI_AndLogsTheLongWaitOnce()
    {
        StartInPI();
        _wantsP = true;
        _drive.Deviation = 500; // a hand holds the control 500 units from the drive command

        Poll(2500);

        Assert.Empty(_drive.Writes);
        Assert.Equal(SpeedLoopMode.PI, _controller.Mode);
        Assert.Single(_log, l => l.Contains("staying PI until the control rests"));
    }

    [Fact]
    public void ToP_DriveTorqueAboveHalfTheLimit_StaysPI()
    {
        // On hardware (Roll): resting on the command with the drive torque at its (low) limit hides the integral
        // behind it. 12 is little effort (≤ 15) but more than half of a 6 % limit (18).
        StartInPI();
        _wantsP = true;
        _appliedTorque = 6;
        _drive.Torque = 12;

        Poll(2000);

        Assert.Empty(_drive.Writes);
    }

    [Fact]
    public void ToP_LongWait_IsLoggedAtTheStart_10s_1min_ThenEvery10min_WithWhatItWaitsFor()
    {
        // On hardware (Roll): resting at center at the 2 % Min Torque limit, the drive pushing at that limit (+6):
        // a line every 2 s for 18 minutes.
        StartInPI();
        _wantsP = true;
        _appliedTorque = 2;
        _drive.Torque = 6;
        _drive.Deviation = -11;

        Poll(25 * 60_000);

        Assert.Empty(_drive.Writes);
        var waits = _log.Where(l => l.Contains("staying PI until the control rests")).ToList();
        Assert.Equal(5, waits.Count); // ~0.6 s, 10 s, 1 min, 10 min, 20 min
        Assert.All(waits, l => Assert.Contains("more than half the torque limit written (6)", l));
        Assert.DoesNotContain("deviation -11 beyond", waits[0]);
    }

    [Theory]
    [InlineData(600, 10_000)]
    [InlineData(10_000, 60_000)]
    [InlineData(60_000, 600_000)]
    [InlineData(600_000, 1_200_000)]
    [InlineData(1_108_172, 1_200_000)]
    public void NextWaitLog_BacksOff(long waited, long next) => Assert.Equal(next, SpeedLoopController.NextWaitLogMs(waited));

    [Fact]
    public void ToP_ControlMovingThroughTheCommand_StartsTheSettleAgain()
    {
        StartInPI();
        _wantsP = true;

        _controller.Update(); // resting at 0: the settle starts
        _now += 200;
        _encoder = 60;        // moved more than 50 units: still moving through, the settle is dropped
        _controller.Update();
        _now += 200;
        _controller.Update(); // the next reading at rest (at 60) starts it again
        _now += SpeedLoopController.SettleMs - 1;
        _controller.Update();
        Assert.Empty(_drive.Writes);

        _now += 1;
        _controller.Update();
        Assert.Equal(new[] { true }, _drive.Writes);
    }

    [Fact]
    public void ToP_MonitorsUnreadable_SwitchesAfterUnreadableMs()
    {
        StartInPI();
        _wantsP = true;
        _drive.MonitorsReadable = false;

        _controller.Update();
        _now += SpeedLoopController.UnreadableMs - 1;
        _controller.Update();
        Assert.Empty(_drive.Writes);

        _now += 1;
        _controller.Update();
        Assert.Equal(new[] { true }, _drive.Writes);
        Assert.Contains(_log, l => l.Contains("unreadable"));
    }

    [Fact]
    public void ToP_WithoutMonitors_SwitchesRightAway()
    {
        _drive.HasMonitors = false;
        StartInPI();
        _wantsP = true;
        _drive.Deviation = 500;

        _controller.Update();

        Assert.Equal(new[] { true }, _drive.Writes);
    }

    [Fact]
    public void ToPI_IsRightAway_EvenWithTheControlHeld()
    {
        StartInPI();
        _wantsP = true;
        Poll(SpeedLoopController.SettleMs + 100);
        Assert.Equal(SpeedLoopMode.P, _controller.Mode);

        _wantsP = false;
        _drive.Deviation = 500;
        _controller.Update();

        Assert.Equal(new[] { true, false }, _drive.Writes);
        Assert.Equal(SpeedLoopMode.PI, _controller.Mode);
    }

    [Fact]
    public void DriveUnavailable_ForgetsTheMode_AndWritesItAgainWhenBack()
    {
        StartInPI();
        _drive.IsAvailable = false;
        _controller.Update();
        Assert.Equal(SpeedLoopMode.Unknown, _controller.Mode);

        _drive.IsAvailable = true; // after a reconnect the drive may be back to its default
        _controller.Update();
        Assert.Equal(new[] { false }, _drive.Writes);
        Assert.Equal(SpeedLoopMode.PI, _controller.Mode);
    }

    // ---- After a manual autopilot override: motor off and on, P only at once ----

    private void Override()
    {
        StartInPI();
        _drive.Calls.Clear();
        _wantsP = true;
        _drive.Deviation = 800; // the hand holds the control away from the command
        _drive.Torque = 30;
        Assert.True(_controller.TurnProportionalClearingPush());
    }

    [Fact]
    public void Override_TurnsPWhileTheMotorIsOff_WithoutWaitingForTheControlToRest()
    {
        Override();
        Assert.Equal(new[] { "off", "P", "on" }, _drive.Calls);
        Assert.Equal(SpeedLoopMode.P, _controller.Mode);
        Assert.True(_controller.IsWatchingForPush);

        Poll(5000); // the pilot keeps holding it: the drive pushes toward its command, nothing left over
        Assert.Equal(new[] { "off", "P", "on" }, _drive.Calls);
    }

    [Fact]
    public void Override_WatchEndsOnceTheControlRestsOnTheCommand()
    {
        Override();
        _drive.Deviation = 5;
        _drive.Torque = 2;
        Poll(SpeedLoopController.SettleMs + 200);
        Assert.False(_controller.IsWatchingForPush);
        Assert.Equal(SpeedLoopMode.P, _controller.Mode);
        Assert.Contains(_log, l => l.Contains("rests on the drive command"));
    }

    [Theory]
    [InlineData(false, -30)]
    [InlineData(true, 30)] // the drive's torque has the motor's sign, the deviation the app's
    public void Override_PushLeftOver_GoesBackToPI_ThenWaitsForRestAsBefore(bool reversed, int torque)
    {
        _settings.ReversedMotor = reversed;
        StartInPI();
        _wantsP = true;
        Assert.True(_controller.TurnProportionalClearingPush());
        _drive.Deviation = 800;
        _drive.Torque = torque; // away from the command

        Poll(100);
        Assert.Equal(SpeedLoopMode.P, _controller.Mode); // one reading is not enough
        Poll(100);
        Assert.Equal(SpeedLoopMode.PI, _controller.Mode);
        Poll(2000);
        Assert.Equal(SpeedLoopMode.PI, _controller.Mode); // held away from the command

        _drive.Deviation = 0;
        _drive.Torque = 0;
        Poll(SpeedLoopController.SettleMs + 200);
        Assert.Equal(SpeedLoopMode.P, _controller.Mode);
    }

    [Fact]
    public void Override_BrakingAControlMovingToTheCommand_IsNotAPushLeftOver()
        => Assert.False(SpeedLoopController.PushesAwayFromCommand(push: -30, deviation: 800, moved: 200, maxDeviation: 50, torqueLimitRegister: 30));

    [Fact]
    public void Override_MotorNotSwitchedOnAgain_IsRetriedByEveryUpdate()
    {
        StartInPI();
        _wantsP = true;
        _drive.Deviation = 800; // the normal switch to P would wait: the motor must not wait with it
        _drive.FailMotorOn = 4;

        Assert.False(_controller.TurnProportionalClearingPush());
        Assert.False(_drive.MotorOn);
        Poll(200);
        Assert.True(_drive.MotorOn);
    }

    [Fact]
    public void Override_ModeWriteFails_MotorIsOnAgain_AndTheNormalRulesApply()
    {
        StartInPI();
        _wantsP = true;
        _drive.FailWrites = true;
        Assert.False(_controller.TurnProportionalClearingPush());
        Assert.True(_drive.MotorOn);
        Assert.False(_controller.IsWatchingForPush);
    }

    [Fact]
    public void Override_AutopilotOnAgainOrAxisClosed_NeverSwitchesTheMotorOff()
    {
        StartInPI();
        _drive.Calls.Clear();
        Assert.False(_controller.TurnProportionalClearingPush()); // P only not wanted
        _wantsP = true;
        _controller.Close();
        Assert.False(_controller.TurnProportionalClearingPush());
        Assert.Empty(_drive.Calls);
    }

    [Fact]
    public void FailedWrite_KeepsTheOldMode_AndIsRetried()
    {
        _drive.FailWrites = true;
        _controller.Update();
        Assert.Equal(SpeedLoopMode.Unknown, _controller.Mode);

        _drive.FailWrites = false;
        _controller.Update();
        Assert.Equal(SpeedLoopMode.PI, _controller.Mode);
    }
}
