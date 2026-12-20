namespace S7.Partner;

/// <summary>One BSEND data unit (a USER_DATA push frame).</summary>
public sealed record BsendUnit(int PduRef, int Sequence, int DuRef, bool Last, uint RId, int? BlockLength, byte[] Payload);

/// <summary>A BSEND acknowledgement.</summary>
public sealed record BsendAck(int PduRef, int Sequence, int ErrorCode);

/// <summary>A USEND frame: one to four data blocks.</summary>
public sealed record UsendFrame(int PduRef, uint RId, List<byte[]> Items);

/// <summary>Partner (peer-to-peer) BSEND and USEND frames as python-snap7's Partner builds and reads them.</summary>
public static class PartnerFrames
{
    private static byte[] VarSpec(BsendUnit u)
    {
        var w = new Writer().U8(0x12).U8(0x06).U8(0x13).U8(0x00).U32(u.RId);
        if (u.BlockLength is { } n)
        {
            w.U16(n);
        }
        return w.ToArray();
    }

    /// <summary>Partner._build_partner_data_pdu.</summary>
    public static byte[] EncodeBsend(BsendUnit u)
    {
        var varSpec = VarSpec(u);
        var data = new Writer().U8(0xFF).U8(0x09).U16(varSpec.Length + u.Payload.Length).Bytes(varSpec).Bytes(u.Payload).ToArray();
        return new Writer().Bytes(new byte[] { 0x32, 0x07, 0, 0 }).U16(u.PduRef).U16(12).U16(data.Length)
            .Bytes(new byte[] { 0x00, 0x01, 0x12, 0x08, 0x12, 0x46, 0x01, (byte)u.Sequence, (byte)u.DuRef, (byte)(u.Last ? 0 : 1), 0, 0 })
            .Bytes(data).ToArray();
    }

    private static int V16(ReadOnlySpan<byte> b, int o) => b[o] << 8 | b[o + 1];

