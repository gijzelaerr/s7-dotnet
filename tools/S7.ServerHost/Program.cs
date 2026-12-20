// Runs this library's S7 server with the areas of integration/emulator.py on a free localhost port: prints
// "PORT <n>" and serves until standard input closes. integration/python_client.py drives python-snap7's client
// against it.
using S7;
using S7.Server;

await using var server = new S7Server();
server.RegisterArea(Area.DB, 1, Enumerable.Range(0, 1024).Select(i => (byte)i).ToArray());
server.RegisterArea(Area.DB, 2, new byte[65536]);
server.RegisterArea(Area.DB, 3, new byte[100]);
foreach (var area in new[] { Area.PE, Area.PA, Area.MK, Area.TM, Area.CT })
{
    server.RegisterArea(area, 0, new byte[100]);
}
server.Start(args.Length > 0 ? int.Parse(args[0], System.Globalization.CultureInfo.InvariantCulture) : 0);
Console.Out.WriteLine($"PORT {server.Port}");
Console.Out.Flush();
await Console.In.ReadToEndAsync();
