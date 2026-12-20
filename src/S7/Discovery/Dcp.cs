using System.Net;
using System.Text;

namespace S7.Discovery;

/// <summary>One DCP block: option, suboption and value.</summary>
public sealed record DcpBlock(byte Option, byte Suboption, byte[] Value);

/// <summary>A PROFINET DCP frame on Ethernet.</summary>
public sealed record DcpFrame(byte[] Destination, byte[] Source, int FrameId, byte ServiceId, byte ServiceType, uint Xid, int Delay,
    List<DcpBlock> Blocks, byte[] Padding);

/// <summary>A device that answered an Identify request (python-snap7's discovery.Device).</summary>
public sealed record Device(byte[] NameBytes, byte[] IpBytes, byte[] Mac, byte[] NetmaskBytes, byte[] GatewayBytes, byte[] FamilyBytes)
{
    public string Name => Encoding.UTF8.GetString(NameBytes);
    public string Family => Encoding.UTF8.GetString(FamilyBytes);
    public string Ip => IpBytes.Length == 4 ? new IPAddress(IpBytes).ToString() : "";
    public string Netmask => NetmaskBytes.Length == 4 ? new IPAddress(NetmaskBytes).ToString() : "";
    public string Gateway => GatewayBytes.Length == 4 ? new IPAddress(GatewayBytes).ToString() : "";
    public string MacAddress => string.Join(":", Mac.Select(b => b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));

    public override string ToString() => $"Device(name={Name}, ip={Ip}, mac={MacAddress}, netmask={Netmask}, gateway={Gateway}, family={Family})";
}

/// <summary>DCP Identify requests and responses as pnio-dcp sends and python-snap7's discovery reads them.</summary>
public static class Dcp
{
    public static readonly byte[] IdentifyMulticast = { 0x01, 0x0E, 0xCF, 0x00, 0x00, 0x00 };

    private static int V16(byte[] b, int o) => b[o] << 8 | b[o + 1];

    public static byte[] EncodeFrame(DcpFrame f)
    {
        var tlvs = new Writer();
        foreach (var t in f.Blocks)
        {
            tlvs.U8(t.Option).U8(t.Suboption).U16(t.Value.Length).Bytes(t.Value);
            if (t.Value.Length % 2 == 1)
            {
                tlvs.U8(0);
            }
        }
        var data = tlvs.ToArray();
        return new Writer().Bytes(f.Destination).Bytes(f.Source).U8(0x88).U8(0x92).U16(f.FrameId).U8(f.ServiceId).U8(f.ServiceType)
            .U32(f.Xid).U16(f.Delay).U16(data.Length).Bytes(data).Bytes(f.Padding).ToArray();
    }

    private static List<DcpBlock> DecodeBlocks(byte[] data)
    {
        var blocks = new List<DcpBlock>();
        var o = 0;
        while (o < data.Length)
        {
            if (data.Length - o < 4)
            {
                throw new S7ProtocolException("truncated DCP block header");
            }
            var n = V16(data, o + 2);
            if (data.Length - o - 4 < n)
            {
                throw new S7ProtocolException("DCP block longer than the data");
            }
            var value = data[(o + 4)..(o + 4 + n)];
            o += 4 + n;
            if (n % 2 == 1)
            {
                if (o >= data.Length)
                {
                    throw new S7ProtocolException("DCP block padding missing");
                }
                if (data[o] != 0)
                {
                    throw new S7ProtocolException("DCP block padding is not zero");
                }
                o++;
            }
            blocks.Add(new DcpBlock(data[o - 4 - n - (n % 2)], data[o - 3 - n - (n % 2)], value));
        }
        return blocks;
    }

    public static DcpFrame DecodeFrame(byte[] b)
    {
        if (b.Length < 12)
        {
            throw new S7ProtocolException("truncated Ethernet header");
        }
        if (b.Length < 26)
        {
            throw new S7ProtocolException("truncated DCP header");
        }
        if (b[12] != 0x88 || b[13] != 0x92)
        {
            throw new S7ProtocolException("not a PROFINET frame");
        }
        var length = V16(b, 24);
        if (b.Length - 26 < length)
        {
            throw new S7ProtocolException("DCP data longer than the frame");
        }
        var blocks = DecodeBlocks(b[26..(26 + length)]);
        return new DcpFrame(b[..6], b[6..12], V16(b, 14), b[16], b[17], (uint)(V16(b, 18) << 16 | V16(b, 20)), V16(b, 22), blocks,
            b[(26 + length)..]);
    }

    /// <summary>The Identify request pnio-dcp sends to <paramref name="destination"/> (the multicast address for identify_all).</summary>
    public static byte[] EncodeIdentifyRequest(byte[] destination, byte[] source, uint xid)
    {
        if (destination.Length != 6 || source.Length != 6)
        {
            throw new ArgumentException("MAC addresses are six bytes");
        }
        return EncodeFrame(new DcpFrame(destination, source, 0xFEFE, 0x05, 0x00, xid, 0x80,
            new List<DcpBlock> { new(0xFF, 0xFF, Array.Empty<byte>()) }, Array.Empty<byte>()));
    }

    public static DcpFrame DecodeIdentifyResponse(byte[] bytes)
    {
        var f = DecodeFrame(bytes);
        if (f.FrameId != 0xFEFF || f.ServiceId != 0x05 || f.ServiceType != 0x01 || f.Delay != 0 || f.Blocks.Any(t => t.Value.Length < 2))
        {
            throw new S7ProtocolException("not a DCP Identify response");
        }
        return f;
    }

    /// <summary>An Identify response to this master's request, or null for a frame meant for someone else.</summary>
    public static DcpFrame? ResponseFor(byte[] mac, uint xid, byte[] bytes)
    {
        var f = DecodeIdentifyResponse(bytes);
        return f.Destination.AsSpan().SequenceEqual(mac) && f.Xid == xid ? f : null;
    }

    private static byte[] StripZeros(byte[] l)
    {
        var end = l.Length;
        while (end > 0 && l[end - 1] == 0)
        {
            end--;
        }
        return l[..end];
    }

    private static bool IsUtf8(byte[] b)
    {
        try
        {
            _ = new UTF8Encoding(false, true).GetString(b);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>The Device python-snap7 makes of an Identify response.</summary>
    public static Device DeviceOf(DcpFrame f)
    {
        var d = new Device(Array.Empty<byte>(), Array.Empty<byte>(), f.Source, Array.Empty<byte>(), Array.Empty<byte>(), Array.Empty<byte>());
        foreach (var t in f.Blocks)
        {
            var v = t.Value[2..];
            if (t.Option == 2 && t.Suboption == 2)
            {
                var name = StripZeros(v);
                d = IsUtf8(name) ? d with { NameBytes = name } : throw new S7ProtocolException("name of station is not UTF-8");
            }
            else if (t.Option == 1 && t.Suboption == 2)
            {
                d = v.Length == 12 ? d with { IpBytes = v[..4], NetmaskBytes = v[4..8], GatewayBytes = v[8..] }
                    : throw new S7ProtocolException("IP block is not 12 bytes");
            }
            else if (t.Option == 2 && t.Suboption == 1)
            {
                var family = StripZeros(v);
                d = IsUtf8(family) ? d with { FamilyBytes = family } : throw new S7ProtocolException("device family is not UTF-8");
            }
        }
        return d;
    }
}
