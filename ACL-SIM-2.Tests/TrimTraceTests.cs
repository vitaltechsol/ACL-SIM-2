using System.IO;
using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Diagnostics;
using ACL_SIM_2.Services.Hardware;

namespace ACL_SIM_2.Tests;

/// <summary>
/// Trim trace and jump detection (<see cref="TrimTraceRecorder"/>, <see cref="TrimJumpDetector"/>), checked against the jerk
/// recorded on hardware (trim-tests jerk-20261205-092813 run-3, Roll trim back down).
/// </summary>
public class TrimTraceTests
{
    private const double WrongWayUnits = 10;   // 0.1 % of the Roll travel
    private const double FastUnitsPerMs = 0.51; // 5 % of the Roll travel per second

    // run-3: the wheel rests at -93, the trim moves down, the wheel goes UP to -40, then lunges down past where it started.
    private static readonly (double Ms, int Encoder)[] Run3TrimBack =
    {
        (0, -93), (105, -93), (168, -93), (199, -93), (223, -92), (258, -91), (342, -86), (377, -80),
        (413, -64), (445, -40), (518, -93), (555, -139), (584, -154), (607, -154), (650, -154), (678, -155),
        (755, -165), (785, -172), (805, -178), (825, -185), (847, -191), (868, -194),
    };

    // A normal held trim: ~0.17 units/ms, readings every 20 ms.
    private static IEnumerable<(double Ms, int Encoder)> SmoothTrim(int start, int direction, int count)
        => Enumerable.Range(0, count).Select(i => (i * 20.0, start + direction * (int)Math.Round(i * 20 * 0.17)));

    [Fact]
    public void Regression_Run3Jerk_IsReportedAsWrongWayAndFast()
    {
        var d = new TrimJumpDetector(WrongWayUnits, FastUnitsPerMs);
        d.SetDirection(-1, -93);
        var jumps = Run3TrimBack.Select(s => d.Add(s.Ms, s.Encoder)).OfType<TrimJump>().ToList();

        Assert.Contains(jumps, j => j.Kind == TrimJumpKind.WrongWay);
        Assert.Contains(jumps, j => j.Kind == TrimJumpKind.Fast);
        Assert.Equal(53, d.MaxWrongWay, 6);
        Assert.Equal(445, d.MaxWrongWayMs, 6);
        Assert.True(d.MaxSpeed > 1.0, $"{d.MaxSpeed:F2}");
    }

    [Theory]
    [InlineData(+1)]
    [InlineData(-1)]
    public void SmoothTrim_IsNotAJump(int direction)
    {
        var d = new TrimJumpDetector(WrongWayUnits, FastUnitsPerMs);
        d.SetDirection(direction, 0);
        var jumps = SmoothTrim(0, direction, 200).Select(s => d.Add(s.Ms, s.Encoder)).OfType<TrimJump>().ToList();
        Assert.Empty(jumps);
        Assert.Equal(0, d.MaxWrongWay, 6);
    }

    [Fact]
    public void WrongWay_IsReportedOncePerDirection_AndAgainAfterAReversal()
    {
        var d = new TrimJumpDetector(WrongWayUnits, FastUnitsPerMs);
        d.SetDirection(+1, 0);
        Assert.Equal(TrimJumpKind.WrongWay, d.Add(0, -20)?.Kind);
        Assert.Null(d.Add(1000, -25));
        d.SetDirection(-1, -25);
        Assert.Equal(TrimJumpKind.WrongWay, d.Add(2000, -10)?.Kind);
    }

    [Fact]
    public void Fast_IsNotReportedAgainWithinTheGap()
    {
        var d = new TrimJumpDetector(WrongWayUnits, FastUnitsPerMs);
        var fast = 0;
        for (var ms = 0; ms <= 200; ms += 10)
            if (d.Add(ms, ms * 2.0)?.Kind == TrimJumpKind.Fast) fast++;
        Assert.Equal(1, fast);
    }

