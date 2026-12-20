using System.Globalization;
using System.Numerics;
using System.Text;
using S7.Tags;

namespace S7.Values;

/// <summary>One value of a tag: what decode_tag returns for one element.</summary>
public abstract record TagScalar
{
    public sealed record Bool(bool Value) : TagScalar;

    public sealed record Nat(BigInteger Value) : TagScalar;

    public sealed record Int(BigInteger Value) : TagScalar;

    public sealed record Dt(DtValue Value) : TagScalar;

    public sealed record Dtl(DtlValue Value) : TagScalar;

    /// <summary>The bytes of a STRING or FSTRING (latin-1: one byte per character).</summary>
    public sealed record Chars(byte[] Value) : TagScalar;

    /// <summary>The UTF-16 code units of a WSTRING.</summary>
    public sealed record WChars(int[] Value) : TagScalar;

    /// <summary>The value as the conformance corpus writes it.</summary>
    public string Text() => this switch
    {
        Bool b => b.Value ? "1" : "0",
        Nat n => n.Value.ToString(CultureInfo.InvariantCulture),
        Int i => i.Value.ToString(CultureInfo.InvariantCulture),
        Dt d => string.Join(":", new[] { d.Value.Year, d.Value.Month, d.Value.Day, d.Value.Hour, d.Value.Minute, d.Value.Second,
            d.Value.Millisecond, d.Value.Weekday }.Select(x => x.ToString(CultureInfo.InvariantCulture))),
        Dtl d => string.Join(":", new long[] { d.Value.Year, d.Value.Month, d.Value.Day, d.Value.Weekday, d.Value.Hour, d.Value.Minute,
            d.Value.Second, d.Value.Nanosecond }.Select(x => x.ToString(CultureInfo.InvariantCulture))),
        Chars c => c.Value.Length == 0 ? "-" : Hex.Of(c.Value),
        WChars w => w.Value.Length == 0 ? "-" : string.Concat(w.Value.Select(u => u.ToString("x4", CultureInfo.InvariantCulture))),
        _ => throw new InvalidOperationException(),
    };

    /// <summary>The value as a CLR object: bool, BigInteger, DtValue, DtlValue, string (latin-1 or UTF-16).</summary>
    public object ToObject() => this switch
    {
        Bool b => b.Value,
        Nat n => n.Value,
        Int i => i.Value,
        Dt d => d.Value,
        Dtl d => d.Value,
        Chars c => Encoding.Latin1.GetString(c.Value),
        WChars w => new string(w.Value.Select(u => (char)u).ToArray()),
        _ => throw new InvalidOperationException(),
    };
}

/// <summary>A fixed-width element codec.</summary>
internal sealed record ElementCodec(int Width, Func<byte[], TagScalar?> Decode, Func<TagScalar, byte[]?> Encode);

/// <summary>decode_tag and encode_tag of python-snap7 on a tag's bytes: BOOL arrays bit by bit, strings, and every fixed-size type.</summary>
public static class TagValueCodec
{
    private static ElementCodec NatCodec(int k, Func<BigInteger, bool> ok) => new(k,
        b => Codecs.DecodeUnsigned(k, ok, b) is { } v ? new TagScalar.Nat(v) : null,
        s => s is TagScalar.Nat n && n.Value >= 0 && n.Value < BigInteger.Pow(256, k) && ok(n.Value) ? Codecs.BeBytes(k, n.Value) : null);

    private static ElementCodec IntCodec(int k) => new(k,
        b => Codecs.DecodeSigned(k, b) is { } v ? new TagScalar.Int(v) : null,
        s =>
        {
            if (s is not TagScalar.Int i)
            {
                return null;
            }
            var range = BigInteger.Pow(256, k);
            return -range <= 2 * i.Value && 2 * i.Value < range ? Codecs.EncodeSigned(k, i.Value) : null;
        });

    private static readonly ElementCodec DtCodec = new(8,
        b => Codecs.DecodeDt(b) is { } v ? new TagScalar.Dt(v) : null,
        s => s is TagScalar.Dt d && d.Value.IsValid ? Codecs.EncodeDt(d.Value) : null);

    private static readonly ElementCodec DtlCodec = new(12,
        b => Codecs.DecodeDtl(b) is { } v ? new TagScalar.Dtl(v) : null,
        s => s is TagScalar.Dtl d && d.Value.IsValid ? Codecs.EncodeDtl(d.Value) : null);

