namespace S7;

/// <summary>One item of a multi-variable read: area code, DB, byte and bit offset, length and its index in the caller's list.</summary>
public sealed record ReadItem(int Area, int DbNumber, int ByteOffset, int BitOffset, int ByteLength, int Index);

/// <summary>A contiguous range read by one request item, holding the caller's items it covers.</summary>
public sealed class ReadBlock
{
    public ReadBlock(int area, int dbNumber, int startOffset, int byteLength, List<ReadItem> items)
    {
        Area = area;
        DbNumber = dbNumber;
        StartOffset = startOffset;
        ByteLength = byteLength;
        Items = items;
    }

    public int Area { get; }
    public int DbNumber { get; }
    public int StartOffset { get; }
    public int ByteLength { get; set; }
    public List<ReadItem> Items { get; }
    public byte[] Buffer { get; set; } = Array.Empty<byte>();
}

/// <summary>The blocks one read request carries.</summary>
public sealed class ReadPacket
{
    public List<ReadBlock> Blocks { get; } = new();
}

/// <summary>python-snap7's read optimizer: sort, merge nearby items, split large blocks and pack them into PDUs.</summary>
public static class ReadOptimizer
{
    public const int MaxItemsPerPdu = 20;
    private static readonly int[] MergeableAreas = { 0x81, 0x82, 0x83, 0x84 };

    public static List<ReadItem> Sort(IEnumerable<ReadItem> items) =>
        items.OrderBy(i => i.Area).ThenBy(i => i.DbNumber).ThenBy(i => i.ByteOffset).ThenBy(i => i.BitOffset)
            .ThenBy(i => -i.ByteLength).ToList();

    public static List<ReadBlock> Merge(IReadOnlyList<ReadItem> sorted, int maxGap = 5, int maxBlockSize = 462)
    {
        var blocks = new List<ReadBlock>();
        if (sorted.Count == 0)
        {
            return blocks;
        }
        var first = sorted[0];
        var block = new ReadBlock(first.Area, first.DbNumber, first.ByteOffset, first.ByteLength, new List<ReadItem> { first });
        foreach (var item in sorted.Skip(1))
        {
            var blockEnd = block.StartOffset + block.ByteLength;
            var itemEnd = item.ByteOffset + item.ByteLength;
            var sameRegion = item.Area == block.Area && item.DbNumber == block.DbNumber;
            var gap = item.ByteOffset - blockEnd;
            var newLength = Math.Max(blockEnd, itemEnd) - block.StartOffset;
            if (sameRegion && MergeableAreas.Contains(block.Area) && gap <= maxGap && newLength <= maxBlockSize)
            {
                block.ByteLength = newLength;
                block.Items.Add(item);
            }
            else
            {
                blocks.Add(block);
                block = new ReadBlock(item.Area, item.DbNumber, item.ByteOffset, item.ByteLength, new List<ReadItem> { item });
            }
        }
        blocks.Add(block);
        return blocks;
    }

    private static List<ReadBlock> Split(ReadBlock block, int maxBlockSize)
    {
        if (block.ByteLength <= maxBlockSize)
        {
            return new List<ReadBlock> { block };
        }
        var result = new List<ReadBlock>();
        var current = new List<ReadItem>();
        var start = block.Items[0].ByteOffset;
        var end = start;
        foreach (var item in block.Items)
        {
            var itemEnd = item.ByteOffset + item.ByteLength;
            var newEnd = Math.Max(end, itemEnd);
            if (current.Count > 0 && newEnd - start > maxBlockSize)
            {
                result.Add(new ReadBlock(block.Area, block.DbNumber, start, end - start, current));
                current = new List<ReadItem> { item };
                start = item.ByteOffset;
                end = itemEnd;
            }
            else
            {
                current.Add(item);
                end = newEnd;
            }
        }
        if (current.Count > 0)
        {
            result.Add(new ReadBlock(block.Area, block.DbNumber, start, end - start, current));
        }
        return result;
    }

    public static List<ReadPacket> Packetize(IEnumerable<ReadBlock> blocks, int pduSize, int maxItems = MaxItemsPerPdu)
    {
        if (maxItems < 1)
        {
            throw new ArgumentException($"max_items must be at least 1, got {maxItems}");
        }
        var maxSingle = pduSize - 12 - 2 - 4;
        var all = blocks.SelectMany(b => Split(b, maxSingle)).ToList();
        var packets = new List<ReadPacket>();
        if (all.Count == 0)
        {
            return packets;
        }
        var packet = new ReadPacket();
        int requestUsed = 14, replyUsed = 14;
        foreach (var block in all)
        {
            var replyCost = 4 + block.ByteLength + block.ByteLength % 2;
            var fits = requestUsed + 12 <= pduSize && replyUsed + replyCost <= pduSize && packet.Blocks.Count < maxItems;
            if (packet.Blocks.Count > 0 && !fits)
            {
                packets.Add(packet);
                packet = new ReadPacket();
                requestUsed = 14;
                replyUsed = 14;
            }
            packet.Blocks.Add(block);
            requestUsed += 12;
            replyUsed += replyCost;
        }
        if (packet.Blocks.Count > 0)
        {
            packets.Add(packet);
        }
        return packets;
    }

    /// <summary>Sort, merge and packetize in one step.</summary>
    public static List<ReadPacket> Plan(IEnumerable<ReadItem> items, int maxGap, int maxBlockSize, int pduSize, int maxItems = MaxItemsPerPdu) =>
        Packetize(Merge(Sort(items), maxGap, maxBlockSize), pduSize, maxItems);

    /// <summary>Each caller item's bytes, cut from the blocks' buffers.</summary>
    public static List<byte[]> ExtractResults(IEnumerable<ReadPacket> packets, int originalCount)
    {
        var results = Enumerable.Range(0, originalCount).Select(_ => Array.Empty<byte>()).ToList();
        foreach (var block in packets.SelectMany(p => p.Blocks))
        {
            foreach (var item in block.Items)
            {
                var local = item.ByteOffset - block.StartOffset;
                var from = Math.Clamp(local, 0, block.Buffer.Length);
                var to = Math.Clamp(local + item.ByteLength, from, block.Buffer.Length);
                results[item.Index] = block.Buffer[from..to];
            }
        }
        return results;
    }
}
