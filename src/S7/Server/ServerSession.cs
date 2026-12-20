// python-snap7's server ISO connection (Server._handle_client over ServerISOConnection), as s7-lean's
// LeanS7/ServerSession.lean models it.
namespace S7.Server;

/// <summary>What the server keeps of a COTP connection request (<c>_parse_cotp_cr</c>).</summary>
public sealed record IsoConnection(int DstRef, byte TpduSize = 0x0A, byte[]? Calling = null, byte[]? Called = null);

/// <summary>The server's ISO-on-TCP framing: connection request and confirmation, data frames, disconnect.</summary>
public static class ServerIso
{
    /// <summary>The most bytes one reassembled PDU may have.</summary>
    public const int MaxReassembled = 1024 * 1024;

    /// <summary><c>_parse_cotp_cr</c> on a COTP payload; null when it is not a connection request.</summary>
    public static IsoConnection? ParseConnectionRequest(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 7 || payload[1] != 0xE0)
        {
            return null;
        }
        var iso = new IsoConnection(ServerModel.Val16(payload[4], payload[5]));
        var rest = payload[7..];
        while (rest.Length >= 2)
        {
            var code = rest[0];
            int len = rest[1];
            rest = rest[2..];
            if (rest.Length < len)
            {
                break;
            }
            var value = rest[..len].ToArray();
            iso = code switch
            {
                0xC0 when value is [var e] && e is >= 7 and <= 13 => iso with { TpduSize = e },
                0xC1 => iso with { Calling = value },
                0xC2 => iso with { Called = value },
                _ => iso,
            };
            rest = rest[len..];
        }
        return iso;
    }

    /// <summary>A TPKT frame around <paramref name="payload"/>.</summary>
    public static byte[] Tpkt(ReadOnlySpan<byte> payload) => [3, 0, .. ServerModel.Be16(payload.Length + 4), .. payload];

    private static byte[] TsapParam(byte code, byte[]? v) => v is null ? [] : [code, (byte)v.Length, .. v];

    /// <summary><c>_build_cotp_cc</c> in a TPKT frame; null where python-snap7's <c>struct.pack</c> raises.</summary>
    public static byte[]? ConnectionConfirm(IsoConnection iso)
    {
        byte[] parameters = [0xC0, 1, iso.TpduSize, .. TsapParam(0xC1, iso.Calling), .. TsapParam(0xC2, iso.Called)];
        if (6 + parameters.Length > 255)
        {
            return null;
        }
        return Tpkt([(byte)(6 + parameters.Length), 0xD0, .. ServerModel.Be16(iso.DstRef), .. ServerModel.Be16(1), 0, .. parameters]);
    }

    /// <summary><c>_build_cotp_dc</c> in a TPKT frame.</summary>
    public static byte[] DisconnectConfirm(IsoConnection iso) => Tpkt([5, 0xC0, .. ServerModel.Be16(iso.DstRef), .. ServerModel.Be16(1)]);

    /// <summary><c>send_data</c>: one data frame; null where the TPKT length does not fit 16 bits.</summary>
    public static byte[]? DataFrame(ReadOnlySpan<byte> data) =>
        data.Length + 7 > 65535 ? null : Tpkt([2, 0xF0, 0x80, .. data]);

    /// <summary>
    /// <c>_handle_client</c> on the bytes one client sends: what the server sends back. Updates <paramref name="state"/>;
    /// the client's upload and download end with the connection.
    /// </summary>
    public static byte[] Session(ServerClock now, ServerState state, byte[] stream)
    {
        var output = new List<byte>();
        try
        {
            // accept_connection
            if (stream.Length < 4 || stream[0] != 3)
            {
                return [];
            }
            var len = ServerModel.Val16(stream[2], stream[3]);
            if (len < 4 || stream.Length - 4 < len - 4)
            {
                return [];
            }
            if (ParseConnectionRequest(stream.AsSpan(4, len - 4)) is not { } iso || ConnectionConfirm(iso) is not { } cc)
            {
                return [];
            }
            output.AddRange(cc);
            var pos = len;
            while (true)
            {
                // receive_data
                var pdu = new List<byte>();
                while (true)
                {
                    if (stream.Length - pos < 4 || stream[pos] != 3)
                    {
                        return [.. output];
                    }
                    var l = ServerModel.Val16(stream[pos + 2], stream[pos + 3]);
                    if (l <= 4 || stream.Length - pos - 4 < l - 4 || l - 4 < 3)
                    {
                        return [.. output];
                    }
                    var t = stream[pos + 5];
                    var eot = stream[pos + 6];
                    var fragment = stream.AsSpan(pos + 7, l - 7);
                    pos += l;
                    if (t == 0x80)
                    {
                        output.AddRange(DisconnectConfirm(iso));
                        return [.. output];
                    }
                    if (t != 0xF0 || pdu.Count + fragment.Length > MaxReassembled)
                    {
                        return [.. output];
                    }
                    pdu.AddRange(fragment);
                    if ((eot & 0x80) != 0)
                    {
                        break;
                    }
                }
                foreach (var frame in ServerModel.Serve(now, state, [.. pdu]))
                {
                    if (DataFrame(frame) is not { } bytes)
                    {
                        return [.. output];
                    }
                    output.AddRange(bytes);
                }
            }
        }
        finally
        {
            state.EndClient();
        }
    }
}
