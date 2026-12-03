using ACL_SIM_2.Services;
using EasyModbus;

namespace ACL_SIM_2.Tests;

public class AxisTorqueControlTests
{
    private static AxisTorqueControl Make(bool enabled) =>
        new AxisTorqueControl(enabled, 1, new ModbusClient(), new object());

    [Fact]
    public void Constructor_NullClient_Throws() =>
        Assert.Throws<ArgumentNullException>(() => new AxisTorqueControl(true, 1, null!, new object()));

    [Fact]
    public void Constructor_NullLock_Throws() =>
        Assert.Throws<ArgumentNullException>(() => new AxisTorqueControl(true, 1, new ModbusClient(), null!));

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // enabled but disconnected: must silently skip
    public void Setters_DoNotThrow_WhenDisabledOrDisconnected(bool enabled)
    {
        using var t = Make(enabled);
        t.SetTorqueRight(10); t.SetTorqueLeft(10); t.SetTorqueBoth(10, 10);
        t.SetCenteringSpeed(100); t.SetDampening(50);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GetExternalTorque_ReturnsZero_WhenDisabledOrDisconnected(bool enabled)
    {
        using var t = Make(enabled);
        Assert.Equal(0, t.GetExternalTorque());
    }

    [Fact]
    public void Dispose_Twice_DoesNotThrow()
    {
        var t = Make(true); t.Dispose(); t.Dispose();
    }
}
