namespace S7.Ppi;

/// <summary>
/// An <see cref="IPpiPort"/> over a stream, such as <c>System.IO.Ports.SerialPort.BaseStream</c> opened at the PPI
/// settings (8 data bits, even parity, one stop bit; 9600 baud by default) with a read timeout. A read that gets no
/// byte in time (a timeout, or the end of the stream) answers null.
/// </summary>
public sealed class StreamPpiPort(Stream stream) : IPpiPort
{
    /// <inheritdoc />
    public byte[]? Read(int count)
    {
        var data = new byte[count];
        var got = 0;
        try
        {
            while (got < count)
            {
                var n = stream.Read(data, got, count - got);
                if (n <= 0)
                {
                    return null;
                }
                got += n;
            }
        }
        catch (Exception e) when (e is TimeoutException or IOException)
        {
            return null;
        }
        return data;
    }

    /// <inheritdoc />
    public void Write(byte[] data)
    {
        stream.Write(data, 0, data.Length);
        stream.Flush();
    }
}

/// <summary>
/// A minimal S7-200 client over PPI (python-snap7's <c>PPIClient</c>): one serial master, one slave station. Reads and
/// writes S, SM, AI, AQ, I, Q, M, V, C and T memory; V memory is DB 1 on the wire.
/// </summary>
public sealed class PpiClient
{
    private readonly object _lock = new();
    private readonly IPpiPort _port;
    private readonly PpiLink _link;
    private int _reference;

    /// <summary>A client of <paramref name="station"/> on <paramref name="port"/>, sending as <paramref name="localStation"/>.</summary>
    public PpiClient(IPpiPort port, int station = 2, int localStation = 0, int retries = 3)
    {
        if (station is < 0 or > 126 || localStation is < 0 or > 126)
        {
            throw new ArgumentException("PPI station addresses are 0 to 126");
        }
        if (retries < 1)
        {
            throw new ArgumentException("retries must be at least 1");
        }
        _port = port;
        _link = new PpiLink(station, localStation, retries);
    }

    /// <summary>The PDU length negotiated by <see cref="Connect"/>, at most 246.</summary>
    public int PduLength { get; private set; } = 240;

    /// <summary>Whether <see cref="Connect"/> succeeded.</summary>
    public bool Connected { get; private set; }

    private S7Response Exchange(Func<int, byte[]> build, out int reference)
    {
        lock (_lock)
        {
            _reference = (_reference + 1) & 0xFFFF;
            reference = _reference;
            var result = _link.Exchange(_port, build(reference));
            if (result.Payload is null)
            {
                throw result.Error switch
                {
                    PpiExchangeError.Connection => new S7ConnectionException("PPI response was not available"),
                    PpiExchangeError.Value => new ArgumentException("PPI request too long"),
                    _ => new S7ProtocolException("invalid PPI exchange"),
                };
            }
            return S7Pdu.DecodeResponse(result.Payload);
        }
    }

    /// <summary>Negotiate the S7 PDU length.</summary>
    public PpiClient Connect()
    {
        var response = Exchange(r => S7Pdu.EncodeSetupCommunication(r, 1, 1, PduLength), out var reference);
        S7Pdu.ValidateResponse(response, reference, S7Pdu.SetupCommunicationFunction);
        if (response.Parameters.Length >= 8)
        {
            PduLength = Math.Min(response.Parameters[6] << 8 | response.Parameters[7], 246);
        }
        Connected = true;
        return this;
    }

    private void RequireConnected()
    {
        if (!Connected)
        {
            throw new S7ConnectionException("PPI client is not connected");
        }
    }

    /// <summary>Read <paramref name="count"/> items: bytes for S, SM, I, Q, M and V, 16-bit items for AI, AQ, C and T.</summary>
    public byte[] ReadArea(PpiArea area, int start, int count)
    {
        RequireConnected();
        var response = Exchange(r => PpiRequests.Read(r, area, start, count, PduLength), out var reference);
        S7Pdu.ValidateResponse(response, reference, S7Pdu.ReadFunction);
        if (response.Parameters.Length != 2 || response.Parameters[1] != 1 || response.Data.Length < 4)
        {
            throw new S7ProtocolException("expected one read response item");
        }
        var d = response.Data;
        if (d[0] != 0xFF)
        {
            throw new S7ProtocolException($"read item failed: {ErrorTexts.ReturnCode(d[0])} (0x{d[0]:x2})", d[0]);
        }
        var length = d[2] << 8 | d[3];
        var size = d[1] is S7Pdu.ByteTransportSize or 5 ? length / 8 : length;
        var expected = count * PpiRequests.ItemSize(PpiRequests.AreaSpec(area).WordLen);
        if (size != expected || d.Length != 4 + size)
        {
            throw new S7ProtocolException($"expected {expected} response bytes, got {size}");
        }
        return d[4..];
    }

    /// <summary>Write items to an area.</summary>
    public void WriteArea(PpiArea area, int start, byte[] data)
    {
        RequireConnected();
        var response = Exchange(r => PpiRequests.Write(r, area, start, data, PduLength), out var reference);
        S7Items.DecodeWrite(reference, 1, response)[0].ThrowIfFailed();
    }

    /// <summary>Read V memory bytes.</summary>
    public byte[] VRead(int start, int size) => ReadArea(PpiArea.V, start, size);

    /// <summary>Write V memory bytes.</summary>
    public void VWrite(int start, byte[] data) => WriteArea(PpiArea.V, start, data);
}
