using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;

namespace ACL_SIM_2.Tests;

/// <summary>
/// Center Controls (Manual §2, §3) against a simulated drive and a simulated ProSim joystick.
/// Accuracy is measured against the joystick's true center; smoothness by stops, reversals and move count.
/// </summary>
public class CenteringControllerTests
{
    private const double TrueGain = 4.0;          // encoder units per ProSim unit
    private const double InitialMagnitude = 3.9;  // what calibration (4000 units / 1024) would suggest

    /// <remarks>
    /// The simulated drive defaults to <see cref="RetriggerMode.Add"/>: a move issued while another runs is added to it.
    /// That is how the real drive behaved when an earlier version re-triggered moves mid-flight (wild overshoot), so
    /// every centering test fails if the controller ever does that again.
    /// </remarks>
    private static (SimulatedServo Servo, SimulatedJoystick Joystick, CenteringController Controller) Make(
        double start, double trueCenter = 0, double trueGain = TrueGain,
        int latencyMs = 0, double backlash = 0, double noise = 0, double railBeyond = 512, double railLowReads = 0, double railHighReads = 1024,
        CenteringOptions? options = null, double minStop = double.NegativeInfinity, double maxStop = double.PositiveInfinity,
        RetriggerMode retrigger = RetriggerMode.Add)
    {
        var servo = new SimulatedServo
        {
            Command = start, Feedback = start, UseRpmSpeed = true, MinStop = minStop, MaxStop = maxStop, Retrigger = retrigger
        };
        var joystick = new SimulatedJoystick(servo, trueCenter, trueGain)
        {
            LatencyMs = latencyMs, BacklashUnits = backlash, NoiseProSim = noise, RailBeyondProSim = railBeyond,
            RailLowReads = railLowReads, RailHighReads = railHighReads
        };
        var controller = new CenteringController(servo, joystick.Read, options, servo.Delay);
        return (servo, joystick, controller);
    }

    private static int DirectionReversals(SimulatedServo servo)
    {
        var reversals = 0;
        for (var i = 1; i < servo.MoveLog.Count; i++)
            if (Math.Sign(servo.MoveLog[i].Units) != Math.Sign(servo.MoveLog[i - 1].Units)) reversals++;
        return reversals;
    }

    // ------------------------------------------------------------------ accuracy

    [Theory]
    [InlineData(-1500)]
    [InlineData(-200)]
    [InlineData(10)]
    [InlineData(300)]
    [InlineData(1700)]
    public async Task UnknownGain_FindsTrueCenter(double start)
    {
        var (servo, js, c) = Make(start);
        var r = await c.RunAsync(InitialMagnitude, savedGain: 0);

        Assert.Equal(CenteringOutcome.Centered, r.Outcome);
        Assert.InRange(r.CenterEncoder - js.TrueCenter, -3, 3);
        Assert.InRange(servo.Feedback - js.TrueCenter, -3, 3); // parked there
    }

    [Fact]
    public async Task ArbitraryAbsoluteEncoder_FindsTrueCenter()
    {
        var (_, js, c) = Make(start: 123_456, trueCenter: 124_700);
        var r = await c.RunAsync(InitialMagnitude, 0);

        Assert.Equal(CenteringOutcome.Centered, r.Outcome);
        Assert.InRange(r.CenterEncoder - js.TrueCenter, -3, 3);
    }

    [Fact]
    public async Task NegativeGain_FindsTrueCenter()
    {
        var (_, js, c) = Make(start: 900, trueGain: -4);
        var r = await c.RunAsync(InitialMagnitude, 0);

        Assert.Equal(CenteringOutcome.Centered, r.Outcome);
        Assert.InRange(r.CenterEncoder - js.TrueCenter, -3, 3);
        Assert.True(r.Gain < 0);
    }

    /// <summary>
    /// ProSim lag (60 ms) and 12 units of slack bias any single-direction measurement by several ProSim units;
    /// sweeping both directions cancels them.
    /// </summary>
    [Fact]
    public async Task LatencyBacklashAndNoise_AreCancelledByTwoDirectionSweep()
    {
        var (_, js, c) = Make(start: -800, latencyMs: 60, backlash: 12, noise: 0.4);
        var r = await c.RunAsync(InitialMagnitude, 0);

        Assert.Equal(CenteringOutcome.Centered, r.Outcome);
        Assert.InRange(r.CenterEncoder - js.TrueCenter, -4, 4); // within one ProSim unit
    }

