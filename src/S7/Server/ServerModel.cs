// python-snap7's server emulator (snap7.server.Server._process_request and one turn of _handle_client),
// as s7-lean's LeanS7/Server.lean models it.
using System.Text;

namespace S7.Server;

/// <summary>A registered memory area: wire area code, DB number (index for other areas), bytes and write protection.</summary>
public sealed class ServerArea
{
    /// <summary>Creates an area.</summary>
    public ServerArea(byte code, long index, byte[] data, bool readOnly = false)
    {
        Code = code;
        Index = index;
        Data = data;
        ReadOnly = readOnly;
    }

    /// <summary>The wire area code (0x84 for DB, 0x81 inputs, 0x82 outputs, 0x83 flags, 0x1C counters, 0x1D timers).</summary>
    public byte Code { get; }

    /// <summary>The DB number, or the index for other areas.</summary>
    public long Index { get; }

    /// <summary>The area's bytes; client writes change them in place.</summary>
    public byte[] Data { get; internal set; }

    /// <summary>Whether client writes are refused.</summary>
    public bool ReadOnly { get; }
}

/// <summary>The server's clock reading (what <c>datetime.now()</c> gives).</summary>
public readonly record struct ServerClock(long Year, long Month, long Day, long Hour, long Minute, long Second,
    long Millisecond, long Weekday)
{
    /// <summary>The clock reading of a <see cref="DateTime"/>.</summary>
    public static ServerClock Of(DateTime t) => new(t.Year, t.Month, t.Day, t.Hour, t.Minute, t.Second, t.Millisecond,
        ((int)t.DayOfWeek) + 1);
}

internal sealed record UploadContext(long BlockNum, int Offset);

internal enum DownloadPhase
{
    StartAck,
    Fragment,
    Finish,
}

/// <summary>A download in progress; <c>Mc7</c> is the MC7 size the request declared.</summary>
internal sealed record DownloadContext(long BlockNum, byte[] Data, long MaxSize, long Mc7, DownloadPhase Phase, int Sequence);

/// <summary>
/// One item a client read or wrote, or tried to: the wire area code, the DB number (0 for the other areas), the first
/// byte, the bit of a BIT item, the size in bytes, the word length and the item's return code (0xFF: success).
/// </summary>
public sealed record SrvAccess(bool Write, byte Area, long Index, long Start, int Bit, int Size, byte WordLen, byte Result);

/// <summary>The calls the job handling makes for each read or write item.</summary>
internal interface IItemHooks
{
    /// <summary>Whether <see cref="Rw"/> serves the items instead of the registered areas.</summary>
    bool ServesItems { get; }

    /// <summary>Serves an item instead of the areas; false answers "object does not exist".</summary>
    bool Rw(SrvAccess access, byte[] data);

    /// <summary>Sees each answered item.</summary>
    void After(SrvAccess access);
}

/// <summary>The server's state for one client: CPU state (0 unknown, 4 STOP, 8 RUN), areas, upload and download.</summary>
public sealed class ServerState
{
    /// <summary>Creates a state.</summary>
    public ServerState(byte cpu, List<ServerArea> areas)
    {
        Cpu = cpu;
        Areas = areas;
    }

    /// <summary>The CPU state: 0 unknown, 4 STOP, 8 RUN.</summary>
    public byte Cpu { get; set; }

    /// <summary>The registered areas.</summary>
    public List<ServerArea> Areas { get; }

    internal IItemHooks? Hooks { get; set; }

    internal UploadContext? Upload { get; set; }

    internal DownloadContext? Download { get; set; }

    /// <summary>Ends the client's upload and download (the connection closed).</summary>
    public void EndClient()
    {
        Upload = null;
        Download = null;
    }
}

/// <summary>The job handling of python-snap7's server, one PDU at a time.</summary>
public static class ServerModel
{
    private sealed record Spec(byte WordLen, int Count, long Db, byte Area, long Start, int Bit)
    {
        public SrvAccess Access(bool write, long size, byte result) =>
            new(write, Area, Db, Start, Bit, (int)Math.Min(size, int.MaxValue), WordLen, result);
    }

    private static (byte, byte[]) ReadItem(List<ServerArea> m, IItemHooks? h, Spec spec)
    {
        var count = ByteCount(spec.WordLen, spec.Count);
        (byte, byte[]) r;
        if (h is { ServesItems: true })
        {
            if (count > 65535)
            {
                r = (0x05, []);
            }
            else
            {
                var data = new byte[count];
                r = h.Rw(spec.Access(false, count, 0xFF), data) ? ((byte)0xFF, data) : ((byte)0x0A, []);
            }
        }
        else
        {
            r = ReadArea(m, spec.Area, spec.Db, spec.Start, count);
        }
        h?.After(spec.Access(false, count, r.Item1));
        return r;
    }

