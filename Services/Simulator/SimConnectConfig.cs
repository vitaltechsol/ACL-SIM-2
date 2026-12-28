using System.IO;

namespace ACL_SIM_2.Services.Simulator;

/// <summary>
/// SimConnect reads its network address from SimConnect.cfg in the folder the app runs from: written next to the exe
/// for a remote MSFS (and the app runs from there), removed again for a local one (if this app wrote it). Shared by
/// every SimConnect connection of the app; they all go to the same PC.
/// </summary>
internal static class SimConnectConfig
{
    private const string Marker = "; Written by ACL-SIM-2 (MsfsPmdgManager)";
    private static readonly Lock WriteLock = new();

    /// <summary>Null when done, otherwise why it could not be written.</summary>
    public static string? Prepare(SimConnectAddress address)
    {
        var folder = AppContext.BaseDirectory;
        var path = Path.Combine(folder, "SimConnect.cfg");
        try
        {
            lock (WriteLock)
            {
                if (address.IsLocal)
                {
                    if (File.Exists(path) && File.ReadLines(path).FirstOrDefault() == Marker)
                        File.Delete(path);
                    return null;
                }
                var text = $"{Marker}\n[SimConnect]\nProtocol=IPv4\nAddress={address.Host}\nPort={address.Port}\nMaxReceiveSize=41088\nDisableNagle=1\n";
                // Not rewritten when it is right: the other connection may be reading it.
                if (!File.Exists(path) || File.ReadAllText(path) != text)
                    File.WriteAllText(path, text);
                Directory.SetCurrentDirectory(folder);
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Cannot write {path} ({ex.Message}): the app folder must be writable to reach MSFS on another PC.";
        }
    }
}
