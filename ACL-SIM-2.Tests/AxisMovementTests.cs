using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Hardware;
using ACL_SIM_2.Services.Infrastructure;
using EasyModbus;

namespace ACL_SIM_2.Tests;

/// <summary>
/// Tests for <see cref="AxisMovement"/> maths and guard behaviour (Manual §12 Position Movement Test).
/// No hardware: a disconnected ModbusClient is used.
/// </summary>
public class AxisMovementTests
{
    private sealed class ListLogger : IAppLogger
    {
        public List<string> Lines { get; } = new();
        public void Log(string message) => Lines.Add(message);
    }

    private static Axis MakeAxis(double left = -1000, double right = 2000, double offset = 0)
    {
        var a = new Axis("Roll", new AxisSettings { FullLeftPosition = left, FullRightPosition = right });
        a.EncoderCenterOffset = offset;
        return a;
    }

    [Fact]
    public void Constructor_NullAxis_Throws() =>
        Assert.Throws<ArgumentNullException>(() => new AxisMovement(null!));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(100, 2000)]
    [InlineData(50, 1000)]
    [InlineData(-100, -1000)]
    [InlineData(-50, -500)]
    public void PercentToEncoderPosition_InterpolatesPerSide(double percent, int expected)
    {
        var m = new AxisMovement(MakeAxis());
        Assert.Equal(expected, m.PercentToEncoderPosition(percent));
    }

    [Fact]
    public void PercentToEncoderPosition_AddsCenterOffset()
    {
        var m = new AxisMovement(MakeAxis(offset: 12345));
        Assert.Equal(12345, m.PercentToEncoderPosition(0));
        Assert.Equal(14345, m.PercentToEncoderPosition(100));
        Assert.Equal(11345, m.PercentToEncoderPosition(-100));
    }

    [Fact]
    public void PercentToEncoderPosition_SymmetricRangeIsSymmetric()
    {
        var m = new AxisMovement(MakeAxis(-1500, 1500));
        Assert.Equal(-m.PercentToEncoderPosition(37), m.PercentToEncoderPosition(-37));
    }

    [Fact]
    public void MoveToward_WithoutModbus_ReturnsTrueAndLogs()
    {
        var log = new ListLogger();
        var m = new AxisMovement(MakeAxis(), modbusClient: null, logger: log);
        Assert.True(m.MoveToward(50));
        Assert.Contains(log.Lines, l => l.Contains("unavailable"));
    }

    [Fact]
    public void MoveToward_DisconnectedClient_ReturnsTrue()
    {
        var m = new AxisMovement(MakeAxis(), new ModbusClient());
        Assert.True(m.MoveToward(-20));
    }

    [Fact]
    public void GoToPosition_WithoutModbus_DoesNotThrow()
    {
        var log = new ListLogger();
        new AxisMovement(MakeAxis(), null, logger: log).GoToPosition(500); // out-of-range input is clamped
        Assert.Contains(log.Lines, l => l.Contains("GoToPosition"));
    }

    [Fact]
    public void MoveRelative_Zero_IsNoOp()
    {
        var log = new ListLogger();
        new AxisMovement(MakeAxis(), null, logger: log).MoveRelative(0, 5);
        Assert.Empty(log.Lines);
    }

    [Fact]
    public void MoveRelative_NoClient_Throws_SoCallersCanReportServoUnavailable()
        => Assert.Throws<InvalidOperationException>(() => new AxisMovement(MakeAxis()).MoveRelative(100, 5));

    [Fact]
    public void IsAvailable_FalseWithoutClientOrEncoder()
    {
        Assert.False(new AxisMovement(MakeAxis()).IsAvailable);
        Assert.False(new AxisMovement(MakeAxis(), new ModbusClient()).IsAvailable);
    }

    [Fact]
    public void Stop_Reset_BeginMove_RefreshTimeout_NeverThrowWithoutClient()
    {
        var m = new AxisMovement(MakeAxis());
        m.Stop(); m.Reset(); m.BeginMove(); m.RefreshMoveTimeout(); m.ReapplyCurrentTarget();
    }
}
