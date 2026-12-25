using System.Net;

namespace S7.Server;

/// <summary>Server event codes, as python-snap7's server reports them (native Snap7's <c>evc*</c> values).</summary>
public static class SrvEventCode
{
    public const uint ServerStarted = 0x00000001;
    public const uint ServerStopped = 0x00000002;
    public const uint ListenerCannotStart = 0x00000004;
    public const uint ClientAdded = 0x00000008;
    public const uint ClientNoRoom = 0x00000020;
    public const uint ClientException = 0x00000040;
    public const uint ClientDisconnected = 0x00000080;
    public const uint DataRead = 0x00020000;
    public const uint DataWrite = 0x00040000;
}

/// <summary>python-snap7's <c>SrvArea</c> codes, which data events carry in <c>Param1</c> (not the wire area codes).</summary>
public static class SrvAreaCode
{
    public const ushort PE = 0;
    public const ushort PA = 1;
    public const ushort MK = 2;
    public const ushort CT = 3;
    public const ushort TM = 4;
    public const ushort DB = 5;
}

/// <summary>Which mask: the event mask filters the events callback, the log mask the event queue.</summary>
public enum MaskKind
{
    Event,
    Log,
}

/// <summary>
/// One server event (Snap7's <c>TSrvEvent</c>). <c>Sender</c> is the client's IPv4 address as a number (0 for the
/// server's own events). A data event (<see cref="SrvEventCode.DataRead"/>, <see cref="SrvEventCode.DataWrite"/>: an
/// item a client read or wrote successfully) has <c>Param1</c> the <c>SrvArea</c> code, <c>Param2</c> the DB number,
/// <c>Param3</c> the first byte and <c>Param4</c> the size in bytes.
/// </summary>
public sealed record SrvEvent(DateTime Time, uint Sender, uint Code, ushort RetCode, ushort Param1, ushort Param2,
    ushort Param3, ushort Param4)
{
    /// <summary>python-snap7's text for the event (<c>Srv_EventText</c>).</summary>
    public string Text => S7Server.EventText(Code);
}

/// <summary>
/// Serves a client's read or write item instead of the registered areas: a read fills <paramref name="data"/> (for a
/// BIT item, the whole byte at <c>Start</c>; the server takes the bit), a write gets the bytes (for a BIT item, one
/// byte holding 0 or 1). Returns true when it served the item, false to answer "object does not exist".
/// </summary>
public delegate bool RwAreaCallback(uint sender, SrvAccess access, byte[] data);

public sealed partial class S7Server
{
    /// <summary>The client limit a new server starts with, python-snap7's default.</summary>
    public const int DefaultMaxClients = 64;

    private const int QueueCapacity = 1024;

    private readonly object _callbackGate = new();
    private readonly object _eventGate = new();
    private readonly object _rwGate = new();
    private readonly Queue<SrvEvent> _queue = new();
    private uint _eventMask = 0xFFFFFFFF;
    private uint _logMask = 0xFFFFFFFF;
    private Action<SrvEvent>? _onEvent;
    private Action<SrvEvent>? _onRead;
    private RwAreaCallback? _onRw;
    private readonly HashSet<(byte, long)> _locked = [];
    private TaskCompletionSource _areaFree = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _maxClients = DefaultMaxClients;

    /// <summary>python-snap7's text for an event code (<c>Srv_EventText</c>).</summary>
    public static string EventText(uint code) => code switch
    {
        SrvEventCode.ServerStarted => "Server started",
        SrvEventCode.ServerStopped => "Server stopped",
        SrvEventCode.ListenerCannotStart => "Listener cannot start",
        SrvEventCode.ClientAdded => "Client connected",
        SrvEventCode.ClientNoRoom => "Client rejected: no room",
        SrvEventCode.ClientException => "Client exception",
        SrvEventCode.ClientDisconnected => "Client disconnected",
        SrvEventCode.DataRead => "Read operation completed",
        SrvEventCode.DataWrite => "Write operation completed",
        _ => $"Event code: 0x{code:x6}",
    };

