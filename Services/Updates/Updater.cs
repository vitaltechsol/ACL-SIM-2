using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ACL_SIM_2.Services.Infrastructure;

namespace ACL_SIM_2.Services.Updates;

/// <summary>
/// Finds the latest release on GitHub, downloads its zip and unpacks it, checked, to a work folder. The app's own files
/// do not change here: that is <see cref="UpdateInstaller"/>, as the app closes.
/// </summary>
public sealed partial class Updater
{
    internal const string AppExe = "ACL-SIM-2.exe";
    private const string AppDll = "ACL-SIM-2.dll";
    private const string RuntimeConfig = "ACL-SIM-2.runtimeconfig.json";
    private const string LatestUrl = "https://api.github.com/repos/vitaltechsol/ACL-SIM-2/releases/latest";
    private const string DownloadPrefix = "https://github.com/vitaltechsol/ACL-SIM-2/releases/download/";
    private const long MaxUnpackedBytes = 500L * 1024 * 1024;

    private static readonly TimeSpan NoAnswerTimeout = TimeSpan.FromSeconds(30);
    private static readonly HttpClient SharedClient = NewClient(new HttpClientHandler());

    private readonly HttpClient _http;

    public Updater() => _http = SharedClient;

    /// <summary>For tests: no network.</summary>
    internal Updater(HttpMessageHandler handler) => _http = NewClient(handler);

    /// <summary>In the app's folder, not in %TEMP%: on the same drive, so installing only renames files.</summary>
    internal static string WorkFolder(string appFolder) => Path.Combine(appFolder, "ACL-SIM-2_update");

    internal static string PackageFolder(string work) => Path.Combine(work, "package");

