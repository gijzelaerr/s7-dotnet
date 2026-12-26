using System.Globalization;
using System.Text.RegularExpressions;

namespace S7.Tags;

/// <summary>Which syntax a tag address was written in.</summary>
public enum TagDialect
{
    Plc4x,
    NodeS7,
}

/// <summary>A typed PLC address: area, DB, byte offset, bit, type and element count (python-snap7's Tag).</summary>
public sealed record Tag
{
    public Tag(Area area, long dbNumber, long byteOffset, string datatype, long bit = 0, long count = 1, string name = "",
        TagDialect dialect = TagDialect.Plc4x)
    {
        if (PyText.Upper(datatype) == "BOOL" && bit is < 0 or > 7)
        {
            throw new ArgumentException($"Bit index must be 0-7, got {bit}");
        }
        Area = area;
        DbNumber = dbNumber;
        ByteOffset = byteOffset;
        Datatype = datatype;
        Bit = bit;
        Count = count;
        Name = name;
        Dialect = dialect;
    }

    public Area Area { get; init; }
    public long DbNumber { get; init; }
    public long ByteOffset { get; init; }
    public string Datatype { get; init; }
    public long Bit { get; init; }
    public long Count { get; init; }
    public string Name { get; init; }
    public TagDialect Dialect { get; init; }

    internal static readonly Regex StringType = new(@"^(STRING|WSTRING|FSTRING)\[(\d+)]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static readonly Dictionary<string, int> TypeSize = new()
    {
        ["BOOL"] = 1,
        ["BYTE"] = 1,
        ["SINT"] = 1,
        ["USINT"] = 1,
        ["CHAR"] = 1,
        ["INT"] = 2,
        ["UINT"] = 2,
        ["WORD"] = 2,
        ["WCHAR"] = 2,
        ["DATE"] = 2,
        ["S5TIME"] = 2,
        ["DINT"] = 4,
        ["UDINT"] = 4,
        ["DWORD"] = 4,
        ["REAL"] = 4,
        ["TIME"] = 4,
        ["TOD"] = 4,
        ["LINT"] = 8,
        ["ULINT"] = 8,
        ["LWORD"] = 8,
        ["LREAL"] = 8,
        ["LTIME"] = 8,
        ["LTOD"] = 8,
        ["LDT"] = 8,
        ["DT"] = 8,
        ["DTL"] = 12,
    };

    /// <summary>A string type's kind (STRING, WSTRING, FSTRING) and length, or null.</summary>
    internal static (string Kind, long Length)? StringOf(string upperDatatype)
    {
        var m = StringType.Match(upperDatatype);
        if (!m.Success || !m.Groups[2].Value.All(char.IsAsciiDigit))
        {
            return null;
        }
        return (m.Groups[1].Value.ToUpperInvariant(), PyText.ParseLong(m.Groups[2].Value));
    }

    /// <summary>The number of bytes the tag occupies.</summary>
    public long Size
    {
        get
        {
            var upper = PyText.Upper(Datatype);
            long element;
            if (StringOf(upper) is var (kind, length))
            {
                element = kind switch
                {
                    "FSTRING" => length,
                    "STRING" => 2 + length,
                    _ => 4 + length * 2,
                };
            }
            else if (TypeSize.TryGetValue(upper, out var size))
            {
                element = size;
            }
            else
            {
                throw new ArgumentException($"Unknown S7 type: {Datatype}");
            }
            return upper == "BOOL" ? (Bit + Count + 7) / 8 : element * Count;
        }
    }

    /// <summary>The PLC4X text of this tag.</summary>
    public override string ToString() => TagAddress.RenderPlc4x(this);
}

/// <summary>Parsing and rendering of PLC4X and nodeS7 tag addresses, as python-snap7's snap7.tags does.</summary>
public static class TagAddress
{
    private static string Num(long v) => v.ToString(CultureInfo.InvariantCulture);

