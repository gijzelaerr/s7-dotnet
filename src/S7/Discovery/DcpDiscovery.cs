namespace S7.Discovery;

/// <summary>
/// An Ethernet interface that sends and receives raw frames (EtherType 0x8892, PROFINET). .NET has no portable raw
/// Ethernet socket, so plug in a packet-capture library (for example SharpPcap) or an <c>AF_PACKET</c> socket here.
/// </summary>
public interface IEthernetLink
{
    /// <summary>The interface's MAC address (six bytes).</summary>
    byte[] Mac { get; }

    /// <summary>Send one Ethernet frame.</summary>
    void Send(byte[] frame);

    /// <summary>The next frame received within <paramref name="timeout"/>, or null.</summary>
    byte[]? Receive(TimeSpan timeout);
}

/// <summary>PROFINET DCP discovery (python-snap7's <c>snap7.discovery</c> through pnio-dcp): Identify All and Identify.</summary>
public static class DcpDiscovery
{
    /// <summary>Send Identify All and collect the devices that answer within <paramref name="timeout"/>; malformed answers are ignored.</summary>
    public static List<Device> Discover(IEthernetLink link, TimeSpan timeout, uint? xid = null) =>
        Collect(link, Dcp.IdentifyMulticast, timeout, xid ?? (uint)Random.Shared.Next(), stopAtFirst: false);

    /// <summary>Identify the device with MAC address <paramref name="mac"/>; throws <see cref="TimeoutException"/> without an answer.</summary>
    public static Device Identify(IEthernetLink link, byte[] mac, TimeSpan timeout, uint? xid = null) =>
        Collect(link, mac, timeout, xid ?? (uint)Random.Shared.Next(), stopAtFirst: true) is [var device, ..]
            ? device
            : throw new TimeoutException($"No response from device {string.Join(":", mac.Select(b => b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)))}");

    private static List<Device> Collect(IEthernetLink link, byte[] destination, TimeSpan timeout, uint xid, bool stopAtFirst)
    {
        link.Send(Dcp.EncodeIdentifyRequest(destination, link.Mac, xid));
        var devices = new List<Device>();
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var frame = link.Receive(deadline - DateTime.UtcNow);
            if (frame is null)
            {
                continue;
            }
            DcpFrame? response;
            try
            {
                response = Dcp.ResponseFor(link.Mac, xid, frame);
            }
            catch (S7ProtocolException)
            {
                continue;
            }
            if (response is null || (stopAtFirst && !response.Source.AsSpan().SequenceEqual(destination)))
            {
                continue;
            }
            devices.Add(Dcp.DeviceOf(response));
            if (stopAtFirst)
            {
                break;
            }
        }
        return devices;
    }
}
