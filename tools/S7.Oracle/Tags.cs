using System.Text;
using S7.Tags;

namespace S7.Oracle;

internal static partial class Program
{
    private static string AreaName(Area a) => a switch
    {
        Area.DB => "DB",
        Area.MK => "MK",
        Area.PE => "PE",
        Area.PA => "PA",
        _ => throw new FormatException("area"),
    };

    private static string Utf8Hex(string s) => H(Encoding.UTF8.GetBytes(s));

    private static string TagOf(string strict, string hex)
    {
        var tag = TagAddress.Parse(Utf8(hex), strict == "1");
        var rendered = TagAddress.RenderPlc4x(tag);
        return Accept(tag.Dialect == TagDialect.NodeS7 ? "nodes7" : "plc4x", AreaName(tag.Area), Str(tag.DbNumber), Str(tag.ByteOffset),
            Str(tag.Bit), Utf8Hex(tag.Datatype), Str(tag.Count), Utf8Hex(rendered));
    }

    private static string NodeRender(string strict, string hex) =>
        Accept(Utf8Hex(TagAddress.RenderNodeS7(TagAddress.Parse(Utf8(hex), strict == "1"))));
}
