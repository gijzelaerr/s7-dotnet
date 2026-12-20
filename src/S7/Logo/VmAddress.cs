using System.Globalization;

namespace S7.Logo;

/// <summary>The kind of a LOGO! VM address.</summary>
public enum VmKind
{
    Bit,
    Byte,
    Word,
    DWord,
}

/// <summary>A LOGO! VM address (<c>V10.3</c>, <c>V10</c>, <c>VW20</c>, <c>VD40</c>): its kind and start (8 * byte + bit for a bit).</summary>
public sealed record VmAddress(VmKind Kind, long Start)
{
    /// <summary>Parse an address as python-snap7's logo.parse_address does.</summary>
    public static VmAddress Parse(string address)
    {
        if (address.Length == 0 || address[0] != 'V')
        {
            throw new ArgumentException($"Unknown address format: '{address}'");
        }
        var body = address[1..];
        if (body.StartsWith('W'))
        {
            return new VmAddress(VmKind.Word, PyText.ParseLong(body[1..]));
        }
        if (body.StartsWith('D'))
        {
            return new VmAddress(VmKind.DWord, PyText.ParseLong(body[1..]));
        }
        var dot = body.IndexOf('.');
        if (dot < 0)
        {
            return new VmAddress(VmKind.Byte, PyText.ParseLong(body));
        }
        var bytePart = body[..dot];
        var bitPart = body[(dot + 1)..];
        if (bytePart.Length > 4 || bitPart.Length != 1 || bitPart[0] is < '0' or > '7')
        {
            throw new ArgumentException($"Unknown address format: '{address}'");
        }
        return new VmAddress(VmKind.Bit, 8 * PyText.ParseLong(bytePart) + (bitPart[0] - '0'));
    }

    /// <summary>The DB 1 byte range read and written: offset and size (a bit is its whole byte).</summary>
    public (long Offset, int Size) Access => Kind switch
    {
        VmKind.Bit => (Start / 8, 1),
        VmKind.Byte => (Start, 1),
        VmKind.Word => (Start, 2),
        _ => (Start, 4),
    };

    /// <summary>The address text without leading zeros.</summary>
    public override string ToString()
    {
        string N(long v) => v.ToString(CultureInfo.InvariantCulture);
        return Kind switch
        {
            VmKind.Bit => $"V{N(Start / 8)}.{N(Start % 8)}",
            VmKind.Byte => $"V{N(Start)}",
            VmKind.Word => $"VW{N(Start)}",
            _ => $"VD{N(Start)}",
        };
    }

    /// <summary>The value Logo.read() returns for the bytes of <see cref="Access"/>: the bit, the unsigned byte, or the signed word or double word.</summary>
    public long? Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length != Access.Size)
        {
            return null;
        }
        return Kind switch
        {
            VmKind.Bit => data[0] >> (int)(Start % 8) & 1,
            VmKind.Byte => data[0],
            VmKind.Word => (short)(data[0] << 8 | data[1]),
            _ => (int)(data[0] << 24 | data[1] << 16 | data[2] << 8 | data[3]),
        };
    }

    /// <summary>The bytes Logo.write() sends for <paramref name="value"/>; <paramref name="current"/> is the byte a bit write reads first. Null when the value is out of range.</summary>
    public byte[]? Encode(System.Numerics.BigInteger value, byte current)
    {
        switch (Kind)
        {
            case VmKind.Bit:
                var mask = (byte)(1 << (int)(Start % 8));
                return new[] { value > 0 ? (byte)(current | mask) : (byte)(current & ~mask) };
            case VmKind.Byte:
                return value >= 0 && value < 256 ? new[] { (byte)value } : null;
            case VmKind.Word:
                if (value < -32768 || value >= 32768)
                {
                    return null;
                }
                var w = (short)value;
                return new[] { (byte)(w >> 8), (byte)w };
            default:
                if (value < int.MinValue || value > int.MaxValue)
                {
                    return null;
                }
                var d = (int)value;
                return new[] { (byte)(d >> 24), (byte)(d >> 16), (byte)(d >> 8), (byte)d };
        }
    }
}
