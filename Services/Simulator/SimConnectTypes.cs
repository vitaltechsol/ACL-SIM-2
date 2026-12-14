using System.Runtime.InteropServices;

namespace ACL_SIM_2.Services.Simulator;

// Types the managed SimConnect API marshals into or takes as ids (internal to MsfsPmdgManager).

/// <summary>Any value works as a SimConnect id; the managed API only wants it as an enum.</summary>
internal enum SimConnectId : uint { }

/// <summary>SIMCONNECT_GROUP_PRIORITY_HIGHEST (the managed API has no enum for it).</summary>
internal enum SimConnectGroupPriority : uint { Highest = 1 }

/// <summary>One simulation variable as FLOAT64.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SimConnectDouble { public double Value; }

/// <summary>One byte of the PMDG data (bool, unsigned char).</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct PmdgByte { public byte Value; }

/// <summary>Two bytes of the PMDG data (unsigned short).</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct PmdgUShort { public ushort Value; }