    private static ushort SrvArea(byte code) => code switch
    {
        0x81 => SrvAreaCode.PE,
        0x82 => SrvAreaCode.PA,
        0x83 => SrvAreaCode.MK,
        0x1C => SrvAreaCode.CT,
        0x1D => SrvAreaCode.TM,
        _ => SrvAreaCode.DB,
    };

    private static uint SenderOf(EndPoint? endpoint)
    {
        if (endpoint is not IPEndPoint ip)
        {
            return 0;
        }
        var address = ip.Address.IsIPv4MappedToIPv6 ? ip.Address.MapToIPv4() : ip.Address;
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return 0;
        }
        var b = address.GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }

    /// <summary>Queue an event (if it passes the log mask) and give it to the callbacks, one event at a time.</summary>
    private void Emit(SrvEvent e)
    {
        lock (_callbackGate)
        {
            Action<SrvEvent>? toEvent;
            Action<SrvEvent>? toRead;
            lock (_eventGate)
            {
                if ((e.Code & _logMask) != 0)
                {
                    if (_queue.Count == QueueCapacity)
                    {
                        _queue.Dequeue();
                    }
                    _queue.Enqueue(e);
                }
                toEvent = (e.Code & _eventMask) != 0 ? _onEvent : null;
                toRead = e.Code == SrvEventCode.DataRead ? _onRead : null;
            }
            // A callback's exception must not stop the server.
            try
            {
                toRead?.Invoke(e);
                toEvent?.Invoke(e);
            }
            catch (Exception)
            {
            }
        }
    }

    private void Emit(uint code, uint sender) => Emit(new SrvEvent(DateTime.Now, sender, code, 0, 0, 0, 0, 0));

    /// <summary>
    /// Set the function every event that passes the event mask is given to (<c>Srv_SetEventsCallback</c>); null removes
    /// it. It runs on a server task, one event at a time, and may call the server's other methods but not set a
    /// callback. Once this returns, the callback it replaced is not running.
    /// </summary>
    public void SetEventsCallback(Action<SrvEvent>? callback)
    {
        lock (_callbackGate)
        {
            lock (_eventGate)
            {
                _onEvent = callback;
            }
        }
    }

    /// <summary>Set the function every data read event is given to, whatever the masks (<c>Srv_SetReadEventsCallback</c>).</summary>
    public void SetReadEventsCallback(Action<SrvEvent>? callback)
    {
        lock (_callbackGate)
        {
            lock (_eventGate)
            {
                _onRead = callback;
            }
        }
    }

    /// <summary>Take the oldest event of the queue (<c>Srv_PickEvent</c>); it keeps the last 1024 that passed the log mask.</summary>
    public bool TryPickEvent(out SrvEvent? e)
    {
        lock (_eventGate)
        {
            return _queue.TryDequeue(out e);
        }
    }

    /// <summary>Empty the event queue (<c>Srv_ClearEvents</c>).</summary>
    public void ClearEvents()
    {
        lock (_eventGate)
        {
            _queue.Clear();
        }
    }

    /// <summary>The event or log mask; both start as 0xFFFFFFFF. An event passes when its code and the mask share a bit.</summary>
    public uint GetMask(MaskKind kind)
    {
        lock (_eventGate)
        {
            return kind == MaskKind.Event ? _eventMask : _logMask;
        }
    }

    /// <summary>Set the event or log mask (<c>Srv_SetMask</c>).</summary>
    public void SetMask(MaskKind kind, uint mask)
    {
        lock (_eventGate)
        {
            if (kind == MaskKind.Event)
            {
                _eventMask = mask;
            }
            else
            {
                _logMask = mask;
            }
        }
    }

    /// <summary>
    /// Hold off client reads and writes of one registered area until <see cref="UnlockArea"/> (<c>Srv_LockArea</c>), for
    /// example to change several values at once. Waits while a client request or another thread holds the area. False
    /// when the area is not registered.
    /// </summary>
    public bool LockArea(Area area, int index)
    {
        var key = ((byte)area, (long)index);
        lock (_gate)
        {
            while (_locked.Contains(key))
            {
                Monitor.Wait(_gate);
            }
            if (!_areas.Exists(a => a.Code == (byte)area && a.Index == index))
            {
                return false;
            }
            _locked.Add(key);
            return true;
        }
    }

    /// <summary>Release an area <see cref="LockArea"/> locked (<c>Srv_UnlockArea</c>); false when it was not locked.</summary>
    public bool UnlockArea(Area area, int index)
    {
        lock (_gate)
        {
            if (!_locked.Remove(((byte)area, (long)index)))
            {
                return false;
            }
            Monitor.PulseAll(_gate);
            var freed = _areaFree;
            _areaFree = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            freed.TrySetResult();
            return true;
        }
    }

    /// <summary>
    /// Serve every read and write item with <paramref name="callback"/> instead of the registered areas
    /// (<c>Srv_SetRWAreaCallback</c>); null goes back to the areas. It runs on a server task, one call at a time, and may
    /// call the server's other methods but not this one. Area locks do not apply while it is set.
    /// </summary>
    public void SetRwAreaCallback(RwAreaCallback? callback)
    {
        lock (_rwGate)
        {
            _onRw = callback;
        }
    }

    /// <summary>
    /// The number of clients served at once; one more is refused with a <see cref="SrvEventCode.ClientNoRoom"/> event.
    /// Starts as <see cref="DefaultMaxClients"/>.
    /// </summary>
    public int MaxClients
    {
        get => Volatile.Read(ref _maxClients);
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            Volatile.Write(ref _maxClients, value);
        }
    }

    private sealed class ClientHooks(uint sender, RwAreaCallback? rw) : IItemHooks
    {
        public List<SrvEvent> Pending { get; } = [];

        public bool ServesItems => rw is not null;

        public bool Rw(SrvAccess access, byte[] data) => rw is not null && rw(sender, access, data);

        public void After(SrvAccess a)
        {
            if (a.Result == 0xFF)
            {
                Pending.Add(new SrvEvent(DateTime.Now, sender, a.Write ? SrvEventCode.DataWrite : SrvEventCode.DataRead, 0,
                    SrvArea(a.Area), (ushort)a.Index, (ushort)a.Start, (ushort)a.Size));
            }
        }
    }

    /// <summary>
    /// Serve one PDU: with the read/write area callback when one is set and the PDU is a read or write job, else from
    /// the areas once no item's area is locked. Returns the replies and the data events.
    /// </summary>
    private async Task<(List<byte[]> Replies, List<SrvEvent> Events)> ServePduAsync(ServerState state, byte[] pdu, uint sender,
        CancellationToken cancellationToken)
    {
        var now = ServerClock.Of(Clock());
        var areas = ServerModel.ItemAreas(pdu);
        while (true)
        {
            // python-snap7 serves one request at a time; LockAsync holds this off too
            await _serve.WaitAsync(cancellationToken).ConfigureAwait(false);
            Task wait;
            try
            {
                if (areas.Count > 0)
                {
                    lock (_rwGate)
                    {
                        if (_onRw is { } rw)
                        {
                            var hooks = new ClientHooks(sender, rw);
                            var scratch = new ServerState(0, []) { Hooks = hooks };
                            CopySession(state, scratch);
                            var replies = ServerModel.Serve(now, scratch, pdu);
                            CopySession(scratch, state);
                            return (replies, hooks.Pending);
                        }
                    }
                }
                lock (_gate)
                {
                    if (!areas.Exists(a => _locked.Contains(a)))
                    {
                        var hooks = new ClientHooks(sender, null);
                        state.Cpu = _cpu;
                        state.Hooks = hooks;
                        var replies = ServerModel.Serve(now, state, pdu);
                        state.Hooks = null;
                        _cpu = state.Cpu;
                        return (replies, hooks.Pending);
                    }
                    wait = _areaFree.Task;
                }
            }
            finally
            {
                _serve.Release();
            }
            // wait for an unlock without holding off requests to other areas
            await wait.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static void CopySession(ServerState from, ServerState to)
    {
        to.Upload = from.Upload;
        to.Download = from.Download;
    }
}