    /// <summary>Parse a tag address: nodeS7 when it holds ',', PLC4X when it holds ':', and (when not strict) nodeS7 short forms.</summary>
    public static Tag Parse(string address, bool strict = true, string name = "")
    {
        var s = PyText.Strip(address);
        Tag tag;
        if (s.Contains(','))
        {
            tag = ParseNodeS7(s, name);
        }
        else if (s.Contains(':'))
        {
            tag = ParsePlc4x(s, name);
        }
        else if (strict)
        {
            throw new ArgumentException($"Ambiguous tag syntax '{address}': must contain ',' (nodeS7) or ':TYPE' (PLC4X)");
        }
        else
        {
            tag = ParseNodeS7(s, name);
        }
        if (strict)
        {
            _ = tag.Size;
        }
        return tag;
    }

    private static long Number(string s) => PyText.ParseLong(s);

    private static (string Datatype, long Count) ParseType(string typePart)
    {
        typePart = PyText.Strip(typePart);
        var open = typePart.IndexOf('[');
        if (open >= 0 && typePart.EndsWith(']'))
        {
            var baseType = typePart[..open];
            var inner = typePart[(open + 1)..^1];
            if (PyText.Upper(baseType) is "STRING" or "WSTRING" or "FSTRING")
            {
                Number(inner);
                return (typePart, 1);
            }
            var count = Number(inner);
            if (count < 1)
            {
                throw new ArgumentException("Array count must be at least 1");
            }
            return (baseType, count);
        }
        return (typePart, 1);
    }

    private static (long Byte, long Bit) ParseOffset(string s)
    {
        if (s.Contains('.'))
        {
            var parts = s.Split('.');
            if (parts.Length != 2)
            {
                throw new ArgumentException($"invalid offset '{s}'");
            }
            return (Number(parts[0]), Number(parts[1]));
        }
        return (Number(s), 0);
    }

    private static void CheckBit(string datatype, string addrPart)
    {
        if (addrPart.Contains('.') && PyText.Upper(datatype) != "BOOL")
        {
            throw new ArgumentException("Only a BOOL tag takes a bit index");
        }
    }

    private static (long, long) ParseDbAddress(string s)
    {
        if (s.StartsWith("DBX", StringComparison.Ordinal))
        {
            return ParseOffset(s[3..]);
        }
        if (s.StartsWith("DBB", StringComparison.Ordinal) || s.StartsWith("DBW", StringComparison.Ordinal)
            || s.StartsWith("DBD", StringComparison.Ordinal))
        {
            return (Number(s[3..]), 0);
        }
        throw new ArgumentException($"Invalid DB address: {s}");
    }

    private static (long, long) ParseSimpleAddress(string s) =>
        s.StartsWith('B') || s.StartsWith('W') || s.StartsWith('D') ? (Number(s[1..]), 0) : ParseOffset(s);

    /// <summary>Parse a PLC4X address such as <c>DB1.DBX0.0:BOOL</c>, <c>DB1:10:INT</c> or <c>%MW4:WORD</c>.</summary>
    public static Tag ParsePlc4x(string address, string name = "")
    {
        var s = PyText.Upper(PyText.Strip(address));
        if (!s.Contains(':'))
        {
            throw new ArgumentException($"PLC4X tag address must include type (e.g. 'DB1.DBX0.0:BOOL'): {address}");
        }
        var parts = s.Split(':');
        if (parts.Length == 3 && parts[0].StartsWith("DB", StringComparison.Ordinal))
        {
            var db = Number(parts[0][2..]);
            var (offset, bit) = ParseOffset(parts[1]);
            var (datatype, count) = ParseType(parts[2]);
            CheckBit(datatype, parts[1]);
            return new Tag(Area.DB, db, offset, datatype, bit, count, name);
        }
        if (parts.Length != 2)
        {
            throw new ArgumentException($"Invalid PLC4X tag address: {address}");
        }
        var addr = parts[0];
        var (dt, n) = ParseType(parts[1]);
        if (addr.StartsWith('%'))
        {
            addr = addr[1..];
        }
        if (addr.StartsWith("DB", StringComparison.Ordinal) && addr.Contains('.'))
        {
            var dot = addr.IndexOf('.');
            var db = Number(addr[2..dot]);
            var rest = addr[(dot + 1)..];
            var (offset, bit) = ParseDbAddress(rest);
            CheckBit(dt, rest);
            return new Tag(Area.DB, db, offset, dt, bit, n, name);
        }
        foreach (var (prefix, area) in new[] { ('M', Area.MK), ('I', Area.PE), ('Q', Area.PA) })
        {
            if (addr.StartsWith(prefix))
            {
                var (offset, bit) = ParseSimpleAddress(addr[1..]);
                CheckBit(dt, addr);
                return new Tag(area, 0, offset, dt, bit, n, name);
            }
        }
        throw new ArgumentException($"Unsupported PLC4X tag address: {address}");
    }

