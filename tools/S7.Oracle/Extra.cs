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
        _ => "reject",
    };
}
