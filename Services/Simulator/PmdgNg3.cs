namespace ACL_SIM_2.Services.Simulator;

/// <summary>
/// The PMDG 737 for MSFS SDK (PMDG_NG3_SDK.h): where the values in <see cref="Pmdg737Field"/> sit in the
/// "PMDG_NG3_Data" client data area (916 bytes), and the events the app sends (<see cref="Pmdg737"/> uses them). The data is only sent with
/// <c>EnableDataBroadcast=1</c> under <c>[SDK]</c> in 737NG3_Options.ini.
/// <para>
/// The documented offsets are from the header, laid out like MSVC does (Tools/MsfsProbe --print-layout). The
/// pressures are in the struct's <c>reserved</c> bytes, found with the probe on 2026-12-13 (pumps off / on matched
/// the lower display; FLT CONTROL OFF does not change them). PMDG may move them in an update:
/// <see cref="MsfsPmdgState"/> checks them and falls back to the LOW PRESSURE lights.
/// </para>
/// </summary>
internal static class PmdgNg3
{
    public const string DataAreaName = "PMDG_NG3_Data";

    /// <summary>Byte offset and size (1 = bool / unsigned char, 2 = unsigned short) of each value.</summary>
    public static readonly IReadOnlyDictionary<Pmdg737Field, (int Offset, int Size)> Layout = new Dictionary<Pmdg737Field, (int, int)>
    {
        [Pmdg737Field.ControlsPitch] = (31, 1),
        [Pmdg737Field.ControlsRoll] = (32, 1),
        [Pmdg737Field.FltControlA] = (55, 1),
        [Pmdg737Field.FltControlB] = (56, 1),
        [Pmdg737Field.FltControlLowPressureA] = (62, 1),
        [Pmdg737Field.FltControlLowPressureB] = (63, 1),
        [Pmdg737Field.StandbyLowPressure] = (66, 1),
        [Pmdg737Field.StandbyRudderOn] = (67, 1),
        [Pmdg737Field.DisengageBar] = (439, 1),
        [Pmdg737Field.NoseWheelSteeringNormal] = (458, 1),
        [Pmdg737Field.PressureA] = (686, 2),
        [Pmdg737Field.PressureB] = (688, 2),
    };

    /// <summary>PMDG FLT CONTROL switch coding (FCTL_FltControl_Sw): 0 STBY RUD, 1 OFF, 2 ON.</summary>
    public const int FltControlStandbyRudder = 0, FltControlOff = 1, FltControlOn = 2;

    /// <summary>EVT_YOKE_L_AP_DISC_SWITCH: the captain's yoke autopilot disconnect button.</summary>
    public const int EventYokeApDisconnect = Pmdg.ThirdPartyEventIdMin + 1004;
    /// <summary>EVT_MCP_DISENGAGE_BAR: the MCP disengage bar (stays down: blocks engaging the autopilot until raised).</summary>
    public const int EventMcpDisengageBar = Pmdg.ThirdPartyEventIdMin + 406;
}
