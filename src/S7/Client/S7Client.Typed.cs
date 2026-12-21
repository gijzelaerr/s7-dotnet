// Typed DB access, process-image forcing and process image partitions (python-snap7's db_read_*/db_write_*,
// force_bit, cancel_force and read_process_image_partitions), each async with a blocking form.
using System.Buffers.Binary;
using System.Text;

namespace S7;

/// <summary>
/// One record of SZL 0x0025, "assignment of process image partitions to OBs" (Siemens, S7-300/S7-400 system status
/// list): the partition number, its usage bits (<c>PPI_use</c>: bit 0 inputs and bit 1 outputs updated by the system
/// for the OB, bit 2 inputs and bit 3 outputs by SYNC_PI/SYNC_PO in a clock-synchronous interrupt OB) and the OB
/// number. SZL 0x0025 is not a force table: no S7 CPU reports forced bits through an SZL.
/// </summary>
public sealed record ProcessImagePartition(int Partition, int Usage, int Ob);

public sealed partial class S7Client
{
    private static void CheckBit(int bit, string what = "Bit index")
    {
        if (bit is < 0 or > 7)
        {
            throw new ArgumentOutOfRangeException(nameof(bit), $"{what} must be 0-7, got {bit}");
        }
    }

    /// <summary>Read one bit of a DB (python-snap7's <c>db_read_bool</c>).</summary>
    public async Task<bool> DbReadBoolAsync(int dbNumber, int byteOffset, int bitOffset, CancellationToken cancellationToken = default)
    {
        CheckBit(bitOffset);
        var data = await DbReadAsync(dbNumber, byteOffset, 1, cancellationToken).ConfigureAwait(false);
        return (data[0] >> bitOffset & 1) != 0;
    }