    private static byte WriteOne(List<ServerArea> m, IItemHooks? h, Spec spec, byte[] w)
    {
        var isBit = spec.WordLen == 0x01;
        byte rc;
        if (h is { ServesItems: true })
        {
            if (isBit && w.Length == 0)
            {
                rc = 0x07;
            }
            else
            {
                byte[] data = isBit ? [(byte)(w[0] & 1)] : [.. w];
                rc = h.Rw(spec.Access(true, data.Length, 0xFF), data) ? (byte)0xFF : (byte)0x0A;
            }
        }
        else
        {
            rc = isBit ? WriteBit(m, spec.Area, spec.Db, spec.Start, spec.Bit, w) : WriteItem(m, spec.Area, spec.Db, spec.Start, w);
        }
        h?.After(spec.Access(true, isBit ? 1 : w.Length, rc));
        return rc;
    }

    /// <summary>The areas (wire code, DB number) a read or write job's items address, for the area locks; empty for others.</summary>
    internal static List<(byte Area, long Index)> ItemAreas(byte[] pdu)
    {
        var r = ParseRequest(pdu);
        if (r is null || r.PduType == 0x07 || r.Parameters.Length < 14 || r.Parameters[0] is not (0x04 or 0x05))
        {
            return [];
        }
        return SpecChunks(Math.Max(1, (int)r.Parameters[1]), Drop(r.Parameters, 2)).Select(ParseSpec).OfType<Spec>()
            .Select(sp => (sp.Area, sp.Db)).ToList();
    }

    private sealed record Request(byte PduType, int Sequence, byte[] Parameters, byte[] Data);

    private static readonly Spec DefaultSpec = new(0, 0, 0, 0x84, 0, 0);

    internal static byte[] Be16(long n) => [(byte)(n / 256), (byte)(n % 256)];

    internal static byte[] Be32(long n) => [.. Be16(n / 65536), .. Be16(n % 65536)];

    internal static int Val16(byte hi, byte lo) => hi * 256 + lo;

    private static byte At(byte[] b, int i) => i < b.Length ? b[i] : (byte)0;

    private static byte[] Take(byte[] b, long start, long count)
    {
        if (start >= b.Length || count <= 0)
        {
            return [];
        }
        return b.AsSpan((int)start, (int)Math.Min(count, b.Length - start)).ToArray();
    }

    private static byte[] Drop(byte[] b, long start) => start >= b.Length ? [] : b[(int)start..];

    private static ServerArea? Lookup(List<ServerArea> m, byte code, long index) =>
        m.Find(a => a.Code == code && a.Index == index);

    // data.take start ++ w ++ data.drop (start + w.length)
    private static byte[] ReplaceAt(byte[] data, int start, byte[] w)
    {
        if (start + w.Length <= data.Length)
        {
            w.CopyTo(data, start);
            return data;
        }
        return [.. data.AsSpan(0, Math.Min(start, data.Length)), .. w];
    }

    private static (byte, byte[]) ReadArea(List<ServerArea> m, byte code, long index, long start, long count)
    {
        var a = Lookup(m, code, index);
        if (a is null)
        {
            return (0x0A, []);
        }
        return start + count > a.Data.Length ? ((byte)0x05, []) : ((byte)0xFF, Take(a.Data, start, count));
    }

    private static byte WriteItem(List<ServerArea> m, byte code, long index, long start, byte[] w)
    {
        var a = Lookup(m, code, index);
        if (a is null)
        {
            return 0x0A;
        }
        if (a.ReadOnly)
        {
            return 0x03;
        }
        if (start + w.Length > a.Data.Length)
        {
            return 0x05;
        }
        foreach (var x in m.Where(x => x.Code == code && x.Index == index))
        {
            x.Data = ReplaceAt(x.Data, (int)start, w);
        }
        return 0xFF;
    }

    private static byte BitOf(byte b, int bit) => bit >= 8 ? (byte)0 : (byte)((b >> bit) & 1);

    private static byte SetBit(byte b, int bit, bool on)
    {
        if (bit >= 8)
        {
            // 2^bit does not fit a byte: Lean adds or subtracts it and wraps, which leaves the byte as it is.
            return b;
        }
        return on ? (byte)(b | (1 << bit)) : (byte)(b & ~(1 << bit));
    }

    private static byte WriteBit(List<ServerArea> m, byte code, long index, long start, int bit, byte[] w)
    {
        var a = Lookup(m, code, index);
        if (a is null)
        {
            return 0x0A;
        }
        if (a.ReadOnly)
        {
            return 0x03;
        }
        if (w.Length == 0)
        {
            return 0x07;
        }
        if (start >= a.Data.Length)
        {
            return 0x05;
        }
        foreach (var x in m.Where(x => x.Code == code && x.Index == index && start < x.Data.Length))
        {
            x.Data[start] = SetBit(x.Data[start], bit, (w[0] & 1) == 1);
        }
        return 0xFF;
    }

