using System.Text;

namespace S7;

/// <summary>Block types and their wire codes.</summary>
public enum BlockType : byte
{
    OB = 0x38,
    DB = 0x41,
    SDB = 0x42,
    FC = 0x43,
    SFC = 0x44,
    FB = 0x45,
    SFB = 0x46,
}

/// <summary>Memory areas and their wire codes.</summary>
public enum Area : byte
{
    PE = 0x81,
    PA = 0x82,
    MK = 0x83,
    DB = 0x84,
    CT = 0x1C,
    TM = 0x1D,
}

/// <summary>Word lengths (transport sizes of a request item).</summary>
public enum WordLen : byte
{
    Bit = 0x01,
    Byte = 0x02,
    Char = 0x03,
    Word = 0x04,
    Int = 0x05,
    DWord = 0x06,
    DInt = 0x07,
    Real = 0x08,
    Counter = 0x1C,
    Timer = 0x1D,
    Counter200 = 0x1E,
    Timer200 = 0x1F,
}

/// <summary>A decoded S7 ACK or ACK_DATA response.</summary>
public sealed record S7Response(byte PduType, ushort Reference, byte[] Parameters, byte[] Data, byte ErrorClass, byte ErrorCode);

/// <summary>A decoded S7 JOB request.</summary>
public sealed record S7Job(ushort Reference, byte[] Parameters, byte[] Data);

/// <summary>A decoded USER_DATA response.</summary>
public sealed record UserDataResponse(ushort Reference, byte Group, byte Subfunction, byte Sequence, byte DataUnitReference,
    bool HasMoreData, ushort Error, byte ReturnCode, byte TransportSize, byte[] Payload);

/// <summary>Counts of each block type, as list-blocks answers them.</summary>
public sealed record BlockCounts(int OB, int FB, int FC, int SFB, int SFC, int DB, int SDB);

/// <summary>One entry of a list-blocks-of-type answer.</summary>
public sealed record BlockEntry(int Number, byte Flags, byte Language);

/// <summary>A block-info answer.</summary>
public sealed record BlockInfo(byte BlockType, byte SubBlockType, byte Flags, byte Language, int Number, uint LoadSize,
    int SbbSize, int LocalDataSize, int Mc7Size, byte[] CodeDateRaw, byte[] InterfaceDateRaw, string Author, string Family,
    string Name, byte Version, int Checksum);

/// <summary>A PLC clock value as the read-clock service carries it.</summary>
public sealed record PlcDateTime(int Year, int Month, int Day, int Hour, int Minute, int Second, int Millisecond, int Weekday)
{
    /// <summary>The value as a <see cref="DateTime"/> (the weekday is dropped).</summary>
    public DateTime ToDateTime() => new(Year, Month, Day, Hour, Minute, Second, Millisecond);
}

/// <summary>The answer to a start-upload job.</summary>
public sealed record StartUploadResponse(byte UploadId, long? LoadSize);

/// <summary>One upload fragment.</summary>
public sealed record UploadFragment(bool IsLast, byte[] Data);

/// <summary>Bounded encoders and decoders of classic S7 PDUs (without TPKT and COTP).</summary>
public static class S7Pdu
{
    public const byte ProtocolId = 0x32;
    public const byte JobType = 1;
    public const byte AckType = 2;
    public const byte AckDataType = 3;
    public const byte UserDataType = 7;
    public const int JobHeaderSize = 10;
    public const int ResponseHeaderSize = 12;
    public const int MaxSectionSize = 0xFFFF;
    public const int MaxItemCount = 20;

    public const byte ReadFunction = 0x04;
    public const byte WriteFunction = 0x05;
    public const byte RequestDownloadFunction = 0x1A;
    public const byte DownloadFunction = 0x1B;
    public const byte DownloadEndedFunction = 0x1C;
    public const byte StartUploadFunction = 0x1D;
    public const byte UploadFunction = 0x1E;
    public const byte EndUploadFunction = 0x1F;
    public const byte StartFunction = 0x28;
    public const byte StopFunction = 0x29;
    public const byte SetupCommunicationFunction = 0xF0;

    public const byte ByteTransportSize = 0x04;
    public const byte OctetTransportSize = 0x09;

    public const byte GroupBlockInfo = 3;
    public const byte GroupSzl = 4;
    public const byte GroupSecurity = 5;
    public const byte GroupTime = 7;

    /// <summary>The block type of a wire code, or null.</summary>
    public static BlockType? BlockTypeOf(int code) =>
        code is 0x38 or 0x41 or 0x42 or 0x43 or 0x44 or 0x45 or 0x46 ? (BlockType)code : null;

    // ---- framing of the S7 header ----

    /// <summary>A JOB PDU with these sections.</summary>
    public static byte[] EncodeJob(int reference, ReadOnlySpan<byte> parameters, ReadOnlySpan<byte> data = default)
    {
        CheckSections(parameters.Length, data.Length);
        return new Writer().U8(ProtocolId).U8(JobType).U16(0).U16(reference).U16(parameters.Length).U16(data.Length)
            .Bytes(parameters).Bytes(data).ToArray();
    }

