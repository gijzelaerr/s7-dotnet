using S7.Server;
using S7.Tags;
using Xunit;

namespace S7.Tests;

public class PduTests
{
    [Fact]
    public void ProcessImagePartitionRecords()
    {
        // LENTHDR 4, N_DR 2; the reserved byte (AA) and the trailing FF are not read.
        var records = S7Client.ParseProcessImagePartitions(Convert.FromHexString("00040002" + "00030100" + "030C3DAA" + "FF"));
        Assert.Equal([new ProcessImagePartition(0, 3, 1), new ProcessImagePartition(3, 0x0C, 61)], records);
        Assert.Empty(S7Client.ParseProcessImagePartitions(Convert.FromHexString("00040000")));
        foreach (var bad in new[] { "", "000400", "000800010000000000000000", "0004000200000000", "00040001000000" })
        {
            Assert.Throws<S7ProtocolException>(() => S7Client.ParseProcessImagePartitions(Convert.FromHexString(bad)));
        }
    }

    [Fact]
    public void StringCodecs()
    {
        // python-snap7's set_string pads with spaces; set_wstring with zeros.
        Assert.Equal(Convert.FromHexString("0402616220202020"[..12]), S7Client.EncodeString("ab", 4));
        Assert.Equal("ab", S7Client.DecodeString(Convert.FromHexString("040261622020")));
        Assert.Throws<S7Exception>(() => S7Client.DecodeString(Convert.FromHexString("0205616263")));
        Assert.Throws<S7Exception>(() => S7Client.DecodeString(Convert.FromHexString("050361")));
        Assert.Throws<ArgumentOutOfRangeException>(() => S7Client.EncodeString("a", 255));
        Assert.Throws<ArgumentException>(() => S7Client.EncodeString("Ω", 4));
        Assert.Equal(Convert.FromHexString("000300010041" + "00000000"), S7Client.EncodeWString("A", 3));
        Assert.Equal("A", S7Client.DecodeWString(Convert.FromHexString("0003000100410000")));
        Assert.Throws<S7Exception>(() => S7Client.DecodeWString(Convert.FromHexString("00010002")));
        Assert.Throws<ArgumentException>(() => S7Client.EncodeWString("😀", 4));
    }

    [Fact]
    public void SetupCommunicationIsByteExact()
    {
        Assert.Equal("32010000000100080000f0000001000101e0", Hex.Of(S7Pdu.EncodeSetupCommunication(1)));
    }

    [Fact]
    public void DbReadIsByteExact()
    {
        Assert.Equal("320100000002000e00000401120a10020004000184000050", Hex.Of(S7Pdu.EncodeDbRead(2, 1, 10, 4)));
    }

    [Fact]
    public void TruncatedResponsesAreRejected()
    {
        var reply = Hex.Parse("3203000000020002000800000401ff04002001020304")!;
        for (var n = 0; n < reply.Length; n++)
        {
            Assert.ThrowsAny<S7Exception>(() => S7Pdu.DecodeResponse(reply.AsSpan(0, n)));
        }
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, S7Pdu.DecodeAreaRead(2, Area.DB, 4, S7Pdu.DecodeResponse(reply)));
    }

    [Fact]
    public void ClockRoundTrips()
    {
        var t = new PlcDateTime(2026, 12, 20, 13, 45, 7, 120, 1);
        Assert.Equal(t, S7Pdu.DecodePlcDateTime(S7Pdu.EncodePlcDateTime(t)));
    }

    [Fact]
    public void TagAddressesRoundTrip()
    {
        var tag = TagAddress.Parse("DB1,X10.3");
        Assert.Equal(Area.DB, tag.Area);
        Assert.Equal(10, tag.ByteOffset);
        Assert.Equal(3, tag.Bit);
        var again = TagAddress.Parse(TagAddress.RenderPlc4x(tag));
        Assert.Equal((tag.Area, tag.DbNumber, tag.ByteOffset, tag.Bit, tag.Datatype, tag.Count),
            (again.Area, again.DbNumber, again.ByteOffset, again.Bit, again.Datatype, again.Count));
    }

    [Theory]
    [InlineData("DB1.DBX9.4:BOOL[6]")]
    [InlineData("M9.4:BOOL[6]")]
    [InlineData("I0.0:BOOL[16]")]
    public void TextOfABoolArrayKeepsItsCount(string address)
    {
        var tag = TagAddress.Parse(address);
        Assert.Equal(address, TagAddress.RenderPlc4x(tag));
        Assert.Equal(tag.Count, TagAddress.Parse(TagAddress.RenderPlc4x(tag)).Count);
    }

    [Fact]
    public void ServerReadsBackWhatWasWritten()
    {
        var state = new ServerState(8, [new ServerArea(0x84, 1, new byte[16])]);
        var now = ServerClock.Of(new DateTime(2026, 12, 20));
        var write = S7Pdu.EncodeWrite(3, Area.DB, 1, 4, WordLen.Byte, new byte[] { 9, 8, 7 });
        var replies = ServerModel.Serve(now, state, write);
        Assert.Single(replies);
        var read = ServerModel.Serve(now, state, S7Pdu.EncodeDbRead(4, 1, 3, 5))[0];
        Assert.Equal(new byte[] { 0, 9, 8, 7, 0 }, S7Pdu.DecodeAreaRead(4, Area.DB, 5, S7Pdu.DecodeResponse(read)));
    }
}

public class LogoTests
{
    [Fact]
    public async Task ReadsAndWritesVmAddressesThroughDb1()
    {
        await using var server = new S7.Server.S7Server();
        var vm = new byte[64];
        server.RegisterArea(Area.DB, 1, vm);
        server.Start(0);
        await using var logo = await S7.Logo.LogoClient.ConnectAsync("127.0.0.1", 0x1000, 0x2000, server.Port);
        await logo.WriteAsync("VW10", -200);
        Assert.Equal(-200, await logo.ReadAsync("VW10"));
        await logo.WriteAsync("V3.2", 1);
        await logo.WriteAsync("V3.5", 1);
        await logo.WriteAsync("V3.2", 0);
        Assert.Equal(0x20, vm[3]);
        Assert.Equal(1, await logo.ReadAsync("V3.5"));
        await logo.WriteAsync("VD20", 123456789);
        Assert.Equal(123456789, await logo.ReadAsync("VD20"));
    }
}
