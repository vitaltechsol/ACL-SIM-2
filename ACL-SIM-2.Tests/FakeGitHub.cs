using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using ACL_SIM_2.Services.Updates;

namespace ACL_SIM_2.Tests;

/// <summary>GitHub for the updater, without a network: one release and its zip.</summary>
internal sealed class FakeGitHub : HttpMessageHandler
{
    public const string ZipUrl = "https://github.com/vitaltechsol/ACL-SIM-2/releases/download/v9/ACL-SIM-9.zip";

    public string Json { get; set; } = "{}";
    public byte[] Zip { get; set; } = [];
    public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
    public List<string> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        Requests.Add(request.RequestUri!.ToString());
        HttpContent content = request.RequestUri.Host == "api.github.com" ? new StringContent(Json) : new ByteArrayContent(Zip);
        return Task.FromResult(new HttpResponseMessage(Status) { Content = content });
    }

    public static string Release(string tag, long size = 10, string? digest = null, string url = ZipUrl, string name = "ACL-SIM-9.zip") => $$"""
        {"tag_name":"{{tag}}","draft":false,"body":"- **New** thing\r\n- Caf\u00e9",
         "assets":[{"name":"notes.txt","size":1,"digest":null,"browser_download_url":"https:\/\/x"},
                   {"name":"{{name}}","size":{{size}},"digest":{{(digest == null ? "null" : $"\"{digest}\"")}},"browser_download_url":"{{url}}"}]}
        """;

    public static byte[] ZipOf(params (string Name, byte[] Data)[] files)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in files)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(data);
            }
        }
        return stream.ToArray();
    }

    /// <summary>A zip like the releases, everything in one folder, with the app under test in it.</summary>
    public static byte[] AppZip(int dotNet = 10) => ZipOf(
        ("ACL-SIM-2/ACL-SIM-2.exe", [1]),
        ("ACL-SIM-2/ACL-SIM-2.dll", File.ReadAllBytes(typeof(Updater).Assembly.Location)),
        ("ACL-SIM-2/ACL-SIM-2.runtimeconfig.json", System.Text.Encoding.UTF8.GetBytes(RuntimeConfig(dotNet))),
        ("ACL-SIM-2/de/x.dll", [2]),
        ("ACL-SIM-2/SimConnect.cfg", [3]), ("ACL-SIM-2/axis-Pitch-settings.json", [3]), ("ACL-SIM-2/logs/app.log", [3]));

    public static string RuntimeConfig(int dotNet) =>
        """{"runtimeOptions":{"frameworks":[{"name":"Microsoft.NETCore.App","version":"N.0.0"},{"name":"Microsoft.WindowsDesktop.App","version":"N.0.0"}]}}"""
            .Replace("N.0.0", $"{dotNet}.0.0");
}
