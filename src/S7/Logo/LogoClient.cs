using System.Numerics;

namespace S7.Logo;

/// <summary>
/// A Siemens LOGO! client (python-snap7's <c>Logo</c>): connects with explicit TSAPs and reads and writes VM addresses
/// (<c>V10.3</c>, <c>V10</c>, <c>VW12</c>, <c>VD20</c>), which the LOGO! serves as DB 1.
/// </summary>
public sealed class LogoClient : IAsyncDisposable, IDisposable
{
    private const int VmDb = 1;

    private LogoClient(S7Client client) => Client = client;

    /// <summary>The underlying S7 client, for everything else.</summary>
    public S7Client Client { get; }

    /// <summary>
    /// Connect to a LOGO! at <paramref name="host"/>: <paramref name="localTsap"/> is the client's TSAP (e.g. 0x1000 for
    /// 10.00) and <paramref name="logoTsap"/> the LOGO!'s (e.g. 0x2000 for 20.00), as configured on the LOGO!.
    /// </summary>
    public static async Task<LogoClient> ConnectAsync(string host, int localTsap, int logoTsap, int port = 102,
        CancellationToken cancellationToken = default)
    {
        var options = new S7ClientOptions { Port = port, LocalTsap = localTsap };
        return new LogoClient(await S7Client.ConnectTsapAsync(host, localTsap, [(byte)(logoTsap >> 8), (byte)logoTsap], options,
            cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Connect to a LOGO! (blocking).</summary>
    public static LogoClient Connect(string host, int localTsap, int logoTsap, int port = 102) =>
        ConnectAsync(host, localTsap, logoTsap, port).GetAwaiter().GetResult();

    /// <summary>Read a VM address: a bit (0 or 1), an unsigned byte, or a signed word or double word.</summary>
    public async Task<long> ReadAsync(string vmAddress, CancellationToken cancellationToken = default)
    {
        var address = VmAddress.Parse(vmAddress);
        var (offset, size) = address.Access;
        var data = await Client.ReadAreaAsync(Area.DB, VmDb, checked((int)offset), size, WordLen.Byte, cancellationToken).ConfigureAwait(false);
        return address.Decode(data) ?? throw new S7ProtocolException("LOGO! answered with the wrong number of bytes");
    }

    /// <summary>Write a VM address; a bit write reads its byte first and keeps the other bits.</summary>
    public async Task WriteAsync(string vmAddress, long value, CancellationToken cancellationToken = default)
    {
        var address = VmAddress.Parse(vmAddress);
        var (offset, size) = address.Access;
        byte current = 0;
        if (address.Kind == VmKind.Bit)
        {
            current = (await Client.ReadAreaAsync(Area.DB, VmDb, checked((int)offset), 1, WordLen.Byte, cancellationToken)
                .ConfigureAwait(false))[0];
        }
        var bytes = address.Encode(new BigInteger(value), current)
            ?? throw new ArgumentOutOfRangeException(nameof(value), $"{value} does not fit {vmAddress}");
        await Client.WriteAreaAsync(Area.DB, VmDb, checked((int)offset), bytes, WordLen.Byte, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Read a VM address (blocking).</summary>
    public long Read(string vmAddress) => ReadAsync(vmAddress).GetAwaiter().GetResult();

    /// <summary>Write a VM address (blocking).</summary>
    public void Write(string vmAddress, long value) => WriteAsync(vmAddress, value).GetAwaiter().GetResult();

    /// <inheritdoc />
    public ValueTask DisposeAsync() => Client.DisposeAsync();

    /// <inheritdoc />
    public void Dispose() => Client.Dispose();
}
