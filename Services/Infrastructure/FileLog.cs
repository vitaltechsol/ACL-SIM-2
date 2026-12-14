using System.IO;

namespace ACL_SIM_2.Services.Infrastructure;

/// <summary>
/// A copy of the main window's log in a file, one per run: <c>%APPDATA%\ACL-SIM-2\logs\app-&lt;date&gt;-&lt;time&gt;.log</c>,
/// with millisecond timestamps (the window keeps only the last 100 lines). Also gets lines too frequent for the
/// window (each simulator axis value). Never throws: a file that cannot be written is given up.
/// </summary>
public sealed class FileLog : IDisposable
{
    private readonly Lock _lock = new();
    private StreamWriter? _writer;

    public FileLog(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Path = System.IO.Path.Combine(folder, $"app-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            _writer = new StreamWriter(Path, append: true) { AutoFlush = true };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = ex.Message;
        }
    }

    public static string DefaultFolder =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ACL-SIM-2", "logs");

    /// <summary>The log file, or null if it could not be created (<see cref="Error"/>).</summary>
    public string? Path { get; }
    public string? Error { get; }

    public void Write(string message)
    {
        lock (_lock)
        {
            if (_writer == null) return;
            try { _writer.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {message}"); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { _writer = null; }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            try { _writer?.Dispose(); } catch { }
            _writer = null;
        }
    }
}
