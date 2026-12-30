using System.Text.Json;
using System.Text.Json.Serialization;

namespace ACL_SIM_2.Models;

/// <summary>
/// <see cref="SimulatorKind"/> as its name. Reads what older files hold too: a display name the centering gain was
/// once saved with ("MSFS (PMDG 737)"), and anything unknown as ProSim (a settings file must never fail to load).
/// </summary>
public sealed class SimulatorKindJsonConverter : JsonConverter<SimulatorKind>
{
    public override SimulatorKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number)
            return reader.TryGetInt32(out var n) && Enum.IsDefined((SimulatorKind)n) ? (SimulatorKind)n : SimulatorKind.ProSim;
        if (reader.TokenType != JsonTokenType.String) return SimulatorKind.ProSim;

        var text = reader.GetString() ?? "";
        if (Enum.TryParse<SimulatorKind>(text, ignoreCase: true, out var kind) && Enum.IsDefined(kind)) return kind;
        return text.StartsWith("MSFS", StringComparison.OrdinalIgnoreCase) ? SimulatorKind.MsfsPmdg : SimulatorKind.ProSim;
    }

    public override void Write(Utf8JsonWriter writer, SimulatorKind value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString());
}
