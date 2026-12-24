using System.Diagnostics;
using System.Net.Sockets;

namespace S7;

/// <summary>ISO-on-TCP framing for the client: RFC 1006 TPKT frames carrying ISO 8073 class 0 COTP TPDUs.</summary>
public static class Iso
{
    public const byte ConnectionRequest = 0xE0;
    public const byte ConnectionConfirm = 0xD0;
    public const byte DisconnectRequest = 0x80;
    public const byte Data = 0xF0;

    /// <summary>The largest S7 PDU this client reassembles from COTP data TPDUs.</summary>
    public const int MaxReassembly = 1 << 20;

    /// <summary>The remote TSAP of a rack and slot: connection type (1 PG, 2 OP, 3 S7 basic) &lt;&lt; 8 | rack &lt;&lt; 5 | slot.</summary>
    public static int Tsap(int connectionType, int rack, int slot)
    {
        if (rack is < 0 or > 7 || slot is < 0 or > 31 || connectionType is < 0 or > 0xFF)
        {
            throw new ArgumentException($"rack {rack} or slot {slot} out of range");
        }
        return connectionType << 8 | rack << 5 | slot;
    }

    /// <summary>A TPKT frame around a COTP TPDU.</summary>
    public static byte[] Tpkt(ReadOnlySpan<byte> payload)
    {
        if (payload.Length + 4 > 0xFFFF)
        {
            throw new ArgumentException("TPKT payload too long");
        }
        return new Writer().U8(3).U8(0).U16(payload.Length + 4).Bytes(payload).ToArray();
    }

    /// <summary>
    /// A COTP connection request as python-snap7 sends it: calling TSAP, called TSAP (two bytes, or a longer name such as
    /// "SIMATIC-ROOT-HMI"), TPDU size.
    /// </summary>
    public static byte[] EncodeConnectionRequest(int sourceReference, int localTsap, ReadOnlySpan<byte> remoteTsap, byte tpduSizeExponent)
    {
        if (remoteTsap.Length > 255)
        {
            throw new ArgumentException("called TSAP too long");
        }
        var p = new Writer().U8(0xC1).U8(2).U16(localTsap).U8(0xC2).U8(remoteTsap.Length).Bytes(remoteTsap).U8(0xC0).U8(1)
            .U8(tpduSizeExponent).ToArray();
        if (6 + p.Length > 254)
        {
            throw new ArgumentException("connection request too long");
        }
        return new Writer().U8(6 + p.Length).U8(ConnectionRequest).U16(0).U16(sourceReference).U8(0).Bytes(p).ToArray();
    }

    /// <summary>Check a COTP connection confirm.</summary>
    public static void DecodeConnectionConfirm(ReadOnlySpan<byte> data)
    {
        if (data.Length < 7)
        {
            throw new S7ConnectionException("COTP connection confirm is too short");
        }
        if (data[1] != ConnectionConfirm)
        {
            throw new S7ConnectionException($"expected COTP connection confirm, got 0x{data[1]:x2}");
        }
    }
}

/// <summary>An open ISO-on-TCP connection.</summary>
internal sealed class IsoTransport : IAsyncDisposable
{
    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;
    private readonly TimeSpan _timeout;

    // What has arrived of the next PDU. It outlives a cancelled receive, so that the next one goes on where it stopped
    // instead of taking the rest of a frame for a new one.
    private readonly byte[] _head = new byte[4];
    private byte[]? _payload;
    private int _received;
    private readonly List<byte> _pdu = [];

    private IsoTransport(TcpClient tcp, TimeSpan timeout)
    {
        _tcp = tcp;
        _stream = tcp.GetStream();
        _timeout = timeout;
    }

