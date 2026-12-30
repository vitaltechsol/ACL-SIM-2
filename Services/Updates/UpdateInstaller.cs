using System.Diagnostics;
using System.IO;
using System.Text;

namespace ACL_SIM_2.Services.Updates;

/// <summary>
/// The second half of an update, as the app closes (<c>App.OnExit</c>, the drives stopped and disconnected): moves the
/// app's files to the work folder and the new ones in their place. Windows lets a running program's files be renamed,
/// not overwritten. When one cannot be moved, every move made is undone. The next start deletes the work folder.
/// </summary>
public static class UpdateInstaller
{
    private static readonly TimeSpan FileTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The cleaning up of the last update, which a new download waits for: both use the work folder.</summary>
    internal static Task CleanUp { get; private set; } = Task.CompletedTask;

    /// <summary>The files an update replaced, in its work folder.</summary>
    internal static string OldFolder(string work) => Path.Combine(work, "old");

    /// <summary>
    /// Installs the update downloaded to the work folder of <paramref name="appFolder"/>, and writes what it did to
    /// update.log. Never throws; returns what to tell the user, null when all went well.
    /// </summary>
    public static string? Run(string appFolder, string logFolder)
    {
        var log = new StringBuilder();
        void Log(string line) => log.AppendLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}");

        string? problem = null;
        try
        {
            Log($"Updating {appFolder}");
            Install(appFolder, Log, FileTimeout);
            Log("Installed");
        }
        catch (Exception ex)
        {
            Log($"Failed: {ex}");
            problem = ex is UpdateException ? ex.Message : $"The update was not installed: {ex.Message}";
        }

        try
        {
            Directory.CreateDirectory(logFolder);
            File.WriteAllText(Path.Combine(logFolder, "update.log"), log.ToString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // the message box still tells
        return problem;
    }

    /// <summary>Moves the new files in place of the app's: all or, when one fails, none.</summary>
    internal static void Install(string appFolder, Action<string> log, TimeSpan fileTimeout)
    {
        var work = Updater.WorkFolder(appFolder);
        var (package, old) = (Updater.PackageFolder(work), OldFolder(work));
        if (!File.Exists(Path.Combine(package, Updater.AppExe)))
            throw new UpdateException("The update was not installed: the downloaded files are gone. Check for updates again.");

        var moves = new List<(string From, string To)>();
        var current = "";
        void Move(string from, string to)
        {
            MoveFile(from, to, fileTimeout);
            moves.Add((from, to));
        }

        try
        {
            foreach (var path in Directory.GetFiles(package, "*", SearchOption.AllDirectories))
            {
                current = Path.GetRelativePath(package, path);
                var target = Path.Combine(appFolder, current);
                var exists = File.Exists(target);
                if (exists) Move(target, Path.Combine(old, current));
                Move(path, target);
                log($"{(exists ? "Replaced" : "Added")} {current}");
            }
        }
        catch (Exception ex) // whatever it is: never leave a mix of two versions
        {
            log($"Could not replace {current}: {ex.Message}. Putting the old files back.");
            var why = $"The update was not installed: {current} could not be replaced ({ex.Message.Trim()})";
            var lost = Undo(moves, old, log, fileTimeout);
            if (lost.Count > 0)
                throw new UpdateException($"{why}\n\nThese files could not be put back: {string.Join(", ", lost)}. Copy them from {old}, or download ACL-SIM again. Your settings were not touched.", ex);
            Updater.DeleteFolder(work);
            throw new UpdateException($"{why}\n\nThe version you had was put back.", ex);
        }
    }

    /// <returns>The old files that could not be put back.</returns>
    private static List<string> Undo(List<(string From, string To)> moves, string old, Action<string> log, TimeSpan fileTimeout)
    {
        var lost = new List<string>();
        foreach (var (from, to) in Enumerable.Reverse(moves))
        {
            try
            {
                MoveFile(to, from, fileTimeout);
            }
            catch (Exception ex)
            {
                log($"Could not move {to} back: {ex.Message}");
                if (to.StartsWith(old + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) lost.Add(Path.GetRelativePath(old, to));
            }
        }
        return lost;
    }

    /// <summary>Another program (a virus scanner, an editor) may hold a file for a moment: retried.</summary>
    private static void MoveFile(string from, string to, TimeSpan timeout)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        var waited = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                File.SetAttributes(from, FileAttributes.Normal); // a read-only file could not be deleted later
                File.Move(from, to, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && waited.Elapsed < timeout)
            {
                Thread.Sleep(200);
            }
        }
    }

    /// <summary>At startup: says in the log what an update left in the work folder, and deletes it.</summary>
    public static void AfterStart(string appFolder, string version, Action<string> log, Func<bool>? otherCopyRuns = null)
    {
        var work = Updater.WorkFolder(appFolder);
        if (!Directory.Exists(work)) return;
        try
        {
            if (HasFiles(OldFolder(work)))
            {
                if (HasFiles(Updater.PackageFolder(work)))
                {
                    // Files of both versions: the old ones are only here, so they stay until the next update.
                    log($"[Update] The last update was interrupted, so ACL-SIM may not work well. Extract the zip from GitHub over it. The files it replaced are in {OldFolder(work)}");
                    return;
                }
                log($"Updated to version {version}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"[Update] {work} could not be read: {ex.Message}");
            return;
        }
        CleanUp = CleanUpAsync(work, otherCopyRuns ?? OtherCopyRuns, TimeSpan.FromMilliseconds(500));
    }

    /// <summary>
    /// Deletes the work folder once no other copy of the app runs: the one that installed the update still uses the old
    /// files while it ends, and one still closing has yet to install the new ones. After 20 tries it is left to the next start.
    /// </summary>
    internal static async Task CleanUpAsync(string work, Func<bool> otherCopyRuns, TimeSpan interval)
    {
        for (var i = 0; i < 20 && Directory.Exists(work); i++)
        {
            await Task.Delay(interval).ConfigureAwait(false);
            if (!otherCopyRuns()) Updater.DeleteFolder(work);
        }
    }

    private static bool OtherCopyRuns()
    {
        using var self = Process.GetCurrentProcess();
        var copies = Process.GetProcessesByName(self.ProcessName);
        foreach (var copy in copies) copy.Dispose();
        return copies.Length > 1;
    }

    private static bool HasFiles(string folder) =>
        Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any();
}
