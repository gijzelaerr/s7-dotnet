using System.Net;
using System.Net.Sockets;

namespace S7.Server;

/// <summary>What happened on a server connection, for <see cref="S7Server.ClientEvent"/>.</summary>
public enum ServerEventKind
{
    ClientConnected,
    ClientDisconnected,
    Request,
    ClientRejected,
}

/// <summary>A server event: what happened, the client's address, and for requests the PDU received.</summary>
public sealed record ServerEvent(ServerEventKind Kind, EndPoint? Client, byte[]? Pdu = null);

/// <summary>
/// A PLC emulator on TCP (python-snap7's <c>snap7.server.Server</c>): it answers S7 jobs from the registered areas, with
/// the job handling of <see cref="ServerModel"/>. For tests and development, not for production use.
/// </summary>
public sealed class S7Server : IAsyncDisposable, IDisposable
{
    private readonly object _gate = new();
    private readonly List<ServerArea> _areas = [];
    private readonly SemaphoreSlim _serve = new(1, 1);
    private readonly List<Task> _clients = [];
    private TcpListener? _listener;
    private CancellationTokenSource? _stop;
    private Task? _acceptLoop;
    private byte _cpu = 8;
    private int _clientCount;

    /// <summary>Raised for each connection, disconnection and request. Handlers run on the connection's task.</summary>
    public event Action<ServerEvent>? ClientEvent;

    /// <summary>The port the server listens on, once started.</summary>
    public int Port { get; private set; }

    /// <summary>The number of connected clients.</summary>
    public int ClientCount => Volatile.Read(ref _clientCount);

    /// <summary>Whether the server is listening.</summary>
    public bool Running => _listener is not null;

    /// <summary>The CPU state clients see: RUN unless a client stopped it or <see cref="CpuStatus"/> is set.</summary>
    public CpuStatus CpuStatus
    {
        get
        {
            lock (_gate)
            {
                return _cpu switch { 8 => CpuStatus.Run, 4 => CpuStatus.Stop, _ => CpuStatus.Unknown };
            }
        }
        set
        {
            lock (_gate)
            {
                _cpu = value switch { CpuStatus.Run => 8, CpuStatus.Stop => 4, _ => 0 };
            }
        }
    }

    /// <summary>The clock the server answers with; the local time by default.</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    /// <summary>
    /// Register a memory area (python-snap7's <c>register_area</c>), replacing one with the same area and index. Client
    /// writes and downloads change <paramref name="data"/> in place; a read-only area refuses client writes with item
    /// return code 0x03.
    /// </summary>
    public void RegisterArea(Area area, int index, byte[] data, bool readOnly = false)
    {
        lock (_gate)
        {
            _areas.RemoveAll(a => a.Code == (byte)area && a.Index == index);
            _areas.Add(new ServerArea((byte)area, index, data, readOnly));
        }
    }

    /// <summary>Remove a registered area.</summary>
    public bool UnregisterArea(Area area, int index)
    {
        lock (_gate)
        {
            return _areas.RemoveAll(a => a.Code == (byte)area && a.Index == index) > 0;
        }
    }

    /// <summary>The bytes of a registered area, or null.</summary>
    public byte[]? GetArea(Area area, int index)
    {
        lock (_gate)
        {
            return _areas.Find(a => a.Code == (byte)area && a.Index == index)?.Data;
        }
    }

    /// <summary>Hold off every client request until the returned handle is disposed (python-snap7's <c>lock_area</c>).</summary>
    public async Task<IDisposable> LockAsync(CancellationToken cancellationToken = default)
    {
        await _serve.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Releaser(_serve);
    }

