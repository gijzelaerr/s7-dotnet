using System.Net;
using System.Net.Sockets;

namespace S7.Partner;

/// <summary>What a partner received: a BSEND block, or the one to four blocks of a USEND frame.</summary>
public sealed record PartnerReceive(uint RId, byte[] Data, IReadOnlyList<byte[]> UsendItems, bool IsUsend);

/// <summary>
/// A peer-to-peer partner (python-snap7's <c>Partner</c>): exchanges BSEND blocks (fragmented and acknowledged) and
/// USEND frames with a PLC or another partner over ISO-on-TCP. An active partner connects; a passive one waits for the
/// peer to connect.
/// </summary>
public sealed class S7Partner : IAsyncDisposable, IDisposable
{
    /// <summary>The largest BSEND block.</summary>
    public const int MaxBsendLength = 65534;

    private readonly SemaphoreSlim _io = new(1, 1);
    private IsoTransport? _transport;
    private int _pduRef;
    private int _duRef = 1;
    private int _sequenceCounter = 1;

    // The block being received. It outlives a receive that timed out or was cancelled between two of its units, which the
    // peer already has acknowledgements for: the next receive goes on with it.
    private BsendReceiver? _receiver;

    private S7Partner(IsoTransport transport, int pduLength)
    {
        _transport = transport;
        PduLength = pduLength;
    }

    /// <summary>The PDU length agreed with the peer.</summary>
    public int PduLength { get; }

    /// <summary>Whether the connection is open.</summary>
    public bool Connected => _transport is not null;

    /// <summary>The R_ID sent with BSEND and USEND data.</summary>
    public uint RId { get; set; }

    /// <summary>How long a send or receive may take.</summary>
    public static TimeSpan DefaultTimeout { get; } = TimeSpan.FromSeconds(3);

    /// <summary>Connect actively to the partner at <paramref name="host"/> and negotiate the PDU length.</summary>
    public static async Task<S7Partner> ConnectAsync(string host, int localTsap, int remoteTsap, int port = 102, int pduLength = 480,
        TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var t = await IsoTransport.ConnectAsync(host, port,
            Iso.EncodeConnectionRequest(1, localTsap, [(byte)(remoteTsap >> 8), (byte)remoteTsap], 0x0A), timeout ?? DefaultTimeout,
            cancellationToken).ConfigureAwait(false);
        try
        {
            await t.SendAsync(S7Pdu.EncodeSetupCommunication(1, 1, 1, pduLength), cancellationToken).ConfigureAwait(false);
            var response = S7Pdu.DecodeResponse(await t.ReceiveAsync(cancellationToken).ConfigureAwait(false));
            S7Pdu.ValidateResponse(response, 1, S7Pdu.SetupCommunicationFunction);
            var negotiated = response.Parameters.Length >= 8 ? response.Parameters[6] << 8 | response.Parameters[7] : pduLength;
            return new S7Partner(t, negotiated);
        }
        catch
        {
            t.Abort();
            throw;
        }
    }

    /// <summary>
    /// Wait passively for one peer on <paramref name="listener"/> (already started), confirm its connection and answer
    /// its setup communication with at most <paramref name="pduLength"/>.
    /// </summary>
    public static async Task<S7Partner> AcceptAsync(TcpListener listener, int pduLength = 480, TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var tcp = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
        IsoTransport? t = null;
        try
        {
            t = await IsoTransport.AcceptAsync(tcp, timeout ?? DefaultTimeout, cancellationToken).ConfigureAwait(false);
            var request = await t.ReceiveAsync(cancellationToken).ConfigureAwait(false);
            if (request.Length < 10 || request[0] != S7Pdu.ProtocolId || request[1] != S7Pdu.JobType)
            {
                throw new S7ConnectionException("expected an S7 setup request");
            }
            var parameterLength = request[6] << 8 | request[7];
            var requested = pduLength;
            if (parameterLength >= 8 && request.Length >= 18)
            {
                requested = request[16] << 8 | request[17];
            }
            var negotiated = Math.Min(requested, pduLength);
            var sequence = request[4] << 8 | request[5];
            await t.SendAsync(S7Pdu.EncodeAckData(sequence, [0xF0, 0, 0, 1, 0, 1, (byte)(negotiated >> 8), (byte)negotiated]),
                cancellationToken).ConfigureAwait(false);
            return new S7Partner(t, negotiated);
        }
        catch
        {
            if (t is not null)
            {
                t.Abort();
            }
            else
            {
                tcp.Dispose();
            }
            throw;
        }
    }

    /// <summary>Listen on <paramref name="port"/> at <paramref name="address"/> and wait for one peer.</summary>
    public static async Task<S7Partner> ListenAsync(int port = 102, IPAddress? address = null, int pduLength = 480,
        CancellationToken cancellationToken = default)
    {
        var listener = new TcpListener(address ?? IPAddress.Any, port);
        listener.Start(1);
        try
        {
            return await AcceptAsync(listener, pduLength, null, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            listener.Stop();
        }
    }

    private IsoTransport Transport => _transport ?? throw new S7ConnectionException("not connected");

    private int NextPduRef()
    {
        _pduRef = (_pduRef + 1) & 0xFFFF;
        return _pduRef == 0 ? _pduRef = 1 : _pduRef;
    }

    private async Task<T> LockedAsync<T>(Func<Task<T>> body, CancellationToken cancellationToken)
    {
        await _io.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await body().ConfigureAwait(false);
        }
        catch (S7ConnectionException e) when (e is not S7TimeoutException)
        {
            Abort();
            throw;
        }
        finally
        {
            _io.Release();
        }
    }

