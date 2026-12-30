namespace MsfsProbe;

/// <summary>
/// Remote SimConnect: the client reads SimConnect.cfg from the folder it runs in. With --host the probe writes one
/// next to the exe and runs from there; without it, it removes the one it wrote before so it connects locally.
/// </summary>
internal static class SimConnectConfig
{
    private const string Marker = "; Written by MsfsProbe";

    public static void Prepare(ProbeOptions options, ProbeLog log)
    {
        var folder = AppContext.BaseDirectory;
        var path = Path.Combine(folder, "SimConnect.cfg");
        if (options.Host is null)
        {
            if (File.Exists(path) && File.ReadLines(path).FirstOrDefault() == Marker)
                File.Delete(path);
            log.Write("Connecting to MSFS on this PC (no --host).");
            return;
        }

        File.WriteAllText(path, $"""
            {Marker}
            [SimConnect]
            Protocol=IPv4
            Address={options.Host}
            Port={options.Port}
            MaxReceiveSize=41088
            DisableNagle=1

            """);
        Directory.SetCurrentDirectory(folder);
        log.Write($"Connecting to MSFS at {options.Host}:{options.Port} (written to {path}).");
    }
}