    private static readonly Regex NodeS7Db = new(@"^DB([0-9]+),([A-Z]+)([0-9]+)(?:\.([0-9]+))?\z", RegexOptions.CultureInvariant);
    private static readonly Regex NodeS7Area = new(@"^([MIQEA])([A-Z]*)([0-9]+)(?:\.([0-9]+))?\z", RegexOptions.CultureInvariant);

    private static readonly (string Code, string Type)[] NodeS7Codes =
    {
        ("USINT", "USINT"), ("SINT", "SINT"), ("ULI", "ULINT"), ("LI", "LINT"), ("LW", "LWORD"), ("LR", "LREAL"),
        ("WS", "WSTRING"), ("DI", "DINT"), ("DW", "DWORD"), ("X", "BOOL"), ("B", "BYTE"), ("C", "CHAR"), ("I", "INT"),
        ("W", "WORD"), ("D", "DWORD"), ("R", "REAL"), ("S", "STRING"),
    };

    private static readonly Dictionary<string, string> TypeToNodeS7 = new()
    {
        ["BOOL"] = "X",
        ["BYTE"] = "B",
        ["CHAR"] = "C",
        ["SINT"] = "SINT",
        ["USINT"] = "USINT",
        ["INT"] = "I",
        ["WORD"] = "W",
        ["DINT"] = "DI",
        ["DWORD"] = "DW",
        ["REAL"] = "R",
        ["LREAL"] = "LR",
        ["LINT"] = "LI",
        ["ULINT"] = "ULI",
        ["LWORD"] = "LW",
    };

    private static (string, long, long) NodeS7Type(string typecode, string? trailing)
    {
        foreach (var (code, dtype) in NodeS7Codes)
        {
            if (typecode != code)
            {
                continue;
            }
            if (dtype == "BOOL")
            {
                return trailing is null ? throw new ArgumentException("nodeS7 BOOL address needs a bit suffix (X0.0)")
                    : ("BOOL", Number(trailing), 1);
            }
            if (dtype is "STRING" or "WSTRING")
            {
                return trailing is null ? throw new ArgumentException($"nodeS7 {dtype} address needs a length suffix (S0.20)")
                    : ($"{dtype}[{Num(Number(trailing))}]", 0, 1);
            }
            if (trailing is not null)
            {
                throw new ArgumentException($"nodeS7 {dtype} address does not take a trailing .N suffix");
            }
            return (dtype, 0, 1);
        }
        throw new ArgumentException($"Unknown nodeS7 typecode: '{typecode}'");
    }

    /// <summary>Parse a nodeS7 address such as <c>DB1,X0.0</c>, <c>DB1,I10</c> or <c>MW4</c>.</summary>
    public static Tag ParseNodeS7(string address, string name = "")
    {
        var s = PyText.Upper(PyText.Strip(address));
        if (s.StartsWith('%'))
        {
            s = s[1..];
        }
        if (s.StartsWith("DB", StringComparison.Ordinal) && s.Contains(','))
        {
            var m = NodeS7Db.Match(s);
            if (!m.Success)
            {
                throw new ArgumentException($"Invalid nodeS7 DB address: {address}");
            }
            var (dt, bit, count) = NodeS7Type(m.Groups[2].Value, m.Groups[4].Success ? m.Groups[4].Value : null);
            return new Tag(Area.DB, Number(m.Groups[1].Value), Number(m.Groups[3].Value), dt, bit, count, name, TagDialect.NodeS7);
        }
        var a = NodeS7Area.Match(s);
        if (a.Success)
        {
            var area = a.Groups[1].Value switch
            {
                "M" => Area.MK,
                "I" or "E" => Area.PE,
                _ => Area.PA,
            };
            var typecode = a.Groups[2].Value;
            var offset = Number(a.Groups[3].Value);
            string? trailing = a.Groups[4].Success ? a.Groups[4].Value : null;
            if (typecode.Length == 0)
            {
                if (trailing is null)
                {
                    throw new ArgumentException($"Ambiguous nodeS7 address '{address}': bare area+offset needs a bit suffix or typecode");
                }
                return new Tag(area, 0, offset, "BOOL", Number(trailing), 1, name, TagDialect.NodeS7);
            }
            var (dt, bit, count) = NodeS7Type(typecode, trailing);
            return new Tag(area, 0, offset, dt, bit, count, name, TagDialect.NodeS7);
        }
        throw new ArgumentException($"Invalid nodeS7 tag address: {address}");
    }

