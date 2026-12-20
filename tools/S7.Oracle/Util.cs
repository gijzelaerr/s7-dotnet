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
}
