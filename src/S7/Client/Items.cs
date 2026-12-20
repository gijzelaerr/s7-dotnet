namespace S7;

/// <summary>
/// A range of PLC memory: <see cref="Count"/> elements of <see cref="WordLen"/> from <see cref="Start"/>, a byte offset
/// (for BIT a bit address, for counters and timers an element number). A null word length is the area's default:
/// timers for TM, counters for CT, bytes otherwise.
/// </summary>
public sealed record S7Item(Area Area, int DbNumber, int Start, int Count, WordLen? WordLen = null)
{
    /// <summary>The word length used on the wire.</summary>
    public WordLen EffectiveWordLen => WordLen ?? DefaultWordLen(Area);

    /// <summary>The number of bytes the item covers (one byte per BIT).</summary>
    public int ByteCount => Count * S7Pdu.ElementSize(EffectiveWordLen);

    /// <summary>python-snap7's word length for an area when none is given.</summary>
    public static WordLen DefaultWordLen(Area area) => area switch
    {
        Area.TM => S7.WordLen.Timer,
        Area.CT => S7.WordLen.Counter,
        _ => S7.WordLen.Byte,
    };
}

/// <summary>An item and the bytes to write to it; its element count is taken from the data.</summary>
public sealed record S7WriteItem(Area Area, int DbNumber, int Start, byte[] Data, WordLen? WordLen = null)
{
    /// <summary>The word length used on the wire.</summary>
    public WordLen EffectiveWordLen => WordLen ?? S7Item.DefaultWordLen(Area);
}

/// <summary>The result of one item of a multi-item read or write.</summary>
public sealed record ItemResult(byte ReturnCode, byte[] Data)
{
    /// <summary>Whether the PLC accepted the item (return code 0xFF).</summary>
    public bool Ok => ReturnCode == 0xFF;

    /// <summary>Throws the item's error when it failed.</summary>
    public void ThrowIfFailed()
    {
        if (!Ok)
        {
            throw new S7ProtocolException($"item failed: {ErrorTexts.ReturnCode(ReturnCode)} (0x{ReturnCode:x2})", ReturnCode);
        }
    }
}

/// <summary>Multi-item read and write requests and their answers.</summary>
public static class S7Items
{
    private static void CheckCount(int count)
    {
        if (count < 1 || count > S7Pdu.MaxItemCount)
        {
            throw new ArgumentException($"a request takes 1 to {S7Pdu.MaxItemCount} items, got {count}");
        }
    }

    /// <summary>A read job for one to twenty items.</summary>
    public static byte[] EncodeRead(int reference, IReadOnlyList<S7Item> items)
    {
        CheckCount(items.Count);
        var w = new Writer().U8(S7Pdu.ReadFunction).U8(items.Count);
        foreach (var it in items)
        {
            if (it.Count < 1)
            {
                throw new ArgumentException("item count must be positive");
            }
            w.Bytes(S7Pdu.EncodeAddress(it.Area, it.DbNumber, it.Start, it.EffectiveWordLen, it.Count));
        }
        return S7Pdu.EncodeJob(reference, w.ToArray());
    }

    /// <summary>A write job for one to twenty items, as python-snap7 builds it (fill bytes after odd items but the last).</summary>
    public static byte[] EncodeWrite(int reference, IReadOnlyList<S7WriteItem> items)
    {
        CheckCount(items.Count);
        var p = new Writer().U8(S7Pdu.WriteFunction).U8(items.Count);
        var d = new Writer();
        for (var i = 0; i < items.Count; i++)
        {
            var it = items[i];
            var wl = it.EffectiveWordLen;
            var size = S7Pdu.ElementSize(wl);
            if (it.Data.Length == 0 || it.Data.Length % size != 0)
            {
                throw new ArgumentException($"write data length {it.Data.Length} is not a whole number of {size}-byte elements");
            }
            p.Bytes(S7Pdu.EncodeAddress(it.Area, it.DbNumber, it.Start, wl, it.Data.Length / size));
            d.Bytes(S7Pdu.EncodeWriteItem(wl, it.Data));
            if (i < items.Count - 1 && it.Data.Length % 2 != 0)
            {
                d.U8(0);
            }
        }
        return S7Pdu.EncodeJob(reference, p.ToArray(), d.ToArray());
    }