    private static HttpClient NewClient(HttpMessageHandler handler)
    {
        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan }; // each request has its own
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ACL-SIM-2-Updater"); // GitHub refuses requests without one
        return http;
    }

    // ---- Check ----

    private sealed record ReleaseJson(
        [property: JsonPropertyName("tag_name")] string? TagName,
        [property: JsonPropertyName("body")] string? Body,
        [property: JsonPropertyName("assets")] AssetJson[]? Assets);

    private sealed record AssetJson(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("size")] long Size,
        [property: JsonPropertyName("digest")] string? Digest,
        [property: JsonPropertyName("browser_download_url")] string? Url);

    /// <summary>The latest release (drafts and pre-releases do not count): newer or not, compare its version.</summary>
    public async Task<UpdateInfo> GetLatestAsync(CancellationToken cancel = default)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        stop.CancelAfter(NoAnswerTimeout);
        try
        {
            using var response = await _http.GetAsync(LatestUrl, stop.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                throw new UpdateException("GitHub does not answer more checks for now. Try again in an hour.");
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"GitHub answered with an error (HTTP {(int)response.StatusCode}).");
            return ReadRelease(await response.Content.ReadAsStringAsync(stop.Token).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !cancel.IsCancellationRequested)
        {
            throw new UpdateException("Could not reach GitHub. Check the internet connection of this PC.", ex);
        }
    }

    internal static UpdateInfo ReadRelease(string json)
    {
        ReleaseJson? release;
        try { release = JsonSerializer.Deserialize<ReleaseJson>(json); }
        catch (JsonException ex) { throw new UpdateException("GitHub's answer could not be read.", ex); }

        var version = ParseTag(release?.TagName)
            ?? throw new UpdateException($"The latest release has no version ACL-SIM can read ('{release?.TagName}').");
        var zip = release!.Assets?.FirstOrDefault(a =>
            a.Name?.StartsWith("ACL-SIM", StringComparison.OrdinalIgnoreCase) == true
            && a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            && a.Url?.StartsWith(DownloadPrefix, StringComparison.OrdinalIgnoreCase) == true);
        const string Sha = "sha256:";
        var sha256 = zip?.Digest?.StartsWith(Sha, StringComparison.OrdinalIgnoreCase) == true ? zip.Digest[Sha.Length..] : null;
        return new UpdateInfo(version, zip?.Url, zip?.Size ?? 0, sha256, release.Body ?? "");
    }

    /// <summary>"v2.1.0", "2.1.0" or "2.1"; null for anything else ("v2.0.0b3").</summary>
    internal static Version? ParseTag(string? tag)
    {
        var match = TagPattern().Match(tag ?? "");
        return match.Success
            ? new Version(int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value), match.Groups[3].Success ? int.Parse(match.Groups[3].Value) : 0)
            : null;
    }

    [GeneratedRegex(@"^\s*[vV]?(\d{1,6})\.(\d{1,6})(?:\.(\d{1,6}))?\s*$")]
    private static partial Regex TagPattern();

    /// <summary>The release notes as plain text, cut to fit a message box.</summary>
    internal static string ShortNotes(string markdown, int maxLines = 12, int maxLength = 700)
    {
        var text = LinkPattern().Replace(markdown, "$1").Replace("**", "").Replace("`", "");
        var lines = text.Split('\n').Select(l => l.TrimEnd().TrimStart('#').TrimStart(' ')).Where(l => l != "").ToList();
        var cut = string.Join("\n", lines.Take(maxLines));
        if (cut.Length > maxLength) return cut[..maxLength].TrimEnd() + "…";
        return lines.Count > maxLines ? cut + "\n…" : cut;
    }

    [GeneratedRegex(@"\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex LinkPattern();

    // ---- Download and unpack ----

    /// <summary>
    /// Downloads and unpacks <paramref name="update"/> to the work folder of <paramref name="appFolder"/>, ready for
    /// <see cref="UpdateInstaller.Run"/>. Leaves nothing behind when it fails or is cancelled.
    /// </summary>
    public async Task DownloadAsync(UpdateInfo update, string appFolder, IProgress<int>? percent, CancellationToken cancel)
    {
        if (update.Url == null) throw new UpdateException($"Version {update.Version} has no zip to download yet. Try again later.");
        await UpdateInstaller.CleanUp.ConfigureAwait(false);
        var work = WorkFolder(appFolder);
        try
        {
            if (Directory.Exists(work)) Directory.Delete(work, recursive: true); // no file of another download may stay
            Directory.CreateDirectory(work);
            var zip = Path.Combine(work, "update.zip");
            await DownloadFileAsync(update, zip, percent, cancel).ConfigureAwait(false);
            Verify(update, zip);
            Unpack(zip, PackageFolder(work));
            CheckPackage(update, PackageFolder(work));
            cancel.ThrowIfCancellationRequested();
        }
        catch (Exception ex)
        {
            DeleteFolder(work);
            cancel.ThrowIfCancellationRequested();
            if (ex is UpdateException) throw;
            throw new UpdateException($"The download failed: {ex.GetBaseException().Message}", ex);
        }
    }

    private async Task DownloadFileAsync(UpdateInfo update, string path, IProgress<int>? percent, CancellationToken cancel)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        stop.CancelAfter(NoAnswerTimeout);
        try
        {
            using var response = await _http.GetAsync(update.Url, HttpCompletionOption.ResponseHeadersRead, stop.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var from = await response.Content.ReadAsStreamAsync(stop.Token).ConfigureAwait(false);
            await using var file = File.Create(path);
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await from.ReadAsync(buffer, stop.Token).ConfigureAwait(false)) > 0)
            {
                stop.CancelAfter(NoAnswerTimeout);
                done += read;
                if (update.Size > 0 && done > update.Size) throw new UpdateException("The download is bigger than it should be.");
                await file.WriteAsync(buffer.AsMemory(0, read), stop.Token).ConfigureAwait(false);
                if (update.Size > 0) percent?.Report((int)(done * 100 / update.Size));
            }
        }
        catch (OperationCanceledException ex) when (!cancel.IsCancellationRequested)
        {
            throw new UpdateException($"The download stopped: no answer for {NoAnswerTimeout.TotalSeconds:F0} seconds.", ex);
        }
    }

    private static void Verify(UpdateInfo update, string zip)
    {
        using var file = File.OpenRead(zip);
        if (update.Size > 0 && file.Length != update.Size) throw new UpdateException("The download is not complete. Try again.");
        if (update.Sha256 != null && !Convert.ToHexString(SHA256.HashData(file)).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new UpdateException("The download is damaged (its checksum is not the one on GitHub). Try again.");
    }

    /// <summary>Unpacks the folder of the zip that holds the app, without the user's files.</summary>
    private static void Unpack(string zip, string folder)
    {
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(zip);
        var files = archive.Entries.Select(e => (Entry: e, Name: e.FullName.Replace('\\', '/'))).Where(f => !f.Name.EndsWith('/')).ToList();
        var app = files.Where(f => ("/" + f.Name).EndsWith("/" + AppExe, StringComparison.OrdinalIgnoreCase))
            .Select(f => f.Name).OrderBy(n => n.Length).FirstOrDefault()
            ?? throw new UpdateException($"The download has no {AppExe} in it.");
        if (files.Sum(f => f.Entry.Length) > MaxUnpackedBytes) throw new UpdateException("The download is bigger than it should be.");

        var appFolder = app[..^AppExe.Length];
        foreach (var (entry, name) in files.Where(f => f.Name.StartsWith(appFolder, StringComparison.OrdinalIgnoreCase)))
        {
            var path = Path.GetFullPath(Path.Combine(root, name[appFolder.Length..]));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("The download has a file that belongs outside the app's folder.");
            if (IsUserFile(Path.GetRelativePath(root, path))) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path, overwrite: true);
        }
    }

    /// <summary>
    /// Files an update leaves alone, also when a zip holds them by mistake. The settings and logs are in %APPDATA%, not
    /// here; SimConnect.cfg (the address of an MSFS on another PC) is written next to the exe.
    /// </summary>
    private static bool IsUserFile(string relativePath) =>
        relativePath.Equals("SimConnect.cfg", StringComparison.OrdinalIgnoreCase)
        || relativePath.EndsWith("-settings.json", StringComparison.OrdinalIgnoreCase)
        || relativePath.StartsWith("logs\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>The app in the zip must be the version of the release, and able to start on this PC.</summary>
    private static void CheckPackage(UpdateInfo update, string package)
    {
        var dll = Path.Combine(package, AppDll);
        var built = File.Exists(dll) ? FileVersionInfo.GetVersionInfo(dll).FileVersion : null;
        if (!Version.TryParse(built, out var version) || AppVersion.ThreeParts(version) != update.Version)
            throw new UpdateException($"The download is not version {update.Version} (it says '{built}').");

        var runtimeConfig = Path.Combine(package, RuntimeConfig);
        if (!File.Exists(runtimeConfig)) throw new UpdateException($"The download has no {RuntimeConfig} in it.");
        if (RequiredDotNet(File.ReadAllText(runtimeConfig)) is { } major && !IsDotNetInstalled(major))
            throw new UpdateException($"Version {update.Version} needs the .NET {major} Desktop Runtime (x64). Install it from https://dotnet.microsoft.com/download, then check again.");
    }

    /// <summary>The .NET major version in a runtimeconfig.json; null when it brings its own.</summary>
    internal static int? RequiredDotNet(string runtimeConfigJson)
    {
        using var json = JsonDocument.Parse(runtimeConfigJson);
        if (!json.RootElement.TryGetProperty("runtimeOptions", out var options) || !options.TryGetProperty("frameworks", out var frameworks)) return null;
        return frameworks.EnumerateArray()
            .Where(f => f.GetProperty("name").GetString() == "Microsoft.WindowsDesktop.App")
            .Select(f => Version.TryParse(f.GetProperty("version").GetString(), out var v) ? v.Major : (int?)null)
            .FirstOrDefault();
    }

    internal static bool IsDotNetInstalled(int major)
    {
        if (major == Environment.Version.Major) return true;
        // ...\shared\Microsoft.NETCore.App\10.0.x\System.Private.CoreLib.dll
        var shared = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", ".."));
        var desktop = Path.Combine(shared, "Microsoft.WindowsDesktop.App");
        return Directory.Exists(desktop) && Directory.GetDirectories(desktop, $"{major}.*").Length > 0;
    }

    /// <summary>Whether the app may change files in <paramref name="folder"/> (not under Program Files, for example).</summary>
    public static bool CanWrite(string folder)
    {
        try
        {
            using var test = File.Create(Path.Combine(folder, $"update_{Guid.NewGuid():N}.tmp"), 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static void DeleteFolder(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // tried again at the next start or download
    }
}
