using System.Runtime.InteropServices;
using Microsoft.FlightSimulator.SimConnect;

namespace MsfsProbe;

// The managed SimConnect API marshals client data into a struct of fixed size, so the PMDG data is read in chunks
// of these sizes (64-byte chunks, the remainder in powers of two).

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct Chunk64 { [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[]? Bytes; }

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct Chunk32 { [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[]? Bytes; }

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct Chunk16 { [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[]? Bytes; }

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct Chunk8 { [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public byte[]? Bytes; }

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct Chunk4 { [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public byte[]? Bytes; }

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct Chunk2 { [MarshalAs(UnmanagedType.ByValArray, SizeConst = 2)] public byte[]? Bytes; }

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct Chunk1 { [MarshalAs(UnmanagedType.ByValArray, SizeConst = 1)] public byte[]? Bytes; }

/// <summary>One double, for a simulation variable requested on its own.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SingleDouble { public double Value; }

/// <summary>The aircraft title.</summary>
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
internal struct TitleString { [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string? Value; }

/// <summary>Any value works as a SimConnect id: the managed API only wants it as an enum.</summary>
internal enum Id : uint { }

/// <summary>SIMCONNECT_GROUP_PRIORITY_HIGHEST (the managed API has no enum for it).</summary>
internal enum GroupPriority : uint { Highest = 1 }

internal static class ClientDataChunks
{
    public static readonly int[] Sizes = [64, 32, 16, 8, 4, 2, 1];

    /// <summary>Splits <paramref name="size"/> bytes into (offset, size) chunks.</summary>
    public static List<(int Offset, int Size)> Split(int size)
    {
        var chunks = new List<(int, int)>();
        var offset = 0;
        foreach (var chunk in Sizes)
        {
            while (size - offset >= chunk)
            {
                chunks.Add((offset, chunk));
                offset += chunk;
                if (chunk != Sizes[0])
                    break;
            }
        }
        return chunks;
    }

    public static void Register(SimConnect sc, Id defineId, int size)
    {
        switch (size)
        {
            case 64: sc.RegisterStruct<SIMCONNECT_RECV_CLIENT_DATA, Chunk64>(defineId); break;
            case 32: sc.RegisterStruct<SIMCONNECT_RECV_CLIENT_DATA, Chunk32>(defineId); break;
            case 16: sc.RegisterStruct<SIMCONNECT_RECV_CLIENT_DATA, Chunk16>(defineId); break;
            case 8: sc.RegisterStruct<SIMCONNECT_RECV_CLIENT_DATA, Chunk8>(defineId); break;
            case 4: sc.RegisterStruct<SIMCONNECT_RECV_CLIENT_DATA, Chunk4>(defineId); break;
            case 2: sc.RegisterStruct<SIMCONNECT_RECV_CLIENT_DATA, Chunk2>(defineId); break;
            case 1: sc.RegisterStruct<SIMCONNECT_RECV_CLIENT_DATA, Chunk1>(defineId); break;
            default: throw new ArgumentOutOfRangeException(nameof(size), size, "Not a chunk size.");
        }
    }

    public static byte[]? BytesOf(object data) => data switch
    {
        Chunk64 c => c.Bytes,
        Chunk32 c => c.Bytes,
        Chunk16 c => c.Bytes,
        Chunk8 c => c.Bytes,
        Chunk4 c => c.Bytes,
        Chunk2 c => c.Bytes,
        Chunk1 c => c.Bytes,
        _ => null,
    };
}
