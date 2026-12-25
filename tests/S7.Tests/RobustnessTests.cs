using System.Net;
using System.Net.Sockets;
using S7.Partner;
using S7.Server;
using S7.Tags;
using Xunit;

namespace S7.Tests;

/// <summary>Timeouts, cancellation and failing callbacks.</summary>
public class RobustnessTests
{
    private static byte[] Block(int size) => [.. Enumerable.Range(0, size).Select(i => (byte)(i * 7))];

    /// <summary>A partner and the raw stream of its peer, which has negotiated a 240-byte PDU.</summary>
    private static async Task<(S7Partner Partner, TcpClient Peer)> ConnectAsync(TimeSpan timeout)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var accepting = S7Partner.AcceptAsync(listener, 240, timeout);
        var peer = new TcpClient { NoDelay = true };
        await peer.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
        var stream = peer.GetStream();
        await stream.WriteAsync(Iso.Tpkt(Iso.EncodeConnectionRequest(1, 0x1000, [0x10, 2], 0x0A)));
        await ReadFrameAsync(stream);
        await stream.WriteAsync(Frame(S7Pdu.EncodeSetupCommunication(1, 1, 1, 240)));
        await ReadFrameAsync(stream);
        listener.Stop();
        return (await accepting, peer);
    }

    private static byte[] Frame(byte[] pdu) => Iso.Tpkt([2, Iso.Data, 0x80, .. pdu]);

    private static async Task<byte[]> ReadFrameAsync(NetworkStream stream)
    {
        var head = new byte[4];
        await stream.ReadExactlyAsync(head);
        var payload = new byte[(head[2] << 8 | head[3]) - 4];
        await stream.ReadExactlyAsync(payload);
        return payload;
    }

    [Fact]
    public async Task AReceiveContinuesABlockAfterATimeout()
    {
        var (partner, peer) = await ConnectAsync(TimeSpan.FromMilliseconds(300));
        await using var _ = partner;
        using var __ = peer;
        var stream = peer.GetStream();
        var block = Block(300);
        await stream.WriteAsync(Frame(PartnerFrames.EncodeBsend(new BsendUnit(1, 0, 2, false, 5, 300, block[..200]))));
        await Assert.ThrowsAsync<S7TimeoutException>(() => partner.BRecvAsync());
        var ack = PartnerFrames.DecodeAck((await ReadFrameAsync(stream))[3..]);
        await stream.WriteAsync(Frame(PartnerFrames.EncodeBsend(new BsendUnit(2, ack.Sequence, 2, true, 5, null, block[200..]))));
        Assert.Equal(block, (await partner.BRecvAsync()).Data);
    }

    [Fact]
    public async Task ASendWithoutAcknowledgementClosesTheConnection()
    {
        var (partner, peer) = await ConnectAsync(TimeSpan.FromMilliseconds(200));
        await using var _ = partner;
        using var __ = peer;
        await Assert.ThrowsAsync<S7TimeoutException>(() => partner.BSendAsync([1, 2, 3]));
        Assert.False(partner.Connected);
    }

    [Fact]
    public async Task MultiReadsReturnWholeElements()
    {
        await using var server = new S7Server();
        server.RegisterArea(Area.DB, 1, Block(32));
        server.Start(0);
        await using var client = await S7Client.ConnectAsync("127.0.0.1", 0, 1, new S7ClientOptions { Port = server.Port });
        var values = await client.ReadMultiVarsAsync(
            [new S7Item(Area.DB, 1, 0, 2, WordLen.Word), new S7Item(Area.DB, 1, 8, 3), new S7Item(Area.DB, 1, 16, 1)]);
        Assert.Equal(Block(32)[..4], values[0]);
        Assert.Equal(Block(32)[8..11], values[1]);
        Assert.Equal(Block(32)[16..17], values[2]);
    }

    [Fact]
    public async Task ATagOutOfRangeIsRefused()
    {
        await using var server = new S7Server();
        server.RegisterArea(Area.DB, 1, Block(32));
        server.Start(0);
        await using var client = await S7Client.ConnectAsync("127.0.0.1", 0, 1, new S7ClientOptions { Port = server.Port });
        await Assert.ThrowsAnyAsync<ArgumentException>(() => client.ReadTagAsync(TagAddress.Parse("DB1:0:BYTE") with { DbNumber = (1L << 32) + 1 }));
    }

    [Fact]
    public async Task AFailingCallbackDoesNotStopTheServer()
    {
        var server = new S7Server();
        server.RegisterArea(Area.DB, 1, Block(32));
        server.ClientEvent += _ => throw new InvalidOperationException("handler");
        server.SetEventsCallback(_ => throw new InvalidOperationException("callback"));
        server.Start(0);
        for (var i = 0; i < 2; i++)
        {
            await using var client = await S7Client.ConnectAsync("127.0.0.1", 0, 1, new S7ClientOptions { Port = server.Port });
            Assert.Equal(Block(32)[..4], await client.DbReadAsync(1, 0, 4));
        }
        await server.StopAsync();
        Assert.False(server.Running);
    }

    /// <summary>Empty data TPDUs that never end the block, each within the timeout: the timeout bounds the whole PDU.</summary>
    [Fact]
    public async Task APduThatTricklesInTimesOut()
    {
        var (partner, peer) = await ConnectAsync(TimeSpan.FromMilliseconds(300));
        await using var _ = partner;
        using var __ = peer;
        using var stop = new CancellationTokenSource();
        var trickle = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await peer.GetStream().WriteAsync(Iso.Tpkt([2, Iso.Data, 0]));
                await Task.Delay(50);
            }
        });
        var receive = partner.BRecvAsync();
        Assert.Same(receive, await Task.WhenAny(receive, Task.Delay(TimeSpan.FromSeconds(5))));
        await Assert.ThrowsAsync<S7TimeoutException>(() => receive);
        await stop.CancelAsync();
        await trickle;
    }

    /// <summary>A PLC that takes `parallel` requests at once and answers each batch of them backwards.</summary>
    private static async Task ServeParallelAsync(TcpListener listener, int parallel, int batches, Func<int, int, byte?> refuse)
    {
        using var peer = await listener.AcceptTcpClientAsync();
        peer.NoDelay = true;
        var stream = peer.GetStream();
        await ReadFrameAsync(stream);
        await stream.WriteAsync(Iso.Tpkt([6, Iso.ConnectionConfirm, 0, 1, 0, 1, 0]));
        var setup = await ReadFrameAsync(stream);
        await stream.WriteAsync(Frame([0x32, 3, 0, 0, setup[7], setup[8], 0, 8, 0, 0, 0, 0, 0xF0, 0, 0, (byte)parallel, 0,
            (byte)parallel, 0, 240]));
        for (var batch = 0; batch < batches; batch++)
        {
            var requests = new List<byte[]>();
            for (var i = 0; i < parallel; i++)
            {
                requests.Add((await ReadFrameAsync(stream))[3..]);
            }
            for (var i = parallel - 1; i >= 0; i--)
            {
                var r = requests[i];
                var count = r[16] << 8 | r[17];
                var start = (r[21] << 16 | r[22] << 8 | r[23]) / 8;
                var data = Block(start + count)[start..];
                byte[] item = refuse(batch, i) is { } code
                    ? [code, 0, 0, 0]
                    : [0xFF, 4, (byte)(count * 8 >> 8), (byte)(count * 8), .. data];
                await stream.WriteAsync(Frame([0x32, 3, 0, 0, r[4], r[5], 0, 2, (byte)(item.Length >> 8), (byte)item.Length, 0, 0,
                    4, 1, .. item]));
            }
        }
        await stream.CopyToAsync(Stream.Null);
    }

    [Fact]
    public async Task ReadsInParallelAndPutsTheRepliesInOrder()
    {
        const int Size = 4 * (240 - 18);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        // The second batch has two refused reads, which must leave the connection usable for the third.
        var plc = ServeParallelAsync(listener, 4, 3, (batch, i) => batch == 1 && (i == 1 || i == 2) ? (byte)(i == 1 ? 5 : 10) : null);
        await using (var client = await S7Client.ConnectAsync("127.0.0.1", 0, 1,
            new S7ClientOptions { Port = ((IPEndPoint)listener.LocalEndpoint).Port }))
        {
            Assert.Equal(Block(Size), await client.DbReadAsync(1, 0, Size));
            var refused = await Assert.ThrowsAsync<S7ProtocolException>(() => client.DbReadAsync(1, 0, Size));
            Assert.Contains("05", refused.Message);
            Assert.Equal(Block(Size), await client.DbReadAsync(1, 0, Size));
        }
        await plc;
        listener.Stop();
    }

    [Fact]
    public async Task ACancelledParallelReadLeavesTheConnectionUsable()
    {
        const int Size = 4 * (240 - 18);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var cancel = new CancellationTokenSource();
        var plc = ServeParallelAsync(listener, 4, 2, (batch, i) =>
        {
            if (batch == 0 && i == 3)
            {
                cancel.Cancel(); // the four requests are on their way
            }
            return null;
        });
        await using (var client = await S7Client.ConnectAsync("127.0.0.1", 0, 1,
            new S7ClientOptions { Port = ((IPEndPoint)listener.LocalEndpoint).Port }))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.DbReadAsync(1, 0, Size, cancel.Token));
            Assert.Equal(Block(Size), await client.DbReadAsync(1, 0, Size));
        }
        await plc;
        listener.Stop();
    }
}