    [Theory]
    [InlineData(4.0)]
    [InlineData(-6.5)]
    public async Task LearnsGain_WithinFivePercent(double trueGain)
    {
        var (_, _, c) = Make(start: 700, trueGain: trueGain);
        var r = await c.RunAsync(InitialMagnitude, 0);

        Assert.InRange(r.Gain / trueGain, 0.95, 1.05);
    }

    // ------------------------------------------------------------------ smoothness

    [Fact]
    public async Task SavedGain_SkipsProbe_AndUsesFewSmoothMoves()
    {
        var opts = new CenteringOptions();
        var (servo, js, c) = Make(start: -1300, options: opts);
        var r = await c.RunAsync(InitialMagnitude, savedGain: TrueGain);

        Assert.Equal(CenteringOutcome.Centered, r.Outcome);
        Assert.DoesNotContain(servo.MoveLog, m => m.Rpm == opts.ProbeRpm);
        Assert.Equal(1, servo.Calls.Count(c => c == "Stop"));   // no stop-and-go
        Assert.True(r.Moves <= 6, $"moves={r.Moves}");          // approach, to start, 2 sweeps, park
        Assert.True(DirectionReversals(servo) <= 3, $"reversals={DirectionReversals(servo)}");
        Assert.InRange(r.CenterEncoder - js.TrueCenter, -3, 3);
    }

    [Fact]
    public async Task NeverStopsBetweenMoves_AndReversesOnlyAFewTimes()
    {
        var (servo, _, c) = Make(start: 1200);
        await c.RunAsync(InitialMagnitude, 0);

        Assert.Equal(1, servo.Calls.Count(c => c == "Stop"));
        Assert.True(DirectionReversals(servo) <= 4, $"reversals={DirectionReversals(servo)}");
    }

    // ------------------------------------------------------------------ speed far from center

    /// <summary>
    /// The four axes from the field log (22:56:28): saved gains 27.8 / 11.3 / 42.2 / 24.1 encoder units per ProSim
    /// unit, starting ProSim positions 28.8 / 924 / 509 / 332, Motor Max Speed 41 / 26 / 14 / 21 RPM.
    /// The ramped version oscillated for minutes; this must center each within a few seconds, whatever the drive
    /// does with a re-trigger, and never issue a move while another is running.
    /// </summary>
    [Theory]
    [InlineData(27.8, 28.8, 41, RetriggerMode.Add)]
    [InlineData(27.8, 28.8, 41, RetriggerMode.Ignore)]
    [InlineData(27.8, 28.8, 41, RetriggerMode.Replace)]
    [InlineData(11.3, 924, 26, RetriggerMode.Add)]
    [InlineData(42.2, 509, 14, RetriggerMode.Add)]
    [InlineData(24.1, 332, 21, RetriggerMode.Add)]
    [InlineData(-27.8, 980, 41, RetriggerMode.Ignore)]
    public async Task FieldLogAxes_CenterQuickly_WithoutRetriggering(double gain, double startProSim, int motorRpm, RetriggerMode mode)
    {
        var start = (startProSim - 512) * gain; // true center at encoder 0
        var options = CenteringOptions.ForAxis(new AxisSettings { MotorSpeedRpm = motorRpm });
        var (servo, js, c) = Make(start, trueGain: gain, latencyMs: 40, backlash: Math.Abs(gain), noise: 0.3,
                                  options: options, retrigger: mode);

        var r = await c.RunAsync(Math.Abs(gain), savedGain: gain);

        Assert.Equal(CenteringOutcome.Centered, r.Outcome);
        Assert.Equal(0, servo.MovesWhileMoving);
        Assert.InRange(Math.Abs(r.CenterEncoder - js.TrueCenter) / Math.Abs(gain), 0, 1.0); // within 1 ProSim unit
        Assert.True(servo.NowMs < 12_000, $"took {servo.NowMs} ms"); // includes the drive ramp on every move
        Assert.True(r.Moves <= 7, $"moves={r.Moves}");
        AssertNoOvershoot(js, startProSim);
    }