    private static readonly ElementCodec S5Codec = new(2,
        b => Codecs.DecodeS5Time(b) is { } v ? new TagScalar.Nat(v) : null,
        s =>
        {
            if (s is not TagScalar.Nat n || n.Value > long.MaxValue)
            {
                return null;
            }
            var bytes = Codecs.EncodeS5Time((long)n.Value);
            return Codecs.DecodeS5Time(bytes) == (long)n.Value ? bytes : null;
        });

    private static ElementCodec StrCodec(int n) => new(2 + n,
        b =>
        {
            if (b.Length < 2)
            {
                return null;
            }
            int m = b[0], l = b[1];
            return b.Length - 2 == n && n <= 254 && l <= m && m <= 254 && l <= n ? new TagScalar.Chars(b[2..(2 + l)]) : null;
        },
        s =>
        {
            if (s is not TagScalar.Chars c || c.Value.Length > n || n > 254)
            {
                return null;
            }
            var result = new byte[2 + n];
            result[0] = (byte)n;
            result[1] = (byte)c.Value.Length;
            c.Value.CopyTo(result, 2);
            Array.Fill(result, (byte)0x20, 2 + c.Value.Length, n - c.Value.Length);
            return result;
        });

    private static ElementCodec FStrCodec(int n) => new(n,
        b =>
        {
            if (b.Length != n)
            {
                return null;
            }
            var end = b.Length;
            while (end > 0 && b[end - 1] == 0x20)
            {
                end--;
            }
            return new TagScalar.Chars(b[..end]);
        },
        s =>
        {
            if (s is not TagScalar.Chars c || c.Value.Length > n || (c.Value.Length > 0 && c.Value[^1] == 0x20))
            {
                return null;
            }
            var result = new byte[n];
            c.Value.CopyTo(result, 0);
            Array.Fill(result, (byte)0x20, c.Value.Length, n - c.Value.Length);
            return result;
        });

    private static int[] Units(ReadOnlySpan<byte> b)
    {
        var units = new int[b.Length / 2];
        for (var i = 0; i < units.Length; i++)
        {
            units[i] = b[2 * i] << 8 | b[2 * i + 1];
        }
        return units;
    }

    private static bool Surrogate(int u) => u is >= 0xD800 and <= 0xDFFF;

    private static ElementCodec WStrCodec(int n) => new(4 + 2 * n,
        b =>
        {
            if (b.Length < 4)
            {
                return null;
            }
            int m = b[0] << 8 | b[1], l = b[2] << 8 | b[3];
            if (b.Length - 4 != 2 * n || n > 16382 || l > m || m > 16382 || l > n)
            {
                return null;
            }
            var units = Units(b.AsSpan(4, 2 * l));
            return units.Any(Surrogate) ? null : new TagScalar.WChars(units);
        },
        s =>
        {
            if (s is not TagScalar.WChars w || w.Value.Length > n || n > 16382 || w.Value.Any(u => u is < 0 or > 0xFFFF || Surrogate(u)))
            {
                return null;
            }
            var result = new byte[4 + 2 * n];
            result[0] = (byte)(n >> 8);
            result[1] = (byte)n;
            result[2] = (byte)(w.Value.Length >> 8);
            result[3] = (byte)w.Value.Length;
            for (var i = 0; i < w.Value.Length; i++)
            {
                result[4 + 2 * i] = (byte)(w.Value[i] >> 8);
                result[5 + 2 * i] = (byte)w.Value[i];
            }
            return result;
        });