    /// <summary>An ACK_DATA PDU with these sections and no error.</summary>
    public static byte[] EncodeAckData(int reference, ReadOnlySpan<byte> parameters, ReadOnlySpan<byte> data = default)
    {
        CheckSections(parameters.Length, data.Length);
        return new Writer().U8(ProtocolId).U8(AckDataType).U16(0).U16(reference).U16(parameters.Length).U16(data.Length)
            .U8(0).U8(0).Bytes(parameters).Bytes(data).ToArray();
    }

    /// <summary>A USER_DATA PDU with these sections.</summary>
    public static byte[] EncodeUserData(int reference, ReadOnlySpan<byte> parameters, ReadOnlySpan<byte> data)
    {
        CheckSections(parameters.Length, data.Length);
        return new Writer().U8(ProtocolId).U8(UserDataType).U16(0).U16(reference).U16(parameters.Length).U16(data.Length)
            .Bytes(parameters).Bytes(data).ToArray();
    }

    private static void CheckSections(int parameters, int data)
    {
        if (parameters > MaxSectionSize || data > MaxSectionSize)
        {
            throw new ArgumentException("an S7 section holds at most 65535 bytes");
        }
    }

    /// <summary>Decode an S7 ACK or ACK_DATA PDU whose section lengths fill it exactly.</summary>
    public static S7Response DecodeResponse(ReadOnlySpan<byte> pdu)
    {
        var r = new Reader(pdu);
        if (r.U8() != ProtocolId)
        {
            throw new S7ProtocolException("expected S7 protocol ID 0x32");
        }
        var type = r.U8();
        if (type != AckType && type != AckDataType)
        {
            throw new S7ProtocolException($"expected S7 ACK or ACK_DATA, got {type}");
        }
        r.U16();
        var reference = r.U16();
        var parameterLength = r.U16();
        var dataLength = r.U16();
        var errorClass = r.U8();
        var errorCode = r.U8();
        if (ResponseHeaderSize + parameterLength + dataLength != pdu.Length)
        {
            throw new S7ProtocolException("S7 section lengths do not match the PDU");
        }
        var parameters = r.Bytes(parameterLength);
        var data = r.Bytes(dataLength);
        r.Finish();
        return new S7Response(type, reference, parameters, data, errorClass, errorCode);
    }

    /// <summary>Decode an S7 JOB PDU whose section lengths fill it exactly.</summary>
    public static S7Job DecodeJob(ReadOnlySpan<byte> pdu)
    {
        var r = new Reader(pdu);
        if (r.U8() != ProtocolId)
        {
            throw new S7ProtocolException("expected S7 protocol ID 0x32");
        }
        if (r.U8() != JobType)
        {
            throw new S7ProtocolException("expected an S7 job");
        }
        r.U16();
        var reference = r.U16();
        var parameterLength = r.U16();
        var dataLength = r.U16();
        if (JobHeaderSize + parameterLength + dataLength != pdu.Length)
        {
            throw new S7ProtocolException("S7 section lengths do not match the PDU");
        }
        var parameters = r.Bytes(parameterLength);
        var data = r.Bytes(dataLength);
        r.Finish();
        return new S7Job(reference, parameters, data);
    }

    /// <summary>Check the reference, error status, type and function of a job's ACK_DATA.</summary>
    public static void ValidateResponse(S7Response response, int reference, byte function)
    {
        if (response.Reference != reference)
        {
            throw new S7ProtocolException($"expected PDU reference {reference}, got {response.Reference}");
        }
        if (response.ErrorClass != 0 || response.ErrorCode != 0)
        {
            throw new S7ProtocolException($"PLC error {response.ErrorClass}:{response.ErrorCode}",
                response.ErrorClass << 8 | response.ErrorCode);
        }
        if (response.PduType != AckDataType)
        {
            throw new S7ProtocolException($"expected S7 ACK_DATA, got PDU type {response.PduType}");
        }
        if (response.Parameters.Length < 1 || response.Parameters[0] != function)
        {
            throw new S7ProtocolException("unexpected S7 response function");
        }
    }

    /// <summary>As <see cref="ValidateResponse"/>, for services whose answer may be a plain ACK.</summary>
    public static void ValidateAcknowledgement(S7Response response, int reference, byte function) =>
        ValidateResponse(response with { PduType = AckDataType }, reference, function);

    // ---- memory areas ----

    public static int ElementSize(WordLen wordLen) => wordLen switch
    {
        WordLen.Bit or WordLen.Byte or WordLen.Char => 1,
        WordLen.Word or WordLen.Int or WordLen.Counter or WordLen.Timer or WordLen.Counter200 or WordLen.Timer200 => 2,
        WordLen.DWord or WordLen.DInt or WordLen.Real => 4,
        _ => throw new ArgumentException($"unknown word length {wordLen}"),
    };

