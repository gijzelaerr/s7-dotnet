namespace S7.Ppi;

/// <summary>An S7-200 PPI frame: the short acknowledgement or an SD1, SD2 or SD3 frame.</summary>
public abstract record PpiFrame
{
    public sealed record Sc : PpiFrame;

    public sealed record Sd1(byte Destination, byte Source, byte Control) : PpiFrame;

    public sealed record Sd2(byte Destination, byte Source, byte Control, byte[] Payload) : PpiFrame;

    public sealed record Sd3(byte Destination, byte Source, byte Control, byte[] Payload) : PpiFrame;
}

/// <summary>Why reading a frame from the serial port failed.</summary>
public enum PpiReadError
{
    Timeout,
    Protocol,
}

/// <summary>PPI frame codecs as python-snap7's snap7.ppi writes and reads them.</summary>
public static class PpiCodec
{
    public const byte Sc = 0xE5;
    public const byte Sd1 = 0x10;
    public const byte Sd2 = 0x68;
    public const byte Sd3 = 0xA2;
    public const byte End = 0x16;

    public static byte Checksum(IEnumerable<byte> body) => (byte)body.Sum(b => b);

    public static byte[] Bytes(PpiFrame frame) => frame switch
    {
        PpiFrame.Sc => new[] { Sc },
        PpiFrame.Sd1 f => new[] { Sd1, f.Destination, f.Source, f.Control, Checksum(new[] { f.Destination, f.Source, f.Control }), End },
        PpiFrame.Sd2 f => Sd2Bytes(f),
        PpiFrame.Sd3 f => new byte[] { Sd3, f.Destination, f.Source, f.Control }.Concat(f.Payload)
            .Append(Checksum(new[] { f.Destination, f.Source, f.Control }.Concat(f.Payload))).Append(End).ToArray(),
        _ => throw new ArgumentException("frame"),
    };

    private static byte[] Sd2Bytes(PpiFrame.Sd2 f)
    {
        var body = new[] { f.Destination, f.Source, f.Control }.Concat(f.Payload).ToArray();
        var le = (byte)body.Length;
        return new[] { Sd2, le, le, Sd2 }.Concat(body).Append(Checksum(body)).Append(End).ToArray();
    }

    private static PpiFrame Finish(byte[] body, byte k, byte e, Func<byte, byte, byte, byte[], PpiFrame> make)
    {
        if (e != End)
        {
            throw new S7ProtocolException("Invalid PPI end delimiter");
        }
        if (k != Checksum(body))
        {
            throw new S7ProtocolException("Invalid PPI frame checksum");
        }
        if (body.Length < 3)
        {
            throw new S7ProtocolException("PPI frame body is too short");
        }
        return make(body[0], body[1], body[2], body[3..]);
    }

    /// <summary>decode_frame.</summary>
    public static PpiFrame Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0)
        {
            throw new S7ProtocolException("Empty PPI frame");
        }
        var t = data[0];
        var rest = data[1..].ToArray();
        switch (t)
        {
            case Sc:
                return rest.Length == 0 ? new PpiFrame.Sc() : throw new S7ProtocolException("SC acknowledgement must be exactly one byte");
            case Sd1:
                if (rest.Length != 5)
                {
                    throw new S7ProtocolException("SD1 frame must be 6 bytes");
                }
                return Finish(rest[..3], rest[3], rest[4], (d, s, c, _) => new PpiFrame.Sd1(d, s, c));
            case Sd2:
                if (rest.Length < 3)
                {
                    throw new S7ProtocolException("SD2 frame is too short");
                }
                if (rest[0] != rest[1] || rest[2] != Sd2)
                {
                    throw new S7ProtocolException("Invalid SD2 repeated length or delimiter");
                }
                var tail = rest[3..];
                if (tail.Length < 2 || tail.Length - 2 != rest[0])
                {
                    throw new S7ProtocolException("SD2 length mismatch");
                }
                return Finish(tail[..^2], tail[^2], tail[^1], (d, s, c, p) => new PpiFrame.Sd2(d, s, c, p));
            case Sd3:
                if (rest.Length != 13)
                {
                    throw new S7ProtocolException("SD3 frame must be 14 bytes");
                }
                return Finish(rest[..11], rest[11], rest[12], (d, s, c, p) => new PpiFrame.Sd3(d, s, c, p));
            default:
                throw new S7ProtocolException("Unknown PPI start delimiter");
        }
    }

    private static void CheckStations(int destination, int source)
    {
        if (destination is < 0 or > 126 || source is < 0 or > 126)
        {
            throw new ArgumentException("PPI station address must be between 0 and 126");
        }
    }

    public static byte[] EncodeSd1(int destination, int source, int control)
    {
        CheckStations(destination, source);
        if (control is < 0 or >= 256)
        {
            throw new ArgumentException("bytes must be in range(0, 256)");
        }
        return Bytes(new PpiFrame.Sd1((byte)destination, (byte)source, (byte)control));
    }

    public static byte[] EncodeSd2(int destination, int source, int control, byte[] payload)
    {
        CheckStations(destination, source);
        if (control is < 0 or >= 256)
        {
            throw new ArgumentException("bytes must be in range(0, 256)");
        }
        if (payload.Length + 3 > 249)
        {
            throw new ArgumentException("SD2 body exceeds the 249-byte limit");
        }
        return Bytes(new PpiFrame.Sd2((byte)destination, (byte)source, (byte)control, payload));
    }

    public static byte[] EncodeSd3(int destination, int source, int control, byte[] payload)
    {
        CheckStations(destination, source);
        if (payload.Length != 8)
        {
            throw new ArgumentException("SD3 payload must contain exactly 8 bytes");
        }
        if (control is < 0 or >= 256)
        {
            throw new ArgumentException("bytes must be in range(0, 256)");
        }
        return Bytes(new PpiFrame.Sd3((byte)destination, (byte)source, (byte)control, payload));
    }
}

