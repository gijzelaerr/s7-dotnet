namespace S7;

/// <summary>An SZL (system status list) answer: id, index, record length, record count and the records.</summary>
public sealed record Szl(int Id, int Index, int RecordLength, int RecordCount, byte[] Data)
{
    /// <summary>Require the data to be exactly the announced records.</summary>
    public void Validate()
    {
        if (Data.Length != RecordLength * RecordCount)
        {
            throw new S7ProtocolException($"SZL records require {RecordLength * RecordCount} data bytes, got {Data.Length}");
        }
    }
}

/// <summary>One entry of the diagnostic buffer (SZL 0x00A0): event ID, ten bytes of information and the eight-byte time stamp.</summary>
public sealed record DiagnosticEntry(int EventId, byte[] Info, byte[] Timestamp);

/// <summary>Typed readings of SZL payloads, as python-snap7's snap7.szl getters make them.</summary>
public static class SzlRecords
{
    /// <summary>The diagnostic buffer in an SZL xyA0 answer of 20-byte records.</summary>
    public static List<DiagnosticEntry> ParseDiagnosticBuffer(Szl szl)
    {
        szl.Validate();
        if ((szl.Id & 0xFF) != 0xA0)
        {
            throw new S7ProtocolException($"expected an SZL xyA0 diagnostic buffer, got {szl.Id}");
        }
        if (szl.RecordLength != 20)
        {
            throw new S7ProtocolException("diagnostic buffer records are 20 bytes");
        }
        var result = new List<DiagnosticEntry>();
        for (var o = 0; o < szl.Data.Length; o += 20)
        {
            result.Add(new DiagnosticEntry(szl.Data[o] << 8 | szl.Data[o + 1], szl.Data[(o + 2)..(o + 12)], szl.Data[(o + 12)..(o + 20)]));
        }
        return result;
    }

    private static byte[] Slice(byte[] d, int a, int b) => a >= d.Length ? Array.Empty<byte>() : d[a..Math.Min(b, d.Length)];

    private static byte[] RStrip(byte[] d, params byte[] chars)
    {
        var end = d.Length;
        while (end > 0 && chars.Contains(d[end - 1]))
        {
            end--;
        }
        return d[..end];
    }

    private static byte[] Visible(byte[] d)
    {
        var zero = Array.IndexOf(d, (byte)0);
        return zero < 0 ? d : d[..zero];
    }

    private static int Get(byte[] d, int o) => o < d.Length ? d[o] : 0;

    private static int U16(byte[] d, int o) => Get(d, o) << 8 | Get(d, o + 1);

    private static long U32(byte[] d, int o) => (long)U16(d, o) << 16 | (uint)U16(d, o + 2);

    private static byte[] TextField(byte[] d, int a, int b) => b <= d.Length ? Visible(RStrip(Slice(d, a, b), 0)) : Array.Empty<byte>();

    /// <summary>parse_cpu_info_szl (SZL 0x001C).</summary>
    public static CpuInfo CpuInfo(byte[] d) => new(TextField(d, 176, 208), TextField(d, 142, 166), TextField(d, 6, 30),
        TextField(d, 108, 134), TextField(d, 40, 64));

    /// <summary>parse_cpu_state_szl (SZL 0x0424): null where python-snap7 raises (fewer than 8 bytes).</summary>
    public static CpuStatus? CpuState(byte[] d)
    {
        if (d.Length < 8)
        {
            return null;
        }
        var mode = d[7];
        return mode == 0 ? CpuStatus.Unknown : mode % 16 == 8 ? CpuStatus.Run : CpuStatus.Stop;
    }

    /// <summary>parse_cp_info_szl (SZL 0x0131 index 1).</summary>
    public static CpInfo CpInfo(byte[] d) => new(d.Length >= 8 ? U16(d, 6) : 0, d.Length >= 10 ? U16(d, 8) : 0,
        d.Length >= 14 ? U32(d, 10) : 0, d.Length >= 18 ? U32(d, 14) : 0);