    public static bool IsElementAddressed(WordLen wordLen) =>
        wordLen is WordLen.Bit or WordLen.Timer or WordLen.Counter or WordLen.Counter200 or WordLen.Timer200;

    public const int MaxWireAddress = 0xFFFFFF;

    /// <summary>Reject a range whose last address does not fit the 24-bit address field (python-snap7's check_address_range).</summary>
    public static void CheckAddressRange(int start, WordLen wordLen, int count)
    {
        if (start < 0)
        {
            throw new ArgumentException($"Start address must be non-negative, got {start}");
        }
        long last;
        long limit;
        if (IsElementAddressed(wordLen))
        {
            limit = MaxWireAddress;
            last = (long)start + Math.Max(count, 1) - 1;
        }
        else
        {
            limit = MaxWireAddress / 8;
            last = (long)start + (long)Math.Max(count, 1) * ElementSize(wordLen) - 1;
        }
        if (last > limit)
        {
            throw new ArgumentException($"Range at start {start} ends at {last}, beyond the 24-bit S7 address field");
        }
    }

    /// <summary>The 12-byte item address of a read or write (python-snap7's encode_address).</summary>
    public static byte[] EncodeAddress(Area area, int dbNumber, int start, WordLen wordLen, int count)
    {
        CheckAddressRange(start, wordLen, count);
        if (count < 0 || count > 0xFFFF || dbNumber < 0 || dbNumber > 0xFFFF)
        {
            throw new ArgumentException("count and DB number must fit in 16 bits");
        }
        var address = IsElementAddressed(wordLen) ? start : start * 8;
        return new Writer().U8(0x12).U8(0x0A).U8(0x10).U8((byte)wordLen).U16(count).U16(area == Area.DB ? dbNumber : 0)
            .U8((byte)area).U8(address >> 16).U16(address & 0xFFFF).ToArray();
    }

    /// <summary>A single-item read job.</summary>
    public static byte[] EncodeRead(int reference, Area area, int dbNumber, int start, WordLen wordLen, int count)
    {
        var parameters = new Writer().U8(ReadFunction).U8(1).Bytes(EncodeAddress(area, dbNumber, start, wordLen, count)).ToArray();
        return EncodeJob(reference, parameters);
    }

    /// <summary>A single-item DB byte read; refuses an empty read and ranges the request cannot carry.</summary>
    public static byte[] EncodeDbRead(int reference, int dbNumber, int start, int size)
    {
        if (size <= 0 || size > 0xFFFF || start < 0 || start >= 2097152)
        {
            throw new ArgumentException("invalid DB read range");
        }
        return EncodeRead(reference, Area.DB, dbNumber, start, WordLen.Byte, size);
    }

    /// <summary>The transport size python-snap7 writes for each word length.</summary>
    public static byte WriteTransportSize(WordLen wordLen) => wordLen switch
    {
        WordLen.Bit => 3,
        WordLen.Byte or WordLen.Word or WordLen.DWord or WordLen.Counter200 or WordLen.Timer200 => 4,
        WordLen.Char or WordLen.Counter or WordLen.Timer => 9,
        WordLen.Int or WordLen.DInt => 5,
        WordLen.Real => 7,
        _ => 4,
    };

    /// <summary>The data item of a write: return code 0, transport size, length in bits or bytes, data.</summary>
    public static byte[] EncodeWriteItem(WordLen wordLen, ReadOnlySpan<byte> data)
    {
        var transport = WriteTransportSize(wordLen);
        var length = transport is 3 or 7 or 9 ? data.Length : data.Length * 8;
        if (length > 0xFFFF)
        {
            throw new ArgumentException("write data is too long for one item");
        }
        return new Writer().U8(0).U8(transport).U16(length).Bytes(data).ToArray();
    }

    /// <summary>A single-item write job.</summary>
    public static byte[] EncodeWrite(int reference, Area area, int dbNumber, int start, WordLen wordLen, ReadOnlySpan<byte> data)
    {
        var itemSize = ElementSize(wordLen);
        if (data.Length % itemSize != 0)
        {
            throw new ArgumentException("Write data length must be a multiple of the element width");
        }
        var parameters = new Writer().U8(WriteFunction).U8(1)
            .Bytes(EncodeAddress(area, dbNumber, start, wordLen, data.Length / itemSize)).ToArray();
        return EncodeJob(reference, parameters, EncodeWriteItem(wordLen, data));
    }

    /// <summary>A setup-communication job.</summary>
    public static byte[] EncodeSetupCommunication(int reference, int maxAmqCaller = 1, int maxAmqCallee = 1, int pduLength = 480) =>
        EncodeJob(reference, new Writer().U8(SetupCommunicationFunction).U8(0).U16(maxAmqCaller).U16(maxAmqCallee).U16(pduLength).ToArray());

