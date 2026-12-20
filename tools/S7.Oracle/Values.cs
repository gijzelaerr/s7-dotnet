using System.Globalization;
using System.Numerics;
using S7.Tags;
using S7.Values;

namespace S7.Oracle;

internal static partial class Program
{
    private static string Nat(BigInteger? v) => v is { } n ? Accept(n.ToString(CultureInfo.InvariantCulture)) : "reject";

    private static string ValueOf(string kind, string hex)
    {
        var b = Bytes(hex);
        return kind switch
        {
            "date" => Nat(Codecs.DecodeDate(b)),
            "tod" => Nat(Codecs.DecodeTod(b)),
            "ltod" => Nat(Codecs.DecodeLtod(b)),
            "ldt" => Nat(Codecs.DecodeLdt(b)),
            "char" => Nat(Codecs.DecodeChar(b)),
            "wchar" => Nat(Codecs.DecodeWChar(b)),
            "s5time" => Nat(Codecs.DecodeS5Time(b)),
            "time" => Nat(Codecs.DecodeTime(b)),
            "ltime" => Nat(Codecs.DecodeLTime(b)),
            "dt" => Codecs.DecodeDt(b) is { } d ? Accept(new TagScalar.Dt(d).Text().Split(':')) : "reject",
            "dtl" => Codecs.DecodeDtl(b) is { } l ? Accept(new TagScalar.Dtl(l).Text().Split(':')) : "reject",
            _ => "reject",
        };
    }

    private static Tag TagOf(string datatype, string count, string bit) => new(Area.DB, 1, 0, datatype, N(bit), N(count));

    private static string TagValue(string datatype, string count, string bit, string hex)
    {
        var values = TagValueCodec.Decode(TagOf(datatype, count, bit), Bytes(hex));
        return values is null ? "reject" : Accept(values.Select(v => v.Text()));
    }

    private static readonly string[] SignedTypes = { "SINT", "INT", "DINT", "LINT", "TIME", "LTIME" };

    private static BigInteger Int(string text)
    {
        var negative = text.StartsWith('-');
        var digits = negative ? text[1..] : text;
        if (!PyText.IsAsciiNumber(digits))
        {
            throw new FormatException("not an integer");
        }
        var v = BigInteger.Parse(digits, CultureInfo.InvariantCulture);
        return negative ? -v : v;
    }

    private static TagScalar Scalar(string datatype, string text)
    {
        if (datatype == "BOOL")
        {
            return text switch
            {
                "0" => new TagScalar.Bool(false),
                "1" => new TagScalar.Bool(true),
                _ => throw new FormatException("bool"),
            };
        }
        if (datatype.StartsWith("STRING[", StringComparison.Ordinal) || datatype.StartsWith("FSTRING[", StringComparison.Ordinal))
        {
            return new TagScalar.Chars(Bytes(text));
        }
        if (datatype.StartsWith("WSTRING[", StringComparison.Ordinal))
        {
            var b = Bytes(text);
            if (b.Length % 2 != 0)
            {
                throw new FormatException("odd UTF-16");
            }
            return new TagScalar.WChars(Enumerable.Range(0, b.Length / 2).Select(i => b[2 * i] << 8 | b[2 * i + 1]).ToArray());
        }
        if (SignedTypes.Contains(datatype))
        {
            return new TagScalar.Int(Int(text));
        }
        int[] Fields(int n)
        {
            var f = text.Split(':');
            if (f.Length != n || !f.All(PyText.IsAsciiNumber))
            {
                throw new FormatException("fields");
            }
            return f.Select(x => checked((int)Math.Min(N(x), int.MaxValue))).ToArray();
        }
        if (datatype == "DT")
        {
            var f = Fields(8);
            return new TagScalar.Dt(new DtValue(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7]));
        }
        if (datatype == "DTL")
        {
            var parts = text.Split(':');
            var f = Fields(8);
            return new TagScalar.Dtl(new DtlValue(f[0], f[1], f[2], f[3], f[4], f[5], f[6], N(parts[7])));
        }
        if (!PyText.IsAsciiNumber(text))
        {
            throw new FormatException("not a natural number");
        }
        return new TagScalar.Nat(BigInteger.Parse(text, CultureInfo.InvariantCulture));
    }

    private static string TagEncode(string datatype, string count, string bit, string current, string values)
    {
        var tag = TagOf(datatype, count, bit);
        var scalars = values.Split(',').Select(v => Scalar(datatype, v)).ToList();
        var bytes = TagValueCodec.Encode(tag, Bytes(current), scalars);
        return bytes is null ? "reject" : Accept(H(bytes));
    }
}