/// <summary>A byte source with nothing to wait for: a serial port's received bytes, read until they run out.</summary>
public interface IPpiPort
{
    /// <summary>Read exactly <paramref name="count"/> bytes, or null when the port times out first (the bytes it had are lost).</summary>
    byte[]? Read(int count);

    void Write(byte[] data);
}

/// <summary>A port over a fixed byte stream that records what is written (for tests and the corpus).</summary>
public sealed class StreamPort : IPpiPort
{
    private readonly Queue<byte> _bytes;

    public StreamPort(IEnumerable<byte> stream) => _bytes = new Queue<byte>(stream);

    public List<byte[]> Writes { get; } = new();

    public byte[] Remaining => _bytes.ToArray();

    public byte[]? Read(int count)
    {
        if (_bytes.Count < count)
        {
            _bytes.Clear();
            return null;
        }
        var result = new byte[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = _bytes.Dequeue();
        }
        return result;
    }

    public void Write(byte[] data) => Writes.Add(data);
}

/// <summary>The error kinds of a PPI exchange.</summary>
public enum PpiExchangeError
{
    Connection,
    Protocol,
    Value,
}

/// <summary>The outcome of one exchange: the S7 reply PDU or why there is none.</summary>
public sealed record PpiExchangeResult(byte[]? Payload, PpiExchangeError? Error);

/// <summary>PPITransport: frame reading and the request/acknowledge/poll exchange over a port.</summary>
public sealed class PpiLink
{
    public PpiLink(int station, int localStation, int retries)
    {
        Station = station;
        LocalStation = localStation;
        Retries = retries;
    }

    public int Station { get; }
    public int LocalStation { get; }
    public int Retries { get; }

    /// <summary>PPITransport._read_frame: one frame, or why there is none.</summary>
    public static (PpiFrame? Frame, PpiReadError? Error) ReadFrame(IPpiPort port)
    {
        var first = port.Read(1);
        if (first is null)
        {
            return (null, PpiReadError.Timeout);
        }
        var t = first[0];
        byte[] head;
        int more;
        switch (t)
        {
            case PpiCodec.Sc:
                return (new PpiFrame.Sc(), null);
            case PpiCodec.Sd1:
                head = first;
                more = 5;
                break;
            case PpiCodec.Sd2:
                var lengths = port.Read(3);
                if (lengths is null)
                {
                    return (null, PpiReadError.Timeout);
                }
                if (lengths[0] != lengths[1] || lengths[2] != PpiCodec.Sd2)
                {
                    return (null, PpiReadError.Protocol);
                }
                head = new[] { t, lengths[0], lengths[1], lengths[2] };
                more = lengths[0] + 2;
                break;
            case PpiCodec.Sd3:
                head = first;
                more = 13;
                break;
            default:
                return (null, PpiReadError.Protocol);
        }
        var rest = port.Read(more);
        if (rest is null)
        {
            return (null, PpiReadError.Timeout);
        }
        try
        {
            return (PpiCodec.Decode(head.Concat(rest).ToArray()), null);
        }
        catch (S7ProtocolException)
        {
            return (null, PpiReadError.Protocol);
        }
    }

    private byte[] Poll(byte control) => PpiCodec.Bytes(new PpiFrame.Sd1((byte)Station, (byte)LocalStation, control));

    private static byte Toggle(byte control) => control == 0x5C ? (byte)0x7C : (byte)0x5C;