    /// <summary>
    /// The control may only pass center by the slow sweep (±<see cref="CenteringOptions.SweepHalfWidthProSim"/>
    /// around the estimate), never by an approach move.
    /// </summary>
    private static void AssertNoOvershoot(SimulatedJoystick js, double startProSim, double margin = 30)
    {
        if (startProSim < 512)
            Assert.True(js.MaxTrueProSim <= 512 + margin, $"went to ProSim {js.MaxTrueProSim:F0} (past center)");
        else
            Assert.True(js.MinTrueProSim >= 512 - margin, $"went to ProSim {js.MinTrueProSim:F0} (past center)");
    }

    /// <summary>
    /// Field log 05:50. Pitch and Tiller start against their end stop, where ProSim stops changing and reads 25 / 43
    /// although the control is further out (Pitch ≈ -258 on the linear scale). The first move then looks short in
    /// ProSim, the measured gain comes out about twice too high, and the next move used to fly far past center
    /// (Pitch to 887). Approach moves must stay short of center and still center within one ProSim unit.
    /// </summary>
    [Theory]
    [InlineData(32.2, 33.07, -258, 25, 487, 41)]   // Pitch
    [InlineData(24.1, 24.29, 80, 43, 420, 21)]     // Tiller
    [InlineData(-32.2, -33.07, -258, 25, 487, 41)] // Pitch, motor reversed
    public async Task StartAgainstEndStop_DoesNotOvershootCenter(
        double trueGain, double savedGain, double trueStartProSim, double railReads, double railBeyond, int motorRpm)
    {
        var start = (trueStartProSim - 512) * trueGain;
        var options = CenteringOptions.ForAxis(new AxisSettings { MotorSpeedRpm = motorRpm });
        var (servo, js, c) = Make(start, trueGain: trueGain, latencyMs: 40, backlash: Math.Abs(trueGain), noise: 0.3,
                                  railBeyond: railBeyond, railLowReads: railReads, options: options);

        var r = await c.RunAsync(Math.Abs(savedGain), savedGain);

        Assert.Equal(CenteringOutcome.Centered, r.Outcome);
        Assert.Equal(0, servo.MovesWhileMoving);
        Assert.InRange(Math.Abs(r.CenterEncoder - js.TrueCenter) / Math.Abs(trueGain), 0, 1.0);
        AssertNoOvershoot(js, trueStartProSim);
        Assert.True(servo.NowMs < 15_000, $"took {servo.NowMs} ms");
    }

    /// <summary>
    /// Field log 06:04: every axis already at center (ProSim 512 / 512 / 515 / 513) with a saved gain. The sweep used
    /// to swing ±20 ProSim units off center first; starting near center it must stay within about ±10 and still
    /// center within one ProSim unit. True gains are the ones the sweep measured; saved gains are a little off.
    /// </summary>
    [Theory]
    [InlineData(33.19, 30.68, 512, 41)]  // Pitch
    [InlineData(11.68, 12.08, 512, 26)]  // Roll
    [InlineData(39.85, 37.04, 515, 14)]  // Rudder
    [InlineData(24.04, 24.56, 513, 21)]  // Tiller
    public async Task StartNearCenter_SweepsNarrowly(double trueGain, double savedGain, double startProSim, int motorRpm)
    {
        var start = (startProSim - 512) * trueGain;
        var options = CenteringOptions.ForAxis(new AxisSettings { MotorSpeedRpm = motorRpm });
        var (servo, js, c) = Make(start, trueGain: trueGain, latencyMs: 40, backlash: Math.Abs(trueGain), noise: 0.3, options: options);

        var r = await c.RunAsync(Math.Abs(savedGain), savedGain);

        Assert.Equal(CenteringOutcome.Centered, r.Outcome);
        Assert.Equal(0, servo.MovesWhileMoving);
        Assert.InRange(Math.Abs(r.CenterEncoder - js.TrueCenter) / trueGain, 0, 1.0);
        var swing = Math.Max(js.MaxTrueProSim - 512, 512 - js.MinTrueProSim);
        Assert.True(swing <= 14, $"swung {swing:F1} ProSim units off center");
    }