    /// <summary>Write one bit of a DB, keeping the other bits of its byte (read, modify, write).</summary>
    public async Task DbWriteBoolAsync(int dbNumber, int byteOffset, int bitOffset, bool value, CancellationToken cancellationToken = default)
    {
        CheckBit(bitOffset);
        var data = await DbReadAsync(dbNumber, byteOffset, 1, cancellationToken).ConfigureAwait(false);
        data[0] = (byte)(value ? data[0] | 1 << bitOffset : data[0] & ~(1 << bitOffset));
        await DbWriteAsync(dbNumber, byteOffset, data[..1], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Read a BYTE.</summary>
    public async Task<byte> DbReadByteAsync(int dbNumber, int offset, CancellationToken cancellationToken = default) =>
        (await DbReadAsync(dbNumber, offset, 1, cancellationToken).ConfigureAwait(false))[0];

    /// <summary>Write a BYTE.</summary>
    public Task DbWriteByteAsync(int dbNumber, int offset, byte value, CancellationToken cancellationToken = default) =>
        DbWriteAsync(dbNumber, offset, [value], cancellationToken);

    /// <summary>Read an INT (16-bit signed, big-endian).</summary>
    public async Task<short> DbReadIntAsync(int dbNumber, int offset, CancellationToken cancellationToken = default) =>
        BinaryPrimitives.ReadInt16BigEndian(await DbReadAsync(dbNumber, offset, 2, cancellationToken).ConfigureAwait(false));

    /// <summary>Write an INT.</summary>
    public Task DbWriteIntAsync(int dbNumber, int offset, short value, CancellationToken cancellationToken = default)
    {
        var data = new byte[2];
        BinaryPrimitives.WriteInt16BigEndian(data, value);
        return DbWriteAsync(dbNumber, offset, data, cancellationToken);
    }

    /// <summary>Read a UINT (16-bit unsigned).</summary>
    public async Task<ushort> DbReadUIntAsync(int dbNumber, int offset, CancellationToken cancellationToken = default) =>
        BinaryPrimitives.ReadUInt16BigEndian(await DbReadAsync(dbNumber, offset, 2, cancellationToken).ConfigureAwait(false));

    /// <summary>Write a UINT.</summary>
    public Task DbWriteUIntAsync(int dbNumber, int offset, ushort value, CancellationToken cancellationToken = default)
    {
        var data = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(data, value);
        return DbWriteAsync(dbNumber, offset, data, cancellationToken);
    }

    /// <summary>Read a WORD (16-bit unsigned).</summary>
    public Task<ushort> DbReadWordAsync(int dbNumber, int offset, CancellationToken cancellationToken = default) =>
        DbReadUIntAsync(dbNumber, offset, cancellationToken);

    /// <summary>Write a WORD.</summary>
    public Task DbWriteWordAsync(int dbNumber, int offset, ushort value, CancellationToken cancellationToken = default) =>
        DbWriteUIntAsync(dbNumber, offset, value, cancellationToken);

    /// <summary>Read a DINT (32-bit signed).</summary>
    public async Task<int> DbReadDIntAsync(int dbNumber, int offset, CancellationToken cancellationToken = default) =>
        BinaryPrimitives.ReadInt32BigEndian(await DbReadAsync(dbNumber, offset, 4, cancellationToken).ConfigureAwait(false));

    /// <summary>Write a DINT.</summary>
    public Task DbWriteDIntAsync(int dbNumber, int offset, int value, CancellationToken cancellationToken = default)
    {
        var data = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(data, value);
        return DbWriteAsync(dbNumber, offset, data, cancellationToken);
    }

    /// <summary>Read a UDINT (32-bit unsigned).</summary>
    public async Task<uint> DbReadUDIntAsync(int dbNumber, int offset, CancellationToken cancellationToken = default) =>
        BinaryPrimitives.ReadUInt32BigEndian(await DbReadAsync(dbNumber, offset, 4, cancellationToken).ConfigureAwait(false));

    /// <summary>Write a UDINT.</summary>
    public Task DbWriteUDIntAsync(int dbNumber, int offset, uint value, CancellationToken cancellationToken = default)
    {
        var data = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(data, value);
        return DbWriteAsync(dbNumber, offset, data, cancellationToken);
    }

    /// <summary>Read a DWORD (32-bit unsigned).</summary>
    public Task<uint> DbReadDWordAsync(int dbNumber, int offset, CancellationToken cancellationToken = default) =>
        DbReadUDIntAsync(dbNumber, offset, cancellationToken);

    /// <summary>Write a DWORD.</summary>
    public Task DbWriteDWordAsync(int dbNumber, int offset, uint value, CancellationToken cancellationToken = default) =>
        DbWriteUDIntAsync(dbNumber, offset, value, cancellationToken);

    /// <summary>Read a REAL (IEEE 754 single, big-endian).</summary>
    public async Task<float> DbReadRealAsync(int dbNumber, int offset, CancellationToken cancellationToken = default) =>
        BinaryPrimitives.ReadSingleBigEndian(await DbReadAsync(dbNumber, offset, 4, cancellationToken).ConfigureAwait(false));

    /// <summary>Write a REAL.</summary>
    public Task DbWriteRealAsync(int dbNumber, int offset, float value, CancellationToken cancellationToken = default)
    {
        var data = new byte[4];
        BinaryPrimitives.WriteSingleBigEndian(data, value);
        return DbWriteAsync(dbNumber, offset, data, cancellationToken);
    }

    /// <summary>Read an LREAL (IEEE 754 double, big-endian).</summary>
    public async Task<double> DbReadLRealAsync(int dbNumber, int offset, CancellationToken cancellationToken = default) =>
        BinaryPrimitives.ReadDoubleBigEndian(await DbReadAsync(dbNumber, offset, 8, cancellationToken).ConfigureAwait(false));

    /// <summary>Write an LREAL.</summary>
    public Task DbWriteLRealAsync(int dbNumber, int offset, double value, CancellationToken cancellationToken = default)
    {
        var data = new byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(data, value);
        return DbWriteAsync(dbNumber, offset, data, cancellationToken);
    }

    /// <summary>
    /// Read an S7 STRING: its two header bytes (maximum and current length) first, then the whole string, decoded as
    /// Latin-1 (python-snap7's <c>db_read_string</c>).
    /// </summary>
    public async Task<string> DbReadStringAsync(int dbNumber, int offset, CancellationToken cancellationToken = default)
    {
        var header = await DbReadAsync(dbNumber, offset, 2, cancellationToken).ConfigureAwait(false);
        var data = await DbReadAsync(dbNumber, offset, 2 + header[0], cancellationToken).ConfigureAwait(false);
        return DecodeString(data);
    }

    /// <summary>
    /// Write an S7 STRING of <paramref name="maxLength"/> characters (at most 254): the header, the Latin-1 bytes and
    /// spaces up to the maximum length, as python-snap7's <c>set_string</c> lays it out.
    /// </summary>
    public Task DbWriteStringAsync(int dbNumber, int offset, string value, int maxLength = 254, CancellationToken cancellationToken = default) =>
        DbWriteAsync(dbNumber, offset, EncodeString(value, maxLength), cancellationToken);

    /// <summary>Read an S7 WSTRING: its four header bytes first, then the whole string, decoded as UTF-16BE.</summary>
    public async Task<string> DbReadWStringAsync(int dbNumber, int offset, CancellationToken cancellationToken = default)
    {
        var header = await DbReadAsync(dbNumber, offset, 4, cancellationToken).ConfigureAwait(false);
        var max = header[0] << 8 | header[1];
        var data = await DbReadAsync(dbNumber, offset, 4 + max * 2, cancellationToken).ConfigureAwait(false);
        return DecodeWString(data);
    }

    /// <summary>
    /// Write an S7 WSTRING of <paramref name="maxLength"/> characters (at most 16382): the header and the UTF-16BE
    /// characters, zero bytes up to the maximum length.
    /// </summary>
    public Task DbWriteWStringAsync(int dbNumber, int offset, string value, int maxLength = 254, CancellationToken cancellationToken = default) =>
        DbWriteAsync(dbNumber, offset, EncodeWString(value, maxLength), cancellationToken);

    /// <summary>The string of an S7 STRING's bytes (header first); refuses a header that does not fit.</summary>
    public static string DecodeString(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
        {
            throw new S7Exception("STRING needs 2 header bytes");
        }
        int max = data[0], length = data[1];
        if (length > max || max > 254)
        {
            throw new S7Exception($"String contains {length} chars, but max. {max} chars are expected or is larger than 254. Bytearray doesn't seem to be a valid string.");
        }
        if (2 + length > data.Length)
        {
            throw new S7Exception($"String contains {length} chars, but only {data.Length - 2} bytes are in the buffer");
        }
        return Encoding.Latin1.GetString(data[2..(2 + length)]);
    }

    /// <summary>The bytes of an S7 STRING of <paramref name="maxLength"/> characters, as python-snap7's <c>set_string</c>.</summary>
    public static byte[] EncodeString(string value, int maxLength = 254)
    {
        if (maxLength is < 0 or > 254)
        {
            throw new ArgumentOutOfRangeException(nameof(maxLength), $"max_size: {maxLength} > max. allowed 254 chars");
        }
        if (value.Any(c => c > 0xFF))
        {
            throw new ArgumentException("STRING takes Latin-1 characters only", nameof(value));
        }
        var encoded = Encoding.Latin1.GetBytes(value);
        if (encoded.Length > maxLength)
        {
            throw new ArgumentException($"encoded byte size {encoded.Length} > max_size {maxLength} {value}", nameof(value));
        }
        var data = new byte[2 + maxLength];
        data[0] = (byte)maxLength;
        data[1] = (byte)encoded.Length;
        encoded.CopyTo(data, 2);
        data.AsSpan(2 + encoded.Length).Fill((byte)' ');
        return data;
    }

    /// <summary>The string of an S7 WSTRING's bytes (header first); refuses a header that does not fit.</summary>
    public static string DecodeWString(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
        {
            throw new S7Exception("WSTRING needs 4 header bytes");
        }
        int max = data[0] << 8 | data[1], length = data[2] << 8 | data[3];
        if (length > max || max > 16382)
        {
            throw new S7Exception($"WString contains {length} chars, but max {max} chars are expected or is larger than 16382. Bytearray doesn't seem to be a valid string.");
        }
        if (4 + 2 * length > data.Length)
        {
            throw new S7Exception($"WString contains {length} chars, but only {data.Length - 4} bytes are in the buffer");
        }
        return Encoding.BigEndianUnicode.GetString(data[4..(4 + 2 * length)]);
    }

    /// <summary>The bytes of an S7 WSTRING of <paramref name="maxLength"/> characters, as python-snap7's <c>set_wstring</c>.</summary>
    public static byte[] EncodeWString(string value, int maxLength = 254)
    {
        if (maxLength is < 0 or > 16382)
        {
            throw new ArgumentOutOfRangeException(nameof(maxLength), $"max_size: {maxLength} > max. allowed 16382 chars");
        }
        if (value.Any(char.IsSurrogate))
        {
            throw new ArgumentException(
                "Value contains characters outside the Basic Multilingual Plane (codepoint > U+FFFF), which are not supported by the PLC WSTRING type.",
                nameof(value));
        }
        if (value.Length > maxLength)
        {
            throw new ArgumentException($"size {value.Length} > max_size {maxLength}", nameof(value));
        }
        var data = new byte[4 + 2 * maxLength];
        BinaryPrimitives.WriteUInt16BigEndian(data, (ushort)maxLength);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), (ushort)value.Length);
        Encoding.BigEndianUnicode.GetBytes(value).CopyTo(data, 4);
        return data;
    }