    /// <summary>Decode a single-item DB (or other byte-addressed area) read answer of exactly <paramref name="expectedSize"/> bytes.</summary>
    public static byte[] DecodeAreaRead(int reference, Area area, int expectedSize, S7Response response)
    {
        ValidateResponse(response, reference, ReadFunction);
        if (response.Parameters.Length != 2 || response.Parameters[1] != 1)
        {
            throw new S7ProtocolException("expected one read response item");
        }
        var r = new Reader(response.Data);
        if (response.Data.Length < 4)
        {
            throw new S7ProtocolException("read response item is truncated");
        }
        var returnCode = r.U8();
        if (returnCode != 0xFF)
        {
            throw new S7ProtocolException($"read item failed with code {returnCode}");
        }
        var transport = r.U8();
        var elementAddressed = area is Area.CT or Area.TM;
        var expectedTransport = elementAddressed ? OctetTransportSize : ByteTransportSize;
        if (transport != expectedTransport && !(elementAddressed && transport == ByteTransportSize))
        {
            throw new S7ProtocolException($"unexpected read transport size {transport}");
        }
        int length = r.U16();
        int payloadSize;
        if (transport == OctetTransportSize)
        {
            payloadSize = length;
        }
        else if (length % 8 != 0)
        {
            throw new S7ProtocolException("read response bit length is not byte aligned");
        }
        else
        {
            payloadSize = length / 8;
        }
        if (payloadSize != expectedSize)
        {
            throw new S7ProtocolException($"expected {expectedSize} response bytes, got {payloadSize}");
        }
        var payload = r.Bytes(payloadSize);
        r.Finish();
        return payload;
    }

    // ---- USER_DATA ----

    /// <summary>The USER_DATA request parameters; a continuation carries the 12-byte form.</summary>
    public static byte[] UserDataParameters(int group, int subfunction, int sequence, bool continuation) => continuation
        ? new byte[] { 0, 1, 0x12, 8, 0x12, (byte)(0x40 | group & 0x0F), (byte)subfunction, (byte)sequence, 0, 0, 0, 0 }
        : new byte[] { 0, 1, 0x12, 4, 0x11, (byte)(0x40 | group & 0x0F), (byte)subfunction, (byte)sequence };

    private static readonly byte[] EmptyUserData = { 0x0A, 0, 0, 0 };

    public static byte[] EncodeListBlocks(int reference) =>
        EncodeUserData(reference, UserDataParameters(GroupBlockInfo, 1, 0, false), EmptyUserData);

    public static byte[] EncodeListBlocksOfType(int reference, BlockType type) =>
        EncodeUserData(reference, UserDataParameters(GroupBlockInfo, 2, 0, false),
            new byte[] { 0xFF, OctetTransportSize, 0, 2, 0x30, (byte)type });

    public static byte[] EncodeUserDataContinuation(int reference, int group, int subfunction, int sequence) =>
        EncodeUserData(reference, UserDataParameters(group, subfunction, sequence, true), EmptyUserData);

    public static byte[] EncodeGetBlockInfo(int reference, BlockType type, int number) =>
        EncodeUserData(reference, UserDataParameters(GroupBlockInfo, 3, 0, false),
            new Writer().U8(0xFF).U8(OctetTransportSize).U16(8).U8(0x30).U8((byte)type).Bytes(Decimal(number, 5)).U8(0x41).ToArray());

    public static byte[] EncodeReadSzl(int reference, int id, int index) =>
        EncodeUserData(reference, UserDataParameters(GroupSzl, 1, 0, false),
            new Writer().U8(0xFF).U8(OctetTransportSize).U16(4).U16(id).U16(index).ToArray());

    public static byte[] EncodeReadSzlContinuation(int reference, int sequence) =>
        EncodeUserDataContinuation(reference, GroupSzl, 1, sequence);

    public static byte[] EncodeReadClock(int reference) =>
        EncodeUserData(reference, UserDataParameters(GroupTime, 1, 0, false), EmptyUserData);

    public static byte[] EncodeSetClock(int reference, ReadOnlySpan<byte> payload) =>
        EncodeUserData(reference, UserDataParameters(GroupTime, 2, 0, false),
            new Writer().U8(0xFF).U8(OctetTransportSize).U16(payload.Length).Bytes(payload).ToArray());

    public static byte[] EncodeSetPassword(int reference, ReadOnlySpan<byte> encodedPassword)
    {
        if (encodedPassword.Length != 8)
        {
            throw new ArgumentException("Encoded session password must contain eight bytes");
        }
        return EncodeUserData(reference, UserDataParameters(GroupSecurity, 1, 0, false),
            new Writer().U8(0xFF).U8(OctetTransportSize).U16(8).Bytes(encodedPassword).ToArray());
    }

    public static byte[] EncodeClearPassword(int reference) =>
        EncodeUserData(reference, UserDataParameters(GroupSecurity, 2, 0, false), EmptyUserData);

    /// <summary>The services whose answer may be a null acknowledgement (return code 0x0A, empty).</summary>
    public static bool SupportsNullAcknowledgement(int group, int subfunction) =>
        (group == GroupTime && subfunction == 2) || (group == GroupSecurity && (subfunction == 1 || subfunction == 2));