    private static uint V32(ReadOnlySpan<byte> b, int o) => (uint)(b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3]);

    private static readonly byte[] BsendHead = { 0x00, 0x01, 0x12, 0x08, 0x12, 0x46, 0x01 };

    /// <summary>The strict reading of a BSEND data frame.</summary>
    public static BsendUnit DecodeBsend(ReadOnlySpan<byte> f)
    {
        if (f.Length < 10 || f[0] != 0x32 || f[1] != 0x07 || f[2] != 0 || f[3] != 0)
        {
            throw new S7ProtocolException("not a USERDATA frame");
        }
        if (V16(f, 6) != 12)
        {
            throw new S7ProtocolException("parameter length");
        }
        var dataLength = V16(f, 8);
        var rest = f[10..];
        if (rest.Length != 12 + dataLength)
        {
            throw new S7ProtocolException("section lengths");
        }
        if (rest.Length < 24 || !rest[..7].SequenceEqual(BsendHead) || rest[10] != 0 || rest[11] != 0 || rest[12] != 0xFF
            || rest[13] != 0x09 || rest[16] != 0x12 || rest[17] != 0x06 || rest[18] != 0x13 || rest[19] != 0x00)
        {
            throw new S7ProtocolException("not a BSEND data frame");
        }
        int seq = rest[7], du = rest[8], lastByte = rest[9];
        if (V16(rest, 14) + 4 != dataLength)
        {
            throw new S7ProtocolException("data length");
        }
        if (lastByte > 1)
        {
            throw new S7ProtocolException("last-unit flag");
        }
        var rid = V32(rest, 20);
        var tail = rest[24..];
        if (seq == 0)
        {
            if (tail.Length < 2)
            {
                throw new S7ProtocolException("first data unit without a block length");
            }
            return new BsendUnit(V16(f, 4), seq, du, lastByte == 0, rid, V16(tail, 0), tail[2..].ToArray());
        }
        return new BsendUnit(V16(f, 4), seq, du, lastByte == 0, rid, null, tail.ToArray());
    }

    /// <summary>Partner._build_partner_ack.</summary>
    public static byte[] EncodeAck(BsendAck a) =>
        new Writer().Bytes(new byte[] { 0x32, 0x07, 0, 0 }).U16(a.PduRef).Bytes(new byte[] { 0x00, 0x0C, 0x00, 0x04 })
            .Bytes(new byte[] { 0x00, 0x01, 0x12, 0x08, 0x12, 0x86, 0x01, (byte)a.Sequence, 0x00, 0x00 }).U16(a.ErrorCode)
            .Bytes(new byte[] { 0x0A, 0, 0, 0 }).ToArray();

    public static BsendAck DecodeAck(ReadOnlySpan<byte> f)
    {
        if (f.Length != 26)
        {
            throw new S7ProtocolException("not a BSEND acknowledgement");
        }
        var template = EncodeAck(new BsendAck(V16(f, 4), f[17], V16(f, 20)));
        if (!f.SequenceEqual(template))
        {
            throw new S7ProtocolException("not a BSEND acknowledgement");
        }
        return new BsendAck(V16(f, 4), f[17], V16(f, 20));
    }

    /// <summary>Partner._build_partner_data_pdu_u.</summary>
    public static byte[] EncodeUsend(UsendFrame frame)
    {
        var data = new Writer().U8(0xFF).U8(0x02).U16(frame.Items.Count);
        for (var i = 0; i < frame.Items.Count; i++)
        {
            var x = frame.Items[i];
            data.U8(0).U8(4).U16(x.Length * 8).Bytes(x);
            if (i < frame.Items.Count - 1 && x.Length % 2 == 1)
            {
                data.U8(0);
            }
        }
        var d = data.ToArray();
        return new Writer().Bytes(new byte[] { 0x32, 0x07, 0, 0 }).U16(frame.PduRef).U16(10).U16(d.Length)
            .Bytes(new byte[] { 0x00, 0x01, 0x12, 0x06, 0x13, 0x00 }).U32(frame.RId).Bytes(d).ToArray();
    }

    private static readonly byte[] UsendHead = { 0x00, 0x01, 0x12, 0x06, 0x13, 0x00 };

    /// <summary>The strict reading of a USEND frame.</summary>
    public static UsendFrame DecodeUsend(ReadOnlySpan<byte> f)
    {
        if (f.Length < 24 || f[0] != 0x32 || f[1] != 0x07 || f[2] != 0 || f[3] != 0 || !f.Slice(10, 6).SequenceEqual(UsendHead)
            || f[20] != 0xFF || f[21] != 0x02)
        {
            throw new S7ProtocolException("not a USEND frame");
        }
        if (V16(f, 6) != 10)
        {
            throw new S7ProtocolException("parameter length");
        }
        var rest = f[24..];
        if (rest.Length + 4 != V16(f, 8))
        {
            throw new S7ProtocolException("data length");
        }
        var count = V16(f, 22);
        if (count is < 1 or > 4)
        {
            throw new S7ProtocolException("one to four data blocks");
        }
        var items = new List<byte[]>();
        for (var n = count; n > 0; n--)
        {
            if (rest.Length < 4 || rest[0] != 0 || rest[1] != 4)
            {
                throw new S7ProtocolException("not a USEND data block");
            }
            var bits = V16(rest, 2);
            if (bits % 8 != 0)
            {
                throw new S7ProtocolException("a length that is not whole bytes");
            }
            rest = rest[4..];
            if (rest.Length < bits / 8)
            {
                throw new S7ProtocolException("data block too short");
            }
            var x = rest[..(bits / 8)].ToArray();
            rest = rest[(bits / 8)..];
            items.Add(x);
            if (n == 1)
            {
                if (rest.Length != 0)
                {
                    throw new S7ProtocolException("bytes after the last data block");
                }
            }
            else if (x.Length % 2 == 1)
            {
                if (rest.Length == 0 || rest[0] != 0)
                {
                    throw new S7ProtocolException("missing fill byte");
                }
                rest = rest[1..];
            }
        }
        return new UsendFrame(V16(f, 4), V32(f, 16), items);
    }

    /// <summary>_next_bsend_param_sequence: the counter plus one, modulo 256, never 0.</summary>
    public static int NextSequence(int c) => (c + 1) % 256 == 0 ? 1 : (c + 1) % 256;

    /// <summary>How b_send splits a block for a negotiated PDU size: the first unit holds <c>pdu - 36</c> bytes, later ones <c>pdu - 34</c>.</summary>
    public static List<byte[]> Chunks(int pduSize, byte[] data)
    {
        int first = pduSize - 36, rest = pduSize - 34;
        if (data.Length <= first)
        {
            return new List<byte[]> { data };
        }
        var result = new List<byte[]> { data[..Math.Max(first, 0)] };
        var remaining = data[Math.Max(first, 0)..];
        while (!(remaining.Length <= rest || rest == 0))
        {
            result.Add(remaining[..rest]);
            remaining = remaining[rest..];
        }
        result.Add(remaining);
        return result;
    }
}

