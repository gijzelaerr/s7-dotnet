// Blocking forms of the client's operations: each waits for its ...Async counterpart.
using S7.Tags;
using S7.Values;

namespace S7;

public sealed partial class S7Client
{
    /// <summary>Connect to the PLC at <paramref name="host"/> in <paramref name="rack"/> and <paramref name="slot"/>.</summary>
    public static S7Client Connect(string host, int rack, int slot, S7ClientOptions? options = null) =>
        ConnectAsync(host, rack, slot, options).GetAwaiter().GetResult();

    /// <summary>Connect with explicit TSAPs; <paramref name="remoteTsap"/> is two bytes, or a longer name.</summary>
    public static S7Client ConnectTsap(string host, int localTsap, byte[] remoteTsap, S7ClientOptions? options = null) =>
        ConnectTsapAsync(host, localTsap, remoteTsap, options).GetAwaiter().GetResult();

    /// <summary>
    /// Connect through the gateway at <paramref name="host"/> (in <paramref name="rack"/> and <paramref name="slot"/>) to
    /// the PLC <paramref name="target"/> names (python-snap7's <c>connect_routed</c>). Experimental.
    /// </summary>
    public static S7Client ConnectRouted(string host, int rack, int slot, RoutingTarget target, S7ClientOptions? options = null) =>
        ConnectRoutedAsync(host, rack, slot, target, options).GetAwaiter().GetResult();

    /// <summary>Send a raw S7 PDU and return the next PDU received (python-snap7's <c>iso_exchange_buffer</c>).</summary>
    public byte[] ExchangePdu(byte[] pdu) =>
        ExchangePduAsync(pdu).GetAwaiter().GetResult();

    /// <summary>
    /// Read <paramref name="size"/> elements of an area in as many requests as the PDU length needs (python-snap7's
    /// <c>read_area</c>). BIT items are read one bit per request and returned one byte per bit.
    /// </summary>
    public byte[] ReadArea(Area area, int dbNumber, int start, int size, WordLen? wordLen = null) =>
        ReadAreaAsync(area, dbNumber, start, size, wordLen).GetAwaiter().GetResult();

    /// <summary>Write to an area in as many requests as the PDU length needs (python-snap7's <c>write_area</c>).</summary>
    public void WriteArea(Area area, int dbNumber, int start, byte[] data, WordLen? wordLen = null) =>
        WriteAreaAsync(area, dbNumber, start, data, wordLen).GetAwaiter().GetResult();

    /// <summary>Read bytes of a DB.</summary>
    public byte[] DbRead(int dbNumber, int start, int size) =>
        DbReadAsync(dbNumber, start, size).GetAwaiter().GetResult();

    /// <summary>Write bytes of a DB.</summary>
    public void DbWrite(int dbNumber, int start, byte[] data) =>
        DbWriteAsync(dbNumber, start, data).GetAwaiter().GetResult();

    /// <summary>Read the outputs (process image).</summary>
    public byte[] AbRead(int start, int size) =>
        AbReadAsync(start, size).GetAwaiter().GetResult();

    /// <summary>Write the outputs (process image).</summary>
    public void AbWrite(int start, byte[] data) =>
        AbWriteAsync(start, data).GetAwaiter().GetResult();

    /// <summary>Read the inputs (process image).</summary>
    public byte[] EbRead(int start, int size) =>
        EbReadAsync(start, size).GetAwaiter().GetResult();

    /// <summary>Write the inputs (process image).</summary>
    public void EbWrite(int start, byte[] data) =>
        EbWriteAsync(start, data).GetAwaiter().GetResult();

    /// <summary>Read the flags (merkers).</summary>
    public byte[] MbRead(int start, int size) =>
        MbReadAsync(start, size).GetAwaiter().GetResult();

    /// <summary>Write the flags (merkers).</summary>
    public void MbWrite(int start, byte[] data) =>
        MbWriteAsync(start, data).GetAwaiter().GetResult();

    /// <summary>Read timers (two bytes each).</summary>
    public byte[] TmRead(int start, int count) =>
        TmReadAsync(start, count).GetAwaiter().GetResult();

    /// <summary>Write timers (two bytes each).</summary>
    public void TmWrite(int start, byte[] data) =>
        TmWriteAsync(start, data).GetAwaiter().GetResult();