    /// <summary>Decode a USER_DATA response for this reference, function group and subfunction.</summary>
    public static UserDataResponse DecodeUserDataResponse(int expectedReference, int expectedGroup, int expectedSubfunction,
        ReadOnlySpan<byte> pdu)
    {
        var r = new Reader(pdu);
        if (r.U8() != ProtocolId)
        {
            throw new S7ProtocolException("expected S7 protocol ID 0x32");
        }
        if (r.U8() != UserDataType)
        {
            throw new S7ProtocolException("expected an S7 USER_DATA response");
        }
        r.U16();
        var reference = r.U16();
        if (reference != expectedReference)
        {
            throw new S7ProtocolException($"expected PDU reference {expectedReference}, got {reference}");
        }
        var parameterLength = r.U16();
        var dataLength = r.U16();
        if (pdu.Length != JobHeaderSize + parameterLength + dataLength)
        {
            throw new S7ProtocolException("S7 section lengths do not match the PDU");
        }
        if (parameterLength != 12)
        {
            throw new S7ProtocolException("USER_DATA response parameters must be 12 bytes");
        }
        var parameters = r.Bytes(parameterLength);
        var data = r.Bytes(dataLength);
        r.Finish();
        if (parameters[0] != 0 || parameters[1] != 1 || parameters[2] != 0x12)
        {
            throw new S7ProtocolException("invalid USER_DATA parameter header");
        }
        if (parameters[3] != 8)
        {
            throw new S7ProtocolException("invalid USER_DATA response parameter length");
        }
        if (parameters[4] != 0x12)
        {
            throw new S7ProtocolException("invalid USER_DATA response method");
        }
        var typeGroup = parameters[5];
        if ((typeGroup & 0xF0) != 0x80 || (typeGroup & 0x0F) != expectedGroup)
        {
            throw GroupMismatch(typeGroup, parameters, data);
        }
        var subfunction = parameters[6];
        if (subfunction != expectedSubfunction)
        {
            throw new S7ProtocolException("unexpected USER_DATA subfunction");
        }
        var sequence = parameters[7];
        var dataUnitReference = parameters[8];
        var lastDataUnit = parameters[9];
        if (lastDataUnit != 0 && lastDataUnit != 1)
        {
            throw new S7ProtocolException("invalid USER_DATA continuation flag");
        }
        var error = (ushort)(parameters[10] << 8 | parameters[11]);
        if (error != 0)
        {
            throw new S7ProtocolException($"USER_DATA request failed with code {error}", error);
        }
        if (data.Length < 4)
        {
            throw new S7ProtocolException("USER_DATA data section is truncated");
        }
        var d = new Reader(data);
        var returnCode = d.U8();
        var transport = d.U8();
        var payloadLength = d.U16();
        var nullAck = returnCode == 0x0A && SupportsNullAcknowledgement(expectedGroup, expectedSubfunction);
        if (returnCode != 0xFF && !nullAck)
        {
            throw new S7ProtocolException($"USER_DATA item failed with code {returnCode}");
        }
        if (nullAck)
        {
            if (transport != 0 || payloadLength != 0 || lastDataUnit != 0)
            {
                throw new S7ProtocolException("USER_DATA null acknowledgement must be complete and empty");
            }
        }
        else if (transport != OctetTransportSize)
        {
            throw new S7ProtocolException($"expected USER_DATA octet transport size, got {transport}");
        }
        var payload = d.Bytes(payloadLength);
        d.Finish();
        return new UserDataResponse(reference, (byte)expectedGroup, subfunction, sequence, dataUnitReference, lastDataUnit != 0,
            error, returnCode, transport, payload);
    }

    private static S7ProtocolException GroupMismatch(byte typeGroup, byte[] parameters, byte[] data)
    {
        if ((typeGroup & 0xF0) == 0x80 && data.Length == 4)
        {
            var lastDataUnit = parameters[9];
            var error = parameters[10] << 8 | parameters[11];
            var returnCode = data[0];
            var payloadLength = data[2] << 8 | data[3];
            if (lastDataUnit == 0 && error != 0 && returnCode != 0xFF && payloadLength == 0)
            {
                return new S7ProtocolException($"USER_DATA request failed with code {error}", error);
            }
        }
        return new S7ProtocolException("unexpected USER_DATA type or function group");
    }

    // ---- blocks ----

    public static BlockCounts DecodeBlockCounts(ReadOnlySpan<byte> payload)
    {
        if (payload.Length != 28)
        {
            throw new S7ProtocolException("block-count response must contain 28 bytes");
        }
        var counts = new Dictionary<int, int>();
        var r = new Reader(payload);
        for (var i = 0; i < 7; i++)
        {
            if (r.U8() != 0x30)
            {
                throw new S7ProtocolException("invalid block-count prefix");
            }
            var type = r.U8();
            var count = r.U16();
            if (BlockTypeOf(type) is null)
            {
                throw new S7ProtocolException($"unknown block type {type}");
            }
            if (!counts.TryAdd(type, count))
            {
                throw new S7ProtocolException($"duplicate block-count type {type}");
            }
        }
        r.Finish();
        int Get(BlockType t) => counts.TryGetValue((int)t, out var v) ? v : 0;
        return new BlockCounts(Get(BlockType.OB), Get(BlockType.FB), Get(BlockType.FC), Get(BlockType.SFB), Get(BlockType.SFC),
            Get(BlockType.DB), Get(BlockType.SDB));
    }

