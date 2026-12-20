using System.Globalization;
using System.Numerics;
using S7.Logo;

namespace S7.Oracle;

internal static partial class Program
{
    private static string KindName(VmKind k) => k switch
    {
        VmKind.Bit => "bit",
        VmKind.Byte => "byte",
        VmKind.Word => "word",
        _ => "dword",
    };

    private static string LogoRead(string hex, string dataHex)
    {
        var data = Bytes(dataHex);
        var a = VmAddress.Parse(Utf8(hex));
        var (offset, size) = a.Access;
        var value = a.Decode(data);
        return Accept(KindName(a.Kind), Str(a.Start), Str(offset), Str(size), Utf8Hex(a.ToString()), value is { } v ? Str(v) : "-");
    }

    private static string LogoWrite(string hex, string value, string curHex)
    {
        var cur = Bytes(curHex);
        if (cur.Length != 1)
        {
            return "reject";
        }
        var a = VmAddress.Parse(Utf8(hex));
        var data = a.Encode(Int(value), cur[0]);
        return data is null ? "reject" : Accept(Str(a.Access.Offset), H(data));
    }
}