    private static bool ValidArea(byte code) => code is 0x81 or 0x82 or 0x83 or 0x84 or 0x1C or 0x1D;

    private static Spec? ParseSpec(byte[] c)
    {
        if (c.Length != 12 || !ValidArea(c[8]))
        {
            return null;
        }
        var wl = c[3];
        long address = c[9] * 65536L + c[10] * 256 + c[11];
        return new Spec(wl, Val16(c[4], c[5]), Val16(c[6], c[7]), c[8],
            wl is 0x1C or 0x1D ? address * 2 : address / 8, wl == 0x01 ? (int)(address % 8) : 0);
    }

    private static long ByteCount(byte wordLen, long count) => wordLen switch
    {
        0x1D or 0x1C or 0x04 or 0x05 => count * 2,
        0x06 or 0x08 or 0x07 => count * 4,
        0x01 => 1,
        _ => count,
    };

    private static List<byte[]> SpecChunks(int n, byte[] bytes)
    {
        var chunks = new List<byte[]>();
        for (var i = 0; i < n && bytes.Length - i * 12 >= 12; i++)
        {
            chunks.Add(bytes.AsSpan(i * 12, 12).ToArray());
        }
        return chunks;
    }

    private static Request? ParseRequest(byte[] pdu)
    {
        if (pdu.Length < 10 || pdu[0] != 0x32)
        {
            return null;
        }
        var pl = Val16(pdu[6], pdu[7]);
        var dl = Val16(pdu[8], pdu[9]);
        if (pdu.Length - 10 != pl + dl)
        {
            return null;
        }
        return new Request(pdu[1], Val16(pdu[4], pdu[5]), pdu[10..(10 + pl)], pdu[(10 + pl)..]);
    }

    private static byte[] SectionData(byte[] d)
    {
        if (d.Length < 4)
        {
            return [];
        }
        var n = Val16(d[2], d[3]);
        return Take(d, 4, d[1] is 0x00 or 0x03 or 0x06 or 0x07 or 0x09 ? n : n / 8);
    }

    private static byte[] ErrorReply(int sequence, int code) =>
        [0x32, 0x02, 0x00, 0x00, .. Be16(sequence), 0, 0, 0, 0, (byte)(code / 256), (byte)code];

    private static byte[] AckData(int sequence, byte[] parameters, byte[] data) =>
        [0x32, 0x03, 0x00, 0x00, .. Be16(sequence), .. Be16(parameters.Length), .. Be16(data.Length), 0, 0, .. parameters, .. data];

    private static byte[]? ReadItemBytes(List<ServerArea> m, IItemHooks? h, Spec spec, bool last)
    {
        var (rc, data) = ReadItem(m, h, spec);
        if (rc != 0xFF)
        {
            return [rc, 0, 0, 0];
        }
        if (spec.WordLen == 0x01)
        {
            var v = data.Length > 0 ? BitOf(data[0], spec.Bit) : (byte)0;
            return last ? [0xFF, 0x03, 0x00, 0x01, v] : [0xFF, 0x03, 0x00, 0x01, v, 0];
        }
        if (data.Length * 8L > 65535)
        {
            return null;
        }
        byte[] item = [0xFF, 0x04, .. Be16(data.Length * 8L), .. data];
        return !last && data.Length % 2 == 1 ? [.. item, 0] : item;
    }

    private static byte[] HandleRead(List<ServerArea> m, IItemHooks? h, Request r)
    {
        var p = r.Parameters;
        if (p.Length >= 14 && At(p, 1) > 1)
        {
            var specs = SpecChunks(At(p, 1), Drop(p, 2)).Select(ParseSpec).OfType<Spec>().ToList();
            var data = new List<byte>();
            for (var i = 0; i < specs.Count; i++)
            {
                var item = ReadItemBytes(m, h, specs[i], i == specs.Count - 1);
                if (item is null)
                {
                    return ErrorReply(r.Sequence, 0x8000);
                }
                data.AddRange(item);
            }
            if (data.Count > 65535)
            {
                return ErrorReply(r.Sequence, 0x8000);
            }
            return AckData(r.Sequence, [0x04, (byte)specs.Count], [.. data]);
        }
        var spec = p.Length >= 14 ? ParseSpec(p[2..14]) : null;
        if (spec is null)
        {
            return ErrorReply(r.Sequence, 0x8001);
        }
        var (rc, bytes) = ReadItem(m, h, spec);
        var isBit = spec.WordLen == 0x01;
        if (isBit && rc == 0xFF)
        {
            bytes = bytes.Length > 0 ? [BitOf(bytes[0], spec.Bit)] : [];
        }
        byte ts = rc != 0xFF ? (byte)0x00 : isBit ? (byte)0x03 : (byte)0x04;
        long len = isBit ? bytes.Length : bytes.Length * 8L;
        if (len > 65535)
        {
            return ErrorReply(r.Sequence, 0x8000);
        }
        return AckData(r.Sequence, [0x04, 0x01], [rc, ts, .. Be16(len), .. bytes]);
    }

