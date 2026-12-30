using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;

namespace ACL_SIM_2.Tests;

/// <summary>Tests that run on real time (Task.Delay, Environment.TickCount64): not in parallel with each other.</summary>
[CollectionDefinition(RealTimeCollection.RealTime, DisableParallelization = true)]
public class RealTimeCollection
{
    public const string RealTime = "Real time";
}

/// <summary>
/// The real trim loop in <see cref="AxisManager"/> (no drive attached: it shifts the trim center and runs the torque
/// assist, the moves are skipped), on simulated time: the trim loop's clock and waits are <see cref="_clock"/>'s, and the
/// pilot's inputs (trim values, the hand on the wheel) arrive at exact simulated times through
/// <see cref="SimulatedServo.OnTick"/>. They used to run on real time and failed now and then on a busy machine.
/// Regression: with Trim Torque 10 % and Min Torque 1 %, moving the roll axis by hand right after a trim kept the
/// torque at Trim Torque — the end of the trim waited for the control to arrive and read the hand as sagging.
/// </summary>
public class TrimLoopTests : IDisposable
{
    private readonly SimulatedServo _clock = new() { IsAvailable = false }; // the simulated time only: no drive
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
        _manager = new AxisManager("Roll", _axis, observer: null, modbusClient: null, modbusLock: null, simulator: null, logger: null);
        _manager.UseTrimClockForTests(() => _clock.NowMs, ms => _clock.Delay(ms, CancellationToken.None));
        _manager.SetCenteredForTests(0);
    }

    public void Dispose()
    {
        try { _manager.Dispose(); } catch { }
    }

    private Axis Axis => _axis;
    private long Now => _clock.NowMs;

    /// <summary>Torque (display %) the axis would apply at <paramref name="encoder"/> right now.</summary>
    private double TorqueAt(double encoder) => Axis.ComputeTorque(encoder, Now).DisplayPercent;

    private double Assist => Axis.TrimAssistLevel(Now);

    /// <summary>
    /// Sends the first trim value (which starts the trim loop; the inputs after it come from <see cref="SimulatedServo.OnTick"/>,
    /// which runs inside the loop's waits) and waits until the loop, including any restart of it, has finished.
    /// </summary>
    private async Task TrimAsync(double firstValue)
    {
        _manager.ReceiveTrimForTests(firstValue);
        while (true)
        {
            var loop = _manager.TrimLoopTaskForTests!;
            await loop.WaitAsync(TimeSpan.FromSeconds(10));
            if (ReferenceEquals(loop, _manager.TrimLoopTaskForTests)) break;
        }
        _clock.OnTick = null;
    }

    [Fact]
    public async Task Regression_HandMovingTheControlAfterATrim_TorqueStillReturnsToMinTorque()
    {
        // Hold the trim switch (a new value every 50 ms, like a real held switch) until Trim Torque is fully on.
        var trim = 0.05;
        long nextTrim = 50, nextHand = 0, stoppedAt = -1;
        double center = double.NaN, torqueBehind = double.NaN, hand = double.NaN;
        var step = 0;
        _clock.OnTick = () =>
        {
            if (stoppedAt < 0)
            {
                if (Axis.IsTrimming && Assist > 0.99)
                {
                    stoppedAt = Now;
                    center = Axis.EncoderCenterOffset;
                    // Trim Torque (10 %) for a wheel lagging behind the moving trim center, the assist at 0.99 or more.
                    torqueBehind = TorqueAt(center - 100);
                }
                else if (Now >= nextTrim && Now < 3000)
                {
                    nextTrim += 50;
                    _manager.ReceiveTrimForTests(trim += 0.05);
                }
                return;
            }

            // The trim has stopped. The pilot grabs the wheel right away and keeps moving it around near the trim center.
            if (Now >= nextHand)
            {
                nextHand = Now + 20;
                _manager.UpdateEncoderPosition(hand = center + 40 * Math.Sin(++step / 3.0) + step);
            }
        };

        await TrimAsync(trim);

        Assert.True(stoppedAt >= 0, "trim assist did not reach Trim Torque while trimming");
        Assert.InRange(torqueBehind, 9.9, 10.0 + 0.02 * (44 - 10));
        Assert.False(Axis.IsTrimming);
        Assert.Equal(0.0, Assist, 9);
        Assert.True(Now - stoppedAt <= 3000, $"torque settled {Now - stoppedAt} ms after the trim stopped");
        Assert.Equal(1.0, TorqueAt(Axis.EncoderCenterOffset), 6);  // back to Min Torque at the (final) trim center
        Assert.True(TorqueAt(hand) < 2.0, $"torque near the trim center {TorqueAt(hand):F2} % should be close to Min Torque");
    }

    [Fact]
    public async Task Regression_ControlHeldAheadOfTheTrim_TorqueFallsToMinWithoutJumpingToTrimTorque()
    {
        // The pilot holds the wheel where trim 2.0 will put it (encoder 1111) and trims toward it. While the trim center
        // approaches, the torque is plain position torque and falls; when the trim center reaches the held wheel it must
        // be Min Torque — it used to jump to Trim Torque 10 % there (the assist zone around the trim center).
        var rollCurve = new FeelCurve(FeelCurveConfig.Aileron737);
        var held = TrimMath.TrimmedCenter(0, "Roll", 2.0, Axis.Settings);
        _manager.UpdateEncoderPosition(held);

        // ...and keeps trimming past it to 4 units, a value every 100 ms. Reported: 5, 4, 3, 2, 1, 10, 10, 10.
        // Wanted: 5, 4, 3, 2, 1, met, 1, 2, 3, 4.
        var torques = new List<(double Trim, double Torque)>();
        var notPositional = new List<string>();
        var trim = 0.1;
        // Checked 1 ms after each loop poll (TrimMoveController.PollMs = 100), once the loop has seen where the wheel is:
        // without a drive the assist may start in the first poll, before the held wheel is noticed (on hardware it waits
        // for the drive command to pass the wheel, TrimMath.TrimAssistMayStart).
        long next = TrimMoveController.PollMs + 1;
        _clock.OnTick = () =>
        {
            if (Now != next || trim > 4.0 + 1e-9) return;
            var torque = TorqueAt(held);
            // Plain position torque for the distance to the trim center, all the way (no assist for a held control).
            var positional = TorqueMath.PositionalDisplayPercent(held - Axis.EncoderCenterOffset, Axis.Settings, 0.0, 0, 0.0, rollCurve);
            if (Math.Abs(torque - positional) >= 1e-6)
                notPositional.Add($"torque {torque:F2} % instead of position torque {positional:F2} % at trim {trim:F1}");
            torques.Add((Math.Round(trim, 1), torque));
            trim += 0.1;
            next += 100;
            if (trim <= 4.0 + 1e-9) _manager.ReceiveTrimForTests(trim);
        };

        await TrimAsync(trim);

        Assert.True(notPositional.Count == 0, string.Join("\n", notPositional));
        Assert.Equal(40, torques.Count);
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
        var trim = 0.05;
        long next = 50;
        _clock.OnTick = () =>
        {
            if (Now != next || trim > 2.0 + 1e-9) return;
            _manager.UpdateEncoderPosition(Axis.EncoderCenterOffset - 10); // following closely
            torques.Add(TorqueAt(Axis.EncoderPosition));
            trim += 0.05;
            next += 50;
            if (trim <= 2.0 + 1e-9) _manager.ReceiveTrimForTests(trim); // a new value every 50 ms
        };

        await TrimAsync(trim);

        Assert.Equal(40, torques.Count);
        Assert.False(Axis.TrimControlHeld);
        Assert.All(torques.Skip(14), t => Assert.True(t >= 10.0 - 1e-6, $"torque {t:F2} % while the motor moves the wheel"));
    }

    [Fact]
    public async Task Regression_TrimAssist_DoesNotRiseBeforeATrimMove()
    {
        // The assist used to start ramping as soon as the trim loop started (~150 ms before the first move on hardware),
        // raising the torque while the drive still pushed toward its old command: the wheel jerked the wrong way.
        long trimmingAt = -1, movedAt = -1, fullAt = -1;
        var maxAssistBeforeMove = 0.0;
        _clock.OnTick = () =>
        {
            if (trimmingAt < 0)
            {
                if (Axis.IsTrimming) trimmingAt = Now;
                return;
            }
            if (movedAt < 0)
            {
                maxAssistBeforeMove = Math.Max(maxAssistBeforeMove, Assist);
                if (Now - trimmingAt < 400) return;
                movedAt = Now;
                _manager.ReceiveTrimForTests(0.5); // a real move: now it rises
                return;
            }
            if (fullAt < 0 && Assist > 0.99) fullAt = Now;
        };

        await TrimAsync(0.0); // a trim value that does not move the trim center

        Assert.True(trimmingAt >= 0 && trimmingAt <= 1000, $"trimming started at {trimmingAt} ms");
        Assert.True(movedAt >= 0, "the trim ended before the real move");
        Assert.Equal(0.0, maxAssistBeforeMove, 9);
        Assert.True(fullAt >= 0 && fullAt - movedAt <= 1500, $"assist did not rise with the trim move (full at {fullAt} ms, move at {movedAt} ms)");
    }

    /// <summary>
    /// Trims up to <paramref name="units"/> (0.1 every 50 ms), leaving the wheel <paramref name="short_"/> units short,
    /// and waits for the trim to finish. Returns where the wheel rests.
    /// </summary>
    private async Task<double> TrimUpLeavingTheWheelShortAsync(double units, double short_)
    {
        var trim = 0.1;
        long next = 50;
        _clock.OnTick = () =>
        {
            if (Now != next) return;
            next += 50;
            if (trim + 0.1 <= units + 1e-9)
                _manager.ReceiveTrimForTests(trim += 0.1);
            else if (!double.IsNaN(trim))
            {
                trim = double.NaN;
                _manager.UpdateEncoderPosition(TrimMath.TrimmedCenter(0, "Roll", units, Axis.Settings) - short_);
            }
        };

        await TrimAsync(trim);

        Assert.False(Axis.IsTrimming);
        Assert.Equal(0.0, Assist, 9);
        return Axis.EncoderPosition;
    }

    [Fact]
    public async Task Regression_WheelLeftShortByTheLastTrim_TrimBack_GetsTrimTorque()
    {
        // Trim right left the wheel 173 units short; trimming left counted it as held by hand ("ahead" of the
        // trim center moving toward it) and the whole trim ran at Min Torque, too weak to move it.
        var resting = await TrimUpLeavingTheWheelShortAsync(1.0, 173);

        var maxAssist = 0.0;
        var trim = 1.0 - 0.05;
        var sent = 1;
        var next = Now + 50;
        _clock.OnTick = () =>
        {
            if (Now != next || sent > 20) return;
            if (Axis.EncoderCenterOffset < resting - 50) // the trim center has passed the wheel: the motor drags it along
                maxAssist = Math.Max(maxAssist, Axis.EffectiveTrimAssist(Now));
            next += 50;
            if (sent++ < 20) _manager.ReceiveTrimForTests(trim -= 0.05);
        };

        await TrimAsync(trim);

        Assert.False(Axis.TrimControlHeld, "the wheel left short by the last trim was counted as held by hand");
        Assert.True(maxAssist > 0.9, $"assist only {maxAssist:P0} once the trim center had passed the wheel");
    }

    [Fact]
    public async Task WheelMovedByHandSinceTheLastTrim_AheadOfTheTrim_IsStillHeld()
    {
        var resting = await TrimUpLeavingTheWheelShortAsync(1.0, 0);
        _manager.UpdateEncoderPosition(resting - 400); // the pilot moves the wheel and holds it where the trim is going

        var trim = 1.0 - 0.05;
        var sent = 1;
        var next = Now + 100;
        bool? held = null;
        var assist = double.NaN;
        _clock.OnTick = () =>
        {
            if (Now != next || held != null) return;
            next += 100;
            if (sent++ < 4)
            {
                _manager.ReceiveTrimForTests(trim -= 0.05);
                return;
            }
            held = Axis.TrimControlHeld; // 100 ms after the 4th value
            assist = Axis.EffectiveTrimAssist(Now);
        };

        await TrimAsync(trim);

        Assert.True(held);
        Assert.Equal(0.0, assist, 9);
    }

    [Fact]
    public async Task ShortTrim_StillGetsFullTrimTorqueBeforeFadingOut()
    {
        // One trim value only: the trim settles no earlier than when the assist has fully ramped up.
        var maxAssist = 0.0;
        _clock.OnTick = () => maxAssist = Math.Max(maxAssist, Assist);

        await TrimAsync(0.1);

        Assert.True(maxAssist > 0.95, $"assist only reached {maxAssist:P0}");
    }

    [Fact]
    public async Task ControlLeftAlone_TorqueReturnsToMinTorqueSoonAfterTheTrimStops()
    {
        long trimmingAt = -1, halfAt = -1, zeroAt = -1;
        var torqueAtZero = double.NaN;
        _clock.OnTick = () =>
        {
            if (trimmingAt < 0 && Axis.IsTrimming) trimmingAt = Now;
            if (halfAt < 0 && Assist > 0.5) halfAt = Now;
            if (halfAt >= 0 && zeroAt < 0 && Assist == 0)
            {
                zeroAt = Now;
                torqueAtZero = TorqueAt(Axis.EncoderCenterOffset);
            }
        };

        await TrimAsync(-1.0);

        Assert.True(trimmingAt >= 0 && trimmingAt <= 1000, $"trimming started at {trimmingAt} ms");
        Assert.True(halfAt >= 0 && halfAt - trimmingAt <= 1000, "assist did not rise");
        // No drive: the trim is settled once the assist is fully up; then a 500 ms fade back to Min Torque.
        Assert.True(zeroAt >= 0 && zeroAt - halfAt <= 1500, "torque did not return to Min Torque");
        Assert.Equal(1.0, torqueAtZero, 6);
        Assert.False(Axis.IsTrimming);
        Assert.True(Now - zeroAt <= 1000, $"still trimming {Now - zeroAt} ms after the torque was back to Min Torque");
    }

    [Fact]
    public async Task TrimHeldOn_KeepsTrimTorqueUntilItStops()
    {
        // A held trim switch: a new value every 100 ms for 1.5 s.
        var trim = 0.05;
        var i = 0;
        long next = 100, lastSentAt = 0;
        var stillTrimming = true;
        _clock.OnTick = () =>
        {
            if (Now != next || i >= 15) return;
            next += 100;
            lastSentAt = Now;
            _manager.ReceiveTrimForTests(trim += 0.05);
            if (i >= 8) stillTrimming &= Axis.IsTrimming && Assist > 0.99;
            i++;
        };

        await TrimAsync(trim);

        Assert.Equal(15, i);
        Assert.True(stillTrimming, "assist dropped while the trim was still changing");
        Assert.False(Axis.IsTrimming);
        Assert.Equal(0.0, Assist, 9);
        Assert.True(Now - lastSentAt <= 4000, $"the trim ended {Now - lastSentAt} ms after the last value");
    }
}
