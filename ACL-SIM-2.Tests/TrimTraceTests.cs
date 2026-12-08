using System.IO;
using ACL_SIM_2.Services.Testing;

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
    public void Recorder_WritesTheTraceWithHistory_JumpLogLines_AndASummary()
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

            Assert.True(written.Task.Wait(5000), "trace not written");
            var lines = File.ReadAllLines(written.Task.Result);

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

    // Speed loop mode (AxisManager.WantsProportionalSpeedLoop): P only while the torque limits set the feel, PI while the
    // motor positions the control.
    [Fact]
    public void SpeedLoop_FlyingOrTrimming_IsProportionalOnly()
    {
        Assert.True(ACL_SIM_2.Services.AxisManager.WantsProportionalSpeedLoop(true, false, false, false, false, motorIsMoving: false, isTrimming: false, hydraulicsOn: true));
        Assert.True(ACL_SIM_2.Services.AxisManager.WantsProportionalSpeedLoop(true, false, false, false, false, motorIsMoving: true, isTrimming: true, hydraulicsOn: true));
    }

    [Theory]
    [InlineData(false, false, false, false, false, false)] // before the first centering
    [InlineData(true, true, false, false, false, false)]   // centering
    [InlineData(true, false, true, false, false, false)]   // position test
    [InlineData(true, false, false, true, false, true)]    // return to trim (moving torque)
    [InlineData(true, false, false, false, true, true)]    // autopilot
    [InlineData(true, false, false, false, false, true)]   // motor moving the control (not trimming)
    public void SpeedLoop_MotorPositioningTheControl_KeepsPi(bool centered, bool centering, bool positionTest, bool returning, bool autopilot, bool moving)
        => Assert.False(ACL_SIM_2.Services.AxisManager.WantsProportionalSpeedLoop(centered, centering, positionTest, returning, autopilot, moving, isTrimming: false, hydraulicsOn: true));

    [Fact]
    public void SpeedLoop_HydraulicsOff_KeepsPi_SoThePitchJamStaysRigid()
        // Pitch jams the column with a motor speed limit of 0 (Pn051): only the integral holds it against a steady push.
        => Assert.False(ACL_SIM_2.Services.AxisManager.WantsProportionalSpeedLoop(true, false, false, false, false, false, false, hydraulicsOn: false));

    [Fact]
    public void Recorder_EventBetweenTrims_IsInTheNextTracesHistory()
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

            Assert.True(written.Task.Wait(5000), "trace not written");
            var text = File.ReadAllText(written.Task.Result);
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
}