    private static void CheckForce(Area area, int bit, string what)
    {
        if (area is not (Area.PE or Area.PA))
        {
            throw new ArgumentException($"{what} is only supported for PE (inputs) and PA (outputs), got {area}", nameof(area));
        }
        CheckBit(bit, "Bit");
    }

    /// <summary>
    /// Set or clear one bit of the process image (inputs or outputs) by read, modify, write (python-snap7's
    /// <c>force_bit</c>). This writes the process image, not the CPU's force table: the scan cycle may overwrite it.
    /// </summary>
    public async Task ForceBitAsync(Area area, int byteOffset, int bit, bool value, CancellationToken cancellationToken = default)
    {
        CheckForce(area, bit, "Force");
        var current = await ReadAreaAsync(area, 0, byteOffset, 1, null, cancellationToken).ConfigureAwait(false);
        current[0] = (byte)(value ? current[0] | 1 << bit : current[0] & ~(1 << bit));
        await WriteAreaAsync(area, 0, byteOffset, current[..1], null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Clear one process-image bit (python-snap7's <c>cancel_force</c>).</summary>
    public async Task CancelForceAsync(Area area, int byteOffset, int bit, CancellationToken cancellationToken = default)
    {
        CheckForce(area, bit, "Cancel force");
        var current = await ReadAreaAsync(area, 0, byteOffset, 1, null, cancellationToken).ConfigureAwait(false);
        current[0] = (byte)(current[0] & ~(1 << bit));
        await WriteAreaAsync(area, 0, byteOffset, current[..1], null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Which process image partitions are assigned to which OBs: SZL 0x0025, or SZL 0x0225 for one OB (python-snap7's
    /// <c>read_process_image_partitions</c>). S7-300/S7-400 CPUs answer it; S7-1200/S7-1500 CPUs refuse it
    /// (<see cref="S7ProtocolException"/>).
    /// </summary>
    public async Task<List<ProcessImagePartition>> ReadProcessImagePartitionsAsync(int? ob = null,
        CancellationToken cancellationToken = default)
    {
        if (ob is < 0 or > 0xFFFF)
        {
            throw new ArgumentOutOfRangeException(nameof(ob), ob, "OB number must be 0-65535");
        }
        var raw = ob is { } number
            ? await ReadSzlRawAsync(0x0225, number, cancellationToken).ConfigureAwait(false)
            : await ReadSzlRawAsync(0x0025, 0, cancellationToken).ConfigureAwait(false);
        return ParseProcessImagePartitions(raw);
    }

    /// <summary>
    /// The records of an SZL 0x0025, 0x0125 or 0x0225 answer: the LENTHDR/N_DR header (LENTHDR 4), then N_DR
    /// four-byte records (partition, usage, OB, reserved), as python-snap7's <c>parse_process_image_partitions_szl</c>
    /// reads them. The reserved byte and bytes after the records are not read.
    /// </summary>
    public static List<ProcessImagePartition> ParseProcessImagePartitions(ReadOnlySpan<byte> raw)
    {
        if (raw.Length < 4)
        {
            throw new S7ProtocolException($"SZL 0x0025 reply too short for its header: {raw.Length} bytes");
        }
        var recordLength = BinaryPrimitives.ReadUInt16BigEndian(raw);
        var count = BinaryPrimitives.ReadUInt16BigEndian(raw[2..]);
        if (recordLength != 4)
        {
            throw new S7ProtocolException($"SZL 0x0025 record length is {recordLength}, expected 4");
        }
        if (raw.Length < 4 + 4 * count)
        {
            throw new S7ProtocolException($"SZL 0x0025 announces {count} records but holds {(raw.Length - 4) / 4}");
        }
        var records = new List<ProcessImagePartition>(count);
        for (var o = 4; o < 4 + 4 * count; o += 4)
        {
            records.Add(new ProcessImagePartition(raw[o], raw[o + 1], raw[o + 2]));
        }
        return records;
    }

    /// <summary>Blocking <see cref="DbReadBoolAsync"/>.</summary>
    public bool DbReadBool(int dbNumber, int byteOffset, int bitOffset) => DbReadBoolAsync(dbNumber, byteOffset, bitOffset).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbWriteBoolAsync"/>.</summary>
    public void DbWriteBool(int dbNumber, int byteOffset, int bitOffset, bool value) => DbWriteBoolAsync(dbNumber, byteOffset, bitOffset, value).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbReadByteAsync"/>.</summary>
    public byte DbReadByte(int dbNumber, int offset) => DbReadByteAsync(dbNumber, offset).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbWriteByteAsync"/>.</summary>
    public void DbWriteByte(int dbNumber, int offset, byte value) => DbWriteByteAsync(dbNumber, offset, value).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbReadIntAsync"/>.</summary>
    public short DbReadInt(int dbNumber, int offset) => DbReadIntAsync(dbNumber, offset).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbWriteIntAsync"/>.</summary>
    public void DbWriteInt(int dbNumber, int offset, short value) => DbWriteIntAsync(dbNumber, offset, value).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbReadUIntAsync"/>.</summary>
    public ushort DbReadUInt(int dbNumber, int offset) => DbReadUIntAsync(dbNumber, offset).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbWriteUIntAsync"/>.</summary>
    public void DbWriteUInt(int dbNumber, int offset, ushort value) => DbWriteUIntAsync(dbNumber, offset, value).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbReadWordAsync"/>.</summary>
    public ushort DbReadWord(int dbNumber, int offset) => DbReadWordAsync(dbNumber, offset).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbWriteWordAsync"/>.</summary>
    public void DbWriteWord(int dbNumber, int offset, ushort value) => DbWriteWordAsync(dbNumber, offset, value).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbReadDIntAsync"/>.</summary>
    public int DbReadDInt(int dbNumber, int offset) => DbReadDIntAsync(dbNumber, offset).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbWriteDIntAsync"/>.</summary>
    public void DbWriteDInt(int dbNumber, int offset, int value) => DbWriteDIntAsync(dbNumber, offset, value).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbReadUDIntAsync"/>.</summary>
    public uint DbReadUDInt(int dbNumber, int offset) => DbReadUDIntAsync(dbNumber, offset).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbWriteUDIntAsync"/>.</summary>
    public void DbWriteUDInt(int dbNumber, int offset, uint value) => DbWriteUDIntAsync(dbNumber, offset, value).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbReadDWordAsync"/>.</summary>
    public uint DbReadDWord(int dbNumber, int offset) => DbReadDWordAsync(dbNumber, offset).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbWriteDWordAsync"/>.</summary>
    public void DbWriteDWord(int dbNumber, int offset, uint value) => DbWriteDWordAsync(dbNumber, offset, value).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbReadRealAsync"/>.</summary>
    public float DbReadReal(int dbNumber, int offset) => DbReadRealAsync(dbNumber, offset).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbWriteRealAsync"/>.</summary>
    public void DbWriteReal(int dbNumber, int offset, float value) => DbWriteRealAsync(dbNumber, offset, value).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbReadLRealAsync"/>.</summary>
    public double DbReadLReal(int dbNumber, int offset) => DbReadLRealAsync(dbNumber, offset).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbWriteLRealAsync"/>.</summary>
    public void DbWriteLReal(int dbNumber, int offset, double value) => DbWriteLRealAsync(dbNumber, offset, value).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbReadStringAsync"/>.</summary>
    public string DbReadString(int dbNumber, int offset) => DbReadStringAsync(dbNumber, offset).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbWriteStringAsync"/>.</summary>
    public void DbWriteString(int dbNumber, int offset, string value, int maxLength = 254) => DbWriteStringAsync(dbNumber, offset, value, maxLength).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbReadWStringAsync"/>.</summary>
    public string DbReadWString(int dbNumber, int offset) => DbReadWStringAsync(dbNumber, offset).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="DbWriteWStringAsync"/>.</summary>
    public void DbWriteWString(int dbNumber, int offset, string value, int maxLength = 254) => DbWriteWStringAsync(dbNumber, offset, value, maxLength).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="ForceBitAsync"/>.</summary>
    public void ForceBit(Area area, int byteOffset, int bit, bool value) => ForceBitAsync(area, byteOffset, bit, value).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="CancelForceAsync"/>.</summary>
    public void CancelForce(Area area, int byteOffset, int bit) => CancelForceAsync(area, byteOffset, bit).GetAwaiter().GetResult();
    /// <summary>Blocking <see cref="ReadProcessImagePartitionsAsync"/>.</summary>
    public List<ProcessImagePartition> ReadProcessImagePartitions(int? ob = null) =>
        ReadProcessImagePartitionsAsync(ob).GetAwaiter().GetResult();
}
