using S7.Values;
using Xunit;

namespace S7.Tests;

/// <summary>
/// Tests against python-snap7's server emulator, which integration/run.py starts and names in S7_EMULATOR
/// (host:port). Without it they pass without doing anything.
/// </summary>
[Trait("Category", "Emulator")]
public class PythonEmulatorTests : ClientTests
{
    protected override async Task<S7Client?> ConnectAsync()
    {
        var address = Environment.GetEnvironmentVariable("S7_EMULATOR");
        if (string.IsNullOrEmpty(address))
        {
            return null;
        }
        var colon = address.LastIndexOf(':');
        return await S7Client.ConnectAsync(address[..colon], 0, 1, new S7ClientOptions { Port = int.Parse(address[(colon + 1)..]) });
    }
}

/// <summary>The areas integration/emulator.py registers, served by this library's own server.</summary>
public sealed class ServerFixture : IDisposable
{
    public ServerFixture()
    {
        Server.RegisterArea(Area.DB, 1, Enumerable.Range(0, 1024).Select(i => (byte)i).ToArray());
        Server.RegisterArea(Area.DB, 2, new byte[65536]);
        Server.RegisterArea(Area.DB, 3, new byte[100]);
        foreach (var area in new[] { Area.PE, Area.PA, Area.MK, Area.TM, Area.CT })
        {
            Server.RegisterArea(area, 0, new byte[100]);
        }
        Server.Start(0);
    }

    public S7.Server.S7Server Server { get; } = new();

    public void Dispose() => Server.Dispose();
}

/// <summary>The same tests against this library's own server.</summary>
public class OwnServerTests(ServerFixture fixture) : ClientTests, IClassFixture<ServerFixture>
{
    protected override async Task<S7Client?> ConnectAsync() =>
        await S7Client.ConnectAsync("127.0.0.1", 0, 1, new S7ClientOptions { Port = fixture.Server.Port });
}

/// <summary>
/// Client tests against an emulator whose DB1 holds bytes(range(256)) * 4, DB2 64 KiB of zeros, and DB3 and every other
/// area 100 bytes.
/// </summary>
public abstract class ClientTests
{
    protected abstract Task<S7Client?> ConnectAsync();

    [Fact]
    public async Task ConnectNegotiatesAPdu()
    {
        await using var c = await ConnectAsync();
        if (c is null)
        {
            return;
        }
        Assert.True(c.PduLength >= 240);
        Assert.True(c.Connected);
    }

    [Fact]
    public async Task DbReadAndWrite()
    {
        await using var c = await ConnectAsync();
        if (c is null)
        {
            return;
        }
        Assert.Equal(new byte[] { 10, 11, 12, 13, 14, 15 }, await c.DbReadAsync(1, 10, 6));
        await c.DbWriteAsync(3, 4, [1, 2, 3]);
        Assert.Equal(new byte[] { 0, 1, 2, 3, 0 }, await c.DbReadAsync(3, 3, 5));
        // The blocking forms.
        c.DbWrite(3, 10, [7]);
        Assert.Equal(new byte[] { 7 }, c.DbRead(3, 10, 1));
    }

    [Fact]
    public async Task LargeRangesAreChunked()
    {
        await using var c = await ConnectAsync();
        if (c is null)
        {
            return;
        }
        var data = Enumerable.Range(0, 5000).Select(i => (byte)(i * 7)).ToArray();
        await c.DbWriteAsync(2, 1000, data);
        Assert.Equal(data, await c.DbReadAsync(2, 1000, data.Length));
        var whole = await c.DbReadAsync(1, 0, 1024);
        Assert.Equal(Enumerable.Range(0, 1024).Select(i => (byte)i).ToArray(), whole);
    }

