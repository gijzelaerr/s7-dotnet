using System.Net;
using System.Net.Sockets;
using S7.Partner;
using Xunit;

namespace S7.Tests;

public class PartnerTests
{
    [Fact]
    public async Task BsendAndUsendBetweenTwoPartners()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var accepting = S7Partner.AcceptAsync(listener, 480);
        await using var active = await S7Partner.ConnectAsync("127.0.0.1", 0x1000, 0x1002, port, 480);
        await using var passive = await accepting;
        listener.Stop();
        Assert.Equal(480, active.PduLength);

        var block = Enumerable.Range(0, 3000).Select(i => (byte)(i * 13)).ToArray();
        active.RId = 7;
        var receiving = passive.BRecvAsync();
        await active.BSendAsync(block);
        var got = await receiving;
        Assert.False(got.IsUsend);
        Assert.Equal(7u, got.RId);
        Assert.Equal(block, got.Data);

        receiving = passive.BRecvAsync();
        await active.BSendAsync([1, 2, 3]);
        Assert.Equal(new byte[] { 1, 2, 3 }, (await receiving).Data);

        await passive.USendAsync([[9], [8, 7]]);
        var usend = await active.BRecvAsync();
        Assert.True(usend.IsUsend);
        Assert.Equal(2, usend.UsendItems.Count);
        Assert.Equal(new byte[] { 8, 7 }, usend.UsendItems[1]);
    }
}

/// <summary>Against python-snap7's partner (integration/partner_peer.py), with the Python that integration/run.py names in S7_PYTHON.</summary>
[Trait("Category", "Emulator")]
public class PythonPartnerTests
{
    [Fact]
    public async Task ExchangesBlocksWithPythonSnap7()
    {
        var python = Environment.GetEnvironmentVariable("S7_PYTHON");
        var script = Environment.GetEnvironmentVariable("S7_PARTNER_PEER");
        if (string.IsNullOrEmpty(python) || string.IsNullOrEmpty(script))
        {
            return;
        }
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var peer = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(python, [script, port.ToString()]))!;
        await using var partner = await S7Partner.AcceptAsync(listener, 480, TimeSpan.FromSeconds(20));
        listener.Stop();
        var block = Enumerable.Range(0, 2000).Select(i => (byte)(i * 3)).ToArray();
        var got = await partner.BRecvAsync();
        Assert.False(got.IsUsend);
        Assert.Equal(block, got.Data);
        await partner.BSendAsync(block.Reverse().ToArray());
        var usend = await partner.BRecvAsync();
        Assert.True(usend.IsUsend);
        Assert.Equal(new byte[] { 0, 3, 6 }, usend.UsendItems[0]);
        Assert.Equal(new byte[] { 0x07, 0xD0 }, usend.UsendItems[1]);
        Assert.True(peer.WaitForExit(20000));
        Assert.Equal(0, peer.ExitCode);
    }
}