    private sealed class Releaser(SemaphoreSlim s) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
            {
                s.Release();
            }
        }
    }

    /// <summary>Start listening on <paramref name="port"/> (0 picks a free port) at <paramref name="address"/> (loopback by default).</summary>
    public void Start(int port = 102, IPAddress? address = null)
    {
        if (_listener is not null)
        {
            throw new InvalidOperationException("the server is already running");
        }
        var listener = new TcpListener(address ?? IPAddress.Loopback, port);
        listener.Start();
        _listener = listener;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _stop = new CancellationTokenSource();
        _acceptLoop = AcceptLoopAsync(listener, _stop.Token);
    }

    /// <summary>Stop listening and close every client connection.</summary>
    public async Task StopAsync()
    {
        if (_listener is not { } listener)
        {
            return;
        }
        _listener = null;
        _stop!.Cancel();
        listener.Stop();
        try
        {
            await _acceptLoop!.ConfigureAwait(false);
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
        Task[] clients;
        lock (_clients)
        {
            clients = [.. _clients];
        }
        await Task.WhenAll(clients).ConfigureAwait(false);
        _stop.Dispose();
    }

    /// <summary>Stop the server.</summary>
    public void Stop() => StopAsync().GetAwaiter().GetResult();

    /// <inheritdoc />
    public ValueTask DisposeAsync() => new(StopAsync());

    /// <inheritdoc />
    public void Dispose() => Stop();

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient tcp;
            try
            {
                tcp = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }
            var task = Task.Run(() => HandleClientAsync(tcp, cancellationToken), CancellationToken.None);
            lock (_clients)
            {
                _clients.RemoveAll(t => t.IsCompleted);
                _clients.Add(task);
            }
        }
    }

    private static async Task<byte[]?> ReadFrameAsync(Stream s, CancellationToken cancellationToken)
    {
        var head = new byte[4];
        try
        {
            await s.ReadExactlyAsync(head, cancellationToken).ConfigureAwait(false);
        }
        catch (EndOfStreamException)
        {
            return null;
        }
        var n = head[2] << 8 | head[3];
        if (head[0] != 3 || n < 4)
        {
            return null;
        }
        var payload = new byte[n - 4];
        try
        {
            await s.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        }
        catch (EndOfStreamException)
        {
            return null;
        }
        return payload;
    }

    private async Task HandleClientAsync(TcpClient tcp, CancellationToken cancellationToken)
    {
        var endpoint = tcp.Client.RemoteEndPoint;
        Interlocked.Increment(ref _clientCount);
        var state = new ServerState(0, _areas);
        try
        {
            using (tcp)
            {
                tcp.NoDelay = true;
                var stream = tcp.GetStream();
                // accept_connection: one connection request, answered with a confirmation.
                var cr = await ReadFrameAsync(stream, cancellationToken).ConfigureAwait(false);
                if (cr is null || ServerIso.ParseConnectionRequest(cr) is not { } iso || ServerIso.ConnectionConfirm(iso) is not { } cc)
                {
                    ClientEvent?.Invoke(new ServerEvent(ServerEventKind.ClientRejected, endpoint));
                    return;
                }
                await stream.WriteAsync(cc, cancellationToken).ConfigureAwait(false);
                ClientEvent?.Invoke(new ServerEvent(ServerEventKind.ClientConnected, endpoint));
                while (true)
                {
                    // receive_data: data frames up to the one with the EOT bit.
                    var pdu = new List<byte>();
                    while (true)
                    {
                        var frame = await ReadFrameAsync(stream, cancellationToken).ConfigureAwait(false);
                        if (frame is null || frame.Length < 3)
                        {
                            return;
                        }
                        if (frame[1] == 0x80)
                        {
                            await stream.WriteAsync(ServerIso.DisconnectConfirm(iso), cancellationToken).ConfigureAwait(false);
                            return;
                        }
                        if (frame[1] != 0xF0 || pdu.Count + frame.Length - 3 > ServerIso.MaxReassembled)
                        {
                            return;
                        }
                        pdu.AddRange(frame.AsSpan(3));
                        if ((frame[2] & 0x80) != 0)
                        {
                            break;
                        }
                    }
                    var request = pdu.ToArray();
                    ClientEvent?.Invoke(new ServerEvent(ServerEventKind.Request, endpoint, request));
                    List<byte[]> replies;
                    await _serve.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        lock (_gate)
                        {
                            state.Cpu = _cpu;
                            replies = ServerModel.Serve(ServerClock.Of(Clock()), state, request);
                            _cpu = state.Cpu;
                        }
                    }
                    finally
                    {
                        _serve.Release();
                    }
                    foreach (var reply in replies)
                    {
                        if (ServerIso.DataFrame(reply) is not { } bytes)
                        {
                            return;
                        }
                        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
        }
        finally
        {
            Interlocked.Decrement(ref _clientCount);
            ClientEvent?.Invoke(new ServerEvent(ServerEventKind.ClientDisconnected, endpoint));
        }
    }
}