    /// <summary>A noisy axis (ProSim jitter ±3) started at center: the narrow sweep still finds center.</summary>
    [Fact]
    public async Task StartNearCenter_NoisyAxis_StillCenters()
    {
        var (servo, js, c) = Make(0, trueGain: 33, latencyMs: 40, backlash: 33, noise: 3,
                                  options: CenteringOptions.ForAxis(new AxisSettings { MotorSpeedRpm = 41 }));

        var r = await c.RunAsync(31, 31);

        Assert.True(r.Succeeded, $"{r.Outcome}: {r.Detail}");
        Assert.InRange(Math.Abs(r.CenterEncoder - js.TrueCenter) / 33, 0, 1.5);
        Assert.Equal(0, servo.MovesWhileMoving);
    }

    // ------------------------------------------------------------------ drive accel ramp

    [Fact]
    public async Task UsesDriveAccelRamp_AndRestoresItAfterTheLastMove()
    {
        var (servo, _, c) = Make(start: -1500);
        var r = await c.RunAsync(InitialMagnitude, TrueGain);

        Assert.Equal(CenteringOutcome.Centered, r.Outcome);
        Assert.Equal(new[] { new CenteringOptions().DriveRampMs }, servo.RampRequests);
        Assert.Equal(0, servo.RampMs);
        Assert.True(servo.Calls.FindIndex(x => x.StartsWith("Ramp ") && x != "Ramp off") < servo.Calls.FindIndex(x => x.StartsWith("Move")));
        Assert.True(servo.Calls.LastIndexOf("Ramp off") > servo.Calls.FindLastIndex(x => x.StartsWith("Move")));
        Assert.Equal(0, servo.MovesWhileMoving);
    }

    [Fact]
    public async Task DriveAccelRamp_IsRestoredWhenCancelled()
    {
        var (servo, _, c) = Make(start: 800);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await c.RunAsync(InitialMagnitude, 0, cts.Token);

        Assert.Equal(0, servo.RampMs);
    }

    [Fact]
    public async Task DriveAccelRamp_CanBeTurnedOff()
    {
        var (servo, _, c) = Make(start: -1500, options: new CenteringOptions { DriveRampMs = 0 });
        await c.RunAsync(InitialMagnitude, TrueGain);
        Assert.Empty(servo.RampRequests);
    }

    [Theory]
    [InlineData(RetriggerMode.Add)]
    [InlineData(RetriggerMode.Ignore)]
    [InlineData(RetriggerMode.Replace)]
    public async Task UnknownGain_AnyRetriggerBehaviour_NeverMovesWhileMoving(RetriggerMode mode)
    {
        var (servo, js, c) = Make(start: -2500, latencyMs: 40, backlash: 8, retrigger: mode);
        var r = await c.RunAsync(InitialMagnitude, 0);

        Assert.Equal(CenteringOutcome.Centered, r.Outcome);
        Assert.Equal(0, servo.MovesWhileMoving);
        Assert.InRange(r.CenterEncoder - js.TrueCenter, -4, 4);
    }

    [Fact]
    public async Task FarFromCenter_FastApproach_IsMuchQuickerThanConstant5Rpm()
    {
        const double gain = 27.8;
        var start = -480 * gain;
        var (fast, js, c) = Make(start, trueGain: gain, options: CenteringOptions.ForAxis(new AxisSettings { MotorSpeedRpm = 41 }));
        var r = await c.RunAsync(gain, gain);

        var (slow, _, cSlow) = Make(start, trueGain: gain, options: new CenteringOptions { ApproachMaxRpm = 5 });
        await cSlow.RunAsync(gain, gain);

        Assert.Equal(CenteringOutcome.Centered, r.Outcome);
        Assert.InRange(Math.Abs(r.CenterEncoder - js.TrueCenter), 0, gain);
        Assert.Equal(41, fast.MoveLog.Max(m => m.Rpm));
        Assert.True(fast.NowMs < slow.NowMs * 0.6, $"fast {fast.NowMs} ms vs constant 5 RPM {slow.NowMs} ms");
    }

    [Theory]
    [InlineData(20, 20)]
    [InlineData(25, 25)]
    [InlineData(50, 50)]
    [InlineData(3, 5)]   // never below the slow approach speed
    [InlineData(1, 5)]
    public void ForAxis_MaxApproachSpeedFollowsMotorMaxSpeed(int motorSpeedRpm, int expectedMax)
    {
        var options = CenteringOptions.ForAxis(new AxisSettings { MotorSpeedRpm = motorSpeedRpm });
        Assert.Equal(expectedMax, options.ApproachMaxRpm);
        Assert.Equal(new CenteringOptions().ApproachRpm, options.ApproachRpm);
        Assert.Equal(new CenteringOptions().SweepProSimPerSecond, options.SweepProSimPerSecond);
    }

