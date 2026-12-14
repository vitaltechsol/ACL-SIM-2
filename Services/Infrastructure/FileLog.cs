using System.IO;
using System.Threading.Channels;

namespace ACL_SIM_2.Services.Infrastructure;

/// <summary>
/// A copy of the main window's log in a file, one per run: <c>%APPDATA%\ACL-SIM-2\logs\app-&lt;date&gt;-&lt;time&gt;.log</c>,
/// with millisecond timestamps (the window keeps only the last 100 lines). Also gets lines too frequent for the
/// window (the simulator axis values while centering). Only the newest <see cref="FilesKept"/> files are kept.
/// <para>
/// <see cref="Write"/> only queues the line: a background task writes it, so callers on time-critical threads (the
/// simulator's, the encoders') never wait on the disk. Never throws: a file that cannot be written is given up.
/// </para>
/// </summary>
public sealed class FileLog : IDisposable
{
    public const int FilesKept = 20;
    private const string FilePrefix = "app-";

    private readonly Channel<string> _lines = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _writerTask = Task.CompletedTask;

    public FileLog(string folder)
    {
        StreamWriter writer;
        try
        {
            Directory.CreateDirectory(folder);
            DeleteOldFiles(folder, FilesKept - 1);
            Path = System.IO.Path.Combine(folder, $"{FilePrefix}{DateTime.Now:yyyyMMdd-HHmmss}.log");
            writer = new StreamWriter(Path, append: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Path = null;
            Error = ex.Message;
            _lines.Writer.TryComplete();
            return;
        }
        _writerTask = Task.Run(() => WriteLinesAsync(writer));
    }

    public static string DefaultFolder =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ACL-SIM-2", "logs");

    /// <summary>The log file, or null if it could not be created (<see cref="Error"/>).</summary>
    public string? Path { get; }
    public string? Error { get; }

    /// <summary>Queues one line, timestamped now.</summary>
    public void Write(string message) => _lines.Writer.TryWrite($"{DateTime.Now:HH:mm:ss.fff} {message}");

    /// <summary>Writes what is queued (waits up to a second), then closes the file.</summary>
    public void Dispose()
    {
        _lines.Writer.TryComplete();
        try { _writerTask.Wait(1000); } catch { }
    }

    /// <summary>Deletes the oldest log files in <paramref name="folder"/> beyond the newest <paramref name="keep"/>.</summary>
    internal static void DeleteOldFiles(string folder, int keep)
    {
        // The names sort by time (yyyyMMdd-HHmmss).
        var old = Directory.GetFiles(folder, $"{FilePrefix}*.log").OrderByDescending(f => f, StringComparer.Ordinal).Skip(Math.Max(0, keep));
        foreach (var file in old)
        {
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private async Task WriteLinesAsync(StreamWriter writer)
    {
        try
        {
            var reader = _lines.Reader;
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (reader.TryRead(out var line))
                    writer.WriteLine(line);
                writer.Flush(); // once per batch: the file is current whenever nothing is waiting
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            _lines.Writer.TryComplete(); // given up: later lines are dropped
        }
        finally
        {
            try { writer.Dispose(); } catch { }
        }
    }
}