    private static byte[] HandleWrite(List<ServerArea> m, IItemHooks? h, Request r)
    {
        var p = r.Parameters;
        if (p.Length >= 14 && At(p, 1) > 1)
        {
            var specs = SpecChunks(At(p, 1), Drop(p, 2)).Select(c => ParseSpec(c) ?? DefaultSpec).ToList();
            var dataSec = r.Data;
            var rcs = new List<byte>();
            var offset = 0L;
            for (var i = 0; i < specs.Count; i++)
            {
                var spec = specs[i];
                var last = i == specs.Count - 1;
                if (offset + 4 > dataSec.Length)
                {
                    rcs.Add(0x07);
                    continue;
                }
                var ts = At(dataSec, (int)offset + 1);
                var len = Val16(At(dataSec, (int)offset + 2), At(dataSec, (int)offset + 3));
                var n = ts is 0x03 or 0x07 or 0x09 ? len : len / 8;
                var w = Take(dataSec, offset + 4, n);
                var next = offset + 4 + n + (!last && n % 2 == 1 ? 1 : 0);
                if (w.Length != n)
                {
                    rcs.Add(0x07);
                    offset = next;
                    continue;
                }
                rcs.Add(WriteOne(m, h, spec, w));
                offset = next;
            }
            return AckData(r.Sequence, [0x05, (byte)specs.Count], [.. rcs]);
        }
        var one = p.Length >= 14 ? ParseSpec(p[2..14]) : null;
        if (one is null)
        {
            return ErrorReply(r.Sequence, 0x8001);
        }
        var data = SectionData(r.Data);
        if (data.Length == 0)
        {
            return ErrorReply(r.Sequence, 0x8001);
        }
        var code = WriteOne(m, h, one, data);
        return AckData(r.Sequence, [0x05, 0x01], [code]);
    }

    private static byte[] HandleSetup(Request r)
    {
        var p = r.Parameters;
        var pdu = p.Length >= 8 ? Val16(p[6], p[7]) : 480;
        return AckData(r.Sequence, [0xF0, 0x00, 0x00, 0x01, 0x00, 0x01, .. Be16(Math.Min(pdu, 480))], []);
    }

    private static byte ToBcd(long n) => (byte)(n / 10 * 16 + n % 10);

    private static long? FromBcd(byte b) => b / 16 > 9 || b % 16 > 9 ? null : b / 16 * 10 + b % 16;

    private static byte[] ClockBytes(ServerClock now) =>
    [
        0x00, now.Year < 2000 ? (byte)0x19 : (byte)0x20, ToBcd(now.Year % 100), ToBcd(now.Month), ToBcd(now.Day),
        ToBcd(now.Hour), ToBcd(now.Minute), ToBcd(now.Second), ToBcd(now.Millisecond / 10),
        (byte)(now.Millisecond % 10 * 16 + now.Weekday),
    ];

    private static bool LeapYear(long y) => y % 4 == 0 && (y % 100 != 0 || y % 400 == 0);

    private static long DaysInMonth(long y, long m) =>
        m == 2 ? (LeapYear(y) ? 29 : 28) : m is 4 or 6 or 9 or 11 ? 30 : 31;

    private static bool ClockValid(byte[] b)
    {
        if (b.Length != 10 || b[0] != 0 || (b[1] != 0x19 && b[1] != 0x20) || b[9] / 16 > 9 || b[9] % 16 < 1 || b[9] % 16 > 7)
        {
            return false;
        }
        if (FromBcd(b[8]) is null || FromBcd(b[2]) is not { } y || FromBcd(b[3]) is not { } mo || FromBcd(b[4]) is not { } d
            || FromBcd(b[5]) is not { } h || FromBcd(b[6]) is not { } mi || FromBcd(b[7]) is not { } s)
        {
            return false;
        }
        var year = y < 90 ? 2000 + y : 1900 + y;
        return mo is >= 1 and <= 12 && d >= 1 && d <= DaysInMonth(year, mo) && h <= 23 && mi <= 59 && s <= 59;
    }

    private static bool IsDigit(byte b) => b is >= 0x30 and <= 0x39;

    private static long? AsciiInt(byte[] raw)
    {
        if (raw.Length == 0 || !raw.All(IsDigit))
        {
            return null;
        }
        long v = 0;
        foreach (var b in raw)
        {
            v = v * 10 + (b - 0x30);
        }
        return v;
    }

    private static byte[] Ascii(string s) => Encoding.Latin1.GetBytes(s);

    private static byte[] PadTo(int n, byte pad, byte[] w)
    {
        var r = Enumerable.Repeat(pad, n).ToArray();
        w.AsSpan(0, Math.Min(n, w.Length)).CopyTo(r);
        return r;
    }

    private static void Place(byte[] d, int offset, byte[] w) => w.CopyTo(d, offset);