    public static List<BlockEntry> DecodeBlockEntries(ReadOnlySpan<byte> payload)
    {
        if (payload.Length % 4 != 0)
        {
            throw new S7ProtocolException("block-list payload is not aligned to four-byte entries");
        }
        var result = new List<BlockEntry>();
        var r = new Reader(payload);
        for (var i = 0; i < payload.Length / 4; i++)
        {
            result.Add(new BlockEntry(r.U16(), r.U8(), r.U8()));
        }
        return result;
    }

    private static string FixedAscii(ReadOnlySpan<byte> field)
    {
        var end = field.Length;
        while (end > 0 && (field[end - 1] == 0 || field[end - 1] == 0x20))
        {
            end--;
        }
        var sb = new StringBuilder();
        foreach (var b in field[..end])
        {
            sb.Append((char)b);
        }
        return sb.ToString();
    }

    public static BlockInfo DecodeBlockInfo(ReadOnlySpan<byte> p)
    {
        if (p.Length != 78)
        {
            throw new S7ProtocolException("block-info response must contain 78 bytes");
        }
        var a = p.ToArray();
        int W(int o) => a[o] << 8 | a[o + 1];
        return new BlockInfo(p[1], p[11], p[9], p[10], W(12), (uint)(W(14) << 16 | W(16)), W(34), W(38), W(40),
            p[22..28].ToArray(), p[28..34].ToArray(), FixedAscii(p.Slice(42, 8)), FixedAscii(p.Slice(50, 8)),
            FixedAscii(p.Slice(58, 8)), p[66], W(68));
    }

    /// <summary>
    /// The block info of a whole block as a full upload returns it, without a PLC (native Snap7's
    /// <c>Cli_GetPgBlockInfo</c>): the 36-byte compact header, whose load size must equal the block's length, the MC7
    /// code and the 56-byte footer with the author, family and name. <c>BlockType</c> and <c>SubBlockType</c> are both
    /// the header's sub-block type (0x0A for a DB), as Snap7 reports it; the checksum and version are 0, as Snap7
    /// leaves them; the dates are the header's raw six bytes.
    /// </summary>
    /// <exception cref="S7ProtocolException">The bytes are not a whole block.</exception>
    public static BlockInfo DecodePgBlockInfo(ReadOnlySpan<byte> block)
    {
        if (block.Length < 36)
        {
            throw new S7ProtocolException($"a block has a 36-byte header: {block.Length} bytes");
        }
        var load = (uint)(block[8] << 24 | block[9] << 16 | block[10] << 8 | block[11]);
        if (load != block.Length)
        {
            throw new S7ProtocolException($"block header gives a load size of {load} for {block.Length} bytes");
        }
        int W(ReadOnlySpan<byte> b, int o) => b[o] << 8 | b[o + 1];
        var mc7 = W(block, 34);
        if (36 + mc7 + 56 > block.Length)
        {
            throw new S7ProtocolException($"MC7 code of {mc7} bytes leaves no room for the footer");
        }
        var footer = block[^56..];
        return new BlockInfo(block[5], block[5], block[3], block[4], W(block, 6), load, W(block, 28), W(block, 32), mc7,
            block[16..22].ToArray(), block[22..28].ToArray(), FixedAscii(footer.Slice(20, 8)), FixedAscii(footer.Slice(28, 8)),
            FixedAscii(footer.Slice(36, 8)), 0, 0);
    }

    // ---- clock ----

    private static int Bcd(byte value)
    {
        int high = value >> 4, low = value & 0x0F;
        if (high > 9 || low > 9)
        {
            throw new S7ProtocolException($"invalid BCD byte {value}");
        }
        return high * 10 + low;
    }

    private static byte ToBcd(int value) => (byte)(value / 10 << 4 | value % 10);

    public static int DaysInMonth(int year, int month) => month switch
    {
        2 => (year % 4 == 0 && year % 100 != 0) || year % 400 == 0 ? 29 : 28,
        4 or 6 or 9 or 11 => 30,
        _ => 31,
    };

    private static void Validate(PlcDateTime v)
    {
        if (v.Year < 1990 || v.Year > 2089)
        {
            throw new S7ProtocolException("S7 DATE_AND_TIME year must be between 1990 and 2089");
        }
        if (v.Month < 1 || v.Month > 12)
        {
            throw new S7ProtocolException("month must be between 1 and 12");
        }
        if (v.Day < 1 || v.Day > DaysInMonth(v.Year, v.Month))
        {
            throw new S7ProtocolException("day is invalid for the selected month");
        }
        if (v.Hour > 23 || v.Minute > 59 || v.Second > 59)
        {
            throw new S7ProtocolException("time of day is out of range");
        }
        if (v.Millisecond > 999 || v.Weekday < 1 || v.Weekday > 7)
        {
            throw new S7ProtocolException("millisecond or weekday is out of range");
        }
    }

