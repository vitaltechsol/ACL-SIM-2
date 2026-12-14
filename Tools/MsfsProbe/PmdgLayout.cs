using System.Text;

namespace MsfsProbe;

internal enum PmdgFieldKind { Bool, U8, I8, U16, I16, U32, I32, U64, I64, F32, F64, Text }

/// <summary>One value in the PMDG data struct (array elements are separate fields; a char array is one text).</summary>
internal sealed record PmdgField(string Name, PmdgFieldKind Kind, int Offset, int Size, bool Continuous = false)
{
    public bool Discrete => !Continuous && Kind is not (PmdgFieldKind.F32 or PmdgFieldKind.F64);

    public double ReadNumber(byte[] buffer) => Kind switch
    {
        PmdgFieldKind.Bool or PmdgFieldKind.U8 => buffer[Offset],
        PmdgFieldKind.I8 => (sbyte)buffer[Offset],
        PmdgFieldKind.U16 => BitConverter.ToUInt16(buffer, Offset),
        PmdgFieldKind.I16 => BitConverter.ToInt16(buffer, Offset),
        PmdgFieldKind.U32 => BitConverter.ToUInt32(buffer, Offset),
        PmdgFieldKind.I32 => BitConverter.ToInt32(buffer, Offset),
        PmdgFieldKind.U64 => BitConverter.ToUInt64(buffer, Offset),
        PmdgFieldKind.I64 => BitConverter.ToInt64(buffer, Offset),
        PmdgFieldKind.F32 => BitConverter.ToSingle(buffer, Offset),
        PmdgFieldKind.F64 => BitConverter.ToDouble(buffer, Offset),
        _ => throw new InvalidOperationException($"{Name} is text."),
    };

    public string ReadText(byte[] buffer)
    {
        var end = Array.IndexOf(buffer, (byte)0, Offset, Size);
        return Encoding.ASCII.GetString(buffer, Offset, (end < 0 ? Offset + Size : end) - Offset);
    }
}

/// <summary>The PMDG data struct as laid out in memory, and the header's numeric #defines (event ids).</summary>
internal sealed record PmdgLayout(string StructName, IReadOnlyList<PmdgField> Fields, int Size, int Pack,
    IReadOnlyDictionary<string, long> Defines)
{
    /// <summary>
    /// Undocumented values found in the NG3 struct's reserved bytes, 16-bit hydraulic pressures in psi (probe logs
    /// 2026-12-13: 09:04 and 09:14 pumps off / on, matched the lower display; 09:31 FLT CONTROL switches).
    /// </summary>
    private static readonly (string Name, int Offset)[] Undocumented =
    [
        ("~HYD_PressA system (reserved 686)", 686),
        ("~HYD_PressB system (reserved 688)", 688),
        ("~HYD_PressStandby (reserved 690)", 690),          // standby pump: 0 -> 2982 psi with FLT CONTROL at STBY RUD
        ("~HYD_PressA flt controls (reserved 692)", 692),   // after the FLT CONTROL valve: falls with the switch OFF
        ("~HYD_PressB flt controls (reserved 694)", 694),
        ("~HYD_PressA copy (reserved 696)", 696),           // has followed the system pressure so far
        ("~HYD_PressB copy (reserved 698)", 698),
    ];

    /// <summary>Adds <see cref="Undocumented"/> when the reserved array sits where it was found (same header version).</summary>
    public PmdgLayout WithUndocumentedValues()
    {
        if (!Fields.Any(f => f.Name == "reserved[27]" && f.Offset == 686))
            return this;
        return this with
        {
            Fields = [.. Fields, .. Undocumented.Select(u => new PmdgField(u.Name, PmdgFieldKind.U16, u.Offset, 2, Continuous: true))],
        };
    }
}
