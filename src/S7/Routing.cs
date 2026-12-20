using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace S7;

/// <summary>A routing target: the S7 subnet ID halves, the address on that subnet and the target TSAP.</summary>
public sealed record RoutingTarget(int SubnetFirst, int SubnetSecond, byte[] Address, int Tsap)
{
    public bool IsValid => SubnetFirst is >= 0 and < 65536 && SubnetSecond is >= 0 and < 65536 && Address.Length is >= 1 and <= 16
        && Tsap is >= 0 and < 65536;
}

/// <summary>Routed connection requests (libnodave's 28-byte TSAP layout), as python-snap7 sends them.</summary>
public static class Routing
{
    public const int TsapLength = 28;
    public const int AddressField = 16;

    /// <summary>Parse an S7 subnet ID: "0152-0013" (hex halves) or a 32-bit integer.</summary>
    public static (int First, int Second) ParseSubnetId(string subnet)
    {
        var m = Regex.Match(subnet, @"^\s*([0-9A-Fa-f]{1,4})\s*-\s*([0-9A-Fa-f]{1,4})\s*$");
        if (!m.Success)
        {
            throw new ArgumentException($"S7 subnet ID must look like '0152-0013', got '{subnet}'");
        }
        return (int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            int.Parse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }

    public static (int First, int Second) ParseSubnetId(uint subnet) => ((int)(subnet >> 16), (int)(subnet & 0xFFFF));

    /// <summary>The routing address of an MPI/PROFIBUS station number (0-127).</summary>
    public static byte[] Address(int station)
    {
        if (station is < 0 or > 127)
        {
            throw new ArgumentException($"MPI/PROFIBUS address must be 0-127, got {station}");
        }
        return new[] { (byte)station };
    }

    /// <summary>The routing address of an IPv4 address text.</summary>
    public static byte[] Address(string ipv4)
    {
        if (!IPAddress.TryParse(ipv4, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
            || ipv4.Split('.').Length != 4)
        {
            throw new ArgumentException($"not an IPv4 address: '{ipv4}'");
        }
        return ip.GetAddressBytes();
    }

    public static byte[] Address(byte[] raw)
    {
        if (raw.Length is < 1 or > AddressField)
        {
            throw new ArgumentException($"routing address must be 1-{AddressField} bytes, got {raw.Length}");
        }
        return (byte[])raw.Clone();
    }

    public static byte[] EncodeCallingTsap(int localTsap) =>
        new Writer().Bytes(new byte[] { 1, 0, 0, 2 }).Bytes(new byte[22]).U16(localTsap).ToArray();

    public static byte[] EncodeCalledTsap(RoutingTarget t)
    {
        if (!t.IsValid)
        {
            throw new ArgumentException("invalid routing target");
        }
        var padded = new byte[AddressField];
        t.Address.CopyTo(padded, 0);
        return new Writer().U8(1).U8(6).U8(t.Address.Length).U8(2).U16(t.SubnetFirst).U16(0).U16(t.SubnetSecond).Bytes(padded)
            .U16(t.Tsap).ToArray();
    }

    /// <summary>Read a called TSAP back; null when it is not the 28-byte routed form with zero padding.</summary>
    public static RoutingTarget? DecodeCalledTsap(ReadOnlySpan<byte> b)
    {
        if (b.Length != TsapLength || b[0] != 1 || b[1] != 6 || b[3] != 2 || b[6] != 0 || b[7] != 0)
        {
            return null;
        }
        int n = b[2];
        if (n is < 1 or > AddressField)
        {
            return null;
        }
        for (var i = 10 + n; i < 10 + AddressField; i++)
        {
            if (b[i] != 0)
            {
                return null;
            }
        }
        return new RoutingTarget(b[4] << 8 | b[5], b[8] << 8 | b[9], b.Slice(10, n).ToArray(), b[26] << 8 | b[27]);
    }

    /// <summary>The routed COTP connection request.</summary>
    public static byte[] EncodeRoutedConnectionRequest(int sourceReference, int localTsap, RoutingTarget t, byte tpduSizeExponent) =>
        new Writer().U8(69).U8(0xE0).U16(0).U16(sourceReference).U8(0).U8(0xC1).U8(TsapLength).Bytes(EncodeCallingTsap(localTsap))
            .U8(0xC2).U8(TsapLength).Bytes(EncodeCalledTsap(t)).U8(0xC0).U8(1).U8(tpduSizeExponent).ToArray();
}