    /// <summary>Read counters (two bytes each).</summary>
    public byte[] CtRead(int start, int count) =>
        CtReadAsync(start, count).GetAwaiter().GetResult();

    /// <summary>Write counters (two bytes each).</summary>
    public void CtWrite(int start, byte[] data) =>
        CtWriteAsync(start, data).GetAwaiter().GetResult();

    /// <summary>Read a whole DB; a size of 0 takes it from the block info (python-snap7's <c>db_get</c>).</summary>
    public byte[] DbGet(int dbNumber, int size = 0) =>
        DbGetAsync(dbNumber, size).GetAwaiter().GetResult();

    /// <summary>Fill a whole DB with one byte; a size of 0 takes it from the block info (python-snap7's <c>db_fill</c>).</summary>
    public void DbFill(int dbNumber, byte filler, int size = 0) =>
        DbFillAsync(dbNumber, filler, size).GetAwaiter().GetResult();

    /// <summary>Read one to twenty items in one request; a refused item carries its return code.</summary>
    public ItemResult[] ReadItems(IReadOnlyList<S7Item> items) =>
        ReadItemsAsync(items).GetAwaiter().GetResult();

    /// <summary>Write one to twenty items in one request; one result each.</summary>
    public ItemResult[] WriteItems(IReadOnlyList<S7WriteItem> items) =>
        WriteItemsAsync(items).GetAwaiter().GetResult();

    /// <summary>
    /// Read several ranges (python-snap7's <c>read_multi_vars</c> on dictionaries): byte ranges are merged and packed into
    /// multi-item requests by the read optimizer, timers and counters are read one by one. Throws on any failed item.
    /// </summary>
    public byte[][] ReadMultiVars(IReadOnlyList<S7Item> items) =>
        ReadMultiVarsAsync(items).GetAwaiter().GetResult();

    /// <summary>Write several ranges, one after the other (python-snap7's <c>write_multi_vars</c>).</summary>
    public void WriteMultiVars(IReadOnlyList<S7WriteItem> items) =>
        WriteMultiVarsAsync(items).GetAwaiter().GetResult();

    /// <summary>Read a tag's values (python-snap7's <c>read_tag</c>): one value per element.</summary>
    public IReadOnlyList<TagScalar> ReadTag(Tag tag) =>
        ReadTagAsync(tag).GetAwaiter().GetResult();

    /// <summary>Read a tag given as PLC4X or nodeS7 text.</summary>
    public IReadOnlyList<TagScalar> ReadTag(string address) =>
        ReadTagAsync(address).GetAwaiter().GetResult();

    /// <summary>Read several tags with the read optimizer (python-snap7's <c>read_tags</c>).</summary>
    public IReadOnlyList<IReadOnlyList<TagScalar>> ReadTags(IReadOnlyList<Tag> tags) =>
        ReadTagsAsync(tags).GetAwaiter().GetResult();

    /// <summary>Write a tag's values (python-snap7's <c>write_tag</c>); BOOL tags keep the other bits of their bytes.</summary>
    public void WriteTag(Tag tag, IReadOnlyList<TagScalar> values) =>
        WriteTagAsync(tag, values).GetAwaiter().GetResult();

    /// <summary>Write a tag given as PLC4X or nodeS7 text.</summary>
    public void WriteTag(string address, IReadOnlyList<TagScalar> values) =>
        WriteTagAsync(address, values).GetAwaiter().GetResult();

    /// <summary>
    /// Read a system status list and return what follows its id and index: record length, record count and records
    /// (the bytes python-snap7's <c>read_szl</c> puts in <c>S7SZL.Data</c>).
    /// </summary>
    public byte[] ReadSzlRaw(int id, int index = 0) =>
        ReadSzlRawAsync(id, index).GetAwaiter().GetResult();

    /// <summary>Read a system status list.</summary>
    public Szl ReadSzl(int id, int index = 0) =>
        ReadSzlAsync(id, index).GetAwaiter().GetResult();

    /// <summary>The SZL ids the PLC supports (SZL 0x0000).</summary>
    public int[] ReadSzlList() =>
        ReadSzlListAsync().GetAwaiter().GetResult();

    /// <summary>The CPU's identification (SZL 0x001C).</summary>
    public CpuInfo GetCpuInfo() =>
        GetCpuInfoAsync().GetAwaiter().GetResult();