    private static byte[]? SzlData(byte cpu, int id)
    {
        switch (id)
        {
            case 0x001C:
                {
                    var d = new byte[210];
                    Place(d, 6, PadTo(24, 0, Ascii("SNAP7-SERVER")));
                    Place(d, 40, PadTo(24, 0, Ascii("CPU 315-2 PN/DP")));
                    Place(d, 108, PadTo(26, 0, Ascii("Original Siemens Equipment")));
                    Place(d, 142, PadTo(24, 0, Ascii("S C-C2UR28922012")));
                    Place(d, 176, PadTo(32, 0, Ascii("CPU 315-2 PN/DP")));
                    return d;
                }
            case 0x0011:
                {
                    var mlfb = PadTo(20, 0x20, Ascii("6ES7 315-2EH14-0AB0"));
                    return [.. Be16(28), .. Be16(3), .. Be16(1), .. mlfb, 0, 0, 0, 1, 0, 0, .. Be16(6), .. mlfb, 0, 0, 0, 1, 0, 0,
                    .. Be16(7), .. Enumerable.Repeat((byte)0x20, 20), 0, 0, 0x56, 3, 3, 0];
                }
            case 0x0131:
                {
                    var record = PadTo(40, 0, [.. Be16(1), .. Be16(480), .. Be16(32), .. Be32(12), .. Be32(12)]);
                    return [.. Be16(40), .. Be16(1), .. record];
                }
            case 0x0232:
                return [.. Be16(12), .. Be16(1), .. Be16(4), .. Be16(1), 0, 0, 0, 0, 0, 0, 0, 0];
            case 0x0424:
                {
                    var ev = cpu == 8 ? 0x4302 : cpu == 4 ? 0x4304 : 0;
                    return [.. Be16(20), .. Be16(1), .. Be16(ev), 0xFF, cpu, .. new byte[16]];
                }
            case 0x0000:
                // LENTHDR 2, N_DR 7, the IDs
                return [.. Be16(2), .. Be16(7), 0x00, 0x00, 0x00, 0x11, 0x00, 0x1C, 0x00, 0xA0, 0x01, 0x31, 0x02, 0x32, 0x04, 0x24];
            case 0x00A0:
                // the diagnostic buffer: one record, event 0x4302 at 2024-01-01 00:00:00.000 (a Monday)
                return [.. Be16(20), .. Be16(1), .. Be16(0x4302), .. new byte[10], 0x24, 0x01, 0x01, 0, 0, 0, 0, 0x02];
            default:
                return null;
        }
    }

    private static byte[] UserDataError(int sequence, byte group, byte sub, byte seq, int code) =>
    [
        0x32, 0x07, 0x00, 0x00, .. Be16(sequence), .. Be16(12), .. Be16(4),
        0x00, 0x01, 0x12, 0x08, 0x12, (byte)(0x80 | group), sub, seq, 0x00, 0x00, .. Be16(code),
        0x0A, 0x00, 0x00, 0x00,
    ];

    private static byte[] UserDataReply(int sequence, byte group, byte sub, byte seq, byte[]? data)
    {
        byte[] s;
        if (data is null)
        {
            s = [0x0A, 0x00, 0x00, 0x00];
        }
        else if (data.Length + 4 > 65535)
        {
            return UserDataError(sequence, group, sub, seq, 0x8000);
        }
        else
        {
            s = [0xFF, 0x09, .. Be16(data.Length), .. data];
        }
        return
        [
            0x32, 0x07, 0x00, 0x00, .. Be16(sequence), .. Be16(12), .. Be16(s.Length),
            0x00, 0x01, 0x12, 0x08, 0x12, (byte)(0x80 | group), sub, seq, 0x00, 0x00, 0x00, 0x00, .. s,
        ];
    }

    private static List<long> DbNumbers(List<ServerArea> m) => m.Where(a => a.Code == 0x84).Select(a => a.Index).ToList();

    private static byte[]? ListAll(List<ServerArea> m)
    {
        var n = DbNumbers(m).Count;
        if (n > 65535)
        {
            return null;
        }
        var r = new List<byte>();
        foreach (byte t in new byte[] { 0x38, 0x45, 0x43, 0x41, 0x42, 0x44, 0x46 })
        {
            r.Add(0x30);
            r.Add(t);
            r.AddRange(Be16(t == 0x41 ? n : 0));
        }
        return [.. r];
    }

    private static byte[]? ListOfType(List<ServerArea> m, byte[] raw)
    {
        var target = raw.Length >= 2 && raw[0] == 0x30 ? raw[1] : raw.Length >= 1 ? raw[0] : (byte)0x41;
        if (target != 0x41)
        {
            return [];
        }
        var dbs = DbNumbers(m);
        dbs.Sort();
        if (dbs.Any(n => n > 65535))
        {
            return null;
        }
        return [.. dbs.SelectMany(n => (byte[])[.. Be16(n), 0, 0])];
    }