    private static string? AreaPrefix(Area area) => area switch
    {
        Area.DB => "DB",
        Area.MK => "M",
        Area.PE => "I",
        Area.PA => "Q",
        _ => null,
    };

    /// <summary>The PLC4X text of a tag.</summary>
    public static string RenderPlc4x(Tag tag)
    {
        var upper = PyText.Upper(tag.Datatype);
        var dtPart = Tag.StringType.IsMatch(upper) ? tag.Datatype : tag.Count > 1 ? $"{tag.Datatype}[{Num(tag.Count)}]" : tag.Datatype;
        if (tag.Area == Area.DB)
        {
            return upper == "BOOL" ? $"DB{Num(tag.DbNumber)}.DBX{Num(tag.ByteOffset)}.{Num(tag.Bit)}:{PyText.Upper(dtPart)}"
                : $"DB{Num(tag.DbNumber)}:{Num(tag.ByteOffset)}:{dtPart}";
        }
        var prefix = AreaPrefix(tag.Area) ?? "?";
        return upper == "BOOL" ? $"{prefix}{Num(tag.ByteOffset)}.{Num(tag.Bit)}:{PyText.Upper(dtPart)}" : $"{prefix}{Num(tag.ByteOffset)}:{dtPart}";
    }

    /// <summary>Why nodeS7 syntax cannot name this tag, or null when it can.</summary>
    public static string? NodeS7NameError(Tag tag)
    {
        var upper = PyText.Upper(tag.Datatype);
        var m = Tag.StringType.Match(upper);
        if (AreaPrefix(tag.Area) is null)
        {
            return $"area {tag.Area}";
        }
        if (tag.Area != Area.DB && tag.DbNumber != 0)
        {
            return "DB number outside a DB";
        }
        if (tag.Count != 1)
        {
            return $"array of {tag.Count}";
        }
        if (upper == "BOOL")
        {
            return null;
        }
        if (tag.Bit != 0)
        {
            return $"bit {tag.Bit} of a {tag.Datatype}";
        }
        if (m.Success)
        {
            if (m.Groups[1].Value == "FSTRING")
            {
                return "FSTRING";
            }
            var digits = m.Groups[2].Value;
            if (!digits.All(char.IsAsciiDigit) || !long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
                || Num(n) != digits)
            {
                return $"string length written '{digits}'";
            }
            return null;
        }
        return TypeToNodeS7.ContainsKey(upper) ? null : $"type {tag.Datatype} has no nodeS7 typecode";
    }

    /// <summary>The nodeS7 text of a tag; throws when nodeS7 cannot name it.</summary>
    public static string RenderNodeS7(Tag tag)
    {
        var error = NodeS7NameError(tag);
        if (error is not null)
        {
            throw new ArgumentException($"nodeS7 syntax cannot name this tag ({error}); use PLC4X syntax: {RenderPlc4x(tag)}");
        }
        var upper = PyText.Upper(tag.Datatype);
        var m = Tag.StringType.Match(upper);
        var prefix = AreaPrefix(tag.Area)!;
        string Body()
        {
            if (m.Success)
            {
                var code = m.Groups[1].Value == "STRING" ? "S" : "WS";
                return $"{code}{Num(tag.ByteOffset)}.{m.Groups[2].Value}";
            }
            return $"{TypeToNodeS7[upper]}{Num(tag.ByteOffset)}";
        }
        if (tag.Area == Area.DB)
        {
            return upper == "BOOL" ? $"DB{Num(tag.DbNumber)},X{Num(tag.ByteOffset)}.{Num(tag.Bit)}" : $"DB{Num(tag.DbNumber)},{Body()}";
        }
        return upper == "BOOL" ? $"{prefix}{Num(tag.ByteOffset)}.{Num(tag.Bit)}" : $"{prefix}{Body()}";
    }
}