    /// <summary>The CPU's operating state (SZL 0x0424).</summary>
    public CpuStatus GetCpuState() =>
        GetCpuStateAsync().GetAwaiter().GetResult();

    /// <summary>The communication processor's limits (SZL 0x0131 index 1).</summary>
    public CpInfo GetCpInfo() =>
        GetCpInfoAsync().GetAwaiter().GetResult();

    /// <summary>The CPU's order code and version (SZL 0x0011).</summary>
    public OrderCode GetOrderCode() =>
        GetOrderCodeAsync().GetAwaiter().GetResult();

    /// <summary>The CPU's protection settings (SZL 0x0232 index 4).</summary>
    public Protection GetProtection() =>
        GetProtectionAsync().GetAwaiter().GetResult();

    /// <summary>The diagnostic buffer (SZL 0x00A0).</summary>
    public List<DiagnosticEntry> ReadDiagnosticBuffer() =>
        ReadDiagnosticBufferAsync().GetAwaiter().GetResult();

    /// <summary>Read the PLC clock.</summary>
    public PlcDateTime GetPlcDateTime() =>
        GetPlcDateTimeAsync().GetAwaiter().GetResult();

    /// <summary>Set the PLC clock.</summary>
    public void SetPlcDateTime(DateTime time) =>
        SetPlcDateTimeAsync(time).GetAwaiter().GetResult();

    /// <summary>Set the PLC clock to this computer's local time.</summary>
    public void SetPlcSystemDateTime() =>
        SetPlcSystemDateTimeAsync().GetAwaiter().GetResult();

    /// <summary>Send the session password (one to eight ASCII characters).</summary>
    public void SetSessionPassword(string password) =>
        SetSessionPasswordAsync(password).GetAwaiter().GetResult();

    /// <summary>Clear the session password.</summary>
    public void ClearSessionPassword() =>
        ClearSessionPasswordAsync().GetAwaiter().GetResult();

    /// <summary>Count the blocks of each type.</summary>
    public BlockCounts ListBlocks() =>
        ListBlocksAsync().GetAwaiter().GetResult();

    /// <summary>List the blocks of one type.</summary>
    public List<BlockEntry> ListBlocksOfType(BlockType type) =>
        ListBlocksOfTypeAsync(type).GetAwaiter().GetResult();

    /// <summary>One block's information.</summary>
    public BlockInfo GetBlockInfo(BlockType type, int number) =>
        GetBlockInfoAsync(type, number).GetAwaiter().GetResult();

    /// <summary>Upload a whole block, its header and footer included (python-snap7's <c>full_upload</c>).</summary>
    public byte[] FullUpload(BlockType type, int number) =>
        FullUploadAsync(type, number).GetAwaiter().GetResult();

    /// <summary>Upload a DB's MC7 code: the block without its 36-byte compact header (python-snap7's <c>upload</c>).</summary>
    public byte[] Upload(int number) =>
        UploadAsync(number).GetAwaiter().GetResult();

    /// <summary>
    /// Download a data block (python-snap7's <c>download</c>). A negative number takes it from the block header (bytes 6
    /// and 7). The PLC drives the transfer; a failure after it has started closes the connection.
    /// </summary>
    public void Download(byte[] data, int number = -1) =>
        DownloadAsync(data, number).GetAwaiter().GetResult();

    /// <summary>Delete a block.</summary>
    public void Delete(BlockType type, int number) =>
        DeleteAsync(type, number).GetAwaiter().GetResult();

    /// <summary>Stop the CPU.</summary>
    public void PlcStop() =>
        PlcStopAsync().GetAwaiter().GetResult();

    /// <summary>Restart the CPU (warm restart).</summary>
    public void PlcHotStart() =>
        PlcHotStartAsync().GetAwaiter().GetResult();

    /// <summary>Start the CPU from cold.</summary>
    public void PlcColdStart() =>
        PlcColdStartAsync().GetAwaiter().GetResult();

    /// <summary>Compress the PLC's memory.</summary>
    public void Compress() =>
        CompressAsync().GetAwaiter().GetResult();

    /// <summary>Copy the PLC's RAM to ROM.</summary>
    public void CopyRamToRom() =>
        CopyRamToRomAsync().GetAwaiter().GetResult();
}
