using S7.Discovery;

namespace S7.Oracle;

internal static partial class Program
{
    private static string DcpIdentify(string dstHex, string srcHex, string xid)
    {
        var x = N(xid);
        if (x >= 1L << 32)
        {
            return "reject";
        }
        return Accept(HexOrDash(Dcp.EncodeIdentifyRequest(Bytes(dstHex), Bytes(srcHex), (uint)x)));
    }

    private static string DcpResponse(string macHex, string xid, string hex)
    {
        var x = N(xid);
        var f = Dcp.ResponseFor(Bytes(macHex), x >= 1L << 32 ? uint.MaxValue : (uint)x, Bytes(hex));
        if (x >= 1L << 32 && f is not null)
        {
            f = null;
        }
        if (f is null)
        {
            return "accept ignored";
        }
        var d = Dcp.DeviceOf(f);
        return Accept(new[] { "device" }.Concat(new[] { d.NameBytes, d.IpBytes, d.NetmaskBytes, d.GatewayBytes, d.FamilyBytes, d.Mac }
            .Select(b => HexOrDash(b))));
    }
}
