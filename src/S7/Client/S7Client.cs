using S7.Tags;
using S7.Values;

namespace S7;

/// <summary>Connection settings; the defaults are python-snap7's.</summary>
public sealed record S7ClientOptions
{
    /// <summary>The TCP port.</summary>
    public int Port { get; init; } = 102;

    /// <summary>How long the connection setup and each reply may take.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The remote TSAP's connection type: 1 PG, 2 OP, 3 S7 basic.</summary>
    public int ConnectionType { get; init; } = 1;

    /// <summary>The calling (local) TSAP.</summary>
    public int LocalTsap { get; init; } = 0x0100;

    /// <summary>The PDU length asked for at setup; the PLC grants at most its own.</summary>
    public int PduLength { get; init; } = 960;

    /// <summary>
    /// How many read requests may be on their way at once. The client asks for it at setup and the PLC grants at most its
    /// own number (an S7-1215C and an S7-1512SP: 3). 1 sends one request at a time, as writes always go.
    /// </summary>
    public int MaxParallel { get; init; } = 8;

    /// <summary>The COTP TPDU size asked for, as a power of two (10: 1024 bytes).</summary>
    public byte TpduSizeExponent { get; init; } = 0x0A;

    /// <summary>The largest gap between two items that the multi-variable read optimizer bridges.</summary>
    public int MultiReadMaxGap { get; init; } = 5;

    /// <summary>Whether <see cref="S7Client.ReadMultiVarsAsync"/> merges byte items into multi-item requests.</summary>
    public bool UseOptimizer { get; init; } = true;
}

/// <summary>
/// A classic S7 client (python-snap7's <c>Client</c>). Every operation has an asynchronous form (<c>...Async</c>) and a
/// blocking one. The requests of a long read are sent several at a time, all others one at a time; the client may be shared
/// between tasks.
/// </summary>
public sealed partial class S7Client : IAsyncDisposable, IDisposable
{
    /// <summary>The most items one multi-item request carries.</summary>
    public const int MaxVars = 20;

    private const int MaxFragments = 100;
    private const int MaxUploadFragments = 1000;

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly S7ClientOptions _options;
    private IsoTransport? _transport;
    private int _reference;
    private int _parallel = 1; // read requests the PLC takes at once

    // References of requests that were sent but whose caller cancelled before the reply came: their replies are still on
    // the way.
    private readonly HashSet<int> _abandoned = [];

    private S7Client(IsoTransport transport, S7ClientOptions options)
    {
        _transport = transport;
        _options = options;
    }

    /// <summary>The PDU length the PLC agreed to.</summary>
    public int PduLength { get; private set; }

    /// <summary>Whether the connection is open.</summary>
    public bool Connected => _transport is not null;

    /// <summary>Connect to the PLC at <paramref name="host"/> in <paramref name="rack"/> and <paramref name="slot"/>.</summary>
    public static Task<S7Client> ConnectAsync(string host, int rack, int slot, S7ClientOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var o = options ?? new S7ClientOptions();
        var tsap = Iso.Tsap(o.ConnectionType, rack, slot);
        return ConnectTsapAsync(host, o.LocalTsap, [(byte)(tsap >> 8), (byte)tsap], o, cancellationToken);
    }

    /// <summary>Connect with explicit TSAPs; <paramref name="remoteTsap"/> is two bytes, or a longer name.</summary>
    public static Task<S7Client> ConnectTsapAsync(string host, int localTsap, byte[] remoteTsap, S7ClientOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var o = options ?? new S7ClientOptions();
        return DialAsync(host, Iso.EncodeConnectionRequest(1, localTsap, remoteTsap, o.TpduSizeExponent), o, cancellationToken);
    }

    /// <summary>
    /// Connect through the gateway at <paramref name="host"/> (in <paramref name="rack"/> and <paramref name="slot"/>) to
    /// the PLC <paramref name="target"/> names (python-snap7's <c>connect_routed</c>). Experimental.
    /// </summary>
    public static Task<S7Client> ConnectRoutedAsync(string host, int rack, int slot, RoutingTarget target, S7ClientOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var o = options ?? new S7ClientOptions();
        Iso.Tsap(o.ConnectionType, rack, slot);
        if (!target.IsValid)
        {
            throw new ArgumentException("invalid routing target");
        }
        return DialAsync(host, Routing.EncodeRoutedConnectionRequest(1, o.LocalTsap, target, o.TpduSizeExponent), o, cancellationToken);
    }

    /// <summary>A routing target: subnet ID, destination address, rack and slot (the TSAP uses the options' connection type).</summary>
    public static RoutingTarget Route(string subnet, byte[] address, int rack, int slot, int connectionType = 1)
    {
        var (first, second) = Routing.ParseSubnetId(subnet);
        return new RoutingTarget(first, second, address, Iso.Tsap(connectionType, rack, slot));
    }

    private static async Task<S7Client> DialAsync(string host, byte[] cr, S7ClientOptions o, CancellationToken cancellationToken)
    {
        if (o.PduLength is < 240 or > 0xFFFF)
        {
            throw new ArgumentException($"PDU length {o.PduLength} out of range");
        }
        if (o.MaxParallel is < 1 or > 0xFFFF)
        {
            throw new ArgumentException($"{o.MaxParallel} parallel requests is out of range");
        }
        var transport = await IsoTransport.ConnectAsync(host, o.Port, cr, o.Timeout, cancellationToken).ConfigureAwait(false);
        var client = new S7Client(transport, o);
        try
        {
            var reference = client.NextReference();
            var response = await client.ExchangeAsync(reference, S7Pdu.EncodeSetupCommunication(reference, o.MaxParallel, o.MaxParallel, o.PduLength), cancellationToken).ConfigureAwait(false);
            S7Pdu.ValidateResponse(response, reference, S7Pdu.SetupCommunicationFunction);
            if (response.Parameters.Length != 8)
            {
                throw new S7ProtocolException("setup-communication parameters must be eight bytes");
            }
            var pdu = response.Parameters[6] << 8 | response.Parameters[7];
            if (pdu < 240)
            {
                throw new S7ProtocolException($"negotiated PDU length is too small: {pdu}");
            }
            client.PduLength = pdu;
            var granted = Math.Min(response.Parameters[2] << 8 | response.Parameters[3], response.Parameters[4] << 8 | response.Parameters[5]);
            client._parallel = Math.Clamp(granted, 1, o.MaxParallel);
            return client;
        }
        catch
        {
            transport.Abort();
            throw;
        }
    }

