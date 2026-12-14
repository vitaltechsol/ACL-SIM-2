using System.Globalization;
using System.Text.RegularExpressions;

namespace MsfsProbe;

/// <summary>
/// Reads the PMDG SDK header (e.g. PMDG_NG3_SDK.h): the data struct's members, laid out like MSVC does (natural
/// alignment, limited by #pragma pack), and the numeric #defines (event ids such as EVT_MCP_DISENGAGE_BAR).
/// Only what a flat struct of plain types needs; anything else stops with a message naming the line.
/// </summary>
internal static partial class PmdgHeader
{
    private const int DefaultPack = 8;

    private static readonly Dictionary<string, (PmdgFieldKind Kind, int Size)> Types = new(StringComparer.Ordinal)
    {
        ["bool"] = (PmdgFieldKind.Bool, 1),
        ["char"] = (PmdgFieldKind.I8, 1),
        ["signed char"] = (PmdgFieldKind.I8, 1),
        ["unsigned char"] = (PmdgFieldKind.U8, 1),
        ["BYTE"] = (PmdgFieldKind.U8, 1),
        ["uint8_t"] = (PmdgFieldKind.U8, 1),
        ["int8_t"] = (PmdgFieldKind.I8, 1),
        ["short"] = (PmdgFieldKind.I16, 2),
        ["short int"] = (PmdgFieldKind.I16, 2),
        ["signed short"] = (PmdgFieldKind.I16, 2),
        ["int16_t"] = (PmdgFieldKind.I16, 2),
        ["unsigned short"] = (PmdgFieldKind.U16, 2),
        ["unsigned short int"] = (PmdgFieldKind.U16, 2),
        ["WORD"] = (PmdgFieldKind.U16, 2),
        ["uint16_t"] = (PmdgFieldKind.U16, 2),
        ["int"] = (PmdgFieldKind.I32, 4),
        ["signed int"] = (PmdgFieldKind.I32, 4),
        ["long"] = (PmdgFieldKind.I32, 4),
        ["signed long"] = (PmdgFieldKind.I32, 4),
        ["INT"] = (PmdgFieldKind.I32, 4),
        ["LONG"] = (PmdgFieldKind.I32, 4),
        ["BOOL"] = (PmdgFieldKind.I32, 4),
        ["int32_t"] = (PmdgFieldKind.I32, 4),
        ["unsigned"] = (PmdgFieldKind.U32, 4),
        ["unsigned int"] = (PmdgFieldKind.U32, 4),
        ["unsigned long"] = (PmdgFieldKind.U32, 4),
        ["DWORD"] = (PmdgFieldKind.U32, 4),
        ["UINT"] = (PmdgFieldKind.U32, 4),
        ["uint32_t"] = (PmdgFieldKind.U32, 4),
        ["float"] = (PmdgFieldKind.F32, 4),
        ["FLOAT"] = (PmdgFieldKind.F32, 4),
        ["double"] = (PmdgFieldKind.F64, 8),
        ["long long"] = (PmdgFieldKind.I64, 8),
        ["__int64"] = (PmdgFieldKind.I64, 8),
        ["int64_t"] = (PmdgFieldKind.I64, 8),
        ["unsigned long long"] = (PmdgFieldKind.U64, 8),
        ["unsigned __int64"] = (PmdgFieldKind.U64, 8),
        ["uint64_t"] = (PmdgFieldKind.U64, 8),
    };

    public static PmdgLayout Parse(string headerText, string structName)
    {
        var text = BlockComment().Replace(LineComment().Replace(headerText, ""), " ");
        var defines = ReadDefines(text);

        var start = Regex.Match(text, @"struct\s+" + Regex.Escape(structName) + @"\s*\{");
        if (!start.Success)
            throw new FormatException($"struct {structName} not found in the header.");
        var pack = PackAt(text[..start.Index]);

        var bodyStart = start.Index + start.Length;
        var bodyEnd = text.IndexOf('}', bodyStart);
        if (bodyEnd < 0)
            throw new FormatException($"struct {structName} has no closing brace.");
        var body = text[bodyStart..bodyEnd];
        if (body.Contains('{'))
            throw new FormatException($"struct {structName} contains a nested struct or union: not supported.");

        var fields = new List<PmdgField>();
        var offset = 0;
        var maxAlign = 1;
        var lines = body.Split('\n').Where(l => !l.TrimStart().StartsWith('#'));
        foreach (var raw in string.Join('\n', lines).Split(';'))
        {
            var statement = Whitespace().Replace(raw, " ").Trim();
            if (statement.Length == 0)
                continue;
            var m = Member().Match(statement);
            if (!m.Success)
                throw new FormatException($"Cannot read struct member \"{statement}\".");
            var typeName = Whitespace().Replace(Qualifiers().Replace(m.Groups["type"].Value, " "), " ").Trim();
            if (!Types.TryGetValue(typeName, out var type))
                throw new FormatException($"Unknown type \"{typeName}\" in \"{statement}\".");
            var align = Math.Min(type.Size, pack);
            maxAlign = Math.Max(maxAlign, align);

            foreach (var declarator in m.Groups["decls"].Value.Split(','))
            {
                var d = Declarator().Match(declarator.Trim());
                if (!d.Success)
                    throw new FormatException($"Cannot read \"{declarator.Trim()}\" in \"{statement}\".");
                var name = d.Groups["name"].Value;
                var dims = d.Groups["dim"].Captures
                    .Select(c => (int)(Evaluate(c.Value, defines)
                        ?? throw new FormatException($"Cannot evaluate array size [{c.Value}] of {name}.")))
                    .ToList();

                offset = AlignUp(offset, align);
                var isText = typeName == "char" && dims.Count > 0;
                var elementSize = isText ? dims[^1] : type.Size;
                var outerDims = isText ? dims.Take(dims.Count - 1).ToList() : dims;
                foreach (var index in Indexes(outerDims))
                {
                    fields.Add(new PmdgField(name + index, isText ? PmdgFieldKind.Text : type.Kind, offset, elementSize));
                    offset += elementSize;
                }
            }
        }

        var size = AlignUp(offset, maxAlign);
        return new PmdgLayout(structName, fields, size, pack, defines);
    }