    [Theory]
    [InlineData(100, 5)]       // short: slow
    [InlineData(830, 5)]       // ~1 s at 5 RPM
    [InlineData(2000, 12)]     // proportional: 2000 units in ~1 s
    [InlineData(13_000, 41)]   // long: capped at Motor Max Speed
    [InlineData(-13_000, 41)]
    public void ApproachSpeed_ScalesWithDistance_UpToMotorMaxSpeed(double units, int expectedRpm)
    {
        var c = new CenteringController(new SimulatedServo(), () => 512, CenteringOptions.ForAxis(new AxisSettings { MotorSpeedRpm = 41 }));
        Assert.Equal(expectedRpm, c.ApproachRpmFor(units));
    }

    [Theory]
    [InlineData(4, 1)]      // low gain: minimum 1 RPM
    [InlineData(27.8, 3)]   // 20 ProSim/s ≈ 556 units/s ≈ 3.3 RPM
    [InlineData(42.2, 5)]
    [InlineData(500, 5)]    // capped at the slow approach speed
    public void SweepSpeed_IsSetInProSimUnitsPerSecond(double gainMagnitude, int expectedRpm)
    {
        var c = new CenteringController(new SimulatedServo(), () => 512);
        Assert.Equal(expectedRpm, c.SweepRpmFor(gainMagnitude));
    }

    [Fact]
    public async Task CompletesInAFewSeconds()
    {
        var (servo, _, c) = Make(start: -1500);
        await c.RunAsync(InitialMagnitude, TrueGain);
        Assert.True(servo.NowMs < 8000, $"took {servo.NowMs} ms");
    }

    // ------------------------------------------------------------------ robustness

    [Fact]
    public async Task SavedGainWithWrongSign_IsCorrected()
    {
        var (_, js, c) = Make(start: 600);
        var r = await c.RunAsync(InitialMagnitude, savedGain: -TrueGain);

        Assert.Equal(CenteringOutcome.Centered, r.Outcome);
        Assert.True(r.Gain > 0);
        Assert.InRange(r.CenterEncoder - js.TrueCenter, -3, 3);
    }

    /// <summary>ProSim clamps at the rail beyond ±150 units of travel; start deep in that zone, probing the wrong way first into an end stop.</summary>
    [Fact]
    public async Task StartInClampedZone_WrongDirectionFirst_RecoversViaEndStop()
    {
        var (_, js, c) = Make(start: 1500, railBeyond: 150, minStop: -2200, maxStop: 2200);
        var r = await c.RunAsync(InitialMagnitude, 0);

        Assert.Equal(CenteringOutcome.Centered, r.Outcome);
        Assert.InRange(r.CenterEncoder - js.TrueCenter, -3, 3);
    }

    [Fact]
    public async Task UnusableFit_FallsBackToCorrectionSteps()
    {
        var opts = new CenteringOptions { MinFitR2 = 1.01, MinFitR2Precise = 1.01 }; // force the fit to be rejected
        var (_, js, c) = Make(start: 500, options: opts);
        var r = await c.RunAsync(InitialMagnitude, 0);

        Assert.Equal(CenteringOutcome.CenteredFallback, r.Outcome);
        Assert.InRange(r.CenterEncoder - js.TrueCenter, -opts.FinalToleranceProSim * TrueGain, opts.FinalToleranceProSim * TrueGain);
    }

    [Fact]
    public async Task ServoUnavailable_DoesNothing()
    {
        var (servo, _, c) = Make(start: 0);
        servo.IsAvailable = false;
        var r = await c.RunAsync(InitialMagnitude, 0);

        Assert.Equal(CenteringOutcome.ServoUnavailable, r.Outcome);
        Assert.Empty(servo.MoveLog);
        Assert.False(r.Succeeded);
    }

    [Fact]
    public async Task ReadFailure_ReportsServoUnavailable()
    {
        var (servo, _, c) = Make(start: 0);
        servo.ThrowOnRead = true;
        var r = await c.RunAsync(InitialMagnitude, 0);

        Assert.Equal(CenteringOutcome.ServoUnavailable, r.Outcome);
    }

