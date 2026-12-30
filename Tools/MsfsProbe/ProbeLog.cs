using System.Diagnostics;

namespace MsfsProbe;

/// <summary>Writes timestamped lines to the console and to a log file.</summary>
internal sealed class ProbeLog : IDisposable
{
    private readonly StreamWriter _file;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Lock _lock = new();
    private bool _consolePaused;
    private int _linesNotShown;

    public ProbeLog(string directory)
    {
        Directory.CreateDirectory(directory);
        FilePath = Path.Combine(directory, $"probe-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        _file = new StreamWriter(FilePath) { AutoFlush = true };
    }

    public string FilePath { get; }

    /// <summary>Milliseconds since the probe started (the log's time column).</summary>
    public long NowMs => _clock.ElapsedMilliseconds;

    public void Write(string line)
    {
        var text = $"{_clock.Elapsed.TotalSeconds,9:F3}  {line}";
        lock (_lock)
        {
            if (_consolePaused)
                _linesNotShown++;
            else
                Console.WriteLine(text);
            _file.WriteLine(text);
        }
    }

    /// <summary>While a note is typed, lines go to the file only (they would break up the typed text).</summary>
    public void PauseConsole()
    {
        lock (_lock)
        {
            _consolePaused = true;
            _linesNotShown = 0;
        }
    }

    public void ResumeConsole()
    {
        lock (_lock)
        {
            _consolePaused = false;
            if (_linesNotShown > 0)
                Console.WriteLine($"          ({_linesNotShown} lines written to the log file only while typing)");
        }
    }

    /// <summary>Lines without timestamp (snapshots, summaries).</summary>
    public void WriteBlock(string title, IEnumerable<string> lines)
    {
        lock (_lock)
        {
            Console.WriteLine();
            _file.WriteLine();
            Console.WriteLine($"===== {title} =====");
            _file.WriteLine($"===== {title} ({_clock.Elapsed.TotalSeconds:F3} s) =====");
            foreach (var line in lines)
            {
                Console.WriteLine(line);
                _file.WriteLine(line);
            }
            Console.WriteLine();
            _file.WriteLine();
        }
    }

    public void Dispose() => _file.Dispose();
}
