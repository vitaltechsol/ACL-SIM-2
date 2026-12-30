using ACL_SIM_2.ViewModels;
using static ACL_SIM_2.ViewModels.CalibrationLamp;
using static ACL_SIM_2.ViewModels.CalibrationStep;

namespace ACL_SIM_2.Tests;

/// <summary>
/// The setup window's calibration lamps and guidance (Manual §7): each lamp lights for its step, the center lamp lights
/// before Done only with the control back at center, and hands off shows when the motor moves (or is about to).
/// </summary>
public class CalibrationGuideTests
{
    [Theory]
    [InlineData(false, false, false, false, false, false, Idle)]
    [InlineData(false, false, true, false, false, false, SetCenter)]
    [InlineData(false, false, true, true, false, false, SetLeft)]
    [InlineData(false, false, true, true, true, false, SetRight)]
    [InlineData(false, false, true, true, true, true, ReturnToCenter)]
    [InlineData(false, true, false, false, false, false, CheckRange)]
    [InlineData(true, true, true, true, true, true, MotorMoving)] // the motor moving wins
    public void StepFor(bool moving, bool checkingRange, bool calibrating, bool center, bool left, bool right, CalibrationStep step)
        => Assert.Equal(step, CalibrationGuide.StepFor(moving, checkingRange, calibrating, center, left, right));

    [Theory]
    //          step            left    center  right   handsOff
    [InlineData(Idle,           Off,    Off,    Off,    Off)]
    [InlineData(SetCenter,      Off,    Active, Off,    Off)]
    [InlineData(SetLeft,        Active, Set,    Off,    Off)]
    [InlineData(SetRight,       Set,    Set,    Active, Off)]
    [InlineData(ReturnToCenter, Set,    Active, Set,    Off)]
    [InlineData(MotorMoving,    Off,    Off,    Off,    Lit)]
    [InlineData(CheckRange,     Active, Set,    Active, Off)]
    public void EachLamp_LightsForItsStep(CalibrationStep step, CalibrationLamp left, CalibrationLamp center,
        CalibrationLamp right, CalibrationLamp handsOff)
    {
        Assert.Equal(left, CalibrationGuide.Left(step, reached: false));
        Assert.Equal(center, CalibrationGuide.Center(step, centerReached: false));
        Assert.Equal(right, CalibrationGuide.Right(step, reached: false));
        Assert.Equal(handsOff, CalibrationGuide.HandsOff(step, centerReached: false));
    }

    [Fact]
    public void MotorMoving_SaysWhatTheMotorIsDoing()
    {
        Assert.Equal("Hands off · Finding ideal moving torque.",
            CalibrationGuide.Text(MotorMoving, false, true, false, "Finding ideal moving torque"));
        Assert.Equal("Hands off · The motor is moving the control.", CalibrationGuide.Text(MotorMoving, false, true, false));
    }

    [Fact]
    public void BackAtCenterBeforeDone_TheCenterLampLights_AndHandsOffWarns()
    {
        Assert.Equal(Lit, CalibrationGuide.Center(ReturnToCenter, centerReached: true));
        Assert.Equal(Active, CalibrationGuide.HandsOff(ReturnToCenter, centerReached: true));
        Assert.Contains("Click Done, then let go", CalibrationGuide.Text(ReturnToCenter, false, false, centerReached: true));
        Assert.Contains("back to center", CalibrationGuide.Text(ReturnToCenter, false, false, centerReached: false));
    }

    [Fact]
    public void RangeCheck_EachEndLightsOnceReached()
    {
        Assert.Equal(Lit, CalibrationGuide.Left(CheckRange, reached: true));
        Assert.Equal(Lit, CalibrationGuide.Right(CheckRange, reached: true));
    }

    [Fact]
    public void Text_PitchSaysForwardAndBack_AndSendPositionHasFiveSteps()
    {
        Assert.Equal("Step 2 of 4 · Move the control to its full forward limit.", CalibrationGuide.Text(SetLeft, true, false, false));
        Assert.Equal("Step 3 of 5 · Move the control to its full right limit.", CalibrationGuide.Text(SetRight, false, true, false));
        Assert.Contains("both stops", CalibrationGuide.Text(ReturnToCenter, false, true, centerReached: true));
        Assert.StartsWith("Step 5 of 5", CalibrationGuide.Text(CheckRange, false, true, false));
    }
}
