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

    // What has arrived and is not yet handed out: _buffer from _start to _end, and the first TPDUs of a split PDU. It
    // outlives a cancelled receive, so that the next one goes on where it stopped instead of taking the rest of a frame
    // for a new one.
    private byte[] _buffer = new byte[8192];
    private int _start;
    private int _end;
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
            Iso.DecodeConnectionConfirm(await t.WithTimeout(t.ReadFrameAsync, "receive", cancellationToken).ConfigureAwait(false));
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
        var cr = await t.WithTimeout(t.ReadFrameAsync, "receive", cancellationToken).ConfigureAwait(false);
        if (cr.Length < 7 || cr[1] != Iso.ConnectionRequest)
        {
            throw new S7ConnectionException("expected a COTP connection request");
        }
        await t.WriteFrameAsync([9, Iso.ConnectionConfirm, cr[4], cr[5], 0, 1, 0, 0xC0, 1, 0x0A], cancellationToken).ConfigureAwait(false);
        return t;
    }

    private async Task<T> WithTimeout<T>(Func<CancellationToken, ValueTask<T>> io, string what, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (_timeout > TimeSpan.Zero)
        {
            cts.CancelAfter(_timeout);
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

    private Task WriteFrameAsync(byte[] payload, CancellationToken cancellationToken) => WriteAsync(Iso.Tpkt(payload), cancellationToken);

    private Task WriteAsync(ReadOnlyMemory<byte> frames, CancellationToken cancellationToken) =>
        WithTimeout(async ct =>
        {
            await _stream.WriteAsync(frames, ct).ConfigureAwait(false);
            return true;
        }, "send", cancellationToken);

    // The payload of the next TPKT frame, if all of it has arrived.
    private byte[]? TakeFrame()
    {
        var arrived = _buffer.AsSpan(_start, _end - _start);
        if (arrived.Length < 4)
        {
            return null;
        }
        if (arrived[0] != 3)
        {
            throw new S7ConnectionException($"invalid TPKT version {arrived[0]}");
        }
        var n = arrived[2] << 8 | arrived[3];
        if (n < 7)
        {
            throw new S7ConnectionException($"invalid TPKT length {n}");
        }
        if (arrived.Length < n)
        {
            if (n > _buffer.Length)
            {
                Array.Resize(ref _buffer, n);
            }
            return null;
        }
        _start += n;
        return arrived[4..n].ToArray();
    }

    private async ValueTask<byte[]> ReadFrameAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            if (TakeFrame() is { } payload)
            {
                return payload;
            }
            if (_start > 0)
            {
                _buffer.AsSpan(_start, _end - _start).CopyTo(_buffer);
                _end -= _start;
                _start = 0;
            }
            var n = await _stream.ReadAsync(_buffer.AsMemory(_end), cancellationToken).ConfigureAwait(false);
            if (n == 0)
            {
                throw new EndOfStreamException();
            }
            _end += n;
        }
    }

    /// <summary>Send one S7 PDU in one COTP data TPDU.</summary>
    public Task SendAsync(byte[] pdu, CancellationToken cancellationToken) => SendAsync([pdu], cancellationToken);

    /// <summary>Send S7 PDUs, each in a COTP data TPDU of its own, with one write.</summary>
    public Task SendAsync(IReadOnlyList<byte[]> pdus, CancellationToken cancellationToken)
    {
        var frames = new byte[pdus.Sum(p => p.Length + 7)];
        var at = 0;
        foreach (var pdu in pdus)
        {
            var n = pdu.Length + 7;
            if (n > 0xFFFF)
            {
                throw new ArgumentException("TPKT payload too long");
            }
            ReadOnlySpan<byte> head = [3, 0, (byte)(n >> 8), (byte)n, 2, Iso.Data, 0x80];
            head.CopyTo(frames.AsSpan(at));
            pdu.CopyTo(frames.AsSpan(at + 7));
            at += n;
        }
        return WriteAsync(frames, cancellationToken);
    }

    /// <summary>
    /// Receive one S7 PDU, reassembling COTP data TPDUs up to the one with the EOT bit. The timeout bounds the whole PDU,
    /// however slowly it arrives.
    /// </summary>
    public Task<byte[]> ReceiveAsync(CancellationToken cancellationToken) => WithTimeout(ReadPduAsync, "receive", cancellationToken);

    private async ValueTask<byte[]> ReadPduAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var p = await ReadFrameAsync(cancellationToken).ConfigureAwait(false);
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
            var last = (p[2] & 0x80) != 0;
            if (last && _pdu.Count == 0)
            {
                return p[3..];
            }
            _pdu.AddRange(p.AsSpan(3));
            if (_pdu.Count > Iso.MaxReassembly)
            {
                throw new S7ConnectionException($"COTP data unit exceeds {Iso.MaxReassembly} bytes");
            }
            if (last)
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
