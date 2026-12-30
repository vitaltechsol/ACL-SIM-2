using System.IO;
using System.Net;
using System.Security.Cryptography;
using ACL_SIM_2.Services.Infrastructure;
using ACL_SIM_2.Services.Updates;

namespace ACL_SIM_2.Tests;

public class UpdaterTests : IDisposable
{
    private readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "acl-sim-2-tests", Guid.NewGuid().ToString("N"))).FullName;
    private readonly FakeGitHub _gitHub = new();

    public void Dispose() => Updater.DeleteFolder(_folder);

    private static UpdateInfo Info(byte[] zip, string? sha256 = null) => new(AppVersion.Current, FakeGitHub.ZipUrl, zip.Length, sha256, "");

    [Fact]
    public void ReadRelease_GivesVersionZipAndNotes()
    {
        var update = Updater.ReadRelease(FakeGitHub.Release("v2.2.0", 123, "sha256:AB12"));

        Assert.Equal(new Version(2, 2, 0), update.Version);
        Assert.Equal((FakeGitHub.ZipUrl, 123L, "AB12"), (update.Url, update.Size, update.Sha256));
        Assert.Equal("- New thing\n- Café", Updater.ShortNotes(update.Notes));
    }

    [Theory]
    [InlineData("v2.1.0", "2.1.0")]
    [InlineData("2.0.0", "2.0.0")] // the first release had no v
    [InlineData("2.10", "2.10.0")]
    [InlineData("v2.0.0b3", null)]
    [InlineData("latest", null)]
    [InlineData(null, null)]
    public void ParseTag_ReadsVersionsOnly(string? tag, string? expected) => Assert.Equal(expected, Updater.ParseTag(tag)?.ToString());

    [Fact]
    public void Versions_CompareAsNumbers_AndTheAssemblysEqualsTheTags()
    {
        Assert.True(Updater.ParseTag("v2.10.0") > Updater.ParseTag("v2.9.5"));
        Assert.Equal(Updater.ParseTag("v2.1.0"), AppVersion.ThreeParts(new Version(2, 1, 0, 0)));
    }

    [Fact]
    public void AppVersion_IsSet() => Assert.True(AppVersion.Current >= new Version(2, 1, 0)); // 1.0.0 = no Version in the project

    [Theory]
    [InlineData("https://evil.example/ACL-SIM-9.zip", "ACL-SIM-9.zip")]
    [InlineData("http://github.com/vitaltechsol/ACL-SIM-2/releases/download/v9/ACL-SIM-9.zip", "ACL-SIM-9.zip")]
    [InlineData(FakeGitHub.ZipUrl, "source.zip")]
    public void ReadRelease_UsesOnlyTheZipOfThisRepository(string url, string name)
        => Assert.Null(Updater.ReadRelease(FakeGitHub.Release("v9.0.0", url: url, name: name)).Url);

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "hour")]
    [InlineData(HttpStatusCode.InternalServerError, "500")]
    [InlineData(HttpStatusCode.OK, "could not be read")]
    public async Task GetLatest_SaysWhatIsWrong(HttpStatusCode status, string expected)
    {
        _gitHub.Status = status;
        _gitHub.Json = "<html>";
        var ex = await Assert.ThrowsAsync<UpdateException>(() => new Updater(_gitHub).GetLatestAsync());
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void ShortNotes_AreCut()
    {
        Assert.Equal("Title\na link\n…", Updater.ShortNotes("## Title\r\n\r\n[a link](https://x)\r\nmore", maxLines: 2));
        Assert.Equal(11, Updater.ShortNotes(new string('x', 50), maxLength: 10).Length);
    }

    [Fact]
    public async Task Download_UnpacksTheAppWithoutItsFolder()
    {
        _gitHub.Zip = FakeGitHub.AppZip();
        var sha256 = Convert.ToHexString(SHA256.HashData(_gitHub.Zip)).ToLowerInvariant();

        var package = Updater.PackageFolder(Updater.WorkFolder(_folder));
        Directory.CreateDirectory(package);
        File.WriteAllText(Path.Combine(package, "of another download.dll"), "");

        await new Updater(_gitHub).DownloadAsync(Info(_gitHub.Zip, sha256), _folder, null, CancellationToken.None);

        // Not SimConnect.cfg and the other files of the user, which the zip has too
        Assert.Equal([Updater.AppExe, "ACL-SIM-2.dll", "ACL-SIM-2.runtimeconfig.json", "de\\x.dll"],
            Directory.GetFiles(package, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(package, f)).OrderBy(f => f != Updater.AppExe).ThenBy(f => f, StringComparer.Ordinal));
    }

    public static TheoryData<string, string> BadDownloads => new()
    {
        { "checksum", "checksum" },
        { "short", "not complete" },
        { "long", "bigger" },
        { "version", "not version 99.0.0" },
        { "garbage", "failed" },
        { "no app", "no ACL-SIM-2.exe" },
        { "outside", "outside" },
        { "newer .NET", "needs the .NET 99 Desktop Runtime" },
        { "no zip", "no zip" },
    };

    [Theory]
    [MemberData(nameof(BadDownloads))]
    public async Task Download_RefusesABadZip(string what, string expected)
    {
        var good = FakeGitHub.AppZip();
        var (zip, info) = what switch
        {
            "checksum" => (good, Info(good, new string('0', 64))),
            "short" => (good, Info(good) with { Size = good.Length + 1 }),
            "long" => (good, Info(good) with { Size = good.Length - 1 }),
            "version" => (good, Info(good) with { Version = new Version(99, 0, 0) }),
            "no zip" => (good, Info(good) with { Url = null }),
            _ => With(what switch
            {
                "garbage" => new byte[] { 1, 2, 3 },
                "no app" => FakeGitHub.ZipOf(("readme.txt", [1])),
                "outside" => FakeGitHub.ZipOf(("A/ACL-SIM-2.exe", [1]), ("A/../../evil.dll", [1])),
                _ => FakeGitHub.AppZip(dotNet: 99),
            }),
        };
        _gitHub.Zip = zip;

        var ex = await Assert.ThrowsAsync<UpdateException>(() => new Updater(_gitHub).DownloadAsync(info, _folder, null, CancellationToken.None));
        Assert.Contains(expected, ex.Message);
        Assert.Empty(Directory.GetFileSystemEntries(_folder));

        static (byte[], UpdateInfo) With(byte[] zip) => (zip, Info(zip));
    }

    [Fact]
    public async Task Download_CanBeCancelled()
    {
        _gitHub.Zip = FakeGitHub.AppZip();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new Updater(_gitHub).DownloadAsync(Info(_gitHub.Zip), _folder, null, new CancellationToken(canceled: true)));
    }

    [Fact]
    public void RequiredDotNet_IsTheDesktopRuntimes()
    {
        Assert.Equal(11, Updater.RequiredDotNet(FakeGitHub.RuntimeConfig(11)));
        Assert.Null(Updater.RequiredDotNet("""{"runtimeOptions":{"includedFrameworks":[]}}"""));
        Assert.True(Updater.IsDotNetInstalled(Environment.Version.Major));
        Assert.False(Updater.IsDotNetInstalled(99));
    }
}
