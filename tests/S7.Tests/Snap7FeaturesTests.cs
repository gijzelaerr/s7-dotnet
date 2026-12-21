using System.Net;
using System.Net.Sockets;
using System.Text;
using S7;
using S7.Server;
using Xunit;

namespace S7.Tests;

/// <summary>
/// What native Snap7 offers beyond python-snap7's synchronous calls: the execution time, offline block info, and the
/// server's events, masks, area locks and read/write callback. (The client is asynchronous already.)
/// </summary>
public class Snap7FeaturesTests
{
    private static byte[] PgBlock(int mc7)
    {
        var n = 36 + mc7 + 56;
        var b = new byte[n];
        new byte[] { 0x70, 0x70, 0x01, 0x01, 0x05, 0x0A, 0x00, 0x07 }.CopyTo(b, 0);
        b[8] = (byte)(n >> 24);
        b[9] = (byte)(n >> 16);
        b[10] = (byte)(n >> 8);
        b[11] = (byte)n;
        new byte[] { 1, 2, 3, 4, 0x22, 0x2D }.CopyTo(b, 16);
        b[26] = 0x22;
        b[27] = 0x2E;
        b[29] = 20;
        b[33] = 8;
        b[35] = (byte)mc7;
        var f = n - 56;
        Encoding.ASCII.GetBytes("AUTHOR  ").CopyTo(b, f + 20);
        Encoding.ASCII.GetBytes("FAM").CopyTo(b, f + 28);
        Encoding.ASCII.GetBytes("MYDB    ").CopyTo(b, f + 36);
        return b;
    }

    [Fact]
    public void PgBlockInfo()
    {
        var b = PgBlock(4);
        var info = S7Pdu.DecodePgBlockInfo(b);
        Assert.Equal((0x0A, 0x0A, 1, 5, 7, 96u, 20, 8, 4), (info.BlockType, info.SubBlockType, info.Flags, info.Language,
            info.Number, info.LoadSize, info.SbbSize, info.LocalDataSize, info.Mc7Size));
        Assert.Equal(new byte[] { 1, 2, 3, 4, 0x22, 0x2D }, info.CodeDateRaw);
        Assert.Equal(new byte[] { 0, 0, 0, 0, 0x22, 0x2E }, info.InterfaceDateRaw);
        Assert.Equal(("AUTHOR", "FAM", "MYDB", (byte)0, 0), (info.Author, info.Family, info.Name, info.Version, info.Checksum));
        var codeIntoFooter = (byte[])b.Clone();
        codeIntoFooter[35] = 40;
        foreach (var bad in new[] { b[..35], [.. b, 0], codeIntoFooter })
        {
            Assert.Throws<S7ProtocolException>(() => S7Pdu.DecodePgBlockInfo(bad));
        }
    }

    private sealed class Recorder
    {
        private readonly List<SrvEvent> _events = [];

        public void Add(SrvEvent e)
        {
            lock (_events)
            {
                _events.Add(e);
            }
        }

        public List<SrvEvent> Take()
        {
            lock (_events)
            {
                var all = _events.ToList();
                _events.Clear();
                return all;
            }
        }

        public bool Has(uint code)
        {
            lock (_events)
            {
                return _events.Exists(e => e.Code == code);
            }
        }
    }

    private static Task<S7Client> ConnectAsync(int port) =>
        S7Client.ConnectAsync("127.0.0.1", 0, 2, new S7ClientOptions { Port = port, Timeout = TimeSpan.FromSeconds(2) });