    private static bool TransportFits(WordLen wl, byte ts) => wl switch
    {
        WordLen.Bit => ts == 3,
        WordLen.Counter or WordLen.Timer or WordLen.Char => ts is S7Pdu.OctetTransportSize or S7Pdu.ByteTransportSize,
        WordLen.Int or WordLen.DInt => ts is 5 or S7Pdu.ByteTransportSize,
        WordLen.Real => ts is 7 or S7Pdu.ByteTransportSize,
        _ => ts == S7Pdu.ByteTransportSize,
    };

    private static int PayloadSize(byte ts, int length)
    {
        if (ts is S7Pdu.ByteTransportSize or 5)
        {
            if (length % 8 != 0)
            {
                throw new S7ProtocolException("response bit length is not byte aligned");
            }
            return length / 8;
        }
        return length;
    }

    private static void CheckItemCount(S7Response response, int reference, byte function, int count)
    {
        S7Pdu.ValidateResponse(response, reference, function);
        if (response.Parameters.Length != 2 || response.Parameters[1] != count)
        {
            throw new S7ProtocolException($"expected {count} response items");
        }
    }

    /// <summary>The answer to a read of <paramref name="items"/>, in their order; a refused item carries its return code.</summary>
    public static ItemResult[] DecodeRead(int reference, IReadOnlyList<S7Item> items, S7Response response)
    {
        CheckCount(items.Count);
        CheckItemCount(response, reference, S7Pdu.ReadFunction, items.Count);
        var r = new Reader(response.Data);
        var results = new ItemResult[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            var code = r.U8();
            var ts = r.U8();
            var size = PayloadSize(ts, r.U16());
            var payload = r.Bytes(size);
            if (i < items.Count - 1 && size % 2 != 0)
            {
                r.U8();
            }
            if (code == 0xFF)
            {
                if (!TransportFits(items[i].EffectiveWordLen, ts))
                {
                    throw new S7ProtocolException($"unexpected read transport size {ts}");
                }
                if (size != items[i].ByteCount)
                {
                    throw new S7ProtocolException($"expected {items[i].ByteCount} response bytes, got {size}");
                }
                results[i] = new ItemResult(code, payload);
            }
            else
            {
                results[i] = new ItemResult(code, []);
            }
        }
        r.Finish();
        return results;
    }

    /// <summary>The answer to a write of <paramref name="count"/> items: one return code each.</summary>
    public static ItemResult[] DecodeWrite(int reference, int count, S7Response response)
    {
        CheckCount(count);
        CheckItemCount(response, reference, S7Pdu.WriteFunction, count);
        if (response.Data.Length != count)
        {
            throw new S7ProtocolException("write response must carry one return code per item");
        }
        return response.Data.Select(c => new ItemResult(c, [])).ToArray();
    }

    /// <summary>python-snap7's session password encoding: space padded, XOR 0x55, chained two bytes back.</summary>
    public static byte[] EncodePassword(string password)
    {
        if (password.Length is < 1 or > 8 || password.Any(c => c > 0x7F))
        {
            throw new ArgumentException("Session password must contain between one and eight ASCII characters");
        }
        var raw = password.PadRight(8).Select(c => (byte)c).ToArray();
        var encoded = new byte[8];
        for (var i = 0; i < 8; i++)
        {
            encoded[i] = (byte)(raw[i] ^ 0x55 ^ (i >= 2 ? encoded[i - 2] : 0));
        }
        return encoded;
    }
}
