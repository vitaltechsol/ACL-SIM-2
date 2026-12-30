using ACL_SIM_2.Models;

namespace ACL_SIM_2.Services.Simulator;

/// <summary>
/// One PMDG aircraft (<see cref="Pmdg737"/>): its SimConnect client data area and the values read from it, how
/// its autopilot is disconnected, and what its values mean for the axes, in ProSim's codes (autopilot flags,
/// <see cref="HydraulicReadings"/>). No SimConnect here: <see cref="MsfsPmdgManager"/> requests every known
/// aircraft's data area, and the aircraft whose data arrives is the one flown (<see cref="MsfsPmdgState"/>).
/// <para>
/// Adding one (the 777): find its values with Tools/MsfsProbe and its SDK header (<c>--pmdg-header</c>,
/// <c>--pmdg-struct</c>, <c>--pmdg-area</c>), implement this, and add it to <see cref="MsfsPmdgManager"/>'s list.
/// </para>
/// Written on the SimConnect thread; read from any thread.
/// </summary>
internal interface IPmdgAircraft
{
    /// <summary>As shown to the user, e.g. "PMDG 737".</summary>
    string Name { get; }

    /// <summary>The SimConnect client data area, e.g. "PMDG_NG3_Data".</summary>
    string DataAreaName { get; }

    /// <summary>What turns its data on, for the log when none arrives.</summary>
    string DataBroadcastHint { get; }

    /// <summary>The values read: byte offset in the data area and size (1 or 2 bytes, unsigned); the index is the field number <see cref="SetField"/> gets.</summary>
    IReadOnlyList<(int Offset, int Size)> Fields { get; }

    PmdgApDisconnect ApDisconnect { get; }

    /// <summary>The autoflight system controls pitch / roll (ProSim B_PITCH_CMD / B_ROLL_CMD).</summary>
    bool PitchCmd { get; }
    bool RollCmd { get; }

    /// <summary>The autopilot cannot engage until the pilot clears it (737: the MCP disengage bar is down).</summary>
    bool McpApDisengage { get; }

    HydraulicReadings Hydraulics { get; }

    /// <summary>A field's new value; returns the changes it makes.</summary>
    IReadOnlyList<AircraftValueChange> SetField(int field, int value, long nowMs);

    /// <summary>Called every 100 ms (unchanged values are not sent again), for checks that take time.</summary>
    IReadOnlyList<AircraftValueChange> Tick(long nowMs);

    /// <summary>Forgets every value (disconnected).</summary>
    void Clear();
}