    private void Abort()
    {
        _transport?.Abort();
        _transport = null;
        _receiver = null;
    }

    // A send that stops halfway leaves part of a frame on the wire, so the connection cannot be used any more.
    private async Task SendAsync(byte[] frame, CancellationToken cancellationToken)
    {
        try
        {
            await Transport.SendAsync(frame, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is S7ConnectionException or OperationCanceledException)
        {
            Abort();
            throw;
        }
    }

    /// <summary>
    /// Send a block with BSEND (python-snap7's <c>b_send</c>): in fragments, each acknowledged by the peer. A timeout,
    /// cancellation or error during the transfer closes the connection: a late acknowledgement would be taken for the
    /// next block's.
    /// </summary>
    public Task BSendAsync(byte[] data, CancellationToken cancellationToken = default)
    {
        if (data.Length > MaxBsendLength)
        {
            throw new ArgumentException("B_send data too long (>65534 bytes)");
        }
        return LockedAsync(async () =>
        {
            _duRef = PartnerFrames.NextSequence(_duRef);
            var chunks = PartnerFrames.Chunks(PduLength, data);
            var sequence = 0;
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                for (var i = 0; i < chunks.Count; i++)
                {
                    var pduRef = NextPduRef();
                    var unit = new BsendUnit(pduRef, sequence, _duRef, i == chunks.Count - 1, RId, i == 0 ? data.Length : null, chunks[i]);
                    await Transport.SendAsync(PartnerFrames.EncodeBsend(unit), cancellationToken).ConfigureAwait(false);
                    var ack = await ReceiveAckAsync(cancellationToken).ConfigureAwait(false);
                    if (ack.PduRef != pduRef)
                    {
                        throw new S7ProtocolException("Send failed: received wrong pdu-referenze-number");
                    }
                    if (ack.ErrorCode != 0)
                    {
                        throw new S7ProtocolException($"Partner ACK error: 0x{ack.ErrorCode:x4}", ack.ErrorCode);
                    }
                    sequence = ack.Sequence;
                }
            }
            catch
            {
                Abort();
                throw;
            }
            return true;
        }, cancellationToken);
    }

    private async Task<BsendAck> ReceiveAckAsync(CancellationToken cancellationToken)
    {
        var frame = await Transport.ReceiveAsync(cancellationToken).ConfigureAwait(false);
        if (frame.Length >= 16 && frame[0] == S7Pdu.ProtocolId && frame[1] == S7Pdu.UserDataType && frame[15] != 0x86)
        {
            // Not an acknowledgement: python-snap7 reads one more frame.
            frame = await Transport.ReceiveAsync(cancellationToken).ConfigureAwait(false);
        }
        return PartnerFrames.DecodeAck(frame);
    }

    /// <summary>Send one to four blocks in one USEND frame (python-snap7's <c>u_send</c>); nothing acknowledges it.</summary>
    public Task USendAsync(IReadOnlyList<byte[]> items, CancellationToken cancellationToken = default)
    {
        if (items.Count is < 1 or > 4)
        {
            throw new ArgumentException("incorrect number of data blocks");
        }
        var length = items.Select((x, i) => (i == 0 ? x.Length : x.Length + 4) + (x.Length % 2)).Sum();
        if (length > PduLength - 28)
        {
            throw new ArgumentException("U_send data too long, does not fit into one PDU");
        }
        return LockedAsync(async () =>
        {
            await SendAsync(PartnerFrames.EncodeUsend(new UsendFrame(0, RId, [.. items])), cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// Receive the next BSEND block or USEND frame (python-snap7's <c>b_recv</c>), acknowledging each BSEND unit. After a
    /// timeout or cancellation nothing is lost: receiving again goes on where this call stopped.
    /// </summary>
    public Task<PartnerReceive> BRecvAsync(CancellationToken cancellationToken = default) =>
        LockedAsync(async () =>
        {
            var receiver = _receiver ??= new BsendReceiver(_sequenceCounter);
            while (true)
            {
                var frame = await Transport.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                object decoded;
                var acks = receiver.Acks.Count;
                ReceiveOutcome? outcome;
                try
                {
                    decoded = frame.Length >= 16 && frame[14] == 0x13 ? PartnerFrames.DecodeUsend(frame) : PartnerFrames.DecodeBsend(frame);
                    outcome = receiver.Feed(decoded);
                }
                catch
                {
                    _receiver = null;
                    throw;
                }
                if (outcome is not null)
                {
                    _receiver = null;
                }
                foreach (var (pduRef, sequence) in receiver.Acks.Skip(acks))
                {
                    await SendAsync(PartnerFrames.EncodeAck(new BsendAck(pduRef, sequence, 0)), cancellationToken).ConfigureAwait(false);
                }
                _sequenceCounter = receiver.Counter;
                switch (outcome)
                {
                    case ReceiveOutcome.Block block:
                        return new PartnerReceive(((BsendUnit)decoded).RId, block.Data, [], false);
                    case ReceiveOutcome.Usend usend:
                        return new PartnerReceive(usend.Frame.RId, usend.Frame.Items[0], usend.Frame.Items, true);
                }
            }
        }, cancellationToken);

    /// <summary>Send a block with BSEND (blocking).</summary>
    public void BSend(byte[] data) => BSendAsync(data).GetAwaiter().GetResult();

    /// <summary>Send a USEND frame (blocking).</summary>
    public void USend(IReadOnlyList<byte[]> items) => USendAsync(items).GetAwaiter().GetResult();

    /// <summary>Receive a block (blocking).</summary>
    public PartnerReceive BRecv() => BRecvAsync().GetAwaiter().GetResult();

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_transport is { } t)
        {
            _transport = null;
            await t.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}