/// <summary>The outcome of the receive loop on a sequence of frames.</summary>
public abstract record ReceiveOutcome
{
    public sealed record Block(byte[] Data) : ReceiveOutcome;

    public sealed record Usend(UsendFrame Frame) : ReceiveOutcome;

    public sealed record Incomplete : ReceiveOutcome;
}

/// <summary>Partner._b_recv_loop: reassembles BSEND data units and records the acknowledgements it sends.</summary>
public sealed class BsendReceiver
{
    public BsendReceiver(int counter) => Counter = counter;

    public bool Fragmented { get; private set; }
    public List<byte> Accumulated { get; } = new();
    public int Total { get; private set; }
    public int Counter { get; private set; }
    public List<(int PduRef, int Sequence)> Acks { get; } = new();

    /// <summary>Feed one frame; returns the outcome when the loop ends with it, or null when it waits for more.</summary>
    public ReceiveOutcome? Feed(object frame)
    {
        if (frame is UsendFrame usend)
        {
            if (Fragmented)
            {
                throw new S7ProtocolException("Received u_send data during a fragmented `bsend` reception");
            }
            return new ReceiveOutcome.Usend(usend);
        }
        var u = (BsendUnit)frame;
        var counter = u.Sequence == 0 ? PartnerFrames.NextSequence(Counter) : Counter;
        var seq = u.Sequence == 0 ? counter : u.Sequence;
        var total = u.Sequence == 0 ? u.BlockLength ?? 0 : Total;
        if (u.Last)
        {
            var received = Fragmented ? Accumulated.Concat(u.Payload).ToArray() : u.Payload;
            var reassembledLength = Fragmented ? received.Length : Accumulated.Count;
            if (Fragmented && total != received.Length)
            {
                throw new S7ProtocolException("Incorrect bsend-lenght");
            }
            if (reassembledLength > 65534 || received.Length > 65534)
            {
                throw new S7ProtocolException("too long");
            }
            if (total < reassembledLength)
            {
                throw new S7ProtocolException("longer than announced");
            }
            Acks.Add((u.PduRef, seq));
            Counter = counter;
            Total = total;
            if (Fragmented)
            {
                Accumulated.Clear();
                Accumulated.AddRange(received);
            }
            return new ReceiveOutcome.Block(received);
        }
        var accLength = Accumulated.Count + u.Payload.Length;
        if (accLength > 65534 || u.Payload.Length > 65534)
        {
            throw new S7ProtocolException("too long");
        }
        if (total < accLength)
        {
            throw new S7ProtocolException("longer than announced");
        }
        Acks.Add((u.PduRef, seq));
        Accumulated.AddRange(u.Payload);
        Total = total;
        Counter = counter;
        Fragmented = true;
        return null;
    }
}
