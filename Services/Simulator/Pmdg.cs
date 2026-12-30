namespace ACL_SIM_2.Services.Simulator;

/// <summary>What every PMDG aircraft's SDK shares (PMDG_NG3_SDK.h, PMDG_777X_SDK.h): event ids and mouse flags.</summary>
internal static class Pmdg
{
    /// <summary>THIRD_PARTY_EVENT_ID_MIN: PMDG's events are this plus the number in the SDK header.</summary>
    public const int ThirdPartyEventIdMin = 0x00011000;

    /// <summary>Event parameters: a left click and its release (MOUSE_FLAG_LEFTSINGLE / LEFTRELEASE).</summary>
    public const uint MouseLeftClick = 0x20000000, MouseLeftRelease = 0x00020000;
}
