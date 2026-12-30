namespace ACL_SIM_2.Services.Simulator;

/// <summary>Where MSFS is reached over SimConnect: this PC, or the network listener in another PC's SimConnect.xml.</summary>
internal readonly record struct SimConnectAddress(string Host, int Port)
{
    public const string ThisPc = "127.0.0.1";
    public const int DefaultPort = 500;

    /// <summary>"host" or "host:port"; an empty host is this PC.</summary>
    public static SimConnectAddress Parse(string? address)
    {
        var text = (address ?? "").Trim();
        var port = DefaultPort;
        var colon = text.LastIndexOf(':');
        if (colon >= 0 && int.TryParse(text[(colon + 1)..], out var given) && given is > 0 and < 65536)
        {
            port = given;
            text = text[..colon].Trim();
        }
        return new(text.Length == 0 ? ThisPc : text, port);
    }

    public bool IsLocal => Host is ThisPc or "localhost" or "::1" || string.Equals(Host, Environment.MachineName, StringComparison.OrdinalIgnoreCase);

    public override string ToString() => $"{Host}:{Port}";
}
