namespace MsfsProbe;

/// <summary>
/// Events the probe listens for (it only observes them: they still reach MSFS and the aircraft). The PMDG 737
/// publishes no aileron / rudder trim position (not in PMDG_NG3_Data; MSFS's trim variables stay 0 in the
/// probe logs), so these show what the trim switches send. With --pmdg-header, every PMDG event with TRIM in its
/// name is watched too.
/// </summary>
internal static class WatchedEvents
{
    public static readonly IReadOnlyList<string> Defaults =
    [
        "AILERON_TRIM_LEFT",
        "AILERON_TRIM_RIGHT",
        "AILERON_TRIM_SET",
        "RUDDER_TRIM_LEFT",
        "RUDDER_TRIM_RIGHT",
        "RUDDER_TRIM_SET",
        "RUDDER_TRIM_RESET",
        // PMDG's cockpit clicks in MSFS: parameter = (PMDG event - THIRD_PARTY_EVENT_ID_MIN) * 100 + mouse action.
        "ROTOR_BRAKE",
    ];

    /// <summary>ROTOR_BRAKE's parameter as the PMDG event it names, if it is one (the probe logs both).</summary>
    public static (long PmdgEvent, long Action) DecodeRotorBrake(uint param, long thirdPartyEventIdMin)
        => (thirdPartyEventIdMin + param / 100, param % 100);
}
