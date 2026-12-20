using S7.Ppi;

namespace S7.Oracle;

internal static partial class Program
{
    private static string[] PpiFields(PpiFrame f) => f switch
    {
        PpiFrame.Sc => new[] { "sc", "-", "-", "-", "-" },
        PpiFrame.Sd1 x => new[] { "sd1", Str(x.Destination), Str(x.Source), Str(x.Control), "-" },
        PpiFrame.Sd2 x => new[] { "sd2", Str(x.Destination), Str(x.Source), Str(x.Control), HexOrDash(x.Payload) },
        PpiFrame.Sd3 x => new[] { "sd3", Str(x.Destination), Str(x.Source), Str(x.Control), HexOrDash(x.Payload) },
        _ => throw new FormatException("frame"),
    };

    private static string PpiFrameOf(string hex) => Accept(PpiFields(PpiCodec.Decode(Bytes(hex))));

    private static string PpiRead(string hex)
    {
        var port = new StreamPort(Bytes(hex));
        var (frame, error) = PpiLink.ReadFrame(port);
        return frame is not null
            ? Accept(PpiFields(frame).Append(HexOrDash(port.Remaining)))
            : Accept("error", error == PpiReadError.Timeout ? "timeout" : "protocol", HexOrDash(port.Remaining));
    }

    private static string PpiEncode(string kind, string dst, string src, string ctl, string hex)
    {
        var data = Bytes(hex);
        int d = I(dst), s = I(src), c = I(ctl);
        var bytes = kind switch
        {
            "sd1" => PpiCodec.EncodeSd1(d, s, c),
            "sd2" => PpiCodec.EncodeSd2(d, s, c, data),
            "sd3" => PpiCodec.EncodeSd3(d, s, c, data),
            _ => throw new FormatException("kind"),
        };
        return Accept(HexOrDash(bytes));
    }

    private static string PpiExchange(string station, string local, string retries, string pduHex, string streamHex)
    {
        var link = new PpiLink(I(station), I(local), I(retries));
        var pdu = Bytes(pduHex);
        var port = new StreamPort(Bytes(streamHex));
        var result = link.Exchange(port, pdu);
        var writes = port.Writes.Count == 0 ? "-" : string.Join(",", port.Writes.Select(w => HexOrDash(w)));
        var res = result.Error switch
        {
            null => "ok:" + HexOrDash(result.Payload!),
            PpiExchangeError.Connection => "connection",
            PpiExchangeError.Protocol => "protocol",
            _ => "value",
        };
        return Accept(writes, res, HexOrDash(port.Remaining));
    }

    private static string PpiRequest(string op, string reference, string area, string start, string arg, string pdu)
    {
        var a = area switch
        {
            "s" => PpiArea.S,
            "sm" => PpiArea.SM,
            "ai" => PpiArea.AI,
            "aq" => PpiArea.AQ,
            "i" => PpiArea.I,
            "q" => PpiArea.Q,
            "m" => PpiArea.M,
            "v" => PpiArea.V,
            "c" => PpiArea.C,
            "t" => PpiArea.T,
            _ => throw new FormatException("area"),
        };
        var bytes = op switch
        {
            "read" => PpiRequests.Read(I(reference), a, N(start), N(arg), I(pdu)),
            "write" => PpiRequests.Write(I(reference), a, N(start), Bytes(arg), I(pdu)),
            _ => throw new FormatException("op"),
        };
        return Accept(HexOrDash(bytes));
    }
}
