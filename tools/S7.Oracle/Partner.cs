using S7.Partner;

namespace S7.Oracle;

internal static partial class Program
{
    private static string PartnerOf(string hex)
    {
        var u = PartnerFrames.DecodeBsend(Bytes(hex));
        return Accept(Str(u.PduRef), Str(u.Sequence), Str(u.DuRef), u.Last ? "1" : "0", Str(u.RId),
            u.BlockLength is { } n ? Str(n) : "-", H(u.Payload));
    }

    private static string PartnerAck(string hex)
    {
        var a = PartnerFrames.DecodeAck(Bytes(hex));
        return Accept(Str(a.PduRef), Str(a.Sequence), Str(a.ErrorCode));
    }

    private static string Usend(string hex)
    {
        var f = PartnerFrames.DecodeUsend(Bytes(hex));
        return Accept(new[] { Str(f.PduRef), Str(f.RId) }.Concat(f.Items.Select(x => HexOrDash(x))));
    }

    private static object Frame(string hex)
    {
        var data = Bytes(hex);
        try
        {
            return PartnerFrames.DecodeBsend(data);
        }
        catch (S7ProtocolException)
        {
            return PartnerFrames.DecodeUsend(data);
        }
    }

    private static string BsendRecv(string counter, string frames)
    {
        var parsed = (frames == "-" ? Array.Empty<string>() : frames.Split(',')).Select(Frame).ToList();
        var receiver = new BsendReceiver(I(counter));
        ReceiveOutcome outcome = new ReceiveOutcome.Incomplete();
        try
        {
            foreach (var f in parsed)
            {
                if (receiver.Feed(f) is { } o)
                {
                    outcome = o;
                    break;
                }
            }
        }
        catch (S7ProtocolException)
        {
            return "accept error";
        }
        var text = outcome switch
        {
            ReceiveOutcome.Block b => "block:" + HexOrDash(b.Data),
            ReceiveOutcome.Usend => "usend",
            _ => "incomplete",
        };
        var acks = receiver.Acks.Count == 0 ? "-" : string.Join(",", receiver.Acks.Select(a => $"{Str(a.PduRef)}.{Str(a.Sequence)}"));
        return Accept(text, acks, Str(receiver.Counter));
    }
}
