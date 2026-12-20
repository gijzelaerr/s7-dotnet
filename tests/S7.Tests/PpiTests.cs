using S7.Ppi;
using S7.Server;
using Xunit;

namespace S7.Tests;

/// <summary>An S7-200 slave on a simulated serial line: acknowledges each request and answers the poll with the server model's reply.</summary>
internal sealed class SimulatedSlave(ServerState state) : IPpiPort
{
    private readonly Queue<byte> _rx = new();
    private byte[]? _pending;

    public byte[]? Read(int count)
    {
        if (_rx.Count < count)
        {
            return null;
        }
        return Enumerable.Range(0, count).Select(_ => _rx.Dequeue()).ToArray();
    }

    public void Write(byte[] data)
    {
        switch (PpiCodec.Decode(data))
        {
            case PpiFrame.Sd2 request:
                _pending = ServerModel.Serve(ServerClock.Of(DateTime.Now), state, request.Payload)[0];
                _rx.Enqueue(PpiCodec.Sc);
                break;
            case PpiFrame.Sd1 poll when _pending is not null:
                foreach (var b in PpiCodec.EncodeSd2(poll.Source, poll.Destination, 0x08, _pending))
                {
                    _rx.Enqueue(b);
                }
                _pending = null;
                break;
        }
    }
}

public class PpiTests
{
    [Fact]
    public void ReadsAndWritesVMemory()
    {
        var v = new byte[64];
        var state = new ServerState(8, [new ServerArea(0x84, 1, v), new ServerArea(0x83, 0, new byte[16])]);
        var client = new PpiClient(new SimulatedSlave(state)).Connect();
        Assert.Equal(240, client.PduLength);
        client.VWrite(10, [1, 2, 3]);
        Assert.Equal(new byte[] { 1, 2, 3 }, v[10..13]);
        Assert.Equal(new byte[] { 0, 1, 2, 3, 0 }, client.VRead(9, 5));
        client.WriteArea(PpiArea.M, 2, [0x55]);
        Assert.Equal(new byte[] { 0x55 }, client.ReadArea(PpiArea.M, 2, 1));
        Assert.Throws<S7ProtocolException>(() => client.ReadArea(PpiArea.Q, 0, 1));
    }
}
