// Decoder oracle for the s7-lean conformance corpus (conformance/v1/decode.json).
// Reads one request per line on stdin and writes one answer per line, as s7-lean's DecodeMain.lean does.
using System.Globalization;
using System.Text;
using S7;

namespace S7.Oracle;

internal static partial class Program
{
    private static int Main()
    {
        Console.InputEncoding = new UTF8Encoding(false);
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = false, NewLine = "\n" };
        string? line;
        while ((line = Console.In.ReadLine()) != null)
        {
            string answer;
            try
            {
                answer = Run(line.Trim());
            }
            catch (Exception e) when (e is S7Exception or ArgumentException or FormatException or OverflowException
                or InvalidOperationException or IndexOutOfRangeException or KeyNotFoundException)
            {
                answer = "reject";
            }
            stdout.WriteLine(answer);
        }
        stdout.Flush();
        return 0;
    }

    internal static string Accept(params string[] fields) =>
        fields.Length == 0 ? "accept" : "accept " + string.Join(" ", fields);

    internal static string Accept(IEnumerable<string> fields) => Accept(fields.ToArray());

    internal static string H(ReadOnlySpan<byte> data) => Hex.Of(data);

    internal static string HexOrDash(ReadOnlySpan<byte> data) => data.Length == 0 ? "-" : Hex.Of(data);

    internal static byte[] Bytes(string text) => Hex.Parse(text) ?? throw new FormatException("not hex");

    internal static long N(string text)
    {
        if (text.Length == 0 || !text.All(char.IsAsciiDigit))
        {
            throw new FormatException("not a natural number");
        }
        return long.Parse(text, CultureInfo.InvariantCulture);
    }

    internal static int I(string text) => checked((int)N(text));

    internal static string Utf8(string hex)
    {
        var bytes = Bytes(hex);
        return new UTF8Encoding(false, true).GetString(bytes);
    }

    internal static string Str(long v) => v.ToString(CultureInfo.InvariantCulture);

    internal static BlockType Block(string code) => S7Pdu.BlockTypeOf(I(code)) ?? throw new FormatException("block type");

    private static string Run(string line)
    {
        var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (p.Length == 0)
        {
            return "reject";
        }
        return p[0] switch
        {
            "enc" => Encode(p[1..]),
            "userdata" when p.Length == 5 => UserData(p),
            "upload" when p.Length == 3 => Upload(p),
            "read" when p.Length == 4 => Read(p),
            "blockcounts" when p.Length == 2 => BlockCountsOf(p[1]),
            "blocklist" when p.Length == 2 => Accept(S7Pdu.DecodeBlockEntries(Bytes(p[1])).Select(e => Str(e.Number))),
            "blockinfo" when p.Length == 2 => BlockInfoOf(p[1]),
            "clock" when p.Length == 2 => ClockOf(p[1]),
            "dlreq" when p.Length == 5 => DownloadRequest(p),
            "startupresp" when p.Length == 3 => StartUpload(p),
            "endupresp" when p.Length == 3 => EndUpload(p),
            "ctrlresp" when p.Length == 4 => Control(p),
            "routedtsap" when p.Length == 2 => RoutedTsap(p[1]),
            _ => Extra(p),
        };
    }

    private static string UserData(string[] p)
    {
        var r = S7Pdu.DecodeUserDataResponse((ushort)N(p[1]), (byte)N(p[2]), (byte)N(p[3]), Bytes(p[4]));
        return Accept(Str(r.Sequence), r.HasMoreData ? "1" : "0", H(r.Payload));
    }

    private static string Upload(string[] p)
    {
        var f = S7Pdu.DecodeUploadFragment((ushort)N(p[1]), S7Pdu.DecodeResponse(Bytes(p[2])));
        return Accept(f.IsLast ? "1" : "0", H(f.Data));
    }

    private static string Read(string[] p)
    {
        var reference = (ushort)N(p[1]);
        var size = I(p[2]);
        return Accept(H(S7Pdu.DecodeAreaRead(reference, Area.DB, size, S7Pdu.DecodeResponse(Bytes(p[3])))));
    }

    private static string BlockCountsOf(string hex)
    {
        var c = S7Pdu.DecodeBlockCounts(Bytes(hex));
        return Accept(Str(c.OB), Str(c.FB), Str(c.FC), Str(c.SFB), Str(c.SFC), Str(c.DB), Str(c.SDB));
    }

    private static string BlockInfoOf(string hex)
    {
        var i = S7Pdu.DecodeBlockInfo(Bytes(hex));
        return Accept(Str(i.Number), Str(i.Mc7Size), Str(i.LoadSize), Str(i.LocalDataSize), Str(i.SbbSize), Str(i.Checksum),
            Str(i.Version), Str(i.Flags), Str(i.Language));
    }

    private static string ClockOf(string hex)
    {
        var t = S7Pdu.DecodePlcDateTime(Bytes(hex));
        return Accept(Str(t.Year), Str(t.Month), Str(t.Day), Str(t.Hour), Str(t.Minute), Str(t.Second), Str(t.Millisecond),
            Str(t.Weekday));
    }

    private static string DownloadRequest(string[] p)
    {
        var function = (byte)N(p[1]);
        var type = S7Pdu.BlockTypeOf((byte)N(p[2])) ?? throw new FormatException("block type");
        var number = I(p[3]);
        S7Pdu.ValidateDownloadServiceRequest(S7Pdu.DecodeJob(Bytes(p[4])), function, type, number);
        return Accept();
    }

    private static string StartUpload(string[] p)
    {
        var s = S7Pdu.DecodeStartUpload((ushort)N(p[1]), S7Pdu.DecodeResponse(Bytes(p[2])));
        return Accept(Str(s.UploadId), s.LoadSize is { } size ? Str(size) : "-");
    }

    private static string EndUpload(string[] p)
    {
        S7Pdu.DecodeEndUpload((ushort)N(p[1]), S7Pdu.DecodeResponse(Bytes(p[2])));
        return Accept();
    }

    private static string Control(string[] p)
    {
        S7Pdu.DecodePlcControl((ushort)N(p[1]), (byte)N(p[2]), S7Pdu.DecodeResponse(Bytes(p[3])));
        return Accept();
    }

    private static string RoutedTsap(string hex)
    {
        var t = Routing.DecodeCalledTsap(Bytes(hex));
        return t is null ? "reject" : Accept(Str(t.SubnetFirst), Str(t.SubnetSecond), H(t.Address), Str(t.Tsap));
    }

    private static string Encode(string[] a)
    {
        ushort R(int i) => (ushort)N(a[i]);
        byte[] pdu = a switch
        {
            ["readclock", _] => S7Pdu.EncodeReadClock(R(1)),
            ["listblocks", _] => S7Pdu.EncodeListBlocks(R(1)),
            ["listblocksoftype", _, var t] => S7Pdu.EncodeListBlocksOfType(R(1), Block(t)),
            ["blockinfo", _, var t, var n] => S7Pdu.EncodeGetBlockInfo(R(1), Block(t), I(n)),
            ["szl", _, var id, var index] => S7Pdu.EncodeReadSzl(R(1), (ushort)N(id), (ushort)N(index)),
            ["szlnext", _, var s] => S7Pdu.EncodeReadSzlContinuation(R(1), (byte)N(s)),
            ["download", _, var t, var n, var load, var mc7] => S7Pdu.EncodeRequestDownload(R(1), Block(t), I(n), N(load), N(mc7)),
            ["dlfrag", _, var last, var hex] => S7Pdu.EncodeDownloadFragmentResponse(R(1), N(last) != 0, Bytes(hex)),
            ["startupload", _, var t, var n] => S7Pdu.EncodeStartUpload(R(1), Block(t), I(n)),
            ["upload", _, var id] => S7Pdu.EncodeUpload(R(1), (byte)N(id)),
            ["endupload", _, var id] => S7Pdu.EncodeEndUpload(R(1), (byte)N(id)),
            ["compress", _] => S7Pdu.EncodeCompress(R(1)),
            ["copyramrom", _] => S7Pdu.EncodeCopyRamToRom(R(1)),
            ["plcstop", _] => S7Pdu.EncodePlcStop(R(1)),
            ["plchot", _] => S7Pdu.EncodePlcHotStart(R(1)),
            ["plccold", _] => S7Pdu.EncodePlcColdStart(R(1)),
            ["dlended", _] => S7Pdu.EncodeDownloadEndedResponse(R(1)),
            ["insert", _, var t, var n] => S7Pdu.EncodeInsertBlock(R(1), Block(t), I(n)),
            ["dbread", _, var db, var start, var size] => S7Pdu.EncodeDbRead(R(1), (ushort)N(db), I(start), I(size)),
            ["routedcr", _, var local, var s1, var s2, var address, var tsap, var exponent] =>
                RoutedCr(R(1), I(local), I(s1), I(s2), Bytes(address), I(tsap), (byte)N(exponent)),
            _ => throw new FormatException("unknown encoder"),
        };
        return Accept(H(pdu));
    }

    private static byte[] RoutedCr(int reference, int local, int s1, int s2, byte[] address, int tsap, byte exponent)
    {
        var target = new RoutingTarget(s1, s2, address, tsap);
        if (!target.IsValid)
        {
            throw new FormatException("invalid target");
        }
        return Routing.EncodeRoutedConnectionRequest(reference, local, target, exponent);
    }

    private static partial string Extra(string[] p);
}
