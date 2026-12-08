using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ACL_SIM_2.Services.Testing
{
    /// <summary>One encoder reading while a trim trace records (all positions in encoder units, app sign).</summary>
    /// <param name="Ms">Time (<see cref="TrimTraceRecorder.Now"/>, ms).</param>
    /// <param name="Encoder">Control position.</param>
    /// <param name="Deviation">Drive command minus control position (Dn03), or null when not read for this sample.</param>
    /// <param name="DriveTorque">Torque the drive is actually putting out (Dn002, raw signed %), or null when not read.</param>
    /// <param name="TrimCenter">Trim center (EncoderCenterOffset).</param>
    /// <param name="IsTrimming">The trim loop owns the motor.</param>
    /// <param name="Assist">Trim assist applied (0..1).</param>
    /// <param name="Held">The control counts as held by hand (no assist).</param>
    /// <param name="TorqueLimit">Torque limit last written to the drive (display %).</param>
    /// <param name="HydraulicLevel">Hydraulic power level reaching the control (0..1, ramped), NaN when not known.</param>
    /// <param name="SpeedLoop">Speed loop mode last written to the drive ("P", "PI"), null when not known.</param>
    public readonly record struct TrimTraceSample(
        double Ms, int Encoder, int? Deviation, int? DriveTorque, double TrimCenter, bool IsTrimming,
        double Assist, bool Held, double TorqueLimit, double HydraulicLevel = double.NaN, string? SpeedLoop = null);

    public enum TrimJumpKind
    {
        /// <summary>The control moved against the trim direction (from where it was when the trim started or reversed).</summary>
        WrongWay,
        /// <summary>The control moved much faster than a trim moves it.</summary>
        Fast
    }

    /// <param name="Amount">WrongWay: units against the trim. Fast: speed in units/ms (signed).</param>
    public readonly record struct TrimJump(TrimJumpKind Kind, double Ms, double Amount);

    /// <summary>
    /// Finds the control jumping during a trim: moving against the trim direction, or much faster than a trim moves it.
    /// Pure (no I/O); fed every encoder reading.
    /// </summary>
    public sealed class TrimJumpDetector
    {
        private readonly double _wrongWayUnits;
        private readonly double _fastUnitsPerMs;
        private readonly double _windowMs;
        private readonly Queue<(double Ms, double Position)> _window = new();
        private int _direction;
        private double _reference = double.NaN;
        private bool _wrongWayReported;
        private double _lastFastReportMs = double.NegativeInfinity;

        /// <summary>A second Fast report needs this much time after the previous one.</summary>
        public const double FastReportGapMs = 300;

        /// <param name="wrongWayUnits">Movement against the trim direction that counts as a jump.</param>
        /// <param name="fastUnitsPerMs">Speed that counts as a jump (a held trim moves at a fraction of it).</param>
        /// <param name="windowMs">Speed is measured over this long, so single noisy readings do not count.</param>
        public TrimJumpDetector(double wrongWayUnits, double fastUnitsPerMs, double windowMs = 50)
        {
            _wrongWayUnits = wrongWayUnits;
            _fastUnitsPerMs = fastUnitsPerMs;
            _windowMs = windowMs;
        }

        public int Direction => _direction;
        public double MaxWrongWay { get; private set; }
        public double MaxWrongWayMs { get; private set; } = double.NaN;
        public double MaxSpeed { get; private set; }
        public double MaxSpeedMs { get; private set; } = double.NaN;

        /// <summary>The trim starts or reverses toward <paramref name="direction"/> with the control at <paramref name="position"/>.</summary>
        public void SetDirection(int direction, double position)
        {
            _direction = Math.Sign(direction);
            _reference = position;
            _wrongWayReported = false;
        }

        /// <summary>Adds one reading; returns a jump when this reading shows one.</summary>
        public TrimJump? Add(double ms, double position)
        {
            TrimJump? jump = null;

            if (_direction != 0 && !double.IsNaN(_reference))
            {
                var wrongWay = (_reference - position) * _direction;
                if (wrongWay > MaxWrongWay) { MaxWrongWay = wrongWay; MaxWrongWayMs = ms; }
                if (!_wrongWayReported && wrongWay >= _wrongWayUnits)
                {
                    _wrongWayReported = true;
                    jump = new TrimJump(TrimJumpKind.WrongWay, ms, wrongWay);
                }
            }

            _window.Enqueue((ms, position));
            while (_window.Count > 2 && ms - _window.Peek().Ms > _windowMs) _window.Dequeue();
            var (oldMs, oldPosition) = _window.Peek();
            if (ms - oldMs >= _windowMs * 0.6)
            {
                var speed = (position - oldPosition) / (ms - oldMs);
                if (Math.Abs(speed) > MaxSpeed) { MaxSpeed = Math.Abs(speed); MaxSpeedMs = ms; }
                if (jump == null && Math.Abs(speed) >= _fastUnitsPerMs && ms - _lastFastReportMs >= FastReportGapMs)
                {
                    _lastFastReportMs = ms;
                    jump = new TrimJump(TrimJumpKind.Fast, ms, speed);
                }
            }

            return jump;
        }
    }

    /// <summary>
    /// Records every encoder reading of one axis around each trim (from <see cref="PreMs"/> before it starts until
    /// <see cref="PostMs"/> after it ends) with the drive's command, the torque limit and the torque the drive actually
    /// puts out, and writes it to <c>%APPDATA%\ACL-SIM-2\trim-traces\&lt;time&gt;-&lt;axis&gt;.csv</c>. Jumps of the control
    /// (<see cref="TrimJumpDetector"/>) and a summary per trim also go to the app log. <see cref="Hold"/> records other
    /// moments the same way (hydraulic power lost / back: <c>&lt;time&gt;-&lt;axis&gt;-hydraulics.csv</c>). Thread-safe:
    /// samples come from the encoder thread, events from the trim loop.
    /// </summary>
    public sealed class TrimTraceRecorder
    {
        public const int PreMs = 2000;
        public const int PostMs = 1500;
        public const int KeepFiles = 50;
        private const int MaxSamples = 60_000; // ~10 min of readings: a stuck trace cannot grow forever

        private static readonly double TicksPerMs = Stopwatch.Frequency / 1000.0;

        /// <summary>Clock for traces: Environment.TickCount64 is too coarse (~16 ms) to measure speed.</summary>
        public static double Now => Stopwatch.GetTimestamp() / TicksPerMs;

        public static string DefaultDirectory() => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ACL-SIM-2", "trim-traces");

        private readonly object _sync = new();
        private readonly string _axis;
        private readonly string _directory;
        private readonly double _wrongWayUnits;
        private readonly double _fastUnitsPerMs;
        private readonly Action<string>? _log;

        private readonly List<TrimTraceSample> _samples = new();
        private readonly List<(double Ms, string Text)> _events = new();
        private TrimJumpDetector _detector;
        private readonly List<TrimJump> _jumps = new();
        private bool _active;          // a trim is running
        private double _startMs = double.NaN; // first trim start of this trace (NaN = idle, only history)
        private double _endMs = double.NaN;   // last trim end (post window running)
        private int _lastDirection;
        private bool _trimInTrace;            // a trim ran in this trace (jumps are detected from then on)
        private double _holdUntilMs = double.NegativeInfinity; // Hold: keep recording at least until then
        private string? _tag;                 // Hold: file name suffix (e.g. "hydraulics")

        public TrimTraceRecorder(string axis, double wrongWayUnits, double fastUnitsPerMs, Action<string>? log, string? directory = null)
        {
            _axis = axis;
            _wrongWayUnits = wrongWayUnits;
            _fastUnitsPerMs = fastUnitsPerMs;
            _log = log;
            _directory = directory ?? DefaultDirectory();
            _detector = new TrimJumpDetector(wrongWayUnits, fastUnitsPerMs);
        }

        /// <summary>Raised with the file path after a trace has been written (tests).</summary>
        public event Action<string>? Written;

        /// <summary>
        /// Encoder thread: whether to read the drive torque and deviation with this reading — only while a trim is traced
        /// (between trims the history keeps positions only, so the bus is not loaded for nothing).
        /// </summary>
        public bool WantsDriveReadings()
        {
            lock (_sync) return !double.IsNaN(_startMs);
        }

        /// <summary>The trim loop starts (a trace in its post window carries on).</summary>
        public void BeginTrim(double ms)
        {
            lock (_sync)
            {
                _active = true;
                _endMs = double.NaN;
                StartTraceIfIdle(ms); // a Hold-only trace has not fed its detector nor set a direction yet
                _trimInTrace = true;
            }
        }

        /// <summary>
        /// Records until at least <paramref name="untilMs"/> (with the usual history before <paramref name="ms"/>) though no
        /// trim runs, e.g. while the hydraulic power comes back. A trace already running is extended. <paramref name="tag"/>
        /// (when the trace starts here) is added to the file name.
        /// </summary>
        public void Hold(double ms, double untilMs, string? tag)
        {
            lock (_sync)
            {
                if (double.IsNaN(_startMs)) _tag = tag;
                StartTraceIfIdle(ms);
                _holdUntilMs = Math.Max(_holdUntilMs, untilMs);
            }
        }

        // Caller holds _sync.
        private void StartTraceIfIdle(double ms)
        {
            if (!double.IsNaN(_startMs)) return;
            _startMs = ms;
            _detector = new TrimJumpDetector(_wrongWayUnits, _fastUnitsPerMs);
            _jumps.Clear();
            _lastDirection = 0;
        }

        /// <summary>The trim moves toward <paramref name="direction"/> for the first time or reverses: jumps are measured from here.</summary>
        public void SetDirection(int direction, double ms)
        {
            lock (_sync)
            {
                if (double.IsNaN(_startMs) || direction == 0 || direction == _lastDirection) return;
                _lastDirection = direction;
                var position = _samples.Count > 0 ? _samples[^1].Encoder : double.NaN;
                _detector.SetDirection(direction, position);
                _events.Add((ms, $"direction {(direction > 0 ? "+" : "-")} from encoder {position:F0}"));
            }
        }

        /// <summary>Adds an event; between trims it is kept with the history (the last <see cref="PreMs"/>).</summary>
        public void AddEvent(double ms, string text)
        {
            lock (_sync) _events.Add((ms, text));
        }

        /// <summary>The trim loop has ended; recording goes on for <see cref="PostMs"/>, then the trace is written.</summary>
        public void EndTrim(double ms)
        {
            lock (_sync)
            {
                if (!_active) return;
                _active = false;
                _endMs = ms;
            }
        }

        /// <summary>Encoder thread: one reading. Detects jumps while a trim trace runs; writes the trace when it is complete.</summary>
        public void AddSample(TrimTraceSample s)
        {
            string? jumpMessage = null;
            Action? write = null;
            lock (_sync)
            {
                _samples.Add(s);

                if (double.IsNaN(_startMs))
                {
                    // Idle: keep only the history before a trim.
                    var drop = 0;
                    while (drop < _samples.Count && s.Ms - _samples[drop].Ms > PreMs) drop++;
                    if (drop > 0) _samples.RemoveRange(0, drop);
                    // Events arrive in time order; no lambda here (it would allocate a closure on every reading).
                    var oldEvents = 0;
                    while (oldEvents < _events.Count && s.Ms - _events[oldEvents].Ms > PreMs) oldEvents++;
                    if (oldEvents > 0) _events.RemoveRange(0, oldEvents);
                    return;
                }

                // Jumps only once a trim ran: a control self-centering after the power came back is not one.
                var jump = _trimInTrace ? _detector.Add(s.Ms, s.Encoder) : null;
                if (jump is TrimJump j)
                {
                    _jumps.Add(j);
                    jumpMessage = FormatJump(j, s);
                    _events.Add((s.Ms, jumpMessage));
                }

                var trimDone = !_active && (!_trimInTrace || (!double.IsNaN(_endMs) && s.Ms - _endMs >= PostMs));
                if ((trimDone && s.Ms >= _holdUntilMs) || _samples.Count >= MaxSamples)
                    write = TakeTrace();
            }

            if (jumpMessage != null) _log?.Invoke($"[{_axis}] {jumpMessage}");
            if (write != null) Task.Run(write);
        }

        private string FormatJump(TrimJump j, TrimTraceSample s)
        {
            var c = CultureInfo.InvariantCulture;
            var what = j.Kind == TrimJumpKind.WrongWay
                ? string.Create(c, $"JUMP wrong way {j.Amount:F0} units")
                : string.Create(c, $"JUMP fast {j.Amount:+0.00;-0.00} units/ms");
            var command = s.Deviation is int d ? string.Create(c, $"{s.Encoder + d}") : "?";
            var deviation = s.Deviation is int d2 ? string.Create(c, $"{d2:+0;-0;0}") : "?";
            var drive = s.DriveTorque is int t ? string.Create(c, $"{t:+0;-0;0} %") : "?";
            return string.Create(c,
                $"{what} at +{j.Ms - _startMs:F0} ms: encoder {s.Encoder}, drive command {command} (deviation {deviation}), " +
                $"trim center {s.TrimCenter:F0}, torque limit {s.TorqueLimit:F1} %, drive torque {drive}, assist {s.Assist:F2}{(s.Held ? " (held)" : "")}");
        }

        // Caller holds _sync. Snapshots the trace, resets to idle (keeping the last PreMs as the next history).
        private Action TakeTrace()
        {
            var startMs = _startMs;
            var samples = _samples.ToArray();
            var events = _events.ToArray();
            var jumps = _jumps.ToArray();
            var detector = _detector;
            var tag = _tag;

            var lastMs = samples.Length > 0 ? samples[^1].Ms : startMs;
            _samples.RemoveAll(x => lastMs - x.Ms > PreMs);
            _events.RemoveAll(e => lastMs - e.Ms > PreMs);
            _jumps.Clear();
            _startMs = double.NaN;
            _endMs = double.NaN;
            _active = false;
            _trimInTrace = false;
            _holdUntilMs = double.NegativeInfinity;
            _tag = null;

            return () => Write(startMs, samples, events, jumps, detector, tag);
        }

        private void Write(double startMs, TrimTraceSample[] samples, (double Ms, string Text)[] events, TrimJump[] jumps,
            TrimJumpDetector detector, string? tag)
        {
            var c = CultureInfo.InvariantCulture;
            var summary = Summarize(startMs, samples, jumps, detector);
            try
            {
                Directory.CreateDirectory(_directory);
                var suffix = string.IsNullOrEmpty(tag) ? "" : "-" + tag;
                var path = Path.Combine(_directory, $"{DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", c)}-{_axis}{suffix}.csv");
                File.WriteAllText(path, Format(startMs, samples, events, summary), Encoding.UTF8);
                Prune();
                var label = string.IsNullOrEmpty(tag) ? "Trim trace" : $"Trace ({tag})";
                _log?.Invoke($"[{_axis}] {label}: {summary} -> {path}");
                Written?.Invoke(path);
            }
            catch (Exception ex)
            {
                _log?.Invoke($"[{_axis}] Trim trace could not be written: {ex.Message}");
            }
        }

        private static string Summarize(double startMs, TrimTraceSample[] samples, TrimJump[] jumps, TrimJumpDetector detector)
        {
            var c = CultureInfo.InvariantCulture;
            var trimming = samples.Where(x => x.Ms >= startMs).ToArray();
            var limits = trimming.Select(x => x.TorqueLimit).Where(x => !double.IsNaN(x)).ToArray();
            var drive = trimming.Where(x => x.DriveTorque != null).Select(x => x.DriveTorque!.Value).ToArray();
            var sb = new StringBuilder();
            sb.Append(string.Create(c, $"{jumps.Length} jump(s)"));
            if (detector.Direction != 0) sb.Append(string.Create(c, $", direction {(detector.Direction > 0 ? "+" : "-")}"));
            sb.Append(string.Create(c, $", max wrong way {detector.MaxWrongWay:F0} units"));
            if (!double.IsNaN(detector.MaxWrongWayMs)) sb.Append(string.Create(c, $" at +{detector.MaxWrongWayMs - startMs:F0} ms"));
            sb.Append(string.Create(c, $", max speed {detector.MaxSpeed:F2} units/ms"));
            if (!double.IsNaN(detector.MaxSpeedMs)) sb.Append(string.Create(c, $" at +{detector.MaxSpeedMs - startMs:F0} ms"));
            if (limits.Length > 0) sb.Append(string.Create(c, $", torque limit {limits.Min():F1}..{limits.Max():F1} %"));
            if (drive.Length > 0) sb.Append(string.Create(c, $", drive torque {drive.Min()}..{drive.Max()} %"));
            return sb.ToString();
        }

        /// <summary>CSV: a summary comment, then one row per reading and one per event, in time order (ms from the trim start).</summary>
        public static string Format(double startMs, IReadOnlyList<TrimTraceSample> samples, IReadOnlyList<(double Ms, string Text)> events, string summary)
        {
            var c = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append("# ").AppendLine(summary);
            sb.AppendLine("t_ms,encoder,command,deviation,trim_center,is_trimming,assist,held,torque_limit_pct,drive_torque_pct,speed_units_per_ms,hydraulic_level,speed_loop,event");

            var rows = new List<(double Ms, int Order, string Line)>(samples.Count + events.Count);
            TrimTraceSample? previous = null;
            foreach (var s in samples)
            {
                var speed = previous is TrimTraceSample p && s.Ms > p.Ms ? (s.Encoder - p.Encoder) / (s.Ms - p.Ms) : double.NaN;
                previous = s;
                rows.Add((s.Ms, 0, string.Join(",",
                    (s.Ms - startMs).ToString("F1", c),
                    s.Encoder.ToString(c),
                    s.Deviation is int d ? (s.Encoder + d).ToString(c) : "",
                    s.Deviation is int d2 ? d2.ToString(c) : "",
                    s.TrimCenter.ToString("F0", c),
                    s.IsTrimming ? "1" : "0",
                    s.Assist.ToString("F2", c),
                    s.Held ? "1" : "0",
                    double.IsNaN(s.TorqueLimit) ? "" : s.TorqueLimit.ToString("F1", c),
                    s.DriveTorque is int t ? t.ToString(c) : "",
                    double.IsNaN(speed) ? "" : speed.ToString("F3", c),
                    double.IsNaN(s.HydraulicLevel) ? "" : s.HydraulicLevel.ToString("F3", c),
                    s.SpeedLoop ?? "",
                    "")));
            }
            foreach (var (ms, text) in events)
                rows.Add((ms, 1, $"{(ms - startMs).ToString("F1", c)},,,,,,,,,,,,,\"{text.Replace("\"", "'")}\""));

            foreach (var row in rows.OrderBy(r => r.Ms).ThenBy(r => r.Order))
                sb.AppendLine(row.Line);
            return sb.ToString();
        }

        private void Prune()
        {
            var files = Directory.GetFiles(_directory, "*.csv").OrderByDescending(f => f, StringComparer.Ordinal).Skip(KeepFiles);
            foreach (var file in files)
            {
                try { File.Delete(file); } catch { }
            }
        }
    }
}
