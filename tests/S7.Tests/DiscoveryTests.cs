using System.Text;
using S7.Discovery;
using Xunit;

namespace S7.Tests;

/// <summary>A link on which one PLC answers every Identify request addressed to it or to the multicast address.</summary>
internal sealed class SimulatedLink : IEthernetLink
{
    private static readonly byte[] PlcMac = [0x00, 0x1B, 0x1B, 0x12, 0x34, 0x56];
    private readonly Queue<byte[]> _rx = new();

    public byte[] Mac { get; } = [0x02, 0, 0, 0, 0, 1];

    public void Send(byte[] frame)
    {
        var request = Dcp.DecodeFrame(frame);
        if (!request.Destination.AsSpan().SequenceEqual(Dcp.IdentifyMulticast) && !request.Destination.AsSpan().SequenceEqual(PlcMac))
        {
            return;
        }
        _rx.Enqueue([1, 2, 3]);
        _rx.Enqueue(Dcp.EncodeFrame(new DcpFrame(Mac, PlcMac, 0xFEFF, 0x05, 0x01, request.Xid, 0,
        [
            new DcpBlock(2, 2, [0, 0, .. Encoding.ASCII.GetBytes("plc-1")]),
            new DcpBlock(1, 2, [0, 0, 192, 168, 0, 10, 255, 255, 255, 0, 192, 168, 0, 1]),
            new DcpBlock(2, 1, [0, 0, .. Encoding.ASCII.GetBytes("S7-1500")]),
        ], [])));
    }

    public byte[]? Receive(TimeSpan timeout) => _rx.Count > 0 ? _rx.Dequeue() : null;
}

public class DiscoveryTests
{
    [Fact]
    public void DiscoverAndIdentify()
    {
        var link = new SimulatedLink();
        var devices = DcpDiscovery.Discover(link, TimeSpan.FromMilliseconds(200));
        var plc = Assert.Single(devices);
        Assert.Equal("plc-1", plc.Name);
        Assert.Equal("192.168.0.10", plc.Ip);
        Assert.Equal("255.255.255.0", plc.Netmask);
        Assert.Equal("S7-1500", plc.Family);
        Assert.Equal("00:1b:1b:12:34:56", plc.MacAddress);
        Assert.Equal("plc-1", DcpDiscovery.Identify(link, plc.Mac, TimeSpan.FromMilliseconds(200)).Name);
        Assert.Throws<TimeoutException>(() => DcpDiscovery.Identify(link, [1, 1, 1, 1, 1, 1], TimeSpan.FromMilliseconds(50)));
    }
}