    /// <summary>Close the connection.</summary>
    public async ValueTask DisposeAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_transport is { } t)
            {
                _transport = null;
                await t.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Close the connection.</summary>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <inheritdoc />
    public override string ToString() => $"S7Client(pdu={PduLength})";

    private int NextReference()
    {
        _reference = (_reference + 1) & 0xFFFF;
        if (_reference == 0)
        {
            _reference = 1;
        }
        return _reference;
    }

    private IsoTransport Transport => _transport ?? throw new S7ConnectionException("not connected");

    // A transport error or timeout leaves the stream out of step: a late reply would answer another request.
    private Exception Failed(Exception e)
    {
        if (e is S7ConnectionException)
        {
            Abort();
        }
        return e;
    }

    private void Abort()
    {
        _transport?.Abort();
        _transport = null;
    }

    // Send a request and read the reply carrying its reference, skipping up to three stale replies (python-snap7). The
    // replies to cancelled requests do not count: any number of them may come first.
    private async Task<byte[]> RoundTripAsync(int reference, byte[] request, CancellationToken cancellationToken)
    {
        var t = Transport;
        cancellationToken.ThrowIfCancellationRequested();
        // The reference counter wraps: a reply to this request is not an abandoned one.
        _abandoned.Remove(reference);
        var sent = false;
        try
        {
            await t.SendAsync(request, cancellationToken).ConfigureAwait(false);
            sent = true;
            for (var stale = 0; ;)
            {
                var pdu = await t.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                if (pdu.Length < 6 || pdu[0] != S7Pdu.ProtocolId)
                {
                    return pdu;
                }
                var answered = pdu[4] << 8 | pdu[5];
                if (answered == reference)
                {
                    return pdu;
                }
                if (!_abandoned.Remove(answered) && stale++ == 3)
                {
                    return pdu;
                }
            }
        }
        catch (S7ConnectionException e)
        {
            throw Failed(e);
        }
        catch (OperationCanceledException)
        {
            if (sent)
            {
                _abandoned.Add(reference);
            }
            else
            {
                Abort(); // part of the request may have left
            }
            throw;
        }
    }

    private async Task<S7Response> ExchangeAsync(int reference, byte[] request, CancellationToken cancellationToken) =>
        S7Pdu.DecodeResponse(await RoundTripAsync(reference, request, cancellationToken).ConfigureAwait(false));

    private async Task<T> LockedAsync<T>(Func<Task<T>> body, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await body().ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    private Task<(int Reference, S7Response Response)> JobAsync(Func<int, byte[]> build, CancellationToken cancellationToken) =>
        LockedAsync(async () =>
        {
            var reference = NextReference();
            var request = build(reference);
            return (reference, await ExchangeAsync(reference, request, cancellationToken).ConfigureAwait(false));
        }, cancellationToken);

    // Send read requests, as many on their way at once as the PLC agreed to, and hand each response to `handle`, which may
    // see them out of order. After a refusal nothing more is sent, but the replies still on their way are read, so that the
    // connection stays usable; the refusal of the earliest request is thrown.
    private async Task ReadJobsAsync(int count, Func<int, int, byte[]> build, Action<int, int, S7Response> handle,
        CancellationToken cancellationToken)
    {
        if (count <= 1 || _parallel <= 1)
        {
            for (var i = 0; i < count; i++)
            {
                var (reference, response) = await JobAsync(r => build(i, r), cancellationToken).ConfigureAwait(false);
                handle(i, reference, response);
            }
            return;
        }
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ReadWindowAsync(count, build, handle, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task ReadWindowAsync(int count, Func<int, int, byte[]> build, Action<int, int, S7Response> handle,
        CancellationToken cancellationToken)
    {
        var t = Transport;
        var pending = new Dictionary<int, int>();
        var burst = new List<byte[]>();
        var (next, stale, failed) = (0, 0, 0);
        S7Exception? failure = null;
        var sending = false;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                burst.Clear();
                while (failure is null && next < count && pending.Count < _parallel)
                {
                    var reference = NextReference();
                    burst.Add(build(next, reference));
                    _abandoned.Remove(reference);
                    pending[reference] = next++;
                }
                if (burst.Count > 0)
                {
                    sending = true;
                    await t.SendAsync(burst, cancellationToken).ConfigureAwait(false);
                    sending = false;
                }
                if (pending.Count == 0)
                {
                    break;
                }
                var pdu = await t.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                var answered = pdu.Length < 6 || pdu[0] != S7Pdu.ProtocolId ? -1 : pdu[4] << 8 | pdu[5];
                if (!pending.Remove(answered, out var index))
                {
                    if (!_abandoned.Remove(answered) && stale++ == 3)
                    {
                        throw new S7ConnectionException("the PLC keeps answering requests that were not sent");
                    }
                    continue;
                }
                stale = 0;
                try
                {
                    handle(index, answered, S7Pdu.DecodeResponse(pdu));
                }
                catch (S7Exception e) when (e is not S7ConnectionException)
                {
                    if (failure is null || index < failed)
                    {
                        (failure, failed) = (e, index);
                    }
                }
            }
        }
        catch (S7ConnectionException e)
        {
            throw Failed(e);
        }
        catch (OperationCanceledException)
        {
            if (sending)
            {
                Abort(); // part of the requests may have left
            }
            else
            {
                _abandoned.UnionWith(pending.Keys);
            }
            throw;
        }
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }
    }

    private long _execTicks;

    /// <summary>
    /// How long the last area or multi-item read or write took (native Snap7's <c>Cli_GetExecTime</c>); zero before
    /// the first.
    /// </summary>
    public TimeSpan ExecTime => TimeSpan.FromTicks(Interlocked.Read(ref _execTicks));

    private async Task<T> TimedAsync<T>(Func<Task<T>> body)
    {
        var began = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            return await body().ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Exchange(ref _execTicks, System.Diagnostics.Stopwatch.GetElapsedTime(began).Ticks);
        }
    }

    /// <summary>
    /// Read <paramref name="size"/> elements of an area in as many requests as the PDU length needs (python-snap7's
    /// <c>read_area</c>). BIT items are read one bit per request and returned one byte per bit.
    /// </summary>
    public Task<byte[]> ReadAreaAsync(Area area, int dbNumber, int start, int size, WordLen? wordLen = null,
        CancellationToken cancellationToken = default) =>
        TimedAsync(() => ReadAreaUntimedAsync(area, dbNumber, start, size, wordLen, cancellationToken));

    /// <summary>Write to an area in as many requests as the PDU length needs (python-snap7's <c>write_area</c>).</summary>
    public Task WriteAreaAsync(Area area, int dbNumber, int start, byte[] data, WordLen? wordLen = null,
        CancellationToken cancellationToken = default) =>
        TimedAsync(async () =>
        {
            await WriteAreaUntimedAsync(area, dbNumber, start, data, wordLen, cancellationToken).ConfigureAwait(false);
            return true;
        });

    /// <summary>
    /// Send a raw S7 PDU and return the next PDU received (python-snap7's <c>iso_exchange_buffer</c>), after the replies to
    /// requests cancelled earlier. The client does not know which reply answers a raw PDU, so cancelling it closes the
    /// connection.
    /// </summary>
    public Task<byte[]> ExchangePduAsync(byte[] pdu, CancellationToken cancellationToken = default) =>
        LockedAsync(async () =>
        {
            var t = Transport;
            cancellationToken.ThrowIfCancellationRequested();
            if (pdu.Length >= 6)
            {
                _abandoned.Remove(pdu[4] << 8 | pdu[5]);
            }
            try
            {
                await t.SendAsync(pdu, cancellationToken).ConfigureAwait(false);
                while (true)
                {
                    var reply = await t.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                    if (reply.Length < 6 || reply[0] != S7Pdu.ProtocolId || !_abandoned.Remove(reply[4] << 8 | reply[5]))
                    {
                        return reply;
                    }
                }
            }
            catch (S7ConnectionException e)
            {
                throw Failed(e);
            }
            catch (OperationCanceledException)
            {
                Abort();
                throw;
            }
        }, cancellationToken);

    // ---- memory areas ----

    private int ReadChunkCount(WordLen wl)
    {
        var n = Math.Min(PduLength - 18, 8191) / S7Pdu.ElementSize(wl);
        if (PduLength < 24 || n < 1)
        {
            throw new S7ProtocolException("negotiated PDU cannot hold one read element");
        }
        return wl == WordLen.Bit ? 1 : n;
    }

    private int WriteChunkBytes(WordLen wl)
    {
        var size = S7Pdu.ElementSize(wl);
        var n = Math.Min(PduLength - 35, 8191) / size * size;
        if (n < size)
        {
            throw new S7ProtocolException("negotiated PDU cannot hold one write element");
        }
        return wl == WordLen.Bit ? 1 : n;
    }

    private static int AddressStep(WordLen wl) => S7Pdu.IsElementAddressed(wl) ? 1 : S7Pdu.ElementSize(wl);

    /// <summary>
    /// Read <paramref name="size"/> elements of an area in as many requests as the PDU length needs (python-snap7's
    /// <c>read_area</c>). BIT items are read one bit per request and returned one byte per bit.
    /// </summary>
    private async Task<byte[]> ReadAreaUntimedAsync(Area area, int dbNumber, int start, int size, WordLen? wordLen,
        CancellationToken cancellationToken)
    {
        var wl = wordLen ?? S7Item.DefaultWordLen(area);
        S7Pdu.CheckAddressRange(start, wl, size);
        if (size < 1)
        {
            throw new ArgumentException("size must be positive");
        }
        var chunk = ReadChunkCount(wl);
        var width = S7Pdu.ElementSize(wl);
        var output = new byte[size * width];
        S7Item Part(int i) => new(area, dbNumber, start + i * chunk * AddressStep(wl), Math.Min(chunk, size - i * chunk), wl);
        await ReadJobsAsync((size + chunk - 1) / chunk, (i, reference) => S7Items.EncodeRead(reference, [Part(i)]),
            (i, reference, response) =>
            {
                var result = S7Items.DecodeRead(reference, [Part(i)], response)[0];
                result.ThrowIfFailed();
                result.Data.CopyTo(output, i * chunk * width);
            }, cancellationToken).ConfigureAwait(false);
        return output;
    }

    /// <summary>Write to an area in as many requests as the PDU length needs (python-snap7's <c>write_area</c>).</summary>
    private async Task WriteAreaUntimedAsync(Area area, int dbNumber, int start, byte[] data, WordLen? wordLen,
        CancellationToken cancellationToken)
    {
        var wl = wordLen ?? S7Item.DefaultWordLen(area);
        var size = S7Pdu.ElementSize(wl);
        if (data.Length == 0 || data.Length % size != 0)
        {
            throw new ArgumentException("Write data length must be a multiple of the element width");
        }
        S7Pdu.CheckAddressRange(start, wl, data.Length / size);
        var chunk = WriteChunkBytes(wl);
        for (var done = 0; done < data.Length;)
        {
            var n = Math.Min(chunk, data.Length - done);
            var part = new S7WriteItem(area, dbNumber, start + done / size * AddressStep(wl), data[done..(done + n)], wl);
            var (reference, response) = await JobAsync(r => S7Items.EncodeWrite(r, [part]), cancellationToken).ConfigureAwait(false);
            S7Items.DecodeWrite(reference, 1, response)[0].ThrowIfFailed();
            done += n;
        }
    }

    /// <summary>Read bytes of a DB.</summary>
    public Task<byte[]> DbReadAsync(int dbNumber, int start, int size, CancellationToken cancellationToken = default) =>
        ReadAreaAsync(Area.DB, dbNumber, start, size, null, cancellationToken);

    /// <summary>Write bytes of a DB.</summary>
    public Task DbWriteAsync(int dbNumber, int start, byte[] data, CancellationToken cancellationToken = default) =>
        WriteAreaAsync(Area.DB, dbNumber, start, data, null, cancellationToken);

    /// <summary>Read the outputs (process image).</summary>
    public Task<byte[]> AbReadAsync(int start, int size, CancellationToken cancellationToken = default) =>
        ReadAreaAsync(Area.PA, 0, start, size, null, cancellationToken);

    /// <summary>Write the outputs (process image).</summary>
    public Task AbWriteAsync(int start, byte[] data, CancellationToken cancellationToken = default) =>
        WriteAreaAsync(Area.PA, 0, start, data, null, cancellationToken);

    /// <summary>Read the inputs (process image).</summary>
    public Task<byte[]> EbReadAsync(int start, int size, CancellationToken cancellationToken = default) =>
        ReadAreaAsync(Area.PE, 0, start, size, null, cancellationToken);

    /// <summary>Write the inputs (process image).</summary>
    public Task EbWriteAsync(int start, byte[] data, CancellationToken cancellationToken = default) =>
        WriteAreaAsync(Area.PE, 0, start, data, null, cancellationToken);

    /// <summary>Read the flags (merkers).</summary>
    public Task<byte[]> MbReadAsync(int start, int size, CancellationToken cancellationToken = default) =>
        ReadAreaAsync(Area.MK, 0, start, size, null, cancellationToken);

    /// <summary>Write the flags (merkers).</summary>
    public Task MbWriteAsync(int start, byte[] data, CancellationToken cancellationToken = default) =>
        WriteAreaAsync(Area.MK, 0, start, data, null, cancellationToken);

    /// <summary>Read timers (two bytes each).</summary>
    public Task<byte[]> TmReadAsync(int start, int count, CancellationToken cancellationToken = default) =>
        ReadAreaAsync(Area.TM, 0, start, count, null, cancellationToken);

    /// <summary>Write timers (two bytes each).</summary>
    public Task TmWriteAsync(int start, byte[] data, CancellationToken cancellationToken = default) =>
        WriteAreaAsync(Area.TM, 0, start, data, null, cancellationToken);

    /// <summary>Read counters (two bytes each).</summary>
    public Task<byte[]> CtReadAsync(int start, int count, CancellationToken cancellationToken = default) =>
        ReadAreaAsync(Area.CT, 0, start, count, null, cancellationToken);

    /// <summary>Write counters (two bytes each).</summary>
    public Task CtWriteAsync(int start, byte[] data, CancellationToken cancellationToken = default) =>
        WriteAreaAsync(Area.CT, 0, start, data, null, cancellationToken);

    private async Task<int> DbSizeAsync(int dbNumber, int size, CancellationToken cancellationToken)
    {
        if (size > 0)
        {
            return size;
        }
        var info = await GetBlockInfoAsync(BlockType.DB, dbNumber, cancellationToken).ConfigureAwait(false);
        return info.Mc7Size > 0 ? info.Mc7Size : 65536;
    }

    /// <summary>Read a whole DB; a size of 0 takes it from the block info (python-snap7's <c>db_get</c>).</summary>
    public async Task<byte[]> DbGetAsync(int dbNumber, int size = 0, CancellationToken cancellationToken = default) =>
        await DbReadAsync(dbNumber, 0, await DbSizeAsync(dbNumber, size, cancellationToken).ConfigureAwait(false), cancellationToken)
            .ConfigureAwait(false);

    /// <summary>Fill a whole DB with one byte; a size of 0 takes it from the block info (python-snap7's <c>db_fill</c>).</summary>
    public async Task DbFillAsync(int dbNumber, byte filler, int size = 0, CancellationToken cancellationToken = default)
    {
        var n = await DbSizeAsync(dbNumber, size, cancellationToken).ConfigureAwait(false);
        await DbWriteAsync(dbNumber, 0, Enumerable.Repeat(filler, n).ToArray(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Read one to twenty items in one request; a refused item carries its return code.</summary>
    public async Task<ItemResult[]> ReadItemsAsync(IReadOnlyList<S7Item> items, CancellationToken cancellationToken = default)
    {
        var (reference, response) = await JobAsync(r => S7Items.EncodeRead(r, items), cancellationToken).ConfigureAwait(false);
        return S7Items.DecodeRead(reference, items, response);
    }

    /// <summary>Write one to twenty items in one request; one result each.</summary>
    public async Task<ItemResult[]> WriteItemsAsync(IReadOnlyList<S7WriteItem> items, CancellationToken cancellationToken = default)
    {
        var (reference, response) = await JobAsync(r => S7Items.EncodeWrite(r, items), cancellationToken).ConfigureAwait(false);
        return S7Items.DecodeWrite(reference, items.Count, response);
    }

    /// <summary>
    /// Read several ranges (python-snap7's <c>read_multi_vars</c> on dictionaries): byte ranges are merged and packed into
    /// multi-item requests by the read optimizer, items of other word lengths are read one by one. Throws on any failed item.
    /// </summary>
    private async Task<byte[][]> ReadMultiVarsUntimedAsync(IReadOnlyList<S7Item> items, CancellationToken cancellationToken)
    {
        var results = new byte[items.Count][];
        var byteIndices = Enumerable.Range(0, items.Count).Where(i => items[i].EffectiveWordLen == WordLen.Byte).ToList();
        var optimized = byteIndices.Count > 1 && _options.UseOptimizer;
        foreach (var it in items)
        {
            S7Pdu.CheckAddressRange(it.Start, it.EffectiveWordLen, it.Count);
        }
        if (optimized)
        {
            var readItems = byteIndices.Select((i, k) => new ReadItem((int)items[i].Area, items[i].DbNumber, items[i].Start, 0,
                items[i].Count, k)).ToList();
            var packets = ReadOptimizer.Plan(readItems, _options.MultiReadMaxGap, Math.Max(1, PduLength - 18), PduLength, MaxVars);
            // A block that no reply can hold takes several requests; every other packet takes one.
            var whole = new List<(ReadPacket Packet, S7Item[] Items)>();
            foreach (var packet in packets)
            {
                var b = packet.Blocks[0];
                if (packet.Blocks.Count == 1 && b.ByteLength > ReadChunkCount(WordLen.Byte))
                {
                    b.Buffer = await ReadAreaUntimedAsync((Area)b.Area, b.DbNumber, b.StartOffset, b.ByteLength, WordLen.Byte,
                        cancellationToken).ConfigureAwait(false);
                    continue;
                }
                whole.Add((packet, [.. packet.Blocks.Select(x => new S7Item((Area)x.Area, x.DbNumber, x.StartOffset, x.ByteLength, WordLen.Byte))]));
            }
            await ReadJobsAsync(whole.Count, (i, reference) => S7Items.EncodeRead(reference, whole[i].Items), (i, reference, response) =>
            {
                var answers = S7Items.DecodeRead(reference, whole[i].Items, response);
                for (var k = 0; k < answers.Length; k++)
                {
                    answers[k].ThrowIfFailed();
                    whole[i].Packet.Blocks[k].Buffer = answers[k].Data;
                }
            }, cancellationToken).ConfigureAwait(false);
            var extracted = ReadOptimizer.ExtractResults(packets, readItems.Count);
            for (var k = 0; k < byteIndices.Count; k++)
            {
                results[byteIndices[k]] = extracted[k];
            }
        }
        for (var i = 0; i < items.Count; i++)
        {
            results[i] ??= await ReadAreaAsync(items[i].Area, items[i].DbNumber, items[i].Start, items[i].Count, items[i].WordLen,
                cancellationToken).ConfigureAwait(false);
        }
        return results;
    }

    /// <summary>
    /// Read several ranges (python-snap7's <c>read_multi_vars</c> on dictionaries): byte ranges are merged and packed into
    /// multi-item requests by the read optimizer, items of other word lengths are read one by one. Throws on any failed item.
    /// </summary>
    public Task<byte[][]> ReadMultiVarsAsync(IReadOnlyList<S7Item> items, CancellationToken cancellationToken = default) =>
        TimedAsync(() => ReadMultiVarsUntimedAsync(items, cancellationToken));

    /// <summary>Write several ranges, one after the other (python-snap7's <c>write_multi_vars</c>).</summary>
    public Task WriteMultiVarsAsync(IReadOnlyList<S7WriteItem> items, CancellationToken cancellationToken = default) =>
        TimedAsync(async () =>
        {
            await WriteMultiVarsUntimedAsync(items, cancellationToken).ConfigureAwait(false);
            return true;
        });

    private async Task WriteMultiVarsUntimedAsync(IReadOnlyList<S7WriteItem> items, CancellationToken cancellationToken)
    {
        if (items.Count > MaxVars)
        {
            throw new ArgumentException($"Too many items: {items.Count} exceeds MAX_VARS ({MaxVars})");
        }
        foreach (var it in items)
        {
            S7Pdu.CheckAddressRange(it.Start, it.EffectiveWordLen, it.Data.Length / S7Pdu.ElementSize(it.EffectiveWordLen));
        }
        foreach (var it in items)
        {
            await WriteAreaAsync(it.Area, it.DbNumber, it.Start, it.Data, it.WordLen, cancellationToken).ConfigureAwait(false);
        }
    }

    // ---- tags ----

    // Tag fields hold any number the text gives; casting would silently address another DB or byte.
    private static int Narrow(long value) =>
        value is >= 0 and <= int.MaxValue ? (int)value : throw new ArgumentException($"tag address {value} out of range");

    private static Tag Resolve(string address) => TagAddress.Parse(address);

    private static List<TagScalar> DecodeTag(Tag tag, byte[] data) =>
        TagValueCodec.Decode(tag, data) ?? throw new S7ProtocolException($"the bytes read do not hold a {tag.Datatype}");

    /// <summary>Read a tag's values (python-snap7's <c>read_tag</c>): one value per element.</summary>
    public async Task<IReadOnlyList<TagScalar>> ReadTagAsync(Tag tag, CancellationToken cancellationToken = default) =>
        DecodeTag(tag, await ReadAreaAsync(tag.Area, Narrow(tag.DbNumber), Narrow(tag.ByteOffset), Narrow(tag.Size), WordLen.Byte,
            cancellationToken).ConfigureAwait(false));

    /// <summary>Read a tag given as PLC4X or nodeS7 text.</summary>
    public Task<IReadOnlyList<TagScalar>> ReadTagAsync(string address, CancellationToken cancellationToken = default) =>
        ReadTagAsync(Resolve(address), cancellationToken);

    /// <summary>Read several tags with the read optimizer (python-snap7's <c>read_tags</c>).</summary>
    public async Task<IReadOnlyList<IReadOnlyList<TagScalar>>> ReadTagsAsync(IReadOnlyList<Tag> tags,
        CancellationToken cancellationToken = default)
    {
        var data = await ReadMultiVarsAsync(tags.Select(t => new S7Item(t.Area, Narrow(t.DbNumber), Narrow(t.ByteOffset), Narrow(t.Size),
            t.Area is Area.CT or Area.TM ? null : WordLen.Byte)).ToList(), cancellationToken).ConfigureAwait(false);
        return tags.Select((t, i) => (IReadOnlyList<TagScalar>)DecodeTag(t, data[i])).ToList();
    }

    /// <summary>Write a tag's values (python-snap7's <c>write_tag</c>); BOOL tags keep the other bits of their bytes.</summary>
    public async Task WriteTagAsync(Tag tag, IReadOnlyList<TagScalar> values, CancellationToken cancellationToken = default)
    {
        var size = Narrow(tag.Size);
        var current = PyText.Upper(tag.Datatype) == "BOOL"
            ? await ReadAreaAsync(tag.Area, Narrow(tag.DbNumber), Narrow(tag.ByteOffset), size, WordLen.Byte, cancellationToken).ConfigureAwait(false)
            : new byte[size];
        var bytes = TagValueCodec.Encode(tag, current, values) ?? throw new ArgumentException($"the values do not fit a {tag.Datatype}");
        await WriteAreaAsync(tag.Area, Narrow(tag.DbNumber), Narrow(tag.ByteOffset), bytes, WordLen.Byte, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Write a tag given as PLC4X or nodeS7 text.</summary>
    public Task WriteTagAsync(string address, IReadOnlyList<TagScalar> values, CancellationToken cancellationToken = default) =>
        WriteTagAsync(Resolve(address), values, cancellationToken);

    // ---- USER_DATA ----

    private async Task<UserDataResponse> UserDataAsync(byte group, byte sub, Func<int, byte[]> build, CancellationToken cancellationToken)
    {
        var reference = NextReference();
        var pdu = await RoundTripAsync(reference, build(reference), cancellationToken).ConfigureAwait(false);
        return S7Pdu.DecodeUserDataResponse(reference, group, sub, pdu);
    }

    private Task<byte[]> UserDataAllAsync(byte group, byte sub, Func<int, byte[]> build, CancellationToken cancellationToken) =>
        LockedAsync(async () =>
        {
            var response = await UserDataAsync(group, sub, build, cancellationToken).ConfigureAwait(false);
            var payload = new List<byte>(response.Payload);
            var dur = response.DataUnitReference;
            for (var i = 0; response.HasMoreData; i++)
            {
                if (i == MaxFragments)
                {
                    throw new S7ProtocolException($"USER_DATA answer exceeds {MaxFragments} fragments");
                }
                var sequence = response.Sequence;
                response = await UserDataAsync(group, sub, r => S7Pdu.EncodeUserDataContinuation(r, group, sub, sequence),
                    cancellationToken).ConfigureAwait(false);
                if (response.DataUnitReference != dur)
                {
                    throw new S7ProtocolException("USER_DATA fragment changes the data-unit reference of the conversation");
                }
                payload.AddRange(response.Payload);
            }
            return payload.ToArray();
        }, cancellationToken);

    private Task<byte[]> UserDataSingleAsync(byte group, byte sub, Func<int, byte[]> build, CancellationToken cancellationToken) =>
        LockedAsync(async () =>
        {
            var response = await UserDataAsync(group, sub, build, cancellationToken).ConfigureAwait(false);
            if (response.HasMoreData)
            {
                throw new S7ProtocolException("USER_DATA response announces more data for a service that is never fragmented");
            }
            return response.Payload;
        }, cancellationToken);

    /// <summary>
    /// Read a system status list and return what follows its id and index: record length, record count and records
    /// (the bytes python-snap7's <c>read_szl</c> puts in <c>S7SZL.Data</c>).
    /// </summary>
    public async Task<byte[]> ReadSzlRawAsync(int id, int index = 0, CancellationToken cancellationToken = default)
    {
        var payload = await UserDataAllAsync(S7Pdu.GroupSzl, 1, r => S7Pdu.EncodeReadSzl(r, id, index), cancellationToken)
            .ConfigureAwait(false);
        if (payload.Length < 4)
        {
            throw new S7ProtocolException("SZL answer has no id and index");
        }
        return payload[4..];
    }

    /// <summary>Read a system status list.</summary>
    public async Task<Szl> ReadSzlAsync(int id, int index = 0, CancellationToken cancellationToken = default)
    {
        var raw = await ReadSzlRawAsync(id, index, cancellationToken).ConfigureAwait(false);
        if (raw.Length < 4)
        {
            throw new S7ProtocolException("SZL payload has no header");
        }
        return new Szl(id, index, raw[0] << 8 | raw[1], raw[2] << 8 | raw[3], raw[4..]);
    }

    /// <summary>The SZL ids the PLC supports (SZL 0x0000).</summary>
    public async Task<int[]> ReadSzlListAsync(CancellationToken cancellationToken = default)
    {
        var szl = await ReadSzlAsync(0, 0, cancellationToken).ConfigureAwait(false);
        return Enumerable.Range(0, szl.Data.Length / 2).Select(i => szl.Data[2 * i] << 8 | szl.Data[2 * i + 1]).ToArray();
    }

    /// <summary>The CPU's identification (SZL 0x001C).</summary>
    public async Task<CpuInfo> GetCpuInfoAsync(CancellationToken cancellationToken = default) =>
        SzlRecords.CpuInfo(await ReadSzlRawAsync(0x001C, 0, cancellationToken).ConfigureAwait(false));

    /// <summary>The CPU's operating state (SZL 0x0424).</summary>
    public async Task<CpuStatus> GetCpuStateAsync(CancellationToken cancellationToken = default) =>
        SzlRecords.CpuState(await ReadSzlRawAsync(0x0424, 0, cancellationToken).ConfigureAwait(false))
            ?? throw new S7ProtocolException("CPU state answer is too short");

    /// <summary>The communication processor's limits (SZL 0x0131 index 1).</summary>
    public async Task<CpInfo> GetCpInfoAsync(CancellationToken cancellationToken = default) =>
        SzlRecords.CpInfo(await ReadSzlRawAsync(0x0131, 1, cancellationToken).ConfigureAwait(false));

    /// <summary>The CPU's order code and version (SZL 0x0011).</summary>
    public async Task<OrderCode> GetOrderCodeAsync(CancellationToken cancellationToken = default) =>
        SzlRecords.OrderCode(await ReadSzlRawAsync(0x0011, 0, cancellationToken).ConfigureAwait(false));

    /// <summary>The CPU's protection settings (SZL 0x0232 index 4).</summary>
    public async Task<Protection> GetProtectionAsync(CancellationToken cancellationToken = default) =>
        SzlRecords.Protection(await ReadSzlRawAsync(0x0232, 4, cancellationToken).ConfigureAwait(false));

    /// <summary>The diagnostic buffer (SZL 0x00A0).</summary>
    public async Task<List<DiagnosticEntry>> ReadDiagnosticBufferAsync(CancellationToken cancellationToken = default) =>
        SzlRecords.ParseDiagnosticBuffer(await ReadSzlAsync(0x00A0, 0, cancellationToken).ConfigureAwait(false));

    /// <summary>Read the PLC clock.</summary>
    public async Task<PlcDateTime> GetPlcDateTimeAsync(CancellationToken cancellationToken = default) =>
        S7Pdu.DecodePlcDateTime(await UserDataSingleAsync(S7Pdu.GroupTime, 1, S7Pdu.EncodeReadClock, cancellationToken)
            .ConfigureAwait(false));

    /// <summary>Set the PLC clock.</summary>
    public async Task SetPlcDateTimeAsync(DateTime time, CancellationToken cancellationToken = default)
    {
        var payload = S7Pdu.EncodePlcDateTime(new PlcDateTime(time.Year, time.Month, time.Day, time.Hour, time.Minute, time.Second,
            time.Millisecond, S7Pdu.Weekday(time)));
        await UserDataSingleAsync(S7Pdu.GroupTime, 2, r => S7Pdu.EncodeSetClock(r, payload), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Set the PLC clock to this computer's local time.</summary>
    public Task SetPlcSystemDateTimeAsync(CancellationToken cancellationToken = default) =>
        SetPlcDateTimeAsync(DateTime.Now, cancellationToken);

    /// <summary>Send the session password (one to eight ASCII characters).</summary>
    public async Task SetSessionPasswordAsync(string password, CancellationToken cancellationToken = default)
    {
        var encoded = S7Items.EncodePassword(password);
        await UserDataSingleAsync(S7Pdu.GroupSecurity, 1, r => S7Pdu.EncodeSetPassword(r, encoded), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Clear the session password.</summary>
    public async Task ClearSessionPasswordAsync(CancellationToken cancellationToken = default) =>
        await UserDataSingleAsync(S7Pdu.GroupSecurity, 2, S7Pdu.EncodeClearPassword, cancellationToken).ConfigureAwait(false);

    /// <summary>Count the blocks of each type.</summary>
    public async Task<BlockCounts> ListBlocksAsync(CancellationToken cancellationToken = default) =>
        S7Pdu.DecodeBlockCounts(await UserDataSingleAsync(S7Pdu.GroupBlockInfo, 1, S7Pdu.EncodeListBlocks, cancellationToken)
            .ConfigureAwait(false));

    /// <summary>List the blocks of one type.</summary>
    public async Task<List<BlockEntry>> ListBlocksOfTypeAsync(BlockType type, CancellationToken cancellationToken = default) =>
        S7Pdu.DecodeBlockEntries(await UserDataAllAsync(S7Pdu.GroupBlockInfo, 2, r => S7Pdu.EncodeListBlocksOfType(r, type),
            cancellationToken).ConfigureAwait(false));

    /// <summary>One block's information.</summary>
    public async Task<BlockInfo> GetBlockInfoAsync(BlockType type, int number, CancellationToken cancellationToken = default) =>
        S7Pdu.DecodeBlockInfo(await UserDataSingleAsync(S7Pdu.GroupBlockInfo, 3, r => S7Pdu.EncodeGetBlockInfo(r, type, number),
            cancellationToken).ConfigureAwait(false));

    // ---- blocks ----

    /// <summary>Upload a whole block, its header and footer included (python-snap7's <c>full_upload</c>).</summary>
    public Task<byte[]> FullUploadAsync(BlockType type, int number, CancellationToken cancellationToken = default) =>
        LockedAsync(async () =>
        {
            var reference = NextReference();
            var response = await ExchangeAsync(reference, S7Pdu.EncodeStartUpload(reference, type, number), cancellationToken)
                .ConfigureAwait(false);
            var start = S7Pdu.DecodeStartUpload(reference, response);
            var data = new List<byte>();
            for (var i = 0; ; i++)
            {
                if (i == MaxUploadFragments)
                {
                    throw new S7ProtocolException($"upload exceeds {MaxUploadFragments} fragments");
                }
                reference = NextReference();
                response = await ExchangeAsync(reference, S7Pdu.EncodeUpload(reference, start.UploadId), cancellationToken)
                    .ConfigureAwait(false);
                var fragment = S7Pdu.DecodeUploadFragment(reference, response);
                data.AddRange(fragment.Data);
                if (fragment.IsLast)
                {
                    break;
                }
            }
            reference = NextReference();
            response = await ExchangeAsync(reference, S7Pdu.EncodeEndUpload(reference, start.UploadId), cancellationToken)
                .ConfigureAwait(false);
            S7Pdu.DecodeEndUpload(reference, response);
            return data.ToArray();
        }, cancellationToken);

    /// <summary>
    /// Upload a DB's MC7 code: as many bytes after the 36-byte compact header as the header declares (python-snap7's
    /// <c>upload</c>).
    /// </summary>
    public async Task<byte[]> UploadAsync(int number, CancellationToken cancellationToken = default)
    {
        var data = await FullUploadAsync(BlockType.DB, number, cancellationToken).ConfigureAwait(false);
        if (data.Length < 36)
        {
            throw new S7ProtocolException("first upload response is missing its compact block header");
        }
        // The MC7 code: as many bytes after the header as it declares; a footer follows them.
        var size = data[34] << 8 | data[35];
        if (36 + size > data.Length)
        {
            throw new S7ProtocolException($"uploaded block declares {size} bytes of MC7 code but holds {data.Length - 36}");
        }
        return data[36..(36 + size)];
    }

    /// <summary>
    /// Download a data block (python-snap7's <c>download</c>). A negative number takes it from the block header (bytes 6
    /// and 7). The PLC drives the transfer; a failure after it has started closes the connection.
    /// </summary>
    public Task DownloadAsync(byte[] data, int number = -1, CancellationToken cancellationToken = default) =>
        LockedAsync(async () =>
        {
            if (number < 0)
            {
                number = data.Length >= 8 ? data[6] << 8 | data[7] : 1;
            }
            var mc7 = data.Length;
            if (data.Length >= 36 && data[2] == 1 && data[4] == 5)
            {
                mc7 = data[34] << 8 | data[35];
            }
            else if (data.Length >= 36)
            {
                mc7 = data.Length - 36;
            }
            var reference = NextReference();
            S7Response response;
            try
            {
                response = await ExchangeAsync(reference, S7Pdu.EncodeRequestDownload(reference, BlockType.DB, number, data.Length, mc7),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Abort(); // the PLC may have started the download, and then refuses every other job
                throw;
            }
            S7Pdu.DecodeRequestDownloadAck(reference, response);
            try
            {
                var slice = PduLength - 18;
                if (slice <= 0)
                {
                    throw new S7ProtocolException("negotiated PDU is too small for a download");
                }
                var offset = 0;
                for (var i = 0; ; i++)
                {
                    if (i == MaxUploadFragments)
                    {
                        throw new S7ProtocolException($"download exceeds {MaxUploadFragments} fragments");
                    }
                    var job = await ReceiveJobAsync(S7Pdu.DownloadFunction, number, cancellationToken).ConfigureAwait(false);
                    var fragment = data[offset..Math.Min(offset + slice, data.Length)];
                    offset += fragment.Length;
                    var last = offset == data.Length;
                    await Transport.SendAsync(S7Pdu.EncodeDownloadFragmentResponse(job.Reference, last, fragment), cancellationToken)
                        .ConfigureAwait(false);
                    if (last)
                    {
                        break;
                    }
                }
                var ended = await ReceiveJobAsync(S7Pdu.DownloadEndedFunction, number, cancellationToken).ConfigureAwait(false);
                await Transport.SendAsync(S7Pdu.EncodeDownloadEndedResponse(ended.Reference), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is S7Exception or ArgumentException or OperationCanceledException)
            {
                Abort();
                throw;
            }
            return true;
        }, cancellationToken);

    private async Task<S7Job> ReceiveJobAsync(byte function, int number, CancellationToken cancellationToken)
    {
        var job = S7Pdu.DecodeJob(await Transport.ReceiveAsync(cancellationToken).ConfigureAwait(false));
        S7Pdu.ValidateDownloadServiceRequest(job, function, BlockType.DB, number);
        return job;
    }

    private async Task ControlAsync(byte function, Func<int, byte[]> build, CancellationToken cancellationToken)
    {
        var (reference, response) = await JobAsync(build, cancellationToken).ConfigureAwait(false);
        S7Pdu.DecodePlcControl(reference, function, response);
    }

    /// <summary>Delete a block.</summary>
    public Task DeleteAsync(BlockType type, int number, CancellationToken cancellationToken = default) =>
        ControlAsync(S7Pdu.StartFunction, r => S7Pdu.EncodeDeleteBlock(r, type, number), cancellationToken);

    /// <summary>Stop the CPU.</summary>
    public Task PlcStopAsync(CancellationToken cancellationToken = default) =>
        ControlAsync(S7Pdu.StopFunction, S7Pdu.EncodePlcStop, cancellationToken);

    /// <summary>Restart the CPU (warm restart).</summary>
    public Task PlcHotStartAsync(CancellationToken cancellationToken = default) =>
        ControlAsync(S7Pdu.StartFunction, S7Pdu.EncodePlcHotStart, cancellationToken);

    /// <summary>Start the CPU from cold.</summary>
    public Task PlcColdStartAsync(CancellationToken cancellationToken = default) =>
        ControlAsync(S7Pdu.StartFunction, S7Pdu.EncodePlcColdStart, cancellationToken);

    /// <summary>Compress the PLC's memory.</summary>
    public Task CompressAsync(CancellationToken cancellationToken = default) =>
        ControlAsync(S7Pdu.StartFunction, S7Pdu.EncodeCompress, cancellationToken);

    /// <summary>Copy the PLC's RAM to ROM.</summary>
    public Task CopyRamToRomAsync(CancellationToken cancellationToken = default) =>
        ControlAsync(S7Pdu.StartFunction, S7Pdu.EncodeCopyRamToRom, cancellationToken);
}