    private static (byte, long) BlockInfoTarget(byte[] raw)
    {
        if (raw.Length >= 2 && raw[0] == 0x30 && raw.Length >= 8)
        {
            return (raw[1], AsciiInt(raw[2..7]) ?? 1);
        }
        return raw.Length >= 3 ? (raw[0], Val16(raw[1], raw[2])) : ((byte)0x41, 1L);
    }

    private static (int Error, byte[]? Data) BlockInfo(List<ServerArea> m, byte[] raw)
    {
        var (t, num) = BlockInfoTarget(raw);
        if (t != 0x41 || num < 0)
        {
            return (0x8104, null);
        }
        var a = Lookup(m, 0x84, num);
        if (a is null)
        {
            return (0x8104, null);
        }
        var size = a.Data.Length;
        if (num > 65535 || size > 65535)
        {
            return (0x8000, null);
        }
        var d = new byte[78];
        Place(d, 0, [0x30, 0x41]);
        Place(d, 11, [0x41, .. Be16(num), .. Be32(size)]);
        Place(d, 40, [.. Be16(size), .. Ascii("SNAP7EMU"), .. Ascii("EMULATOR"), .. Ascii("DB")]);
        d[66] = 1;
        return (0, d);
    }

    // The answer to a USER_DATA job: (0, data) with null data for the null acknowledgement, or (code, null).
    private static (int Error, byte[]? Data) UserDataAnswer(ServerClock now, byte cpu, List<ServerArea> m, byte group, byte sub,
        byte[] data)
    {
        byte[]? raw = data.Length == 0 ? null : SectionData(data);
        (int, byte[]?) Opt(byte[]? x) => x is null ? (0x8000, null) : (0, x);
        switch (group)
        {
            case 3:
                return sub switch
                {
                    1 => Opt(ListAll(m)),
                    2 => raw is null ? (0x8000, null) : Opt(ListOfType(m, raw)),
                    3 => raw is null ? (0x8000, null) : BlockInfo(m, raw),
                    _ => (0x8104, null),
                };
            case 4:
                {
                    if (raw is null)
                    {
                        return (0x8000, null);
                    }
                    var (id, index) = raw.Length >= 4 ? (Val16(raw[0], raw[1]), Val16(raw[2], raw[3])) : (0, 0);
                    var d = SzlData(cpu, id);
                    return d is null ? (0x8104, null) : (0, [.. Be16(id), .. Be16(index), .. d]);
                }
            case 7:
                if (sub == 1)
                {
                    return (0, ClockBytes(now));
                }
                if (sub == 2)
                {
                    return raw is null ? (0x8000, null) : ClockValid(raw) ? (-1, null) : (0x8104, null);
                }
                return (0x8104, null);
            case 5:
                return (-1, null);
            default:
                return (0x8104, null);
        }
    }

    private static byte[] HandleUserData(ServerClock now, byte cpu, List<ServerArea> m, Request r)
    {
        var p = r.Parameters;
        if (p.Length < 8)
        {
            return UserDataError(r.Sequence, 0, 0, 0, 0x8104);
        }
        var group = (byte)(p[5] & 0x0F);
        var (error, data) = UserDataAnswer(now, cpu, m, group, p[6], r.Data);
        return error switch
        {
            0 => UserDataReply(r.Sequence, group, p[6], p[7], data),
            -1 => UserDataReply(r.Sequence, group, p[6], p[7], null),
            _ => UserDataError(r.Sequence, group, p[6], p[7], error),
        };
    }

    private static bool Occurs(string needle, byte[] hay) => hay.AsSpan().IndexOf(Ascii(needle)) >= 0;

    private static bool ControlStarts(byte[] p) =>
        Occurs("P_PROGRAM", p) || !(Occurs("_MODU", p) || Occurs("_GARB", p) || Occurs("_DELE", p));

    private static byte[] Digits5(long n) => Ascii(n.ToString("D5", System.Globalization.CultureInfo.InvariantCulture));

    private static byte[] StartUpload(ServerState s, int sequence, byte[] p)
    {
        if (!(p.Length == 18 && p[0] == 0x1D && p[8] == 9 && p[9] == 0x5F && p[10] == 0x30 && p[17] == 0x41))
        {
            return ErrorReply(sequence, 0x8104);
        }
        if (AsciiInt(p[12..17]) is not { } num)
        {
            return ErrorReply(sequence, 0x8104);
        }
        if (p[11] != 0x41 || Lookup(s.Areas, 0x84, num) is not { } a)
        {
            return ErrorReply(sequence, 0xD209);
        }
        s.Upload = new UploadContext(num, 0);
        return AckData(sequence, [0x1D, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, .. Digits5(36L + a.Data.Length + BlockFooterSize)], []);
    }

