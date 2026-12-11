using ACL_SIM_2.Models;

namespace ACL_SIM_2.Tests;

/// <summary>The setup window's calibration steps (<see cref="AxisCalibration"/>; Manual §7 Axis Setup – Position Calibration).</summary>
public class AxisCalibrationTests
{
    private readonly Axis _axis = new("Roll", new AxisSettings { FullLeftPosition = -1000, FullRightPosition = 1000 });
    private readonly AxisCalibration _calibration;

    public AxisCalibrationTests()
    {
        _axis.EncoderCenterOffset = 123;
        _calibration = new AxisCalibration(_axis);
        _calibration.Begin();
    }

    [Fact]
    public void SetCenter_MakesTheControlTheAxisCenter_AndShowsItAsZero()
    {
        _calibration.SetCenter(5000);
        Assert.Equal(5000, _axis.EncoderCenterOffset);
        Assert.Equal(0, _axis.Settings.CenterPosition);
        Assert.Equal(0, _calibration.DisplayPosition(5000));
        Assert.Equal(-300, _calibration.DisplayPosition(4700));
    }

    [Fact]
    public void Ends_AreSavedAsDistancesFromTheCenter()
    {
        _calibration.SetCenter(5000);
        Assert.Equal(-3000, _calibration.SetFullLeft(2000));
        Assert.Equal(4000, _calibration.SetFullRight(9000));
        Assert.Equal(-3000, _axis.Settings.FullLeftPosition);
        Assert.Equal(4000, _axis.Settings.FullRightPosition);

        Assert.False(_calibration.Finish());
        Assert.Equal(5000, _axis.EncoderCenterOffset);
        Assert.False(_axis.Settings.ReversedMotor);
    }

    [Fact]
    public void Finish_FullLeftRightOfFullRight_MeansReversed_AndFlipsBothEnds()
    {
        _calibration.SetCenter(5000);
        _calibration.SetFullLeft(8000);  // +3000
        _calibration.SetFullRight(1000); // -4000
        Assert.True(_calibration.Finish());
        Assert.True(_axis.Settings.ReversedMotor);
        Assert.Equal(-3000, _axis.Settings.FullLeftPosition);
        Assert.Equal(4000, _axis.Settings.FullRightPosition);
    }

    [Fact]
    public void Finish_WithoutFullRight_DoesNotDecideReversed()
    {
        _calibration.SetCenter(5000);
        _calibration.SetFullLeft(8000);
        Assert.False(_calibration.Finish());
        Assert.False(_axis.Settings.ReversedMotor);
    }

    [Fact]
    public void Finish_WithoutSetCenter_KeepsTheAxisCenter()
    {
        // Done straight away: the center found by the last Center Controls stays (it used to become raw encoder 0).
        Assert.False(_calibration.Finish());
        Assert.Equal(123, _axis.EncoderCenterOffset);
    }

    [Fact]
    public void Finish_PutsTheCenterSetThisSessionBack()
    {
        _calibration.SetCenter(5000);
        _axis.EncoderCenterOffset = 777; // changed meanwhile
        _calibration.Finish();
        Assert.Equal(5000, _axis.EncoderCenterOffset);
        Assert.Equal(4700, _calibration.DisplayPosition(4700)); // no calibration offset any more
    }

    [Fact]
    public void SetCenterAgain_ClearsTheEnds_AndSetFullLeftClearsFullRight()
    {
        _calibration.SetCenter(5000);
        _calibration.SetFullLeft(2000);
        _calibration.SetFullRight(9000);
        _calibration.SetFullLeft(2100);
        Assert.True(_calibration.IsFullLeftSet);
        Assert.False(_calibration.IsFullRightSet);
        _calibration.SetCenter(5100);
        Assert.False(_calibration.IsFullLeftSet);
        Assert.False(_calibration.IsFullRightSet);
    }

    [Fact]
    public void Begin_ClearsAllSteps()
    {
        _calibration.SetCenter(5000);
        _calibration.SetFullLeft(2000);
        _calibration.Begin();
        Assert.False(_calibration.IsCenterSet);
        Assert.False(_calibration.IsFullLeftSet);
        Assert.Equal(4700, _calibration.DisplayPosition(4700));
    }

    [Theory]
    [InlineData(0, 0.8, true)]
    [InlineData(0, 1.0, false)]
    [InlineData(1, -98.5, true)]
    [InlineData(1, 0.0, false)]
    [InlineData(2, 100.0, true)]
    [InlineData(2, -100.0, false)]
    public void ProSim_MustShowTheControlWhereTheNextStepExpectsIt(int stepsDone, double proSim, bool expected)
    {
        if (stepsDone >= 1) _calibration.SetCenter(5000);
        if (stepsDone >= 2) _calibration.SetFullLeft(2000);
        Assert.Equal(expected, _calibration.ProSimMatchesNextStep(proSim));
    }
}