    public static async Task<IsoTransport> ConnectAsync(string host, int port, byte[] connectionRequest, TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var tcp = new TcpClient { NoDelay = true };
        try
        {
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                cts.CancelAfter(timeout);
                try
                {
                    await tcp.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new S7TimeoutException($"TCP connection to {host}:{port} timed out");
                }
                catch (SocketException e)
                {
                    throw new S7ConnectionException($"TCP connection to {host}:{port} failed: {e.Message}", e);
                }
            }
            var t = new IsoTransport(tcp, timeout);
            await t.WriteFrameAsync(connectionRequest, cancellationToken).ConfigureAwait(false);
            Iso.DecodeConnectionConfirm(await t.ReadFrameAsync(Stopwatch.GetTimestamp(), cancellationToken).ConfigureAwait(false));
            return t;
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Take an accepted TCP connection: read the COTP connection request and confirm it as python-snap7's partner does
    /// (the peer's reference, source reference 1, TPDU size 1024).
    /// </summary>
    public static async Task<IsoTransport> AcceptAsync(TcpClient tcp, TimeSpan timeout, CancellationToken cancellationToken)
    {
        tcp.NoDelay = true;
        var t = new IsoTransport(tcp, timeout);
        var cr = await t.ReadFrameAsync(Stopwatch.GetTimestamp(), cancellationToken).ConfigureAwait(false);
        if (cr.Length < 7 || cr[1] != Iso.ConnectionRequest)
        {
            throw new S7ConnectionException("expected a COTP connection request");
        }
        await t.WriteFrameAsync([9, Iso.ConnectionConfirm, cr[4], cr[5], 0, 1, 0, 0xC0, 1, 0x0A], cancellationToken).ConfigureAwait(false);
        return t;
    }

    private async Task<T> WithTimeout<T>(Func<CancellationToken, ValueTask<T>> io, string what, CancellationToken cancellationToken,
        long? started = null)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (_timeout > TimeSpan.Zero)
        {
            var left = started is { } s ? _timeout - Stopwatch.GetElapsedTime(s) : _timeout;
            cts.CancelAfter(left > TimeSpan.Zero ? left : TimeSpan.Zero);
        }
        try
        {
            return await io(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new S7TimeoutException($"{what} timed out");
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
        {
            throw new S7ConnectionException($"{what} failed: {e.Message}", e);
        }
    }

    private Task WriteFrameAsync(byte[] payload, CancellationToken cancellationToken)
    {
        var frame = Iso.Tpkt(payload);
        return WithTimeout(async ct =>
        {
            await _stream.WriteAsync(frame, ct).ConfigureAwait(false);
            return true;
        }, "send", cancellationToken);
    }

    // The timeout counts from `started`, so that it bounds a whole PDU however slowly it arrives.
    private async Task<byte[]> ReadFrameAsync(long started, CancellationToken cancellationToken)
    {
        if (_payload is null)
        {
            await FillAsync(_head, started, cancellationToken).ConfigureAwait(false);
            if (_head[0] != 3)
            {
                throw new S7ConnectionException($"invalid TPKT version {_head[0]}");
            }
            var n = _head[2] << 8 | _head[3];
            if (n < 7)
            {
                throw new S7ConnectionException($"invalid TPKT length {n}");
            }
            _payload = new byte[n - 4];
            _received = 0;
        }
        await FillAsync(_payload, started, cancellationToken).ConfigureAwait(false);
        var payload = _payload;
        _payload = null;
        _received = 0;
        return payload;
    }

    // Read until the buffer is full, counting in _received what it already holds.
    private Task FillAsync(byte[] buffer, long started, CancellationToken cancellationToken) =>
        WithTimeout(async ct =>
        {
            while (_received < buffer.Length)
            {
                var n = await _stream.ReadAsync(buffer.AsMemory(_received), ct).ConfigureAwait(false);
                if (n == 0)
                {
                    throw new EndOfStreamException();
                }
                _received += n;
            }
            return true;
        }, "receive", cancellationToken, started);

    /// <summary>Send one S7 PDU in one COTP data TPDU.</summary>
    public Task SendAsync(ReadOnlySpan<byte> pdu, CancellationToken cancellationToken) =>
        WriteFrameAsync([2, Iso.Data, 0x80, .. pdu], cancellationToken);

    /// <summary>Receive one S7 PDU, reassembling COTP data TPDUs up to the one with the EOT bit.</summary>
    public async Task<byte[]> ReceiveAsync(CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            var p = await ReadFrameAsync(started, cancellationToken).ConfigureAwait(false);
            if (p.Length < 3 || p[0] != 2 || p[1] != Iso.Data)
            {
                if (p.Length >= 2 && p[1] == Iso.DisconnectRequest)
                {
                    throw new S7ConnectionException("the peer sent a COTP disconnect request");
                }
                throw new S7ConnectionException("expected a COTP data TPDU");
            }
            if ((p[2] & 0x7F) != 0)
            {
                throw new S7ConnectionException("invalid class 0 COTP TPDU number");
            }
            _pdu.AddRange(p.AsSpan(3));
            if (_pdu.Count > Iso.MaxReassembly)
            {
                throw new S7ConnectionException($"COTP data unit exceeds {Iso.MaxReassembly} bytes");
            }
            if ((p[2] & 0x80) != 0)
            {
                var pdu = _pdu.ToArray();
                _pdu.Clear();
                return pdu;
            }
        }
    }

    /// <summary>Close the connection without the graceful shutdown (after a failure).</summary>
    public void Abort() => _tcp.Dispose();

    public async ValueTask DisposeAsync()
    {
        try
        {
            // RFC 1006 releases a connection by closing TCP: shut down the sending side and let the peer close its own.
            _tcp.Client.Shutdown(SocketShutdown.Send);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            var buffer = new byte[1024];
            while (await _stream.ReadAsync(buffer, cts.Token).ConfigureAwait(false) > 0)
            {
            }
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
        }
        _tcp.Dispose();
    }
}