    private static readonly Dictionary<string, ElementCodec> Fixed = new()
    {
        ["BYTE"] = NatCodec(1, _ => true),
        ["SINT"] = IntCodec(1),
        ["USINT"] = NatCodec(1, _ => true),
        ["CHAR"] = NatCodec(1, _ => true),
        ["INT"] = IntCodec(2),
        ["UINT"] = NatCodec(2, _ => true),
        ["WORD"] = NatCodec(2, _ => true),
        ["WCHAR"] = NatCodec(2, Codecs.NotSurrogate),
        ["DATE"] = NatCodec(2, v => v <= Codecs.DateMaxDays),
        ["S5TIME"] = S5Codec,
        ["DINT"] = IntCodec(4),
        ["UDINT"] = NatCodec(4, _ => true),
        ["DWORD"] = NatCodec(4, _ => true),
        ["REAL"] = NatCodec(4, _ => true),
        ["TIME"] = IntCodec(4),
        ["TOD"] = NatCodec(4, v => v <= Codecs.TodMaxMs),
        ["LINT"] = IntCodec(8),
        ["ULINT"] = NatCodec(8, _ => true),
        ["LWORD"] = NatCodec(8, _ => true),
        ["LREAL"] = NatCodec(8, _ => true),
        ["LTIME"] = IntCodec(8),
        ["LTOD"] = NatCodec(8, v => v <= Codecs.LtodMaxNs),
        ["LDT"] = NatCodec(8, v => v <= Codecs.LdtMaxNs),
        ["DT"] = DtCodec,
        ["DTL"] = DtlCodec,
    };

    /// <summary>The text type of an (upper-case) datatype such as <c>STRING[10]</c>: kind and length.</summary>
    internal static (string Kind, int Length)? TextType(string datatype)
    {
        var open = datatype.IndexOf('[');
        if (open < 0)
        {
            return null;
        }
        var kind = datatype[..open];
        var rest = datatype[(open + 1)..];
        if (kind is not ("STRING" or "WSTRING" or "FSTRING") || !rest.EndsWith(']'))
        {
            return null;
        }
        var digits = rest[..^1];
        if (!PyText.IsAsciiNumber(digits) || !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
        {
            return null;
        }
        return (kind, n);
    }

    private static ElementCodec? Codec(string datatype)
    {
        if (TextType(datatype) is var (kind, n))
        {
            return kind switch
            {
                "FSTRING" => FStrCodec(n),
                "STRING" => StrCodec(n),
                _ => WStrCodec(n),
            };
        }
        return Fixed.TryGetValue(datatype, out var c) ? c : null;
    }

    private static bool Bit(byte[] bytes, long p) => (bytes[p / 8] >> (int)(p % 8) & 1) != 0;

    /// <summary>The values in a tag's bytes, or null when the bytes are not exactly the tag's size or hold a value the type refuses.</summary>
    public static List<TagScalar>? Decode(Tag tag, byte[] bytes)
    {
        if (tag.Datatype == "BOOL")
        {
            if (bytes.Length != (tag.Bit + tag.Count + 7) / 8)
            {
                return null;
            }
            var bits = new List<TagScalar>();
            for (var i = 0L; i < tag.Count; i++)
            {
                bits.Add(new TagScalar.Bool(Bit(bytes, tag.Bit + i)));
            }
            return bits;
        }
        var codec = Codec(tag.Datatype);
        if (codec is null || (long)codec.Width * tag.Count != bytes.Length)
        {
            return null;
        }
        var result = new List<TagScalar>();
        for (var i = 0; i < tag.Count; i++)
        {
            var v = codec.Decode(bytes[(i * codec.Width)..((i + 1) * codec.Width)]);
            if (v is null)
            {
                return null;
            }
            result.Add(v);
        }
        return result;
    }

    /// <summary>The bytes to write for these values; <paramref name="current"/> is what the tag holds now (only BOOL keeps any of it).</summary>
    public static byte[]? Encode(Tag tag, byte[] current, IReadOnlyList<TagScalar> values)
    {
        if (tag.Datatype == "BOOL")
        {
            if (current.Length != (tag.Bit + tag.Count + 7) / 8 || values.Count != tag.Count
                || values.Any(v => v is not TagScalar.Bool))
            {
                return null;
            }
            var result = (byte[])current.Clone();
            for (var i = 0; i < values.Count; i++)
            {
                var p = tag.Bit + i;
                var mask = (byte)(1 << (int)(p % 8));
                result[p / 8] = ((TagScalar.Bool)values[i]).Value ? (byte)(result[p / 8] | mask) : (byte)(result[p / 8] & ~mask);
            }
            return result;
        }
        var codec = Codec(tag.Datatype);
        if (codec is null || values.Count != tag.Count)
        {
            return null;
        }
        var output = new List<byte>();
        foreach (var v in values)
        {
            var b = codec.Encode(v);
            if (b is null)
            {
                return null;
            }
            output.AddRange(b);
        }
        return output.ToArray();
    }
}