    [Fact]
    public async Task ServerEventsMasksAndRwCallback()
    {
        var srv = new S7Server();
        var events = new Recorder();
        var reads = 0;
        srv.SetEventsCallback(events.Add);
        srv.SetReadEventsCallback(_ => Interlocked.Increment(ref reads));
        srv.RegisterArea(Area.DB, 1, new byte[64]);
        srv.RegisterArea(Area.MK, 0, new byte[16]);
        srv.Start(0);
        Assert.True(events.Has(SrvEventCode.ServerStarted));
        var c = await ConnectAsync(srv.Port);
        events.Take();

        await c.DbWriteAsync(1, 10, [9, 8, 7, 6]);
        await c.MbReadAsync(2, 3);
        var got = events.Take();
        Assert.Equal(2, got.Count);
        Assert.Equal(1, reads);
        var (w, r) = (got[0], got[1]);
        Assert.Equal((SrvEventCode.DataWrite, SrvAreaCode.DB, (ushort)1, (ushort)10, (ushort)4, 0x7F000001u),
            (w.Code, w.Param1, w.Param2, w.Param3, w.Param4, w.Sender));
        Assert.Equal((SrvEventCode.DataRead, SrvAreaCode.MK, (ushort)2, (ushort)3), (r.Code, r.Param1, r.Param3, r.Param4));
        Assert.Equal("Read operation completed", r.Text);
        Assert.Equal("Event code: 0x001234", S7Server.EventText(0x1234));
        await Assert.ThrowsAnyAsync<S7Exception>(() => c.DbReadAsync(99, 0, 1));
        Assert.Empty(events.Take());

        // the queue keeps what passes the log mask, the callback what passes the event mask
        srv.ClearEvents();
        srv.SetMask(MaskKind.Log, SrvEventCode.DataWrite);
        srv.SetMask(MaskKind.Event, SrvEventCode.DataRead);
        await c.DbWriteAsync(1, 0, [1]);
        await c.DbReadAsync(1, 0, 1);
        got = events.Take();
        Assert.True(got.Count == 1 && got[0].Code == SrvEventCode.DataRead);
        Assert.True(srv.TryPickEvent(out var picked));
        Assert.Equal(SrvEventCode.DataWrite, picked!.Code);
        Assert.False(srv.TryPickEvent(out _));
        Assert.Equal(SrvEventCode.DataWrite, srv.GetMask(MaskKind.Log));
        srv.SetMask(MaskKind.Log, 0xFFFFFFFF);
        srv.SetMask(MaskKind.Event, 0xFFFFFFFF);

        // the rw callback serves areas that are not registered
        byte[]? written = null;
        srv.SetRwAreaCallback((sender, a, data) =>
        {
            if (a.Area != 0x84 || a.Index != 9)
            {
                return false;
            }
            if (a.Write)
            {
                written = [.. data];
            }
            else
            {
                for (var i = 0; i < data.Length; i++)
                {
                    data[i] = (byte)(a.Start + i);
                }
            }
            return true;
        });
        Assert.Equal(new byte[] { 100, 101, 102 }, await c.DbReadAsync(9, 100, 3));
        await c.DbWriteAsync(9, 0, [5, 6]);
        Assert.Equal(new byte[] { 5, 6 }, written);
        await Assert.ThrowsAnyAsync<S7Exception>(() => c.DbReadAsync(1, 0, 1));
        srv.SetRwAreaCallback(null);
        Assert.Equal(new byte[] { 9 }, await c.DbReadAsync(1, 10, 1));

        // a client beyond the limit is refused
        Assert.Throws<ArgumentOutOfRangeException>(() => srv.MaxClients = 0);
        srv.MaxClients = 1;
        await Assert.ThrowsAnyAsync<Exception>(async () => await (await ConnectAsync(srv.Port)).DisposeAsync());
        Assert.True(events.Has(SrvEventCode.ClientNoRoom));
        await c.DisposeAsync();
        await srv.StopAsync();
        Assert.True(events.Has(SrvEventCode.ClientDisconnected));
        Assert.True(events.Has(SrvEventCode.ServerStopped));

        // a port in use cannot be listened on
        var busy = new TcpListener(IPAddress.Loopback, 0);
        busy.Start();
        try
        {
            var other = new S7Server();
            other.SetEventsCallback(events.Add);
            Assert.Throws<SocketException>(() => other.Start(((IPEndPoint)busy.LocalEndpoint).Port));
            Assert.True(events.Has(SrvEventCode.ListenerCannotStart));
        }
        finally
        {
            busy.Stop();
        }
    }

    [Fact]
    public async Task ExecTimeAndAreaLocks()
    {
        await using var srv = new S7Server();
        srv.RegisterArea(Area.DB, 1, new byte[64]);
        srv.RegisterArea(Area.DB, 2, new byte[8]);
        srv.Start(0);
        await using var c = await ConnectAsync(srv.Port);
        await using var other = await ConnectAsync(srv.Port);
        Assert.Equal(TimeSpan.Zero, c.ExecTime);
        await c.DbWriteAsync(1, 10, [1, 2, 3, 4]);

        // a locked area holds off requests to it, not to other areas
        Assert.False(srv.LockArea(Area.DB, 7));
        Assert.True(srv.LockArea(Area.DB, 1));
        var job = c.DbReadAsync(1, 10, 4);
        await Task.Delay(150);
        Assert.False(job.IsCompleted);
        Assert.Equal(new byte[8], await other.DbReadAsync(2, 0, 8));
        srv.GetArea(Area.DB, 1)![10] = 7;
        Assert.True(srv.UnlockArea(Area.DB, 1));
        Assert.False(srv.UnlockArea(Area.DB, 1));
        Assert.Equal(new byte[] { 7, 2, 3, 4 }, await job);
        Assert.True(c.ExecTime >= TimeSpan.FromMilliseconds(100), c.ExecTime.ToString());
        await c.ReadMultiVarsAsync([new S7Item(Area.DB, 1, 0, 1)]);
        Assert.True(c.ExecTime < TimeSpan.FromMilliseconds(100), c.ExecTime.ToString());
    }
}