    [Fact]
    public async Task TypedDbAccess()
    {
        await using var c = await ConnectAsync();
        if (c is null)
        {
            return;
        }
        // DB1 holds bytes(range(256)): 0x10 0x11 0x12 0x13 at 16.
        Assert.Equal(0x1011, await c.DbReadWordAsync(1, 16));
        Assert.Equal(0x10111213u, await c.DbReadDWordAsync(1, 16));
        Assert.Equal(-257, await c.DbReadIntAsync(1, 0xFE));
        Assert.True(await c.DbReadBoolAsync(1, 3, 0));
        Assert.False(await c.DbReadBoolAsync(1, 3, 2));

        await c.DbWriteByteAsync(2, 5000, 0xAB);
        Assert.Equal(0xAB, await c.DbReadByteAsync(2, 5000));
        await c.DbWriteBoolAsync(2, 5000, 2, true);
        await c.DbWriteBoolAsync(2, 5000, 0, false);
        Assert.Equal(0xAE, await c.DbReadByteAsync(2, 5000));
        await c.DbWriteIntAsync(2, 5002, -2);
        Assert.Equal(new byte[] { 0xFF, 0xFE }, await c.DbReadAsync(2, 5002, 2));
        Assert.Equal(-2, await c.DbReadIntAsync(2, 5002));
        Assert.Equal(0xFFFE, await c.DbReadUIntAsync(2, 5002));
        await c.DbWriteUIntAsync(2, 5004, 65535);
        Assert.Equal(65535, await c.DbReadWordAsync(2, 5004));
        await c.DbWriteDIntAsync(2, 5008, int.MinValue);
        Assert.Equal(int.MinValue, await c.DbReadDIntAsync(2, 5008));
        Assert.Equal(0x80000000u, await c.DbReadUDIntAsync(2, 5008));
        await c.DbWriteDWordAsync(2, 5012, 0xDEADBEEF);
        Assert.Equal(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, await c.DbReadAsync(2, 5012, 4));
        await c.DbWriteRealAsync(2, 5016, 3.14159274f);
        Assert.Equal(new byte[] { 0x40, 0x49, 0x0F, 0xDB }, await c.DbReadAsync(2, 5016, 4));
        Assert.Equal(3.14159274f, await c.DbReadRealAsync(2, 5016));
        await c.DbWriteLRealAsync(2, 5020, -1.5);
        Assert.Equal(-1.5, await c.DbReadLRealAsync(2, 5020));

        await c.DbWriteStringAsync(2, 5100, "héllo", 10);
        Assert.Equal(new byte[] { 10, 5, (byte)'h', 0xE9, (byte)'l', (byte)'l', (byte)'o', 32, 32, 32, 32, 32 },
            await c.DbReadAsync(2, 5100, 12));
        Assert.Equal("héllo", await c.DbReadStringAsync(2, 5100));
        await c.DbWriteWStringAsync(2, 5200, "ΩK", 4);
        Assert.Equal(new byte[] { 0, 4, 0, 2, 0x03, 0xA9, 0, (byte)'K', 0, 0, 0, 0 }, await c.DbReadAsync(2, 5200, 12));
        Assert.Equal("ΩK", await c.DbReadWStringAsync(2, 5200));

        Assert.Equal(-2, c.DbReadInt(2, 5002));
        c.DbWriteBool(2, 5000, 7, true);
        Assert.True(c.DbReadBool(2, 5000, 7));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => c.DbReadBoolAsync(2, 5000, 8));
        await Assert.ThrowsAsync<ArgumentException>(() => c.DbWriteStringAsync(2, 5100, "too long", 3));
    }

    [Fact]
    public async Task ForcingTheProcessImage()
    {
        await using var c = await ConnectAsync();
        if (c is null)
        {
            return;
        }
        await c.AbWriteAsync(20, [0x00]);
        await c.ForceBitAsync(Area.PA, 20, 3, true);
        await c.ForceBitAsync(Area.PA, 20, 0, true);
        Assert.Equal(new byte[] { 0x09 }, await c.AbReadAsync(20, 1));
        await c.CancelForceAsync(Area.PA, 20, 3);
        Assert.Equal(new byte[] { 0x01 }, await c.AbReadAsync(20, 1));
        c.ForceBit(Area.PE, 20, 7, true);
        Assert.Equal(new byte[] { 0x80 }, await c.EbReadAsync(20, 1));
        await Assert.ThrowsAsync<ArgumentException>(() => c.ForceBitAsync(Area.DB, 0, 0, true));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => c.ForceBitAsync(Area.PA, 0, 8, true));
        // Neither emulator serves SZL 0x0025, like an S7-1200/1500: the refusal is an error, and the connection stays
        // usable.
        await Assert.ThrowsAsync<S7ProtocolException>(() => c.ReadProcessImagePartitionsAsync());
        Assert.Equal(new byte[] { 0x01 }, await c.AbReadAsync(20, 1));
    }

    [Fact]
    public async Task EveryAreaReadsBackWhatWasWritten()
    {
        await using var c = await ConnectAsync();
        if (c is null)
        {
            return;
        }
        await c.MbWriteAsync(4, [9, 8, 7]);
        Assert.Equal(new byte[] { 9, 8, 7 }, await c.MbReadAsync(4, 3));
        await c.EbWriteAsync(4, [1, 2]);
        Assert.Equal(new byte[] { 1, 2 }, await c.EbReadAsync(4, 2));
        await c.AbWriteAsync(4, [3, 4]);
        Assert.Equal(new byte[] { 3, 4 }, await c.AbReadAsync(4, 2));
        await c.TmWriteAsync(4, [0, 5, 0, 6]);
        Assert.Equal(new byte[] { 0, 5, 0, 6 }, await c.TmReadAsync(4, 2));
        await c.CtWriteAsync(4, [0x12, 0x34]);
        Assert.Equal(new byte[] { 0x12, 0x34 }, await c.CtReadAsync(4, 1));
    }

    [Fact]
    public async Task MultiItemRequests()
    {
        await using var c = await ConnectAsync();
        if (c is null)
        {
            return;
        }
        var written = await c.WriteItemsAsync([new S7WriteItem(Area.DB, 3, 20, [0xAA]), new S7WriteItem(Area.MK, 0, 50, [0xBB, 0xCC])]);
        Assert.All(written, r => Assert.True(r.Ok));
        var read = await c.ReadItemsAsync([
            new S7Item(Area.DB, 3, 20, 1), new S7Item(Area.MK, 0, 50, 2), new S7Item(Area.DB, 1, 100, 3), new S7Item(Area.DB, 999, 0, 2),
        ]);
        Assert.Equal(new byte[] { 0xAA }, read[0].Data);
        Assert.Equal(new byte[] { 0xBB, 0xCC }, read[1].Data);
        Assert.Equal(new byte[] { 100, 101, 102 }, read[2].Data);
        Assert.False(read[3].Ok);

        var many = Enumerable.Range(0, 45).Select(i => new S7Item(Area.DB, 1, i * 9, 2)).ToList();
        many.Add(new S7Item(Area.TM, 0, 4, 2));
        var values = await c.ReadMultiVarsAsync(many);
        for (var i = 0; i < 45; i++)
        {
            Assert.Equal(new[] { (byte)(i * 9), (byte)(i * 9 + 1) }, values[i]);
        }
        Assert.Equal(4, values[45].Length);
        await c.WriteMultiVarsAsync([new S7WriteItem(Area.DB, 3, 30, [1, 2]), new S7WriteItem(Area.DB, 3, 40, [3])]);
        Assert.Equal(new byte[] { 1, 2 }, await c.DbReadAsync(3, 30, 2));
    }

    [Fact]
    public async Task Tags()
    {
        await using var c = await ConnectAsync();
        if (c is null)
        {
            return;
        }
        await c.WriteTagAsync("DB3.DBW60:INT", [new TagScalar.Int(-1234)]);
        Assert.Equal(new TagScalar.Int(-1234), (await c.ReadTagAsync("DB3.DBW60:INT"))[0]);
        await c.WriteTagAsync("DB3.DBX62.3:BOOL", [new TagScalar.Bool(true)]);
        var tags = await c.ReadTagsAsync([S7.Tags.TagAddress.Parse("DB3.DBX62.3:BOOL"), S7.Tags.TagAddress.Parse("DB1.DBB5:BYTE")]);
        Assert.Equal(new TagScalar.Bool(true), tags[0][0]);
        Assert.Equal(5, (int)((TagScalar.Nat)tags[1][0]).Value);
    }

    [Fact]
    public async Task ARefusedReadKeepsTheConnection()
    {
        await using var c = await ConnectAsync();
        if (c is null)
        {
            return;
        }
        await Assert.ThrowsAsync<S7ProtocolException>(() => c.DbReadAsync(999, 0, 4));
        Assert.Single(await c.DbReadAsync(1, 0, 1));
    }

    [Fact]
    public async Task SystemStatusLists()
    {
        await using var c = await ConnectAsync();
        if (c is null)
        {
            return;
        }
        var ids = await c.ReadSzlListAsync();
        Assert.Equal(7, ids.Length);
        Assert.Contains(0x00A0, ids);
        var diagnostic = await c.ReadSzlAsync(0x00A0);
        Assert.Equal(1, diagnostic.RecordCount);
        Assert.Equal(0x4302, diagnostic.Data[0] << 8 | diagnostic.Data[1]);
        Assert.True((await c.ReadSzlAsync(0x0424)).RecordCount >= 1);
        Assert.NotEmpty((await c.GetCpuInfoAsync()).ModuleTypeName);
        Assert.NotEmpty((await c.GetOrderCodeAsync()).Code);
        Assert.Equal(480, (await c.GetCpInfoAsync()).MaxPduLength);
        await c.GetProtectionAsync();
        await c.GetCpuStateAsync();
    }

    [Fact]
    public async Task Clock()
    {
        await using var c = await ConnectAsync();
        if (c is null)
        {
            return;
        }
        var now = await c.GetPlcDateTimeAsync();
        Assert.InRange(now.Year, 2000, 2099);
        await c.SetPlcDateTimeAsync(new DateTime(2024, 2, 29, 13, 14, 15, 160));
        await c.SetPlcSystemDateTimeAsync();
    }

    [Fact]
    public async Task Blocks()
    {
        await using var c = await ConnectAsync();
        if (c is null)
        {
            return;
        }
        Assert.True((await c.ListBlocksAsync()).DB >= 3);
        Assert.Contains(await c.ListBlocksOfTypeAsync(BlockType.DB), e => e.Number == 1);
        Assert.Equal(1, (await c.GetBlockInfoAsync(BlockType.DB, 1)).Number);
    }

    [Fact]
    public async Task UploadAndDownload()
    {
        await using var c = await ConnectAsync();
        if (c is null)
        {
            return;
        }
        // Snap7's block layout: 36-byte header, the MC7 code, a 56-byte footer.
        var full = await c.FullUploadAsync(BlockType.DB, 1);
        Assert.Equal(36 + 1024 + 56, full.Length);
        Assert.Equal(Enumerable.Range(0, 1024).Select(i => (byte)i).ToArray(), await c.UploadAsync(1));
        // The uploaded block downloads back into a DB of its MC7 size: only the MC7 code is stored.
        var after = await c.DbReadAsync(2, 1024, 8);
        await c.DownloadAsync(full, 2);
        Assert.Equal(full[36..(36 + 1024)], await c.DbReadAsync(2, 0, 1024));
        Assert.Equal(after, await c.DbReadAsync(2, 1024, 8));
        var block = Enumerable.Range(0, 100).Select(i => (byte)(200 - i)).ToArray();
        await c.DownloadAsync(block, 2);
        Assert.Equal(block, await c.DbReadAsync(2, 0, 100));
    }

    [Fact]
    public async Task ControlAndPassword()
    {
        await using var c = await ConnectAsync();
        if (c is null)
        {
            return;
        }
        await c.PlcStopAsync();
        Assert.Equal(CpuStatus.Stop, await c.GetCpuStateAsync());
        await c.PlcHotStartAsync();
        Assert.Equal(CpuStatus.Run, await c.GetCpuStateAsync());
        await c.PlcColdStartAsync();
        await c.CompressAsync();
        await c.CopyRamToRomAsync();
        await c.SetSessionPasswordAsync("secret");
        await c.ClearSessionPasswordAsync();
    }
}
