namespace S7.Oracle;

internal static partial class Program
{
    private static partial string Extra(string[] p) => p switch
    {
        ["tag", var strict, var hex] => TagOf(strict, hex),
        ["noderender", var strict, var hex] => NodeRender(strict, hex),
        ["value", var kind, var hex] => ValueOf(kind, hex),
        ["tagvalue", var t, var count, var bit, var hex] => TagValue(t, count, bit, hex),
        ["tagencode", var t, var count, var bit, var current, var values] => TagEncode(t, count, bit, current, values),
        ["dbspec", var hex] => DbSpec(hex),
        ["diagbuf", var hex] => DiagBuf(hex),
        ["szlrecord", var hex] => SzlRecord(hex),
        ["optimize", var g, var m, var pdu, var k, var items] => Optimize(g, m, pdu, k, items),
        ["logo", var hex, var data] => LogoRead(hex, data),
        ["logowrite", var hex, var value, var cur] => LogoWrite(hex, value, cur),
        ["partner", var hex] => PartnerOf(hex),
        ["partnerack", var hex] => PartnerAck(hex),
        ["usend", var hex] => Usend(hex),
        ["bsendrecv", var counter, var frames] => BsendRecv(counter, frames),
        ["ppiframe", var hex] => PpiFrameOf(hex),
        ["ppiread", var hex] => PpiRead(hex),
        ["ppiencode", var kind, var d, var s, var c, var hex] => PpiEncode(kind, d, s, c, hex),
        ["ppiexchange", var st, var lo, var r, var pdu, var stream] => PpiExchange(st, lo, r, pdu, stream),
        ["ppireq", var op, var reference, var area, var start, var arg, var pdu] => PpiRequest(op, reference, area, start, arg, pdu),
        ["dcpidentify", var dst, var src, var xid] => DcpIdentify(dst, src, xid),
        ["dcpresponse", var mac, var xid, var hex] => DcpResponse(mac, xid, hex),
        ["serverjob", var cpu, var clock, var areas, var hex] => ServerJob(cpu, clock, areas, hex),
        ["serversession", var cpu, var clock, var areas, var hex] => ServerSessionOf(cpu, clock, areas, hex),
        _ => "reject",
    };
}