    /// <summary>Decode the 10-byte read-clock payload (two reserved bytes, then the BCD DATE_AND_TIME).</summary>
    public static PlcDateTime DecodePlcDateTime(ReadOnlySpan<byte> p)
    {
        if (p.Length != 10)
        {
            throw new S7ProtocolException("clock payload must contain 10 bytes");
        }
        if (p[9] >> 4 > 9)
        {
            throw new S7ProtocolException("invalid BCD millisecond digit");
        }
        var yearLow = Bcd(p[2]);
        var value = new PlcDateTime(yearLow < 90 ? 2000 + yearLow : 1900 + yearLow, Bcd(p[3]), Bcd(p[4]), Bcd(p[5]), Bcd(p[6]),
            Bcd(p[7]), Bcd(p[8]) * 10 + (p[9] >> 4), p[9] & 0x0F);
        Validate(value);
        return value;
    }

    /// <summary>The 10-byte set-clock payload for this value.</summary>
    public static byte[] EncodePlcDateTime(PlcDateTime v)
    {
        Validate(v);
        return new byte[]
        {
            0, 0x19, ToBcd(v.Year % 100), ToBcd(v.Month), ToBcd(v.Day), ToBcd(v.Hour),
            ToBcd(v.Minute), ToBcd(v.Second), ToBcd(v.Millisecond / 10), (byte)(v.Millisecond % 10 << 4 | v.Weekday),
        };
    }

    /// <summary>The PLC weekday (1 = Sunday … 7 = Saturday) of a date, as python-snap7 writes it.</summary>
    public static int Weekday(DateTime dt) => (int)dt.DayOfWeek + 1;

    // ---- block addresses, upload, download, PI services ----

    /// <summary>ASCII decimal digits of <paramref name="value"/>, zero padded to <paramref name="width"/>.</summary>
    public static byte[] Decimal(long value, int width)
    {
        if (value < 0 || value >= (long)Math.Pow(10, width))
        {
            throw new ArgumentException($"{value} does not fit in {width} decimal digits");
        }
        return Encoding.ASCII.GetBytes(value.ToString(new string('0', width), System.Globalization.CultureInfo.InvariantCulture));
    }

    private static byte[] BlockAddress(BlockType type, int number, byte suffix) =>
        new Writer().U8(0x5F).U8(0x30).U8((byte)type).Bytes(Decimal(number, 5)).U8(suffix).ToArray();

    public static byte[] EncodeStartUpload(int reference, BlockType type, int number) =>
        EncodeJob(reference, new Writer().U8(StartUploadFunction).Bytes(new byte[7]).U8(9).Bytes(BlockAddress(type, number, 0x41)).ToArray());

    public static byte[] EncodeUpload(int reference, int uploadId) =>
        EncodeJob(reference, new byte[] { UploadFunction, 0, 0, 0, 0, 0, 0, (byte)uploadId });

    public static byte[] EncodeEndUpload(int reference, int uploadId) =>
        EncodeJob(reference, new byte[] { EndUploadFunction, 0, 0, 0, 0, 0, 0, (byte)uploadId });

    private static long AsciiNumber(ReadOnlySpan<byte> data)
    {
        long value = 0;
        foreach (var b in data)
        {
            if (b < 0x30 || b > 0x39)
            {
                throw new S7ProtocolException("expected an ASCII decimal digit");
            }
            value = value * 10 + (b - 0x30);
        }
        return value;
    }

    public static StartUploadResponse DecodeStartUpload(int reference, S7Response response)
    {
        ValidateResponse(response, reference, StartUploadFunction);
        if (response.Parameters.Length != 8 && response.Parameters.Length != 16)
        {
            throw new S7ProtocolException("start-upload response must contain 8 or 16 parameter bytes");
        }
        if (response.Data.Length != 0)
        {
            throw new S7ProtocolException("start-upload response must not contain data");
        }
        long? loadSize = response.Parameters.Length >= 16 ? AsciiNumber(response.Parameters.AsSpan(11, 5)) : null;
        return new StartUploadResponse(response.Parameters[7], loadSize);
    }

    public static UploadFragment DecodeUploadFragment(int reference, S7Response response)
    {
        ValidateResponse(response, reference, UploadFunction);
        if (response.Parameters.Length != 2)
        {
            throw new S7ProtocolException("upload response parameters must contain two bytes");
        }
        var end = response.Parameters[1];
        if (end != 0 && end != 1)
        {
            throw new S7ProtocolException("invalid upload continuation flag");
        }
        var r = new Reader(response.Data);
        var declared = r.U16();
        if (r.U16() != 0x00FB)
        {
            throw new S7ProtocolException("invalid upload data marker");
        }
        if (declared + 4 != response.Data.Length)
        {
            throw new S7ProtocolException("upload data length does not match its section");
        }
        var data = r.Bytes(declared);
        r.Finish();
        return new UploadFragment(end == 0, data);
    }

