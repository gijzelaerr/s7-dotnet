using System.Buffers.Binary;
using System.Text;

namespace S7;

/// <summary>A bounded big-endian reader that throws <see cref="S7ProtocolException"/> instead of reading past its input.</summary>
internal ref struct Reader
{
    private readonly ReadOnlySpan<byte> _data;

    public Reader(ReadOnlySpan<byte> data, int offset = 0)
    {
        _data = data;
        Offset = offset;
    }

    public int Offset { get; private set; }
    public readonly int Remaining => _data.Length - Offset;

    private void Need(int count)
    {
        if (count < 0 || Offset > _data.Length - count)
        {
            throw new S7ProtocolException($"need {count} bytes at offset {Offset}, have {_data.Length - Offset}");
        }
    }

    public byte U8()
    {
        Need(1);
        return _data[Offset++];
    }

    public ushort U16()
    {
        Need(2);
        var v = BinaryPrimitives.ReadUInt16BigEndian(_data[Offset..]);
        Offset += 2;
        return v;
    }

    public uint U32()
    {
        Need(4);
        var v = BinaryPrimitives.ReadUInt32BigEndian(_data[Offset..]);
        Offset += 4;
        return v;
    }

    public byte[] Bytes(int count)
    {
        Need(count);
        var v = _data.Slice(Offset, count).ToArray();
        Offset += count;
        return v;
    }

    public readonly void Finish()
    {
        if (Offset != _data.Length)
        {
            throw new S7ProtocolException($"{_data.Length - Offset} trailing bytes");
        }
    }
}

/// <summary>A growable big-endian writer.</summary>
internal sealed class Writer
{
    private readonly List<byte> _bytes = new();

    public int Length => _bytes.Count;

    public Writer U8(int value)
    {
        _bytes.Add((byte)value);
        return this;
    }

    public Writer U16(int value)
    {
        _bytes.Add((byte)(value >> 8));
        _bytes.Add((byte)value);
        return this;
    }

    public Writer U32(uint value)
    {
        U16((int)(value >> 16));
        return U16((int)(value & 0xFFFF));
    }

    public Writer Bytes(ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            _bytes.Add(b);
        }
        return this;
    }

    public Writer Ascii(string text) => Bytes(Encoding.ASCII.GetBytes(text));

    public byte[] ToArray() => _bytes.ToArray();
}

/// <summary>Hex helpers.</summary>
public static class Hex
{
    /// <summary>Lower-case hex of <paramref name="data"/>.</summary>
    public static string Of(ReadOnlySpan<byte> data) => Convert.ToHexString(data).ToLowerInvariant();

    /// <summary>Bytes of a hex string; <c>-</c> or empty is no bytes. Returns null when the text is not hex.</summary>
    public static byte[]? Parse(string text)
    {
        if (text == "-" || text.Length == 0)
        {
            return Array.Empty<byte>();
        }
        if (text.Length % 2 != 0)
        {
            return null;
        }
        foreach (var c in text)
        {
            if (!Uri.IsHexDigit(c))
            {
                return null;
            }
        }
        return Convert.FromHexString(text);
    }
}
