using System.Net;
using System.Net.Sockets;
using Xunit;

namespace S7.Tests;

/// <summary>Requests cancelled after they were sent leave their replies on the way (python-snap7 #1045).</summary>
public class CancellationTests
{
    /// <summary>A PLC that answers when the test says so: DB reads return the request's start address as two bytes.</summary>
    private sealed class ManualPlc : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private NetworkStream _stream = null!;
        private TcpClient _tcp = null!;

        public ManualPlc() => _listener.Start(1);

        public async Task<S7Client> ConnectAsync()
        {
            var connecting = S7Client.ConnectAsync("127.0.0.1", 0, 1,
                new S7ClientOptions { Port = ((IPEndPoint)_listener.LocalEndpoint).Port });
            _tcp = await _listener.AcceptTcpClientAsync();
            _stream = _tcp.GetStream();
            await ReadFrameAsync();
            await _stream.WriteAsync(Iso.Tpkt([9, Iso.ConnectionConfirm, 0, 1, 0, 1, 0, 0xC0, 1, 0x0A]));
            var setup = await ReadRequestAsync();
            await _stream.WriteAsync(Frame(S7Pdu.EncodeAckData(setup[4] << 8 | setup[5], [0xF0, 0, 0, 1, 0, 1, 1, 0xE0])));
            return await connecting;
        }

        private async Task<byte[]> ReadFrameAsync()
        {
            var head = new byte[4];
            await _stream.ReadExactlyAsync(head);
            var payload = new byte[(head[2] << 8 | head[3]) - 4];
            await _stream.ReadExactlyAsync(payload);
            return payload;
        }

        /// <summary>The next request PDU.</summary>
        public async Task<byte[]> ReadRequestAsync() => (await ReadFrameAsync())[3..];

        public Task SendAsync(byte[] bytes) => _stream.WriteAsync(bytes).AsTask();

        public static byte[] Frame(byte[] pdu) => Iso.Tpkt([2, Iso.Data, 0x80, .. pdu]);

        /// <summary>The framed reply to a two-byte read.</summary>
        public static byte[] ReadReply(byte[] request)
        {
            var start = (request[21] << 16 | request[22] << 8 | request[23]) >> 3;
            return Frame([0x32, 3, 0, 0, request[4], request[5], 0, 2, 0, 6, 0, 0, 4, 1, 0xFF, 4, 0, 16, (byte)(start >> 8), (byte)start]);
        }

        public void Dispose()
        {
            _tcp?.Dispose();
            _listener.Stop();
        }
    }

    private static async Task<byte[]> CancelledReadAsync(S7Client client, ManualPlc plc, int start)
    {
        using var cancel = new CancellationTokenSource();
        var read = client.DbReadAsync(1, start, 2, cancel.Token);
        var request = await plc.ReadRequestAsync();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        return request;
    }

    [Fact]
    public async Task AnyNumberOfCancelledRequestsLeavesTheNextOneItsReply()
    {
        using var plc = new ManualPlc();
        await using var client = await plc.ConnectAsync();
        var late = new List<byte>();
        for (var i = 0; i < 6; i++)
        {
            late.AddRange(ManualPlc.ReadReply(await CancelledReadAsync(client, plc, 100 + i)));
        }
        var read = client.DbReadAsync(1, 7, 2);
        late.AddRange(ManualPlc.ReadReply(await plc.ReadRequestAsync()));
        await plc.SendAsync([.. late]);
        Assert.Equal(new byte[] { 0, 7 }, await read);
        Assert.True(client.Connected);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(10)]
    public async Task ACancelledReceiveKeepsThePartOfTheFrameThatArrived(int split)
    {
        using var plc = new ManualPlc();
        await using var client = await plc.ConnectAsync();
        using var cancel = new CancellationTokenSource();
        var first = client.DbReadAsync(1, 100, 2, cancel.Token);
        var reply = ManualPlc.ReadReply(await plc.ReadRequestAsync());
        await plc.SendAsync(reply[..split]);
        await Task.Delay(100); // let the client read that part
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        var read = client.DbReadAsync(1, 7, 2);
        var request = await plc.ReadRequestAsync();
        await plc.SendAsync([.. reply[split..], .. ManualPlc.ReadReply(request)]);
        Assert.Equal(new byte[] { 0, 7 }, await read);
    }

    [Fact]
    public async Task ARawExchangeSkipsTheRepliesToCancelledRequests()
    {
        using var plc = new ManualPlc();
        await using var client = await plc.ConnectAsync();
        var late = ManualPlc.ReadReply(await CancelledReadAsync(client, plc, 100));
        byte[] answer = [0x32, 3, 0, 0, 0x99, 0x99, 0, 0, 0, 0, 0, 0];
        var exchange = client.ExchangePduAsync([0x32, 1, 0, 0, 0x99, 0x99, 0, 0, 0, 0]);
        await plc.ReadRequestAsync();
        await plc.SendAsync([.. late, .. ManualPlc.Frame(answer)]);
        Assert.Equal(answer, await exchange);
    }

    [Fact]
    public async Task ADownloadCancelledBeforeItsAcknowledgementClosesTheConnection()
    {
        using var plc = new ManualPlc();
        await using var client = await plc.ConnectAsync();
        using var cancel = new CancellationTokenSource();
        var download = client.DownloadAsync(new byte[10], 1, cancel.Token);
        await plc.ReadRequestAsync();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
        Assert.False(client.Connected);
    }
}
