using ACL_SIM_2.Models;
using ACL_SIM_2.Services;

namespace ACL_SIM_2.Tests;

public class TrimMathTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(9, 50)]
    [InlineData(4.5, 25)]
    [InlineData(-9, -50)]
    [InlineData(20, 50)]     // clamped
    public void Roll_ScalesPlusMinus9_ToPlusMinus50Percent(double raw, double expected)
        => Assert.Equal(expected, TrimMath.ScaleTrimToPercent("Roll", raw), 6);

    [Theory]
    [InlineData(15, 50)]
    [InlineData(-7.5, -25)]
    [InlineData(-30, -50)]
    public void Rudder_ScalesPlusMinus15_ToPlusMinus50Percent(double raw, double expected)
        => Assert.Equal(expected, TrimMath.ScaleTrimToPercent("rudder", raw), 6);

    [Theory]
    [InlineData("Pitch")]
    [InlineData("Tiller")]
    public void AxesWithoutTrim_ReturnZero(string axis)
        => Assert.Equal(0, TrimMath.ScaleTrimToPercent(axis, 5));

    [Fact]
    public void Offset_UsesPerSideCalibratedRange()
    {
        var s = new AxisSettings { FullLeftPosition = -1000, FullRightPosition = 3000 };
        Assert.Equal(1500, TrimMath.TrimPercentToEncoderOffset(50, s), 6);
        Assert.Equal(-500, TrimMath.TrimPercentToEncoderOffset(-50, s), 6);
    }

    [Fact]
    public void TrimmedCenter_IsCalibratedCenterPlusTrimOffset()
    {
        var s = new AxisSettings { FullLeftPosition = -2000, FullRightPosition = 2000 };
        Assert.Equal(10_000 + 1000, TrimMath.TrimmedCenter(10_000, "Roll", 9, s), 6);
        Assert.Equal(10_000, TrimMath.TrimmedCenter(10_000, "Roll", 0, s), 6);
        Assert.Equal(10_000, TrimMath.TrimmedCenter(10_000, "Pitch", 9, s), 6);
    }
}
