using System.Numerics;

namespace S7.Values;

/// <summary>A DATE_AND_TIME (DT) value: BCD fields and the weekday nibble as sent.</summary>
public sealed record DtValue(int Year, int Month, int Day, int Hour, int Minute, int Second, int Millisecond, int Weekday)
{
    public bool IsValid => Year is >= 1990 and <= 2089 && Codecs.ValidDate(Year, Month, Day) && Hour is >= 0 and < 24
        && Minute is >= 0 and < 60 && Second is >= 0 and < 60 && Millisecond is >= 0 and < 1000 && Weekday is >= 0 and < 16;
}

/// <summary>A DTL value.</summary>
public sealed record DtlValue(int Year, int Month, int Day, int Weekday, int Hour, int Minute, int Second, long Nanosecond)
{
    private long Key => ((((Month * 32L + Day) * 24 + Hour) * 60 + Minute) * 60 + Second) * 1_000_000_000L + Nanosecond;

    public bool IsValid => Year is >= 1970 and <= 2262 && Codecs.ValidDate(Year, Month, Day) && Weekday is >= 1 and <= 7
        && Hour is >= 0 and < 24 && Minute is >= 0 and < 60 && Second is >= 0 and < 60 && Nanosecond is >= 0 and < 1_000_000_000
        && (Year < 2262 || Key <= new DtlValue(2262, 4, 11, 0, 23, 47, 16, 854775807).Key);
}

/// <summary>Strict codecs of the S7 date, time and character types, with the ranges TIA Portal allows.</summary>
public static class Codecs
{
    public const long DateMaxDays = 65378;
    public const long TodMaxMs = 86399999;
    public const long LtodMaxNs = 86399999999999;
    public const ulong LdtMaxNs = 9223372036854775807;

    public static bool IsLeap(int year) => year % 4 == 0 && (year % 100 != 0 || year % 400 == 0);

    public static int DaysInMonth(int year, int month) => month switch
    {
        2 => IsLeap(year) ? 29 : 28,
        4 or 6 or 9 or 11 => 30,
        _ => 31,
    };

    public static bool ValidDate(int year, int month, int day) => month is >= 1 and <= 12 && day >= 1 && day <= DaysInMonth(year, month);

    public static BigInteger BeValue(ReadOnlySpan<byte> bytes)
    {
        BigInteger v = BigInteger.Zero;
        foreach (var b in bytes)
        {
            v = v * 256 + b;
        }
        return v;
    }

    public static byte[] BeBytes(int width, BigInteger value)
    {
        var result = new byte[width];
        for (var i = width - 1; i >= 0; i--)
        {
            result[i] = (byte)(value % 256);
            value /= 256;
        }
        return result;
    }

