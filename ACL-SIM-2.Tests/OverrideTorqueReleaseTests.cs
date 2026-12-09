using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;

namespace ACL_SIM_2.Tests;

/// <summary>
/// After a manual autopilot override the torque leaves Moving Torque at once, ramped, instead of staying there for the
/// whole return to trim (2026-12-09, Roll: 50 % for 2-3 s with the pilot's hand on the wheel).
/// </summary>
[Collection(nameof(TrimLoopTests))] // real timing: not in parallel with other tests
public class OverrideTorqueReleaseTests : IDisposable
{
    private readonly Axis _axis;
    private readonly AxisManager _manager;

    public OverrideTorqueReleaseTests()
    {
        var settings = new AxisSettings
        {
            FullLeftPosition = -10000, FullRightPosition = 10000,
            MinTorquePercent = 2, MaxTorquePercent = 40, MovingTorquePercentage = 50,
            RS485Ip = "",
        };
        _axis = new Axis("Roll", settings);
        _manager = new AxisManager("Roll", _axis, observer: null, modbusClient: null, modbusLock: null, proSimManager: null, logger: null);
        _manager.SetCenteredForTests(0);
    }

    public void Dispose()
    {
        try { _manager.Dispose(); } catch { }
    }

    private static async Task<bool> WaitForAsync(Func<bool> condition, int timeoutMs)
    {
        var end = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < end)
        {
            if (condition()) return true;
            await Task.Delay(10);
        }
        return condition();
    }

    [Fact]
    public async Task Release_LeavesMovingTorque_WithoutAStep_AndEndsAtTheNormalTorque()
    {
        _axis.MotorIsMoving = true; // the autopilot flies the control
        await _manager.UpdateTorqueAsync();
        Assert.Equal(50, _manager.AppliedTorqueDisplay, 3);

        _manager.ReleaseMovingTorque(300);
        Assert.False(_axis.MotorIsMoving);

        await _manager.UpdateTorqueAsync();
        Assert.True(_manager.AppliedTorqueDisplay > 10, $"stepped down to {_manager.AppliedTorqueDisplay:F1} %");

        Assert.True(await WaitForAsync(() => Math.Abs(_manager.AppliedTorqueDisplay - 2) < 1e-6, 1500),
            $"torque {_manager.AppliedTorqueDisplay:F1} %, expected Min Torque 2 %");
    }
}
