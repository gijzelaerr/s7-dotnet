using System.Globalization;
using System.Text;
using S7.Util;

namespace S7.Oracle;

internal static partial class Program
{
    private static string TextHex(string s) => s.Length == 0 ? "-" : H(Encoding.UTF8.GetBytes(s));

    private static string DbSpec(string hex)
    {
        var fields = DbSpecification.Parse(Utf8(hex)).Select(e =>
        {
            var o = e.RowOffset();
            var offset = o is not { } v ? "-"
                : v.Bit is { } bit ? $"{v.Byte.ToString(CultureInfo.InvariantCulture)}.{bit.ToString(CultureInfo.InvariantCulture)}"
                : v.Byte.ToString(CultureInfo.InvariantCulture);
            return $"{TextHex(e.Name)}:{TextHex(e.Index)}:{TextHex(e.Type)}:{offset}";
        });
        return Accept(fields);
    }

    private static string DiagBuf(string hex)
    {
        var d = Bytes(hex);
        if (d.Length < 4)
        {
            return "reject";
        }
        var szl = new Szl(0x00A0, 0, d[0] << 8 | d[1], d[2] << 8 | d[3], d[4..]);
        return Accept(SzlRecords.ParseDiagnosticBuffer(szl).Select(e => $"{Str(e.EventId)}:{H(e.Info)}:{H(e.Timestamp)}"));
    }

    private static string SzlRecord(string hex)
    {
        var d = Bytes(hex);
        var c = SzlRecords.CpuInfo(d);
        var state = SzlRecords.CpuState(d) switch
        {
            null => "raise",
            CpuStatus.Run => "run",
            CpuStatus.Stop => "stop",
            _ => "unknown",
        };
        var cp = SzlRecords.CpInfo(d);
        var o = SzlRecords.OrderCode(d);
        var p = SzlRecords.Protection(d);
        return Accept(string.Join(":", new[] { c.ModuleTypeName, c.SerialNumber, c.AsName, c.Copyright, c.ModuleName }.Select(b => HexOrDash(b))),
            state, $"{Str(cp.MaxPduLength)}:{Str(cp.MaxConnections)}:{Str(cp.MaxMpiRate)}:{Str(cp.MaxBusRate)}",
            $"{HexOrDash(o.Code)}:{Str(o.V1)}:{Str(o.V2)}:{Str(o.V3)}",
            $"{Str(p.SchSchal)}:{Str(p.SchPar)}:{Str(p.SchRel)}:{Str(p.BartSch)}:{Str(p.AnlSch)}");
    }

    private static string Optimize(string g, string m, string pdu, string k, string items)
    {
        var specs = items == "-" ? Array.Empty<string>() : items.Split(',');
        var parsed = specs.Select((spec, n) =>
        {
            var f = spec.Split('.');
            if (f.Length != 5)
            {
                throw new FormatException("item");
            }
            return new ReadItem(I(f[0]), I(f[1]), I(f[2]), I(f[3]), I(f[4]), n);
        }).ToList();
        var packets = ReadOptimizer.Plan(parsed, I(g), I(m), I(pdu), I(k));
        return Accept(packets.Select(p => string.Join("/", p.Blocks.Select(b =>
            $"{Str(b.Area)}.{Str(b.DbNumber)}.{Str(b.StartOffset)}.{Str(b.ByteLength)}." + string.Join("+", b.Items.Select(i => Str(i.Index)))))));
    }
}