    /// <summary>
    /// The footer an uploaded block ends with: Snap7's <c>TS7BlockFooter</c> (src/core/s7_types.h in davenardella/snap7).
    /// </summary>
    private const int BlockFooterSize = 56;

    /// <summary>The 36-byte header of a block with <paramref name="size"/> bytes of MC7 code and the footer.</summary>
    private static byte[]? CompactHeader(long blockNum, int size)
    {
        if (blockNum > 65535 || size > 65535)
        {
            return null;
        }
        return [0, 0, 1, 0, 5, 0x0A, .. Be16(blockNum), .. Be32(36L + size + BlockFooterSize), .. new byte[22], .. Be16(size)];
    }

    private static byte[] Upload(ServerState s, int sequence, byte[] p)
    {
        if (s.Upload is not { } u || !(p.Length == 8 && p[0] == 0x1E && p[7] == 1))
        {
            return ErrorReply(sequence, 0x8104);
        }
        var code = Lookup(s.Areas, 0x84, u.BlockNum)?.Data ?? [];
        byte[] block = [.. code, .. new byte[BlockFooterSize]];
        var header = u.Offset == 0 ? CompactHeader(u.BlockNum, code.Length) : [];
        if (header is null)
        {
            return ErrorReply(sequence, 0x8000);
        }
        var chunk = Take(block, u.Offset, 462 - header.Length);
        var offset = u.Offset + chunk.Length;
        byte[] payload = [.. header, .. chunk];
        s.Upload = u with { Offset = offset };
        return AckData(sequence, [0x1E, offset >= block.Length ? (byte)0 : (byte)1], [.. Be16(payload.Length), 0, 0xFB, .. payload]);
    }

    private static byte[] EndUpload(ServerState s, int sequence, byte[] p)
    {
        if (s.Upload is not { } u || !(p.Length == 8 && p[0] == 0x1F && p[7] == 1))
        {
            return ErrorReply(sequence, 0x8104);
        }
        if (Lookup(s.Areas, 0x84, u.BlockNum) is not { } a)
        {
            return ErrorReply(sequence, 0x8000);
        }
        if (u.Offset < a.Data.Length + BlockFooterSize)
        {
            return ErrorReply(sequence, 0x8104);
        }
        s.Upload = null;
        return AckData(sequence, [0x1F], []);
    }

    private static byte[] RequestDownload(ServerState s, int sequence, byte[] p, byte[] dataSec)
    {
        if (!(p.Length == 32 && p.AsSpan(0, 8).SequenceEqual((byte[])[0x1A, 0, 1, 0, 0, 0, 0, 0])
              && p.AsSpan(8, 3).SequenceEqual((byte[])[0x09, 0x5F, 0x30]) && p.AsSpan(17, 3).SequenceEqual((byte[])[0x50, 0x0D, 0x31])
              && dataSec.Length == 0))
        {
            return ErrorReply(sequence, 0x8104);
        }
        if (AsciiInt(p[12..17]) is not { } num || AsciiInt(p[20..26]) is not { } declared || AsciiInt(p[26..32]) is not { } mc7
            || p[11] != 0x41 || Lookup(s.Areas, 0x84, num) is not { } a || mc7 > declared
            // Bytes that fit the DB are stored as they are; a larger download must be a block whose MC7 code fits.
            || !(declared <= a.Data.Length || (mc7 <= a.Data.Length && declared >= mc7 + 36)))
        {
            return ErrorReply(sequence, 0x8104);
        }
        s.Download = new DownloadContext(num, [], declared, mc7, DownloadPhase.StartAck, sequence);
        return AckData(sequence, [0x1A], []);
    }

    /// <summary>
    /// Whether downloaded bytes are a DB block: a compact header (format 1, language DB) declaring <paramref name="mc7"/>
    /// bytes of MC7 code, which the bytes hold after the header.
    /// </summary>
    private static bool IsBlock(byte[] data, long mc7) =>
        mc7 >= 0 && data.Length >= 36 + mc7 && data[2] == 1 && data[4] == 5 && Val16(data[34], data[35]) == mc7;

    /// <summary>What a download stores at the start of its DB: a block's MC7 code, other bytes as they are.</summary>
    private static byte[] DownloadedBytes(DownloadContext d) => IsBlock(d.Data, d.Mc7) ? d.Data[36..(36 + (int)d.Mc7)] : d.Data;

    private static (byte[], DownloadContext) ServiceRequest(DownloadContext d, byte function)
    {
        var seq = (d.Sequence + 1) % 65536;
        byte[] parameters = [function, 0, 0, 0, 0, 0, 0, 0, 0x09, 0x5F, 0x30, 0x41, .. Digits5(d.BlockNum), 0x50];
        byte[] pdu = [0x32, 0x01, 0x00, 0x00, .. Be16(seq), .. Be16(parameters.Length), .. Be16(0), .. parameters];
        return (pdu, d with { Sequence = seq });
    }