    /// <summary>PPITransport.exchange: send the PDU in an SD2 frame, wait for the acknowledgement, then poll for the reply.</summary>
    public PpiExchangeResult Exchange(IPpiPort port, byte[] pdu)
    {
        byte[] request;
        try
        {
            request = PpiCodec.EncodeSd2(Station, LocalStation, 0x6C, pdu);
        }
        catch (ArgumentException)
        {
            return new PpiExchangeResult(null, PpiExchangeError.Value);
        }
        var acknowledged = false;
        for (var n = Retries; n > 0 && !acknowledged; n--)
        {
            port.Write(request);
            var (frame, error) = ReadFrame(port);
            if (error is { } e)
            {
                if (n == 1)
                {
                    return new PpiExchangeResult(null, e == PpiReadError.Timeout ? PpiExchangeError.Connection : PpiExchangeError.Protocol);
                }
                continue;
            }
            if (frame is PpiFrame.Sc)
            {
                acknowledged = true;
            }
            else
            {
                return new PpiExchangeResult(null, PpiExchangeError.Protocol);
            }
        }
        if (!acknowledged && Retries > 0)
        {
            return new PpiExchangeResult(null, PpiExchangeError.Connection);
        }
        byte control = 0x5C;
        port.Write(Poll(control));
        for (var n = 2 * Retries; n > 0; n--)
        {
            var (frame, error) = ReadFrame(port);
            if (error == PpiReadError.Protocol)
            {
                continue;
            }
            if (error == PpiReadError.Timeout)
            {
                return new PpiExchangeResult(null, PpiExchangeError.Connection);
            }
            switch (frame)
            {
                case PpiFrame.Sc:
                    control = Toggle(control);
                    port.Write(Poll(control));
                    continue;
                case PpiFrame.Sd2 sd2:
                    return sd2.Destination == LocalStation && sd2.Source == Station
                        ? new PpiExchangeResult(sd2.Payload, null)
                        : new PpiExchangeResult(null, PpiExchangeError.Protocol);
                default:
                    return new PpiExchangeResult(null, PpiExchangeError.Protocol);
            }
        }
        return new PpiExchangeResult(null, PpiExchangeError.Connection);
    }
}

/// <summary>S7-200 memory areas reachable over PPI.</summary>
public enum PpiArea
{
    S,
    SM,
    AI,
    AQ,
    I,
    Q,
    M,
    V,
    C,
    T,
}

/// <summary>The S7 request PDUs PPIClient sends.</summary>
public static class PpiRequests
{
    /// <summary>_area_spec: wire area, DB number and word length.</summary>
    public static (byte Code, int Db, byte WordLen) AreaSpec(PpiArea area) => area switch
    {
        PpiArea.V => (0x84, 1, 0x02),
        PpiArea.AI => (0x06, 0, 0x04),
        PpiArea.AQ => (0x07, 0, 0x04),
        PpiArea.C => (0x1E, 0, 0x1E),
        PpiArea.T => (0x1F, 0, 0x1F),
        PpiArea.S => (0x03, 0, 0x02),
        PpiArea.SM => (0x05, 0, 0x02),
        PpiArea.I => (0x81, 0, 0x02),
        PpiArea.Q => (0x82, 0, 0x02),
        _ => (0x83, 0, 0x02),
    };

    private static bool ElementAddressed(byte wordLen) => wordLen is 0x1E or 0x1F;

    public static int ItemSize(byte wordLen) => wordLen == 0x02 ? 1 : 2;

    private static bool StartFits(long start, long count, byte wordLen) => ElementAddressed(wordLen)
        ? start + count - 1 <= 0xFFFFFF
        : start <= 0x1FFFFF && start + count * ItemSize(wordLen) - 1 <= 0x1FFFFF;

    private static byte[] AddressSpec(PpiArea area, long start, long count)
    {
        var (code, db, wordLen) = AreaSpec(area);
        var address = ElementAddressed(wordLen) ? start : start * 8;
        return new Writer().U8(0x0A).U8(0x10).U8(wordLen).U16((int)count).U16(db).U8(code).U8((int)(address >> 16))
            .U8((int)(address >> 8)).U8((int)address).ToArray();
    }

    public static byte[] Read(int reference, PpiArea area, long start, long count, int pduSize)
    {
        var wordLen = AreaSpec(area).WordLen;
        if (count < 1)
        {
            throw new ArgumentException("count must be at least 1");
        }
        if (count * ItemSize(wordLen) + 18 > pduSize)
        {
            throw new ArgumentException("PPI read exceeds the negotiated PDU size");
        }
        if (!StartFits(start, count, wordLen))
        {
            throw new ArgumentException("start out of range");
        }
        return new Writer().Bytes(new byte[] { 0x32, 0x01, 0, 0 }).U16(reference).Bytes(new byte[] { 0, 0x0E, 0, 0, 0x04, 0x01, 0x12 })
            .Bytes(AddressSpec(area, start, count)).ToArray();
    }

    public static byte[] Write(int reference, PpiArea area, long start, byte[] data, int pduSize)
    {
        var wordLen = AreaSpec(area).WordLen;
        var size = ItemSize(wordLen);
        if (data.Length == 0 || data.Length % size != 0)
        {
            throw new ArgumentException("data length must be a non-zero multiple of the item size");
        }
        if (data.Length + 35 > pduSize)
        {
            throw new ArgumentException("PPI write exceeds the negotiated PDU size");
        }
        if (!StartFits(start, data.Length / size, wordLen))
        {
            throw new ArgumentException("start out of range");
        }
        return new Writer().Bytes(new byte[] { 0x32, 0x01, 0, 0 }).U16(reference).U8(0).U8(0x0E).U16(4 + data.Length)
            .Bytes(new byte[] { 0x05, 0x01, 0x12 }).Bytes(AddressSpec(area, start, data.Length / size)).U8(0).U8(4)
            .U16(data.Length * 8).Bytes(data).ToArray();
    }
}