    public static BigInteger? DecodeUnsigned(int width, Func<BigInteger, bool> ok, ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != width)
        {
            return null;
        }
        var v = BeValue(bytes);
        return ok(v) ? v : null;
    }

    public static BigInteger? DecodeSigned(int width, ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != width)
        {
            return null;
        }
        var u = BeValue(bytes);
        var range = BigInteger.Pow(256, width);
        return 2 * u < range ? u : u - range;
    }

    public static byte[] EncodeSigned(int width, BigInteger value)
    {
        var range = BigInteger.Pow(256, width);
        var v = value % range;
        if (v < 0)
        {
            v += range;
        }
        return BeBytes(width, v);
    }

    public static BigInteger? DecodeDate(ReadOnlySpan<byte> b) => DecodeUnsigned(2, v => v <= DateMaxDays, b);
    public static BigInteger? DecodeTod(ReadOnlySpan<byte> b) => DecodeUnsigned(4, v => v <= TodMaxMs, b);
    public static BigInteger? DecodeLtod(ReadOnlySpan<byte> b) => DecodeUnsigned(8, v => v <= LtodMaxNs, b);
    public static BigInteger? DecodeLdt(ReadOnlySpan<byte> b) => DecodeUnsigned(8, v => v <= LdtMaxNs, b);
    public static BigInteger? DecodeChar(ReadOnlySpan<byte> b) => DecodeUnsigned(1, _ => true, b);
    public static BigInteger? DecodeWChar(ReadOnlySpan<byte> b) => DecodeUnsigned(2, NotSurrogate, b);
    public static BigInteger? DecodeTime(ReadOnlySpan<byte> b) => DecodeSigned(4, b);
    public static BigInteger? DecodeLTime(ReadOnlySpan<byte> b) => DecodeSigned(8, b);

    public static bool NotSurrogate(BigInteger u) => u < 0xD800 || u > 0xDFFF;

    private static int? Unbcd(byte b) => b >> 4 <= 9 && (b & 0x0F) <= 9 ? (b >> 4) * 10 + (b & 0x0F) : null;

    private static byte Bcd(int n) => (byte)(n / 10 * 16 + n % 10);

    private static readonly int[] S5BaseMs = { 10, 100, 1000, 10000 };

    /// <summary>python-snap7's get_s5time: base in bits 12-13, three BCD digits; milliseconds.</summary>
    public static long? DecodeS5Time(ReadOnlySpan<byte> b)
    {
        if (b.Length != 2)
        {
            return null;
        }
        int hi = b[0], lo = b[1];
        if ((hi & 0x0F) > 9 || lo >> 4 > 9 || (lo & 0x0F) > 9)
        {
            return null;
        }
        return (long)((hi & 0x0F) * 100 + (lo >> 4) * 10 + (lo & 0x0F)) * S5BaseMs[(hi >> 4) % 4];
    }

    private static int S5Base(long ms) => ms / 10 <= 999 ? 0 : ms / 100 <= 999 ? 1 : ms / 1000 <= 999 ? 2 : 3;

    public static byte[] EncodeS5Time(long ms)
    {
        var b = S5Base(ms);
        var count = ms / S5BaseMs[b];
        return new[] { (byte)(b * 16 + count / 100), (byte)(count / 10 % 10 * 16 + count % 10) };
    }

    public static DtValue? DecodeDt(ReadOnlySpan<byte> b)
    {
        if (b.Length != 8)
        {
            return null;
        }
        var f = new int?[7];
        for (var i = 0; i < 7; i++)
        {
            f[i] = Unbcd(b[i]);
            if (f[i] is null)
            {
                return null;
            }
        }
        var yy = f[0]!.Value;
        var v = new DtValue(yy < 90 ? 2000 + yy : 1900 + yy, f[1]!.Value, f[2]!.Value, f[3]!.Value, f[4]!.Value, f[5]!.Value,
            f[6]!.Value * 10 + (b[7] >> 4), b[7] & 0x0F);
        return b[7] >> 4 <= 9 && v.IsValid ? v : null;
    }

    public static byte[] EncodeDt(DtValue v) => new[]
    {
        Bcd(v.Year >= 2000 ? v.Year - 2000 : v.Year - 1900), Bcd(v.Month), Bcd(v.Day), Bcd(v.Hour), Bcd(v.Minute), Bcd(v.Second),
        Bcd(v.Millisecond / 10), (byte)(v.Millisecond % 10 * 16 + v.Weekday),
    };

    public static DtlValue? DecodeDtl(ReadOnlySpan<byte> b)
    {
        if (b.Length != 12)
        {
            return null;
        }
        var v = new DtlValue(b[0] << 8 | b[1], b[2], b[3], b[4], b[5], b[6], b[7], (long)(uint)(b[8] << 24 | b[9] << 16 | b[10] << 8 | b[11]));
        return v.IsValid ? v : null;
    }

    public static byte[] EncodeDtl(DtlValue v)
    {
        var ns = (uint)v.Nanosecond;
        return new[]
        {
            (byte)(v.Year >> 8), (byte)v.Year, (byte)v.Month, (byte)v.Day, (byte)v.Weekday, (byte)v.Hour, (byte)v.Minute,
            (byte)v.Second, (byte)(ns >> 24), (byte)(ns >> 16), (byte)(ns >> 8), (byte)ns,
        };
    }
}