    private static byte[]? DownloadResponse(ServerState s, byte[] pdu)
    {
        var sequence = pdu.Length >= 6 ? Val16(pdu[4], pdu[5]) : 0;
        byte[] Reject()
        {
            s.Download = null;
            return ErrorReply(sequence, 0x8104);
        }
        if (s.Download is not { } d)
        {
            return Reject();
        }
        var pl = Val16(At(pdu, 6), At(pdu, 7));
        var dl = Val16(At(pdu, 8), At(pdu, 9));
        if (pdu.Length < 12 || pdu[0] != 0x32 || pdu[1] != 0x03 || Val16(pdu[4], pdu[5]) != d.Sequence
            || Val16(pdu[10], pdu[11]) != 0 || pdu.Length != 12 + pl + dl)
        {
            return Reject();
        }
        var parameters = pdu[12..(12 + pl)];
        var data = pdu[(12 + pl)..];
        switch (d.Phase)
        {
            case DownloadPhase.Finish:
                {
                    var stored = DownloadedBytes(d);
                    if (parameters is not [0x1C] || data.Length != 0 || Lookup(s.Areas, 0x84, d.BlockNum) is not { } target
                        || d.Data.Length != d.MaxSize || stored.Length > target.Data.Length)
                    {
                        return Reject();
                    }
                    foreach (var a in s.Areas.Where(a => a.Code == 0x84 && a.Index == d.BlockNum))
                    {
                        a.Data = ReplaceAt(a.Data, 0, stored);
                    }
                    s.Download = null;
                    return null;
                }
            case DownloadPhase.Fragment:
                {
                    if (parameters is not [0x1B, var more] || data.Length < 4)
                    {
                        return Reject();
                    }
                    var payload = data[4..];
                    long size = d.Data.Length + payload.Length;
                    if (more > 1 || Val16(data[2], data[3]) != 0xFB || Val16(data[0], data[1]) != payload.Length || payload.Length > 462
                        || size > d.MaxSize || (more == 0) != (size == d.MaxSize) || (payload.Length == 0 && more == 1))
                    {
                        return Reject();
                    }
                    var next = d with { Data = [.. d.Data, .. payload], Phase = more == 0 ? DownloadPhase.Finish : DownloadPhase.Fragment };
                    var (req, after) = ServiceRequest(next, next.Phase == DownloadPhase.Finish ? (byte)0x1C : (byte)0x1B);
                    s.Download = after;
                    return req;
                }
            default:
                return Reject();
        }
    }

    // _process_request for one PDU: the reply, or null for none.
    private static byte[]? Handle(ServerClock now, ServerState s, byte[] pdu)
    {
        if (pdu.Length >= 2 && pdu[1] == 0x03)
        {
            return DownloadResponse(s, pdu);
        }
        if (ParseRequest(pdu) is not { } r)
        {
            return null;
        }
        if (s.Download is not null)
        {
            return ErrorReply(r.Sequence, 0x8104);
        }
        if (r.PduType == 0x07)
        {
            return HandleUserData(now, s.Cpu, s.Areas, r);
        }
        if (r.Parameters.Length == 0)
        {
            return null;
        }
        switch (r.Parameters[0])
        {
            case 0xF0:
                return HandleSetup(r);
            case 0x04:
                return HandleRead(s.Areas, s.Hooks, r);
            case 0x05:
                return HandleWrite(s.Areas, s.Hooks, r);
            case 0x28:
                if (ControlStarts(r.Parameters))
                {
                    s.Cpu = 8;
                }
                return AckData(r.Sequence, [0x28], []);
            case 0x29:
                s.Cpu = 4;
                return AckData(r.Sequence, [0x29], []);
            case 0x1D:
                return StartUpload(s, r.Sequence, r.Parameters);
            case 0x1E:
                return Upload(s, r.Sequence, r.Parameters);
            case 0x1F:
                return EndUpload(s, r.Sequence, r.Parameters);
            case 0x1A:
                return RequestDownload(s, r.Sequence, r.Parameters, r.Data);
            case 0x1B or 0x1C:
                return ErrorReply(r.Sequence, 0x8104);
            default:
                return ErrorReply(r.Sequence, 0x8001);
        }
    }

    /// <summary>
    /// One turn of the server for one client: the S7 PDUs it sends for <paramref name="pdu"/> (its reply, then the first
    /// fragment request right after it acknowledges a download request). Updates <paramref name="state"/>.
    /// </summary>
    public static List<byte[]> Serve(ServerClock now, ServerState state, byte[] pdu)
    {
        var sent = new List<byte[]>();
        if (Handle(now, state, pdu) is { } reply)
        {
            sent.Add(reply);
        }
        if (state.Download is { Phase: DownloadPhase.StartAck } d)
        {
            var (req, after) = ServiceRequest(d with { Phase = DownloadPhase.Fragment }, 0x1B);
            sent.Add(req);
            state.Download = after;
        }
        return sent;
    }
}
