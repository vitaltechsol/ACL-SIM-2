using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Hardware;

namespace ACL_SIM_2.Tests;

/// <summary>
/// <see cref="TrimMoveController"/> on simulated time: the clock and every wait are the <see cref="SimulatedServo"/>'s,
/// so a whole trim runs in microseconds and the same way every time. New trim values arrive at exact simulated times
/// through <see cref="SimulatedServo.OnTick"/>. Axis travel ±10000: a 10 % trim is 1000 units.
/// </summary>
public class TrimMoveControllerTests
{
    private sealed class FakeHost(SimulatedServo servo, Axis axis) : ITrimHost
    {
        public bool IsTrimBlocked { get; set; }
        public bool IsSimPaused { get; set; }
        public double TrimBaseCenter { get; set; }
        public double LatestEncoderPosition => servo.Feedback;
        public double AppliedTorqueDisplay => 5;
        public void ApplyCenterOffset(double encoderCenterOffset) => axis.EncoderCenterOffset = encoderCenterOffset;
        public void UpdateTorque() { }

        public bool TryReadDriveTorque(out int driveTorque)
        {
            driveTorque = 0;
            return false;
        }
    }

    private readonly SimulatedServo _servo = new() { UseRpmSpeed = true };
    private readonly Axis _axis;
    private readonly FakeHost _host;
    private readonly TrimMoveController _trim;
    private readonly List<string> _log = new();

    public TrimMoveControllerTests()
    {
        _axis = new Axis("Roll", new AxisSettings
        {
            FullLeftPosition = -10000, FullRightPosition = 10000,
            MinTorquePercent = 1, MaxTorquePercent = 44, TrimTorquePercent = 10, MotorSpeedRpm = 50,
        });
        _host = new FakeHost(_servo, _axis);
        _trim = new TrimMoveController(_servo, _axis, _host, _log.Add,
            clock: () => _servo.NowMs, delay: ms => _servo.Delay(ms, CancellationToken.None));
    }

    private static double Units(double trimPercent) => trimPercent / 100.0 * 10000;

    /// <summary>Waits (real time) until the trim loop, including any restart of it, has finished.</summary>
    private async Task RunToEndAsync()
    {
        while (true)
        {
            var loop = _trim.LoopTask!;
            await loop.WaitAsync(TimeSpan.FromSeconds(10));
            if (ReferenceEquals(loop, _trim.LoopTask)) return;
        }
    }

    [Fact]
    public async Task ATrim_MovesTheDriveCommandToTheTrimCenter_ThenEndsWithTheAssistFadedOut()
    {
        _trim.Schedule(10);
        await RunToEndAsync();

        Assert.Equal(Units(10), _axis.EncoderCenterOffset);
        Assert.InRange(_servo.Command, Units(10) - 5, Units(10) + 5); // within the trim tolerance (0.05 % of travel)
        Assert.False(_axis.IsTrimming);
        Assert.Equal(0.0, _axis.TrimAssistLevel(_servo.NowMs), 9);
        Assert.Equal(new[] { TrimMoveController.DriveFilterMs }, _servo.RampRequests); // drive filter on while trimming
    }

    [Fact]
    public async Task AHeldTrim_SizesEachMoveFromWhereTheIssuedMovesEnd_NeverAddingDistanceTwice()
    {
        // ProSim sends a new value about every 210 ms while the trim switch is held: 1 %, 2 %, ... 10 %.
        var next = 2;
        _servo.OnTick = () =>
        {
            if (next <= 10 && _servo.NowMs >= (next - 1) * 210L) _trim.Schedule(next++);
        };

        _trim.Schedule(1);
        await RunToEndAsync();

        Assert.Equal(Units(10), _servo.MoveLog.Sum(m => m.Units)); // sized from the lagging command, it overshoots
        Assert.InRange(_servo.Command, Units(10) - 5, Units(10) + 5);
        Assert.Equal(10, _servo.MoveLog.Count); // one move per new value
        // Each move runs at the RPM that makes it last until the next value is due (~210 ms), not sprint and stop.
        Assert.All(_servo.MoveLog, m =>
        {
            var durationMs = Math.Abs(m.Units) / (m.Rpm * Services.Hardware.AxisMovement.UnitsPerMsAtOneRpm);
            Assert.InRange(durationMs, 150, 300);
        });
    }

    [Fact]
    public async Task TrimBlockedMidway_IssuesNoMoreMoves_AndDropsTheAssist()
    {
        var movesWhenBlocked = -1;
        var next = 2;
        _servo.OnTick = () =>
        {
            if (next <= 10 && _servo.NowMs >= (next - 1) * 210L) _trim.Schedule(next++);
            if (_servo.NowMs == 700) // e.g. the autopilot engages
            {
                _host.IsTrimBlocked = true;
                movesWhenBlocked = _servo.MoveLog.Count;
            }
        };

        _trim.Schedule(1);
        await RunToEndAsync();

        Assert.Equal(movesWhenBlocked, _servo.MoveLog.Count);
        Assert.False(_axis.IsTrimming);
        _servo.Advance(TorqueMath.TrimAssistFadeMs);
        Assert.Equal(0.0, _axis.TrimAssistLevel(_servo.NowMs), 9);
    }

