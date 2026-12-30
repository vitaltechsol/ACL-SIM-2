using System.Globalization;

namespace MsfsProbe;

/// <summary>Command line options.</summary>
internal sealed class ProbeOptions
{
    public const string Usage = """
        MsfsProbe: logs what MSFS and the PMDG 737 publish over SimConnect (spike for replacing ProSim).

        Usage: MsfsProbe [options]

          --host <ip>              MSFS PC address (remote SimConnect). Omit to connect to MSFS on this PC.
          --port <n>               SimConnect port set in SimConnect.xml on the MSFS PC (default 500).
          --pmdg-header <file>     PMDG_NG3_SDK.h from the PMDG 737 package: names every PMDG value.
                                   Without it the PMDG data is logged as raw bytes.
          --pmdg-struct <name>     Data struct in the header (default PMDG_NG3_Data).
          --print-layout           Print the header's values with their offsets, then exit (no connection).
          --pmdg-area <name>       SimConnect client data area (default PMDG_NG3_Data).
          --pmdg-size <bytes>      Raw mode only: bytes to read (default 2048).
          --var "<name>,<units>"   Extra simulation variable, e.g. --var "L:MY_LVAR,number". Repeatable.
          --send-event <name>[=<param>]
                                   Event sent when you press E: a PMDG event from the header
                                   (e.g. EVT_MCP_DISENGAGE_BAR, default param 0x20000000 = left click),
                                   or an MSFS event (e.g. AUTOPILOT_OFF, default param 0). Repeatable.
          --watch-event <name>     Extra event to log whenever anything sends it (MSFS name, or a PMDG EVT_ name
                                   with --pmdg-header). Repeatable. Trim events and ROTOR_BRAKE are always watched.
          --float-interval <ms>    Log a changing number at most this often (default 250).
          --log-dir <folder>       Default %APPDATA%\ACL-SIM-2\msfs-probe.

        Keys while running: M = add a note to the log, S = summary now, E = send the events, Q = quit.
        """;

    public string? Host { get; private set; }
    public int Port { get; private set; } = 500;
    public string? PmdgHeaderPath { get; private set; }
    public string PmdgStruct { get; private set; } = "PMDG_NG3_Data";
    public string PmdgArea { get; private set; } = "PMDG_NG3_Data";
    public int PmdgRawSize { get; private set; } = 2048;
    public List<(string Name, string Units)> ExtraVars { get; } = [];
    public List<(string Name, uint? Param)> SendEvents { get; } = [];
    public List<string> WatchEvents { get; } = [];
    public int FloatIntervalMs { get; private set; } = 250;
    public string LogDirectory { get; private set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ACL-SIM-2", "msfs-probe");
    public bool ShowHelp { get; private set; }
    public bool PrintLayout { get; private set; }

    public static ProbeOptions Parse(string[] args)
    {
        var o = new ProbeOptions();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{arg} needs a value.");
            switch (arg.ToLowerInvariant())
            {
                case "-h" or "--help" or "/?":
                    o.ShowHelp = true;
                    break;
                case "--host":
                    o.Host = Next();
                    break;
                case "--port":
                    o.Port = ParseInt(arg, Next());
                    break;
                case "--pmdg-header":
                    o.PmdgHeaderPath = Next();
                    break;
                case "--print-layout":
                    o.PrintLayout = true;
                    break;
                case "--pmdg-struct":
                    o.PmdgStruct = Next();
                    break;
                case "--pmdg-area":
                    o.PmdgArea = Next();
                    break;
                case "--pmdg-size":
                    o.PmdgRawSize = ParseInt(arg, Next());
                    break;
                case "--var":
                    var v = Next();
                    var comma = v.LastIndexOf(',');
                    if (comma <= 0)
                        throw new ArgumentException($"--var \"{v}\": expected \"<name>,<units>\".");
                    o.ExtraVars.Add((v[..comma].Trim(), v[(comma + 1)..].Trim()));
                    break;
                case "--send-event":
                    var e = Next();
                    var eq = e.IndexOf('=');
                    o.SendEvents.Add(eq < 0 ? (e.Trim(), null) : (e[..eq].Trim(), ParseUInt(arg, e[(eq + 1)..].Trim())));
                    break;
                case "--watch-event":
                    o.WatchEvents.Add(Next().Trim());
                    break;
                case "--float-interval":
                    o.FloatIntervalMs = ParseInt(arg, Next());
                    break;
                case "--log-dir":
                    o.LogDirectory = Next();
                    break;
                default:
                    throw new ArgumentException($"Unknown option {arg}.");
            }
        }
        return o;
    }

    private static int ParseInt(string option, string value)
        => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0
            ? n
            : throw new ArgumentException($"{option} {value}: expected a whole number.");

    private static uint ParseUInt(string option, string value)
    {
        var ok = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? uint.TryParse(value[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n)
            : uint.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n);
        return ok ? n : throw new ArgumentException($"{option} {value}: expected a number (decimal or 0x hex).");
    }
}