    [Fact]
    public async Task Cancellation_StopsAndReportsCancelled()
    {
        var (servo, _, c) = Make(start: 800);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var r = await c.RunAsync(InitialMagnitude, 0, cts.Token);

        Assert.Equal(CenteringOutcome.Cancelled, r.Outcome);
        Assert.Contains("Stop", servo.Calls);
    }

    // ------------------------------------------------------------------ saved gain rules

    [Fact]
    public void EstimateGainMagnitude_IsCalibratedRangeOver1024()
        => Assert.Equal(4000 / 1024.0, CenteringController.EstimateGainMagnitude(new AxisSettings { FullLeftPosition = -1500, FullRightPosition = 2500 }), 6);

    [Fact]
    public void UsableSavedGain_Rules()
    {
        var s = new AxisSettings { CenteringGain = -4, CenteringGainReversedMotor = false, ReversedMotor = false };
        Assert.Equal(-4, CenteringController.UsableSavedGain(s, 3.9));

        s.ReversedMotor = true;                                   // motor reversed since it was learned
        Assert.Equal(0, CenteringController.UsableSavedGain(s, 3.9));

        s.ReversedMotor = false;
        Assert.Equal(0, CenteringController.UsableSavedGain(s, 20));   // > 3x off from calibration
        Assert.Equal(0, CenteringController.UsableSavedGain(new AxisSettings(), 3.9)); // never learned
        s.CenteringGain = double.NaN;
        Assert.Equal(0, CenteringController.UsableSavedGain(s, 3.9));
    }

    [Fact]
    public void UsableSavedGain_OnlyWithTheSimulatorItWasLearnedWith()
    {
        // ProSim and MSFS read the pilot's controls from different inputs: the sign may differ.
        var s = new AxisSettings { CenteringGain = -4 };
        Assert.Equal(SimulatorKind.ProSim, s.CenteringGainSimulator); // files from before MSFS support: learned with ProSim
        Assert.Equal(-4, CenteringController.UsableSavedGain(s, 3.9, SimulatorKind.ProSim));
        Assert.Equal(0, CenteringController.UsableSavedGain(s, 3.9, SimulatorKind.MsfsPmdg));

        s.CenteringGainSimulator = SimulatorKind.MsfsPmdg;
        Assert.Equal(-4, CenteringController.UsableSavedGain(s, 3.9, SimulatorKind.MsfsPmdg));
    }

    [Fact]
    public void CenteringGain_IsCopiedByCloneAndSurvivesJson()
    {
        var s = new AxisSettings { CenteringGain = 3.75, CenteringGainReversedMotor = true, CenteringGainSimulator = SimulatorKind.MsfsPmdg };
        Assert.Equal(3.75, s.Clone().CenteringGain);
        Assert.Equal(SimulatorKind.MsfsPmdg, s.Clone().CenteringGainSimulator);
        var json = System.Text.Json.JsonSerializer.Serialize(s);
        Assert.Contains("\"CenteringGainSimulator\":\"MsfsPmdg\"", json); // by name, not a number
        var back = System.Text.Json.JsonSerializer.Deserialize<AxisSettings>(json)!;
        Assert.Equal(3.75, back.CenteringGain);
        Assert.True(back.CenteringGainReversedMotor);
        Assert.Equal(SimulatorKind.MsfsPmdg, back.CenteringGainSimulator);
    }

    [Theory]
    [InlineData("""{ "CenteringGain": 3.75 }""", SimulatorKind.ProSim)]                                  // before MSFS support
    [InlineData("""{ "CenteringGainSimulator": "ProSim" }""", SimulatorKind.ProSim)]
    [InlineData("""{ "CenteringGainSimulator": "MSFS (PMDG 737)" }""", SimulatorKind.MsfsPmdg)]          // early MSFS builds: the display name
    [InlineData("""{ "CenteringGainSimulator": "MsfsPmdg" }""", SimulatorKind.MsfsPmdg)]
    [InlineData("""{ "CenteringGainSimulator": "Something new" }""", SimulatorKind.ProSim)]              // never fails to load
    [InlineData("""{ "CenteringGainSimulator": 1 }""", SimulatorKind.MsfsPmdg)]
    public void CenteringGainSimulator_ReadsEveryVersion(string json, SimulatorKind expected)
        => Assert.Equal(expected, System.Text.Json.JsonSerializer.Deserialize<AxisSettings>(json)!.CenteringGainSimulator);
}
