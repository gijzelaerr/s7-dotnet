// The stress client integration/stress.py runs: HOST PORT SECONDS SEED. It writes and reads back data, reads several
// items at once and asks for CPU information until SECONDS have passed, connects again when the connection is gone, and
// prints what happened as one line of JSON.

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using S7;

const int Db = 2;
const int DbSize = 65536;
const int Longest = 1200;

if (args.Length != 4)
{
    Console.Error.WriteLine("usage: s7-stress HOST PORT SECONDS SEED");
    return 2;
}
var length = TimeSpan.FromSeconds(double.Parse(args[2], CultureInfo.InvariantCulture));
var random = new Random(int.Parse(args[3], CultureInfo.InvariantCulture));
var options = new S7ClientOptions
{
    Port = int.Parse(args[1], CultureInfo.InvariantCulture),
    Timeout = TimeSpan.FromMilliseconds(500),
};
int ok = 0, errors = 0, connects = 0, mismatches = 0, wrongSize = 0, start = 0;
long slowest = 0;
var recovered = false;
var unexpected = new List<string>();
byte[] written = []; // what the last successful write left at start
S7Client? client = null;

void Compare(byte[] got, ReadOnlySpan<byte> want)
{
    if (got.Length != want.Length)
    {
        wrongSize++;
    }
    else if (!want.SequenceEqual(got))
    {
        mismatches++;
    }
}

async Task WriteAndReadAsync(S7Client c)
{
    written = [];
    var data = new byte[1 + random.Next(Longest)];
    random.NextBytes(data);
    start = random.Next(DbSize - data.Length);
    await c.DbWriteAsync(Db, start, data);
    written = data;
    Compare(await c.DbReadAsync(Db, start, data.Length), data);
}

async Task ReadItemsAsync(S7Client c)
{
    if (written.Length < 8)
    {
        await WriteAndReadAsync(c);
        return;
    }
    var items = new S7Item[5];
    for (var i = 0; i < items.Length; i++)
    {
        var size = 1 + random.Next(Math.Min(200, written.Length));
        items[i] = new S7Item(Area.DB, Db, start + random.Next(written.Length - size + 1), size);
    }
    var got = await c.ReadMultiVarsAsync(items);
    if (got.Length != items.Length)
    {
        wrongSize++;
        return;
    }
    for (var i = 0; i < items.Length; i++)
    {
        Compare(got[i], written.AsSpan(items[i].Start - start, items[i].Count));
    }
}

Task InformationAsync(S7Client c) => random.Next(8) switch
{
    0 => c.GetCpuInfoAsync(),
    1 => c.GetCpuStateAsync(),
    2 => c.ListBlocksAsync(),
    3 => c.ListBlocksOfTypeAsync(BlockType.DB),
    4 => c.GetBlockInfoAsync(BlockType.DB, 1),
    5 => c.GetPlcDateTimeAsync(),
    6 => c.FullUploadAsync(BlockType.DB, 1),
    _ => c.ReadSzlAsync(0x001C),
};

var clock = Stopwatch.StartNew();
while (clock.Elapsed < length)
{
    var began = clock.ElapsedMilliseconds;
    try
    {
        if (client is not { Connected: true })
        {
            connects++;
            client = await S7Client.ConnectAsync(args[0], 0, 1, options);
        }
        else
        {
            var choice = random.Next(500);
            await (choice == 0 ? client.DisposeAsync().AsTask()
                : choice < 250 ? WriteAndReadAsync(client)
                : choice < 400 ? ReadItemsAsync(client)
                : InformationAsync(client));
        }
        ok++;
        recovered = true;
    }
    catch (Exception e)
    {
        errors++;
        recovered = false;
        Console.Error.WriteLine($"{e.GetType().Name}: {e.Message}");
        if (e is not S7Exception)
        {
            unexpected.Add(e.ToString());
        }
        await Task.Delay(10);
    }
    slowest = Math.Max(slowest, clock.ElapsedMilliseconds - began);
}
if (client is not null)
{
    await client.DisposeAsync();
}
Console.WriteLine(JsonSerializer.Serialize(new Dictionary<string, object>
{
    ["ok"] = ok,
    ["errors"] = errors,
    ["connects"] = connects,
    ["mismatches"] = mismatches,
    ["wrong_size"] = wrongSize,
    ["unexpected"] = unexpected,
    ["slowest_ms"] = slowest,
    ["recovered"] = recovered,
}));
return 0;
