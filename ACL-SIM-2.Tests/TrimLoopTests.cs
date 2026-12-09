using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;

namespace ACL_SIM_2.Tests;

[CollectionDefinition(nameof(TrimLoopTests), DisableParallelization = true)]
public class TrimLoopTestsCollection { }

/// <summary>
/// The real trim loop in <see cref="AxisManager"/> (no drive attached: it shifts the trim center and runs the torque
/// assist, the moves are skipped).
/// Regression: with Trim Torque 10 % and Min Torque 1 %, moving the roll axis by hand right after a trim kept the
/// torque at Trim Torque — the end of the trim waited for the control to arrive and read the hand as sagging.
/// </summary>
[Collection(nameof(TrimLoopTests))] // real timing (100 ms polls): not in parallel with other tests
public class TrimLoopTests : IDisposable
{
    private readonly Axis _axis;
    private readonly AxisManager _manager;

    public TrimLoopTests()
    {
        var settings = new AxisSettings
        {
            FullLeftPosition = -10000, FullRightPosition = 10000,
            MinTorquePercent = 1, MaxTorquePercent = 44, TrimTorquePercent = 10,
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

    private Axis Axis => _axis;

    /// <summary>Waits until <paramref name="condition"/> holds (true) or <paramref name="timeoutMs"/> passes (false), running <paramref name="eachStep"/> every 20 ms.</summary>
    private static async Task<bool> WaitForAsync(Func<bool> condition, int timeoutMs, Action? eachStep = null)
    {
        var end = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < end)
        {
            if (condition()) return true;
            eachStep?.Invoke();
            await Task.Delay(20);
        }
        return condition();
    }

    /// <summary>Torque (display %) the axis would apply at <paramref name="encoder"/> right now.</summary>
    private double TorqueAt(double encoder)
        => Axis.ComputeTorque(encoder, Environment.TickCount64).DisplayPercent;

    [Fact]
    public async Task Regression_HandMovingTheControlAfterATrim_TorqueStillReturnsToMinTorque()
    {
        // Hold the trim switch for a second (a new value every 100 ms), up to 2 units.
        // (a new value every 50 ms, faster than the loop polls, like a real held switch) until Trim Torque is fully on
        var trim = 0.0;
        var deadline = Environment.TickCount64 + 3000;
        while (!(Axis.IsTrimming && Axis.TrimAssistLevel(Environment.TickCount64) > 0.99) && Environment.TickCount64 < deadline)
        {
            _manager.ReceiveTrimForTests(trim += 0.05);
            await Task.Delay(50);
        }
        Assert.True(Axis.IsTrimming && Axis.TrimAssistLevel(Environment.TickCount64) > 0.99, "trim assist did not reach Trim Torque while trimming");
        var center = Axis.EncoderCenterOffset;
        // Trim Torque (10 %) for a wheel lagging behind the moving trim center, plus a little for the distance. The loop
        // may still apply the last value sent (one step further), hence a range.
        Assert.InRange(TorqueAt(center - 100), 10.0, 10.0 + 0.02 * (44 - 10));

        // The trim has stopped. The pilot grabs the wheel right away and keeps moving it around near the trim center.
        var hand = center;
        var step = 0;
        var settled = await WaitForAsync(
            () => !Axis.IsTrimming && Axis.TrimAssistLevel(Environment.TickCount64) == 0,
            timeoutMs: 3000,
            eachStep: () => _manager.UpdateEncoderPosition(hand = center + 40 * Math.Sin(++step / 3.0) + step));

        Assert.True(settled, $"torque did not settle after the trim stopped (assist {Axis.TrimAssistLevel(Environment.TickCount64):P0})");
        Assert.Equal(1.0, TorqueAt(Axis.EncoderCenterOffset), 6);  // back to Min Torque at the (final) trim center
        Assert.True(TorqueAt(hand) < 2.0, $"torque near the trim center {TorqueAt(hand):F2} % should be close to Min Torque");
    }

    [Fact]
    public async Task Regression_ControlHeldAheadOfTheTrim_TorqueFallsToMinWithoutJumpingToTrimTorque()
    {
        // The pilot holds the wheel where trim 2.0 will put it (encoder 1111) and trims toward it. While the trim center
        // approaches, the torque is plain position torque and falls; when the trim center reaches the held wheel it must
        // be Min Torque — it used to jump to Trim Torque 10 % there (the assist zone around the trim center).
        var held = TrimMath.TrimmedCenter(0, "Roll", 2.0, Axis.Settings);
        _manager.UpdateEncoderPosition(held);

        // ...and keeps trimming past it to 4 units. Reported: 5, 4, 3, 2, 1, 10, 10, 10. Wanted: 5, 4, 3, 2, 1, met, 1, 2, 3, 4.
        var torques = new List<(double Trim, double Torque)>();
        for (var trim = 0.1; trim <= 4.0 + 1e-9; trim += 0.1)
        {
            _manager.ReceiveTrimForTests(trim);
            await Task.Delay(100);
            var torque = TorqueAt(held);
            // Plain position torque for the distance to the trim center, all the way (no assist for a held control).
            var positional = TorqueMath.PositionalDisplayPercent(held - Axis.EncoderCenterOffset, Axis.Settings, 0.0, 0, false);
            Assert.True(Math.Abs(torque - positional) < 1e-6, $"torque {torque:F2} % instead of position torque {positional:F2} % at trim {trim:F1}");
            torques.Add((Math.Round(trim, 1), torque));
        }

        Assert.Equal(1.0, torques.Single(t => t.Trim == 2.0).Torque, 6); // met: Min Torque
        for (var i = 1; i < torques.Count; i++)
        {
            var falling = torques[i].Trim <= 2.0;
            Assert.True(falling ? torques[i].Torque <= torques[i - 1].Torque + 1e-6 : torques[i].Torque >= torques[i - 1].Torque - 1e-6,
                $"torque {(falling ? "rose" : "fell")} {torques[i - 1].Torque:F2} -> {torques[i].Torque:F2} % at trim {torques[i].Trim:F1}");
            Assert.True(Math.Abs(torques[i].Torque - torques[i - 1].Torque) < 1.0, $"torque jumped {torques[i - 1].Torque:F2} -> {torques[i].Torque:F2} %");
        }
    }

    [Fact]
    public async Task Regression_HandsOffTrim_ControlFollowingClosely_GetsTrimTorque()
    {
        // Nobody holds the wheel: the motor moves it along, a few units behind the trim center. It must get the full
        // Trim Torque 10 % (after the 500 ms fade-in) — it got next to nothing when the assist was phased with the lag.
        var torques = new List<double>();
        for (var trim = 0.05; trim <= 2.0 + 1e-9; trim += 0.05) // a new value every 50 ms
        {
            _manager.ReceiveTrimForTests(trim);
            await Task.Delay(50);
            _manager.UpdateEncoderPosition(Axis.EncoderCenterOffset - 10); // following closely
            torques.Add(TorqueAt(Axis.EncoderPosition));
        }

        Assert.False(Axis.TrimControlHeld);
        Assert.All(torques.Skip(14), t => Assert.True(t >= 10.0 - 1e-6, $"torque {t:F2} % while the motor moves the wheel"));
    }

    [Fact]
    public async Task Regression_TrimAssist_DoesNotRiseBeforeATrimMove()
    {
        // The assist used to start ramping as soon as the trim loop started (~150 ms before the first move on hardware),
        // raising the torque while the drive still pushed toward its old command: the wheel jerked the wrong way.
        _manager.ReceiveTrimForTests(0.0); // a trim value that does not move the trim center
        Assert.True(await WaitForAsync(() => Axis.IsTrimming, 1000));
        var maxAssist = 0.0;
        await WaitForAsync(() => false, 400, () => maxAssist = Math.Max(maxAssist, Axis.TrimAssistLevel(Environment.TickCount64)));
        Assert.Equal(0.0, maxAssist, 9);

        _manager.ReceiveTrimForTests(0.5); // a real move: now it rises
        Assert.True(await WaitForAsync(() => Axis.TrimAssistLevel(Environment.TickCount64) > 0.99, 1500), "assist did not rise with the trim move");
    }

    /// <summary>Trims up to <paramref name="units"/>, leaving the wheel <paramref name="short_"/> units short, and waits for the trim to finish.</summary>
    private async Task<double> TrimUpLeavingTheWheelShortAsync(double units, double short_)
    {
        for (var trim = 0.1; trim <= units + 1e-9; trim += 0.1)
        {
            _manager.ReceiveTrimForTests(trim);
            await Task.Delay(50);
        }
        _manager.UpdateEncoderPosition(TrimMath.TrimmedCenter(0, "Roll", units, Axis.Settings) - short_);
        Assert.True(await WaitForAsync(() => !Axis.IsTrimming && Axis.TrimAssistLevel(Environment.TickCount64) == 0, 4000));
        return Axis.EncoderPosition;
    }

    [Fact]
    public async Task Regression_WheelLeftShortByTheLastTrim_TrimBack_GetsTrimTorque()
    {
        // 2026-12-07: trim right left the wheel 173 units short; trimming left counted it as held by hand ("ahead" of the
        // trim center moving toward it) and the whole trim ran at Min Torque, too weak to move it.
        var resting = await TrimUpLeavingTheWheelShortAsync(1.0, 173);

        var maxAssist = 0.0;
        var trim = 1.0;
        for (var i = 0; i < 20; i++)
        {
            _manager.ReceiveTrimForTests(trim -= 0.05);
            await Task.Delay(50);
            if (Axis.EncoderCenterOffset < resting - 50) // the trim center has passed the wheel: the motor drags it along
                maxAssist = Math.Max(maxAssist, Axis.EffectiveTrimAssist(Environment.TickCount64));
        }

        Assert.False(Axis.TrimControlHeld, "the wheel left short by the last trim was counted as held by hand");
        Assert.True(maxAssist > 0.9, $"assist only {maxAssist:P0} once the trim center had passed the wheel");
    }

    [Fact]
    public async Task WheelMovedByHandSinceTheLastTrim_AheadOfTheTrim_IsStillHeld()
    {
        var resting = await TrimUpLeavingTheWheelShortAsync(1.0, 0);
        _manager.UpdateEncoderPosition(resting - 400); // the pilot moves the wheel and holds it where the trim is going

        var trim = 1.0;
        for (var i = 0; i < 4; i++)
        {
            _manager.ReceiveTrimForTests(trim -= 0.05);
            await Task.Delay(100);
        }

        Assert.True(Axis.TrimControlHeld);
        Assert.Equal(0.0, Axis.EffectiveTrimAssist(Environment.TickCount64), 9);
    }

    [Fact]
    public async Task ShortTrim_StillGetsFullTrimTorqueBeforeFadingOut()
    {
        // One trim value only: the trim settles no earlier than when the assist has fully ramped up.
        var maxAssist = 0.0;
        _manager.ReceiveTrimForTests(0.1);
        await WaitForAsync(() => false, 1500, () => maxAssist = Math.Max(maxAssist, Axis.TrimAssistLevel(Environment.TickCount64)));
        // It peaks at full just as the fade-out starts; sampled every 20 ms.
        Assert.True(maxAssist > 0.95, $"assist only reached {maxAssist:P0}");
    }

    [Fact]
    public async Task ControlLeftAlone_TorqueReturnsToMinTorqueSoonAfterTheTrimStops()
    {
        _manager.ReceiveTrimForTests(-1.0);
        Assert.True(await WaitForAsync(() => Axis.IsTrimming, 1000));
        Assert.True(await WaitForAsync(() => Axis.TrimAssistLevel(Environment.TickCount64) > 0.5, 1000), "assist did not rise");

        // No drive: the trim is settled once the assist is fully up; then a 500 ms fade back to Min Torque.
        Assert.True(await WaitForAsync(() => Axis.TrimAssistLevel(Environment.TickCount64) == 0, 1500), "torque did not return to Min Torque");
        Assert.Equal(1.0, TorqueAt(Axis.EncoderCenterOffset), 6);
        Assert.True(await WaitForAsync(() => !Axis.IsTrimming, 1000));
    }

    [Fact]
    public async Task TrimHeldOn_KeepsTrimTorqueUntilItStops()
    {
        // A held trim switch: a new value every 100 ms for 1.5 s.
        var trim = 0.0;
        _manager.ReceiveTrimForTests(trim += 0.05);
        var stillTrimming = true;
        for (var i = 0; i < 15; i++)
        {
            await Task.Delay(100);
            _manager.ReceiveTrimForTests(trim += 0.05);
            if (i >= 8) stillTrimming &= Axis.IsTrimming && Axis.TrimAssistLevel(Environment.TickCount64) > 0.99;
        }
        Assert.True(stillTrimming, "assist dropped while the trim was still changing");

        Assert.True(await WaitForAsync(() => !Axis.IsTrimming && Axis.TrimAssistLevel(Environment.TickCount64) == 0, 4000));
    }
}
