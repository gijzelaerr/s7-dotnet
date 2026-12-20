using S7.Server;

namespace S7.Oracle;

internal static partial class Program
{
    private static ServerState? ServerStateOf(string cpu, string areas)
    {
        var list = new List<ServerArea>();
        if (areas != "-")
        {
            foreach (var text in areas.Split(','))
            {
                var parts = text.Split('.');
                if (parts.Length != 4)
                {
                    return null;
                }
                list.Add(new ServerArea((byte)N(parts[0]), N(parts[1]), Bytes(parts[3]), parts[2] == "1"));
            }
        }
        return new ServerState((byte)N(cpu), list);
    }

    private static ServerClock? ServerClockOf(string text)
    {
        var p = text.Split('.');
        if (p.Length != 8)
        {
            return null;
        }
        return new ServerClock(N(p[0]), N(p[1]), N(p[2]), N(p[3]), N(p[4]), N(p[5]), N(p[6]), N(p[7]));
    }

    private static string ShowAreas(ServerState s) => s.Areas.Count == 0
        ? "-"
        : string.Join(",", s.Areas.Select(a => $"{a.Code}.{a.Index}.{(a.ReadOnly ? 1 : 0)}.{HexOrDash(a.Data)}"));

    private static string ServerJob(string cpu, string clock, string areas, string hex)
    {
        if (ServerStateOf(cpu, areas) is not { } s || ServerClockOf(clock) is not { } now)
        {
            return "reject";
        }
        var pdus = hex.Split(',').Select(h => h == "-" ? [] : Bytes(h)).ToList();
        var sent = pdus.Select(pdu =>
        {
            var frames = ServerModel.Serve(now, s, pdu);
            return frames.Count == 0 ? "-" : string.Join("+", frames.Select(f => HexOrDash(f)));
        }).ToList();
        return Accept(string.Join(";", sent), s.Cpu.ToString(System.Globalization.CultureInfo.InvariantCulture), ShowAreas(s));
    }

    private static string ServerSessionOf(string cpu, string clock, string areas, string hex)
    {
        if (ServerStateOf(cpu, areas) is not { } s || ServerClockOf(clock) is not { } now)
        {
            return "reject";
        }
        var output = ServerIso.Session(now, s, Bytes(hex));
        return Accept(HexOrDash(output), s.Cpu.ToString(System.Globalization.CultureInfo.InvariantCulture), ShowAreas(s));
    }
}
