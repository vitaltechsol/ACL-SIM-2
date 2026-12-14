using System.IO;
using ACL_SIM_2.Services.Infrastructure;

namespace ACL_SIM_2.Tests;

/// <summary>The log file: lines written off the caller's thread, all of them by Dispose; old files pruned.</summary>
public class FileLogTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "acl-sim-2-tests", "logs-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch { }
    }

    [Fact]
    public void Lines_AreAllInTheFile_AfterDispose()
    {
        string path;
        using (var log = new FileLog(_folder))
        {
            path = log.Path!;
            for (var i = 0; i < 1000; i++) log.Write($"line {i}");
        }

        var lines = File.ReadAllLines(path);
        Assert.Equal(1000, lines.Length);
        Assert.EndsWith(" line 0", lines[0]);
        Assert.EndsWith(" line 999", lines[^1]);
        Assert.Matches(@"^\d\d:\d\d:\d\d\.\d{3} ", lines[0]); // millisecond timestamp
    }

    [Fact]
    public void Write_AfterDispose_DoesNotThrow()
    {
        var log = new FileLog(_folder);
        log.Dispose();
        log.Write("too late");
        log.Dispose();
    }

    [Fact]
    public void OnlyTheNewestFiles_AreKept()
    {
        Directory.CreateDirectory(_folder);
        for (var day = 1; day <= 25; day++)
            File.WriteAllText(Path.Combine(_folder, $"app-202612{day:00}-120000.log"), "");
        File.WriteAllText(Path.Combine(_folder, "other.txt"), ""); // not a log: left alone

        using var log = new FileLog(_folder);

        var logs = Directory.GetFiles(_folder, "app-*.log").Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(FileLog.FilesKept, logs.Count); // 19 old + this run's
        Assert.Equal("app-20261207-120000.log", logs[0]);
        Assert.True(File.Exists(Path.Combine(_folder, "other.txt")));
    }

    [Fact]
    public void UnwritableFolder_GivesNoFile_AndNeverThrows()
    {
        Directory.CreateDirectory(_folder);
        var notAFolder = Path.Combine(_folder, "file");
        File.WriteAllText(notAFolder, "");

        using var log = new FileLog(notAFolder);
        Assert.Null(log.Path);
        Assert.NotNull(log.Error);
        log.Write("dropped");
    }
}