    /// <summary>parse_protection_szl (SZL 0x0232 index 4).</summary>
    public static Protection Protection(byte[] d) => new(d.Length >= 8 ? U16(d, 6) : 0, d.Length >= 10 ? U16(d, 8) : 0,
        d.Length >= 12 ? U16(d, 10) : 0, d.Length >= 14 ? U16(d, 12) : 0, d.Length >= 16 ? U16(d, 14) : 0);

    private static readonly byte[] MlfbPrefix = "6ES7"u8.ToArray();

    private static OrderCode Flat(byte[] d)
    {
        var p = d.Length > 4 ? d[4..] : Array.Empty<byte>();
        var m = p.AsSpan().IndexOf(MlfbPrefix);
        if (m < 0)
        {
            return new OrderCode(Array.Empty<byte>(), 0, 0, 0);
        }
        var code = m + 20 <= p.Length ? RStrip(Slice(p, m, m + 20), 0, 0x20) : Array.Empty<byte>();
        return m + 24 <= p.Length ? new OrderCode(code, p[m + 21], p[m + 22], p[m + 23]) : new OrderCode(code, 0, 0, 0);
    }

    private static OrderCode OrderCodeRaw(byte[] d)
    {
        var empty = new OrderCode(Array.Empty<byte>(), 0, 0, 0);
        if (d.Length < 4)
        {
            return empty;
        }
        var len = U16(d, 0);
        var ndr = U16(d, 2);
        if (len < 22 || ndr < 1 || 4 + (long)len * ndr > d.Length)
        {
            return empty;
        }
        var oc = empty;
        bool has7 = false, found = false;
        for (var i = 0; i < ndr; i++)
        {
            var r = Slice(d, 4 + i * len, 4 + i * len + len);
            var id = U16(r, 0);
            if (id == 1 && len >= 22)
            {
                found = true;
                oc = oc with { Code = RStrip(Slice(r, 2, 22), 0, 0x20) };
                if (len >= 26 && !has7 && (Get(r, 23) != 0 || Get(r, 24) != 0))
                {
                    oc = oc with { V1 = Get(r, 23), V2 = Get(r, 24), V3 = Get(r, 25) };
                }
            }
            else if (id == 2 && len >= 26 && oc.V1 == 0 && !has7)
            {
                oc = oc with { V1 = Get(r, 23), V2 = Get(r, 24), V3 = Get(r, 25) };
                found = true;
            }
            else if (id == 7 && len >= 28)
            {
                oc = oc with { V1 = Get(r, len - 3), V2 = Get(r, len - 2), V3 = Get(r, len - 1) };
                found = true;
                has7 = true;
            }
            else if (id == 0x81)
            {
                found = true;
            }
        }
        return found ? oc : Flat(d);
    }

    /// <summary>parse_order_code_szl (SZL 0x0011).</summary>
    public static OrderCode OrderCode(byte[] d)
    {
        var o = OrderCodeRaw(d);
        return o with { Code = Visible(o.Code) };
    }
}

/// <summary>The CPU identification texts (SZL 0x001C).</summary>
public sealed record CpuInfo(byte[] ModuleTypeName, byte[] SerialNumber, byte[] AsName, byte[] Copyright, byte[] ModuleName)
{
    private static string T(byte[] b) => System.Text.Encoding.ASCII.GetString(b);
    public override string ToString() => $"CpuInfo(ModuleTypeName={T(ModuleTypeName)}, SerialNumber={T(SerialNumber)}, AsName={T(AsName)}, ModuleName={T(ModuleName)})";
}

/// <summary>The CPU's operating state.</summary>
public enum CpuStatus
{
    Unknown,
    Run,
    Stop,
}

/// <summary>Communication processor limits (SZL 0x0131).</summary>
public sealed record CpInfo(int MaxPduLength, int MaxConnections, long MaxMpiRate, long MaxBusRate);

/// <summary>Protection levels (SZL 0x0232).</summary>
public sealed record Protection(int SchSchal, int SchPar, int SchRel, int BartSch, int AnlSch);

/// <summary>The order code (MLFB) and firmware version (SZL 0x0011).</summary>
public sealed record OrderCode(byte[] Code, int V1, int V2, int V3)
{
    public override string ToString() => $"{System.Text.Encoding.ASCII.GetString(Code)} V{V1}.{V2}.{V3}";
}