    [Fact]
    public async Task TheAssist_WaitsWhileTheDriveCommandIsBehindTheControl()
    {
        // The hand holds the control 300 units ahead of the drive command in the trim direction. More torque before the
        // command has passed it would pull the control the wrong way, toward the command (TrimMath.TrimAssistMayStart).
        _servo.Feedback = 300;     // already there when the trim starts
        _servo.HandHoldsAt = 300;
        _servo.HandReleaseAtMs = 3000;
        string? roseWhileBehind = null;
        var maxAssist = 0.0;
        _servo.OnTick = () =>
        {
            var assist = _axis.TrimAssistLevel(_servo.NowMs);
            maxAssist = Math.Max(maxAssist, assist);
            if (assist > 0 && _servo.Command < _servo.Feedback - 3)
                roseWhileBehind ??= $"at {_servo.NowMs} ms: assist {assist:F3}, command {_servo.Command:F1}, control {_servo.Feedback:F1}";
        };

        _trim.Schedule(10);
        await RunToEndAsync();

        Assert.True(roseWhileBehind == null, $"the assist rose while the drive command was still behind the control {roseWhileBehind}\n{string.Join("\n", _log)}");
        Assert.True(maxAssist > 0.99, $"the assist never came up (max {maxAssist:F2})");
    }

    /// <summary>
    /// A held trim (1 % ... 10 %) starting with the control resting 250 units ahead of the trim center in the trim
    /// direction, kept there (friction) until the trim center has passed it. Returns the highest trim assist applied.
    /// </summary>
    private async Task<double> TrimFromAControlRestingAheadAsync()
    {
        _servo.Feedback = 250;
        _servo.HandHoldsAt = 250;      // friction: stays until the trim center has passed it
        _servo.HandReleaseAtMs = 700;
        var maxAssist = 0.0;
        var next = 2;
        _servo.OnTick = () =>
        {
            if (next <= 10 && _servo.NowMs >= (next - 1) * 210L) _trim.Schedule(next++);
            maxAssist = Math.Max(maxAssist, _axis.EffectiveTrimAssist(_servo.NowMs));
        };

        _trim.Schedule(1);
        await RunToEndAsync();
        return maxAssist;
    }

    [Fact]
    public async Task AfterAReturnToTrim_AControlRestingShortOfTheTrimCenter_IsNotHeldByHand()
    {
        // Roll: after a manual autopilot override the return ran at normal torque and friction stopped
        // the released wheel 251 units short of the trim center. The next trim found it "ahead", counted it as held by
        // hand and ran without Trim Torque.
        _trim.NoteReturnToTrim();

        var maxAssist = await TrimFromAControlRestingAheadAsync();

        Assert.False(_axis.TrimControlHeld, string.Join("\n", _log));
        Assert.True(maxAssist > 0.99, $"no Trim Torque (max assist {maxAssist:F2})\n{string.Join("\n", _log)}");
    }

    [Fact]
    public async Task WithoutAReturnToTrim_AControlAheadOfTheTrimCenter_IsHeldByHand()
    {
        // The rule above is for the first trim after a return to trim only: otherwise a control ahead may be a hand.
        var maxAssist = await TrimFromAControlRestingAheadAsync();

        Assert.True(_axis.TrimControlHeld);
        Assert.Equal(0.0, maxAssist, 9);
    }

    [Fact]
    public async Task ATrimArrivingAsTheLastOneEnds_NeverStacksTheDriveFilter()
    {
        // The loop counted as ended before it had put the drive filter back. A trim arriving in between started a second
        // loop, which read the filter still on as the drive's own setting and "restored" it: on for every later move.
        var servo = new FilterServo(_servo);
        TrimMoveController trim = null!;
        trim = new TrimMoveController(servo, _axis, _host, _log.Add,
            clock: () => _servo.NowMs, delay: ms => _servo.Delay(ms, CancellationToken.None));
        var sent = false;
        servo.PuttingBack = () =>
        {
            if (sent) return;
            sent = true;
            trim.Schedule(20);
            // Time for a second loop, if one was started, to turn its filter on.
            SpinWait.SpinUntil(() => servo.TurnedOn > 1, 300);
        };

        trim.Schedule(10);
        while (true)
        {
            var loop = trim.LoopTask!;
            await loop.WaitAsync(TimeSpan.FromSeconds(10));
            if (ReferenceEquals(loop, trim.LoopTask)) break;
        }

        Assert.True(sent);
        Assert.Equal(1, servo.MostAtOnce);
        Assert.Equal(2, servo.TurnedOn);
        Assert.Equal(Units(20), _axis.EncoderCenterOffset); // the new trim is not lost
        Assert.InRange(_servo.Command, Units(20) - 5, Units(20) + 5);
        Assert.False(_axis.IsTrimming);
    }

    /// <summary>Counts the drive filters on at once; <see cref="PuttingBack"/> runs just before one is put back.</summary>
    private sealed class FilterServo(SimulatedServo servo) : IServoAxis
    {
        private int _on;
        private int _turnedOn;
        public int TurnedOn => Volatile.Read(ref _turnedOn);
        public int MostAtOnce { get; private set; }
        public Action? PuttingBack { get; set; }

        public bool IsAvailable => servo.IsAvailable;
        public ServoPositionSnapshot ReadPosition() => servo.ReadPosition();
        public void MoveRelative(int encoderUnits, int rpm) => servo.MoveRelative(encoderUnits, rpm);
        public void Stop() => servo.Stop();

        public IDisposable UseAccelRamp(int rampMs)
        {
            MostAtOnce = Math.Max(MostAtOnce, Interlocked.Increment(ref _on));
            Interlocked.Increment(ref _turnedOn);
            return new Filter(this, servo.UseAccelRamp(rampMs));
        }

        private sealed class Filter(FilterServo owner, IDisposable inner) : IDisposable
        {
            public void Dispose()
            {
                owner.PuttingBack?.Invoke();
                inner.Dispose();
                Interlocked.Decrement(ref owner._on);
            }
        }
    }
}