    public static void DecodeEndUpload(int reference, S7Response response)
    {
        ValidateResponse(response, reference, EndUploadFunction);
        if (response.Parameters.Length != 1 || response.Data.Length != 0)
        {
            throw new S7ProtocolException("invalid end-upload response");
        }
    }

    private static byte[] PiService(int reference, BlockType type, int number, byte suffix, string service) =>
        EncodeJob(reference, new Writer().U8(StartFunction).Bytes(new byte[] { 0, 0, 0, 0, 0, 0, 0xFD, 0, 10, 1, 0, 0x30, (byte)type })
            .Bytes(Decimal(number, 5)).U8(suffix).U8(5).Ascii(service).ToArray());

    public static byte[] EncodeDeleteBlock(int reference, BlockType type, int number) => PiService(reference, type, number, 0x42, "_DELE");

    public static byte[] EncodeInsertBlock(int reference, BlockType type, int number) => PiService(reference, type, number, 0x50, "_INSE");

    public static byte[] EncodeCompress(int reference) =>
        EncodeJob(reference, new Writer().U8(StartFunction).Bytes(new byte[] { 0, 0, 0, 0, 0, 0, 0xFD, 0, 0, 5 }).Ascii("_GARB").ToArray());

    public static byte[] EncodeCopyRamToRom(int reference) =>
        EncodeJob(reference, new Writer().U8(StartFunction).Bytes(new byte[] { 0, 0, 0, 0, 0, 0, 0xFD, 0, 2, 0x45, 0x50, 5 }).Ascii("_MODU").ToArray());

    public static byte[] EncodePlcStop(int reference) =>
        EncodeJob(reference, new Writer().U8(StopFunction).Bytes(new byte[] { 0, 0, 0, 0, 0, 9 }).Ascii("P_PROGRAM").ToArray());

    public static byte[] EncodePlcHotStart(int reference) =>
        EncodeJob(reference, new Writer().U8(StartFunction).Bytes(new byte[] { 0, 0, 0, 0, 0, 0, 0xFD, 0, 0, 9 }).Ascii("P_PROGRAM").ToArray());

    public static byte[] EncodePlcColdStart(int reference) =>
        EncodeJob(reference, new Writer().U8(StartFunction).Bytes(new byte[] { 0, 0, 0, 0, 0, 0, 0xFD, 0, 2, 0x43, 0x20, 9 }).Ascii("P_PROGRAM").ToArray());

    public static void DecodePlcControl(int reference, byte function, S7Response response)
    {
        ValidateAcknowledgement(response, reference, function);
        if (response.Parameters.Length != 1 && response.Parameters.Length != 2)
        {
            throw new S7ProtocolException("PLC control response must have one or two parameter bytes");
        }
        if (response.Data.Length != 0)
        {
            throw new S7ProtocolException("PLC control response must not contain data");
        }
    }

    public static byte[] EncodeRequestDownload(int reference, BlockType type, int number, long loadSize, long mc7Size) =>
        EncodeJob(reference, new Writer().U8(RequestDownloadFunction).Bytes(new byte[] { 0, 1, 0, 0, 0, 0, 0, 9 })
            .Bytes(BlockAddress(type, number, 0x50)).U8(0x0D).U8(0x31).Bytes(Decimal(loadSize, 6)).Bytes(Decimal(mc7Size, 6)).ToArray());

    public static void DecodeRequestDownloadAck(int reference, S7Response response)
    {
        ValidateResponse(response, reference, RequestDownloadFunction);
        if (response.Parameters.Length != 1 || response.Data.Length != 0)
        {
            throw new S7ProtocolException("invalid request-download acknowledgement");
        }
    }

    /// <summary>Check a download service job (download block or download ended) that the PLC sends for this block.</summary>
    public static void ValidateDownloadServiceRequest(S7Job job, byte function, BlockType type, int number)
    {
        if (number > 99999)
        {
            throw new S7ProtocolException("download block number exceeds five digits");
        }
        var expected = new Writer().U8(function).Bytes(new byte[7]).U8(9).Bytes(BlockAddress(type, number, 0x50)).ToArray();
        if (!job.Parameters.AsSpan().SequenceEqual(expected))
        {
            throw new S7ProtocolException("invalid PLC download service parameters or block address");
        }
        if (job.Data.Length != 0)
        {
            throw new S7ProtocolException("PLC download service request must not contain data");
        }
    }

    public static byte[] EncodeDownloadFragmentResponse(int reference, bool isLast, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > MaxSectionSize - 4)
        {
            throw new ArgumentException("download fragment is too long");
        }
        return EncodeAckData(reference, new byte[] { DownloadFunction, (byte)(isLast ? 0 : 1) },
            new Writer().U16(payload.Length).U8(0).U8(0xFB).Bytes(payload).ToArray());
    }

    public static byte[] EncodeDownloadEndedResponse(int reference) => EncodeAckData(reference, new byte[] { DownloadEndedFunction });
}