    /// <summary>"" for no dimensions, else every index in order: "[0][0]", "[0][1]", ...</summary>
    private static IEnumerable<string> Indexes(List<int> dims)
    {
        if (dims.Count == 0)
        {
            yield return "";
            yield break;
        }
        var tail = Indexes(dims.Skip(1).ToList()).ToList();
        for (var i = 0; i < dims[0]; i++)
        {
            foreach (var t in tail)
                yield return $"[{i}]{t}";
        }
    }

    private static int AlignUp(int value, int align) => (value + align - 1) / align * align;

    /// <summary>The #pragma pack in force at the end of <paramref name="text"/>.</summary>
    private static int PackAt(string text)
    {
        var stack = new Stack<int>();
        var pack = DefaultPack;
        foreach (Match m in Pragma().Matches(text))
        {
            var args = m.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (args.Length == 0)
            {
                pack = DefaultPack;
                continue;
            }
            switch (args[0])
            {
                case "push":
                    stack.Push(pack);
                    if (args.Length > 1 && int.TryParse(args[^1], out var pushed))
                        pack = pushed;
                    break;
                case "pop":
                    pack = stack.Count > 0 ? stack.Pop() : DefaultPack;
                    break;
                default:
                    if (int.TryParse(args[0], out var n))
                        pack = n;
                    break;
            }
        }
        return pack;
    }

    private static Dictionary<string, long> ReadDefines(string text)
    {
        var raw = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in Define().Matches(text))
            raw[m.Groups[1].Value] = m.Groups[2].Value.Trim();

        var values = new Dictionary<string, long>(StringComparer.Ordinal);
        var pending = new Dictionary<string, string>(raw);
        // Defines may use defines declared later: evaluate until nothing more resolves.
        bool progress;
        do
        {
            progress = false;
            foreach (var (name, expr) in pending.ToList())
            {
                if (Evaluate(expr, values) is not { } v)
                    continue;
                values[name] = v;
                pending.Remove(name);
                progress = true;
            }
        } while (progress && pending.Count > 0);
        return values;
    }

    /// <summary>Integer expression with + - * ( ), decimal / hex numbers and known defines; null if not one.</summary>
    public static long? Evaluate(string expression, IReadOnlyDictionary<string, long> defines)
    {
        var tokens = Token().Matches(expression).Select(m => m.Value).ToList();
        if (tokens.Count == 0 || string.Concat(tokens) != Whitespace().Replace(expression, ""))
            return null;
        var pos = 0;
        var result = Expr();
        return pos == tokens.Count ? result : null;

        long? Expr()
        {
            var value = Term();
            while (value is not null && pos < tokens.Count && tokens[pos] is "+" or "-")
            {
                var op = tokens[pos++];
                var rhs = Term();
                value = rhs is null ? null : op == "+" ? value + rhs : value - rhs;
            }
            return value;
        }

        long? Term()
        {
            var value = Factor();
            while (value is not null && pos < tokens.Count && tokens[pos] == "*")
            {
                pos++;
                var rhs = Factor();
                value = rhs is null ? null : value * rhs;
            }
            return value;
        }

        long? Factor()
        {
            if (pos >= tokens.Count)
                return null;
            var t = tokens[pos++];
            if (t == "(")
            {
                var inner = Expr();
                return pos < tokens.Count && tokens[pos++] == ")" ? inner : null;
            }
            if (t == "-")
                return -Factor();
            var number = t.TrimEnd('u', 'U', 'l', 'L');
            if (number.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return long.TryParse(number[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ? h : null;
            if (char.IsDigit(number[0]))
                return long.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) ? d : null;
            return defines.TryGetValue(t, out var v) ? v : null;
        }
    }

    [GeneratedRegex(@"//[^\n]*")]
    private static partial Regex LineComment();

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex BlockComment();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"\b(const|volatile)\b")]
    private static partial Regex Qualifiers();

    [GeneratedRegex(@"^[ \t]*#\s*define\s+([A-Za-z_]\w*)[ \t]+([^\n]+)$", RegexOptions.Multiline)]
    private static partial Regex Define();

    [GeneratedRegex(@"#\s*pragma\s+pack\s*\(([^)]*)\)")]
    private static partial Regex Pragma();

    [GeneratedRegex(@"^(?<type>[A-Za-z_][\w ]*?)\s+(?<decls>[A-Za-z_]\w*\s*(\[[^\]]*\]\s*)*(,\s*[A-Za-z_]\w*\s*(\[[^\]]*\]\s*)*)*)$")]
    private static partial Regex Member();

    [GeneratedRegex(@"^(?<name>[A-Za-z_]\w*)\s*(\[(?<dim>[^\]]*)\]\s*)*$")]
    private static partial Regex Declarator();

    [GeneratedRegex(@"0[xX][0-9A-Fa-f]+[uUlL]*|\d+[uUlL]*|[A-Za-z_]\w*|[()+\-*]")]
    private static partial Regex Token();
}