    [Fact]
    public async Task Recorder_WritesTheTraceWithHistory_JumpLogLines_AndASummary()
    {
        var dir = Path.Combine(Path.GetTempPath(), "acl-sim-trim-trace-" + Guid.NewGuid().ToString("N"));
        var log = new List<string>();
        var recorder = new TrimTraceRecorder("Roll", WrongWayUnits, FastUnitsPerMs, m => { lock (log) log.Add(m); }, dir);
        var written = new TaskCompletionSource<string>();
        recorder.Written += path => written.TrySetResult(path);
        try
        {
            static TrimTraceSample At(double ms, int encoder, int deviation, int torque, bool trimming, double limit)
                => new(ms, encoder, deviation, torque, -106, trimming, 0.3, false, limit);

            // History: 3 s at rest, 4 units short of the command (only the last 2 s are kept).
            for (var ms = 0; ms < 3000; ms += 50) recorder.AddSample(At(ms, -93, 4, 2, false, 2.0));

            recorder.BeginTrim(3000);
            recorder.AddSample(At(3000, -93, 4, 2, true, 2.0));
            recorder.SetDirection(-1, 3005);
            recorder.AddEvent(3010, "Trim move -17 @ 1 RPM");
            foreach (var (ms, encoder) in Run3TrimBack.Skip(1))
                recorder.AddSample(At(3000 + ms, encoder, -10, 7, true, 8.6));
            recorder.EndTrim(4000);
            for (var ms = 4000; ms <= 4000 + TrimTraceRecorder.PostMs; ms += 50) recorder.AddSample(At(ms, -194, 0, 1, false, 2.0));

            var path = await written.Task.WaitAsync(TimeSpan.FromSeconds(5)); // TimeoutException: trace not written
            var lines = File.ReadAllLines(path);

            Assert.StartsWith("# ", lines[0]);
            Assert.Contains("max wrong way 53 units", lines[0]);
            Assert.StartsWith("t_ms,encoder,command,deviation", lines[1]);
            var first = double.Parse(lines[2].Split(',')[0], System.Globalization.CultureInfo.InvariantCulture);
            Assert.InRange(first, -2100, -1900);                       // history before the trim, ~2 s of it
            Assert.Contains(lines, l => l.StartsWith("0.0,-93,-89,4,")); // command = encoder + deviation
            Assert.Contains(lines, l => l.Contains("\"Trim move -17 @ 1 RPM\""));
            Assert.Contains(lines, l => l.Contains("JUMP wrong way"));

            lock (log)
            {
                Assert.Contains(log, m => m.StartsWith("[Roll] JUMP wrong way") && m.Contains("drive torque +7 %") && m.Contains("torque limit 8.6 %"));
                Assert.Contains(log, m => m.StartsWith("[Roll] Trim trace: ") && m.Contains(dir));
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // Speed loop mode (SpeedLoopController.WantsProportional): P only while the torque limits set the feel, PI while the
    // motor positions the control.
    [Fact]
    public void SpeedLoop_FlyingOrTrimming_IsProportionalOnly()
    {
        Assert.True(SpeedLoopController.WantsProportional(true, false, false, false, false, motorIsMoving: false, isTrimming: false, hydraulicsOn: true));
        Assert.True(SpeedLoopController.WantsProportional(true, false, false, false, false, motorIsMoving: true, isTrimming: true, hydraulicsOn: true));
    }

    [Theory]
    [InlineData(false, false, false, false, false, false)] // before the first centering
    [InlineData(true, true, false, false, false, false)]   // centering
    [InlineData(true, false, true, false, false, false)]   // position test
    [InlineData(true, false, false, true, false, true)]    // return to trim (moving torque)
    [InlineData(true, false, false, false, true, true)]    // autopilot
    [InlineData(true, false, false, false, false, true)]   // motor moving the control (not trimming)
    public void SpeedLoop_MotorPositioningTheControl_KeepsPi(bool centered, bool centering, bool positionTest, bool returning, bool autopilot, bool moving)
        => Assert.False(SpeedLoopController.WantsProportional(centered, centering, positionTest, returning, autopilot, moving, isTrimming: false, hydraulicsOn: true));

    [Fact]
    public void SpeedLoop_HydraulicsOff_KeepsPi()
        // Unpowered, Pitch / Rudder stop self-centering (Pn051 = 0): only the integral keeps the control where it is left.
        => Assert.False(SpeedLoopController.WantsProportional(true, false, false, false, false, false, false, hydraulicsOn: false));

    [Fact]
    public async Task Recorder_EventBetweenTrims_IsInTheNextTracesHistory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "acl-sim-trim-trace-" + Guid.NewGuid().ToString("N"));
        var recorder = new TrimTraceRecorder("Roll", WrongWayUnits, FastUnitsPerMs, null, dir);
        var written = new TaskCompletionSource<string>();
        recorder.Written += path => written.TrySetResult(path);
        try
        {
            static TrimTraceSample At(double ms) => new(ms, 0, 0, 0, 0, false, 0, false, 2.0);
            recorder.AddEvent(100, "too old");
            for (var ms = 0; ms < 3000; ms += 50) recorder.AddSample(At(ms));
            recorder.AddEvent(2500, "Speed loop: P only");
            for (var ms = 3000; ms < 3500; ms += 50) recorder.AddSample(At(ms));

            recorder.BeginTrim(3500);
            recorder.EndTrim(3600);
            for (var ms = 3500; ms <= 3600 + TrimTraceRecorder.PostMs; ms += 50) recorder.AddSample(At(ms));

            var path = await written.Task.WaitAsync(TimeSpan.FromSeconds(5)); // TimeoutException: trace not written
            var text = File.ReadAllText(path);
            Assert.Contains("\"Speed loop: P only\"", text);
            Assert.DoesNotContain("too old", text);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Recorder_ReadsTheDriveOnlyWhileATrimIsTraced()
    {
        var recorder = new TrimTraceRecorder("Roll", WrongWayUnits, FastUnitsPerMs, null, Path.GetTempPath());
        Assert.False(recorder.WantsDriveReadings()); // between trims: no extra bus traffic

        recorder.BeginTrim(70);
        Assert.True(recorder.WantsDriveReadings());
        recorder.EndTrim(100);
        Assert.True(recorder.WantsDriveReadings());  // the 1.5 s after the trim are traced too
    }

    [Fact]
    public async Task Recorder_Hold_TracesAHydraulicChangeWithoutATrim_UntilTheHoldEnds_WithoutJumps()
    {
        var dir = Path.Combine(Path.GetTempPath(), "acl-sim-trim-trace-" + Guid.NewGuid().ToString("N"));
        var log = new List<string>();
        var recorder = new TrimTraceRecorder("Pitch", WrongWayUnits, FastUnitsPerMs, m => { lock (log) log.Add(m); }, dir);
        var written = new TaskCompletionSource<string>();
        recorder.Written += path => written.TrySetResult(path);
        try
        {
            static TrimTraceSample At(double ms, int encoder) => new(ms, encoder, 0, 0, 0, false, 0, false, 2.0, 0.75, "PI");
            for (var ms = 0; ms < 3000; ms += 50) recorder.AddSample(At(ms, 3000));

            recorder.Hold(3000, 6000, "hydraulics");
            Assert.True(recorder.WantsDriveReadings());
            recorder.AddEvent(3000, "Hydraulics ON");
            // The control self-centers fast (20 units/ms): not a trim jump.
            for (var ms = 3000; ms < 6000; ms += 10) recorder.AddSample(At(ms, Math.Max(0, 3000 - (ms - 3000) * 20)));
            Assert.False(written.Task.IsCompleted); // not before the hold ends
            recorder.AddSample(At(6000, 0));

            var path = await written.Task.WaitAsync(TimeSpan.FromSeconds(5)); // TimeoutException: trace not written
            Assert.EndsWith("-Pitch-hydraulics.csv", path);
            var lines = File.ReadAllLines(path);
            Assert.EndsWith("hydraulic_level,speed_loop,event", lines[1]);
            Assert.Contains(lines, l => l.StartsWith("0.0,3000,3000,0,") && l.EndsWith(",0.750,PI,"));
            Assert.Contains(lines, l => l.EndsWith(",,,,,,,,,,,,,\"Hydraulics ON\""));
            Assert.DoesNotContain(lines, l => l.Contains("JUMP"));
            lock (log) Assert.Contains(log, m => m.StartsWith("[Pitch] Trace (hydraulics): 0 jump(s)"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task Recorder_TrimDuringAHold_IsWrittenOnlyOnceTheHoldEnds()
    {
        var dir = Path.Combine(Path.GetTempPath(), "acl-sim-trim-trace-" + Guid.NewGuid().ToString("N"));
        var recorder = new TrimTraceRecorder("Roll", WrongWayUnits, FastUnitsPerMs, null, dir);
        var written = new TaskCompletionSource<string>();
        recorder.Written += path => written.TrySetResult(path);
        try
        {
            static TrimTraceSample At(double ms) => new(ms, 0, 0, 0, 0, false, 0, false, 2.0);
            recorder.Hold(0, 8000, "hydraulics");
            recorder.BeginTrim(100); // the trim catch-up when the power is back
            recorder.EndTrim(300);
            for (var ms = 0; ms < 8000; ms += 50) recorder.AddSample(At(ms));
            Assert.False(written.Task.IsCompleted); // trim post window long over, the hold is not
            recorder.AddSample(At(8000));
            var path = await written.Task.WaitAsync(TimeSpan.FromSeconds(5)); // TimeoutException: trace not written
            Assert.EndsWith("-Roll-hydraulics.csv", path);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // PI -> P waits for the control to rest on the drive command with little effort (SpeedLoopController.DriveRestsOnCommand):
    // the drive keeps the speed loop integral when it turns P only.
    [Theory]
    [InlineData(1, 1, 17, true)]        // at rest on the command, drive torque well below its limit (trace 2026-12-08 07:17)
    [InlineData(-40, 3, 6, true)]       // half the 2 % Min Torque limit
    [InlineData(-10, 6, 6, false)]      // at rest but AT the 2 % limit: the integral behind it is unknown; turning P sent Roll to the stop (trace 2026-12-08 10:17)
    [InlineData(0, -6, 6, false)]       // the same the other way
    [InlineData(5059, -77, 93, false)]  // held off center at the torque limit (trace 2026-12-08, Roll)
    [InlineData(2, 93, 132, false)]     // on the command but the drive pushes hard (a hand holds it there)
    [InlineData(9999, 0, 60, false)]    // deviation at the drive's reporting limit
    public void SpeedLoop_TurnsPOnlyOnlyWhenTheDriveRestsOnItsCommand(int deviation, int torque, int torqueLimit, bool expected)
        => Assert.Equal(expected, SpeedLoopController.DriveRestsOnCommand(deviation, torque, maxDeviation: 50,
            maxTorqueRegister: 15, torqueLimitRegister: torqueLimit));

    [Theory]
    [InlineData(9999, true)]
    [InlineData(-9999, true)]
    [InlineData(9998, false)]
    public void ServoSnapshot_DeviationAtTheReportingLimit_IsSaturated(double deviation, bool saturated)
        => Assert.Equal(saturated, new ServoPositionSnapshot(-11001, deviation).DeviationSaturated);
}
