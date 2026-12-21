// s7-cli: the command-line tool of s7-lean's command-line contract (docs/CLI.md in gijzelaerr/s7-lean), so one
// harness (integration/cli.py) can drive every port against the python-snap7 emulator. Read-only unless
// --allow-write is given.
using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using S7;

return Cli.Run(args, Console.Out, Console.Error);

/// <summary>A usage or argument error: printed as <c>error: ...</c>, exit status 1.</summary>
internal sealed class UsageException(string message) : Exception(message);

internal static class Cli
{
    private const string Usage = """
        usage: s7-cli --host HOST [--port N] [--rack N] [--slot N] [--timeout-ms N]
                      [--allow-write] COMMAND

        --slot defaults to 2, the CPU slot of an S7-300/400; S7-1200 and S7-1500 CPUs are in slot 1.

        read-only commands:
          read db DB START (SIZE | --as TYPE)   read bytes or one typed value from a data block
          read (i|q|m) START (SIZE | --as TYPE) read inputs, outputs or markers
          read (c|t) START COUNT                read COUNT counters or timers from number START
          info                                  order code, CPU, CP and protection information
          state                                 CPU operating state
          clock                                 PLC date and time
          blocks list                           block counts by type
          blocks info TYPE NUMBER               block metadata

        commands that need --allow-write (they can change controller state):
          write db DB START (HEXBYTES | --as TYPE VALUE)
          write (i|q|m) START (HEXBYTES | --as TYPE VALUE)
          cpu (stop | hot-start | cold-start)
          blocks delete TYPE NUMBER

        TYPE: u8 i8 u16 i16 u32 i32 u64 i64 real lreal bit:N   (write: integer types only)
        BLOCKTYPE: ob db sdb fc sfc fb sfb

        WARNING: s7-dotnet is unofficial and experimental. Do not use it on operating equipment
        without independent review.
        """;

    private static readonly int[] TimeBases = [10, 100, 1000, 10000];

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0 || args.Contains("--help") || args.Contains("-h"))
        {
            output.WriteLine(Usage);
            return 0;
        }
        S7Client? client = null;
        try
        {
            string? host = null;
            long port = 102, rack = 0, slot = 2, timeoutMs = 5000;
            var allowWrite = false;
            var i = 0;
            for (; i < args.Length; i++)
            {
                var a = args[i];
                if (a == "--host") { host = Value(args, ++i, a); }
                else if (a == "--port") { port = Number("--port", Value(args, ++i, a)); }
                else if (a == "--rack") { rack = Number("--rack", Value(args, ++i, a)); }
                else if (a == "--slot") { slot = Number("--slot", Value(args, ++i, a)); }
                else if (a == "--timeout-ms") { timeoutMs = Math.Max(1, Number("--timeout-ms", Value(args, ++i, a))); }
                else if (a == "--allow-write") { allowWrite = true; }
                else { break; }
            }
            var command = args[i..];
            if (host is null)
            {
                throw new UsageException("--host is required\n\n" + Usage);
            }
            if (port > 65535)
            {
                throw new UsageException("--port must be at most 65535");
            }
            if (rack > 7 || slot > 31)
            {
                throw new UsageException("--rack must be at most 7 and --slot at most 31");
            }
            if (command.Length == 0)
            {
                throw new UsageException(Usage);
            }
            if (IsMutating(command) && !allowWrite)
            {
                throw new UsageException("this command can change controller state; repeat it with --allow-write");
            }
            var options = new S7ClientOptions { Port = (int)port, Timeout = TimeSpan.FromMilliseconds(Math.Min(timeoutMs, int.MaxValue)) };
            try
            {
                client = S7Client.Connect(host, (int)rack, (int)slot, options);
            }
            catch (Exception e) when (e is S7Exception or IOException or System.Net.Sockets.SocketException or TimeoutException)
            {
                error.WriteLine("error: " + Message(e));
                if (slot != 1)
                {
                    error.WriteLine("hint: S7-1200 and S7-1500 CPUs are in slot 1; try --slot 1");
                }
                return 1;
            }
            return Command(client, command, output, error, host, (int)rack, (int)slot, options);
        }
        catch (UsageException e)
        {
            error.WriteLine("error: " + e.Message);
            return 1;
        }
        catch (Exception e) when (e is S7Exception or IOException or System.Net.Sockets.SocketException or TimeoutException
            or ArgumentException or InvalidOperationException)
        {
            error.WriteLine("error: " + Message(e));
            return 1;
        }
        finally
        {
            try
            {
                client?.Dispose();
            }
            catch (Exception e) when (e is S7Exception or IOException or System.Net.Sockets.SocketException)
            {
                // already reported, or nothing to close
            }
        }
    }

    private static string Message(Exception e) => string.IsNullOrEmpty(e.Message) ? e.GetType().Name : e.Message;

    private static string Value(string[] args, int i, string option) =>
        i < args.Length ? args[i] : throw new UsageException(option + " needs a value\n\n" + Usage);

    /// <summary>A nonnegative integer in decimal or with a 0x prefix; at most <see cref="long.MaxValue"/>.</summary>
    internal static long Number(string label, string text)
    {
        var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        var digits = hex ? text[2..] : text;
        if (digits.Length == 0 || !digits.All(c => hex ? char.IsAsciiHexDigit(c) : char.IsAsciiDigit(c)))
        {
            throw new UsageException($"{label} must be a nonnegative integer, got '{text}'");
        }
        var value = hex ? BigInteger.Parse("0" + digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)
            : BigInteger.Parse(digits, CultureInfo.InvariantCulture);
        return value > long.MaxValue ? long.MaxValue : (long)value;
    }

    private static int IntArg(string label, string text)
    {
        var v = Number(label, text);
        return v > int.MaxValue ? throw new UsageException($"{label} is too large: {text}") : (int)v;
    }

    private static bool IsMutating(string[] c) =>
        c[0] is "write" or "cpu" || (c[0] == "blocks" && c.Length > 1 && c[1] == "delete");

    private static Area? AreaOf(string text) => text switch
    {
        "i" => Area.PE,
        "q" => Area.PA,
        "m" => Area.MK,
        "db" => Area.DB,
        _ => null,
    };

    private static BlockType BlockTypeOf(string text) => text switch
    {
        "ob" => BlockType.OB,
        "db" => BlockType.DB,
        "sdb" => BlockType.SDB,
        "fc" => BlockType.FC,
        "sfc" => BlockType.SFC,
        "fb" => BlockType.FB,
        "sfb" => BlockType.SFB,
        _ => throw new UsageException($"unknown block type '{text}' (use ob db sdb fc sfc fb sfb)"),
    };

    internal static int TypeSize(string type)
    {
        switch (type)
        {
            case "u8" or "i8": return 1;
            case "u16" or "i16": return 2;
            case "u32" or "i32" or "real": return 4;
            case "u64" or "i64" or "lreal": return 8;
        }
        if (type.StartsWith("bit:", StringComparison.Ordinal))
        {
            return IntArg("bit index", type[4..]) > 7 ? throw new UsageException("bit index must be 0-7") : 1;
        }
        throw new UsageException($"unknown type '{type}'");
    }

    internal static string ShowValue(string type, byte[] d) => type switch
    {
        "u8" => d[0].ToString(CultureInfo.InvariantCulture),
        "i8" => ((sbyte)d[0]).ToString(CultureInfo.InvariantCulture),
        "u16" => BinaryPrimitives.ReadUInt16BigEndian(d).ToString(CultureInfo.InvariantCulture),
        "i16" => BinaryPrimitives.ReadInt16BigEndian(d).ToString(CultureInfo.InvariantCulture),
        "u32" => BinaryPrimitives.ReadUInt32BigEndian(d).ToString(CultureInfo.InvariantCulture),
        "i32" => BinaryPrimitives.ReadInt32BigEndian(d).ToString(CultureInfo.InvariantCulture),
        "u64" => BinaryPrimitives.ReadUInt64BigEndian(d).ToString(CultureInfo.InvariantCulture),
        "i64" => BinaryPrimitives.ReadInt64BigEndian(d).ToString(CultureInfo.InvariantCulture),
        "real" => BinaryPrimitives.ReadSingleBigEndian(d).ToString("R", CultureInfo.InvariantCulture),
        "lreal" => BinaryPrimitives.ReadDoubleBigEndian(d).ToString("R", CultureInfo.InvariantCulture),
        _ => (d[0] >> IntArg("bit index", type[4..]) & 1) != 0 ? "true" : "false",
    };

    internal static byte[] EncodeValue(string type, string text)
    {
        var (size, signed) = type switch
        {
            "u8" => (1, false),
            "i8" => (1, true),
            "u16" => (2, false),
            "i16" => (2, true),
            "u32" => (4, false),
            "i32" => (4, true),
            "u64" => (8, false),
            "i64" => (8, true),
            _ => throw new UsageException($"typed writes support integer types only, got '{type}'"),
        };
        var body = text.StartsWith('-') ? text[1..] : text;
        if (body.Length == 0 || !body.All(char.IsAsciiDigit))
        {
            throw new UsageException($"value must be an integer, got '{text}'");
        }
        var value = BigInteger.Parse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var low = signed ? -(BigInteger.One << (size * 8 - 1)) : BigInteger.Zero;
        var high = signed ? (BigInteger.One << (size * 8 - 1)) - 1 : (BigInteger.One << (size * 8)) - 1;
        if (value < low || value > high)
        {
            throw new UsageException($"{value} is out of range for {type}");
        }
        var out_ = new byte[size];
        var v = value < 0 ? (ulong)(long)value : (ulong)value;
        for (var i = size - 1; i >= 0; i--)
        {
            out_[i] = (byte)v;
            v >>= 8;
        }
        return out_;
    }

    internal static byte[] FromHex(string text)
    {
        var digits = new string(text.Where(c => c is not (' ' or ':')).ToArray());
        if (digits.Length % 2 != 0)
        {
            throw new UsageException("hex data must have an even number of digits");
        }
        foreach (var c in digits)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                throw new UsageException($"invalid hex digit '{c}'");
            }
        }
        return Convert.FromHexString(digits);
    }

    private static int Bcd3(int word)
    {
        int ones = word & 0xF, tens = word >> 4 & 0xF, hundreds = word >> 8 & 0xF;
        return ones < 10 && tens < 10 && hundreds < 10 ? hundreds * 100 + tens * 10 + ones : -1;
    }

    private static void CounterTimer(S7Client client, bool counters, string startText, string countText, TextWriter output)
    {
        var start = IntArg("START", startText);
        var count = IntArg("COUNT", countText);
        var data = counters ? client.CtRead(start, count) : client.TmRead(start, count);
        for (var i = 0; i < data.Length / 2; i++)
        {
            var word = data[2 * i] << 8 | data[2 * i + 1];
            var value = Bcd3(word);
            string decoded;
            if (value < 0)
            {
                decoded = "not BCD";
            }
            else if (counters)
            {
                decoded = value.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                var b = TimeBases[word >> 12 & 3];
                decoded = $"{value * b} ms ({value} x {b} ms)";
            }
            output.WriteLine(FormattableString.Invariant($"{(counters ? "C" : "T")}{start + i} {word:x4} {decoded}"));
        }
    }

    private static int Command(S7Client client, string[] c, TextWriter output, TextWriter error, string host, int rack, int slot,
        S7ClientOptions options)
    {
        var n = c.Length;
        var verb = c[0];
        if (verb == "read" && n == 4 && c[1] is "c" or "t")
        {
            CounterTimer(client, c[1] == "c", c[2], c[3], output);
            return 0;
        }
        if (verb is "read" or "write" && n >= 2)
        {
            var area = AreaOf(c[1]) ?? throw new UsageException(
                $"unknown area '{c[1]}' (use db i q m{(verb == "read" ? ", or c t START COUNT)" : ")")}");
            var k = 2;
            var db = 0;
            if (area == Area.DB)
            {
                if (n <= k)
                {
                    throw new UsageException(Usage);
                }
                db = IntArg("DB", c[k++]);
            }
            if (n <= k)
            {
                throw new UsageException(Usage);
            }
            var start = IntArg("START", c[k++]);
            var spec = c[k..];
            if (verb == "read")
            {
                if (spec.Length == 1)
                {
                    var size = IntArg("SIZE", spec[0]);
                    output.WriteLine(Hex.Of(size == 0 ? [] : client.ReadArea(area, db, start, size)));
                }
                else if (spec.Length == 2 && spec[0] == "--as")
                {
                    var size = TypeSize(spec[1]);
                    output.WriteLine(ShowValue(spec[1], client.ReadArea(area, db, start, size)));
                }
                else
                {
                    throw new UsageException(Usage);
                }
                return 0;
            }
            var payload = spec.Length switch
            {
                1 => FromHex(spec[0]),
                3 when spec[0] == "--as" => EncodeValue(spec[1], spec[2]),
                _ => throw new UsageException(Usage),
            };
            if (payload.Length > 0)
            {
                client.WriteArea(area, db, start, payload);
            }
            output.WriteLine($"wrote {payload.Length} byte(s); the controller acknowledged the write");
            return 0;
        }
        switch (string.Join(' ', c))
        {
            case "info":
                return Info(client, output, error, host, rack, slot, options);
            case "state":
                output.WriteLine("CpuState." + client.GetCpuState() switch
                {
                    CpuStatus.Run => "running",
                    CpuStatus.Stop => "stopped",
                    _ => "unknown",
                });
                return 0;
            case "clock":
                output.WriteLine(client.GetPlcDateTime().ToDateTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff", CultureInfo.InvariantCulture));
                return 0;
            case "blocks list":
                var b = client.ListBlocks();
                output.WriteLine(FormattableString.Invariant($"OB {b.OB} FB {b.FB} FC {b.FC} SFB {b.SFB} SFC {b.SFC} DB {b.DB} SDB {b.SDB}"));
                return 0;
            case "cpu stop":
                client.PlcStop();
                output.WriteLine("stop acknowledged");
                return 0;
            case "cpu hot-start":
                client.PlcHotStart();
                output.WriteLine("hot start acknowledged");
                return 0;
            case "cpu cold-start":
                client.PlcColdStart();
                output.WriteLine("cold start acknowledged");
                return 0;
        }
        if (n == 4 && verb == "blocks" && c[1] == "info")
        {
            var info = client.GetBlockInfo(BlockTypeOf(c[2]), IntArg("NUMBER", c[3]));
            output.WriteLine(FormattableString.Invariant($"number: {info.Number}"));
            output.WriteLine(FormattableString.Invariant($"block type (outer byte): {info.BlockType}"));
            output.WriteLine(FormattableString.Invariant($"sub block type: {info.SubBlockType}"));
            output.WriteLine(FormattableString.Invariant($"language: {info.Language}"));
            output.WriteLine(FormattableString.Invariant($"flags: {info.Flags}"));
            output.WriteLine(FormattableString.Invariant($"MC7 size: {info.Mc7Size}"));
            output.WriteLine(FormattableString.Invariant($"load size: {info.LoadSize}"));
            output.WriteLine(FormattableString.Invariant($"local data size: {info.LocalDataSize}"));
            output.WriteLine(FormattableString.Invariant($"SBB size: {info.SbbSize}"));
            output.WriteLine(FormattableString.Invariant($"checksum: {info.Checksum}"));
            output.WriteLine(FormattableString.Invariant($"version: {info.Version}"));
            output.WriteLine("code date (raw): " + Hex.Of(info.CodeDateRaw));
            output.WriteLine("interface date (raw): " + Hex.Of(info.InterfaceDateRaw));
            output.WriteLine("author: " + info.Author.TrimEnd('\0', ' '));
            output.WriteLine("family: " + info.Family.TrimEnd('\0', ' '));
            output.WriteLine("name: " + info.Name.TrimEnd('\0', ' '));
            return 0;
        }
        if (n == 4 && verb == "blocks" && c[1] == "delete")
        {
            client.Delete(BlockTypeOf(c[2]), IntArg("NUMBER", c[3]));
            output.WriteLine("block deleted");
            return 0;
        }
        throw new UsageException(Usage);
    }

    /// <summary>
    /// Prints the order code, CPU, CP and protection information; a part the controller refuses is reported and the
    /// rest still printed, reconnecting when the refusal closed the connection.
    /// </summary>
    private static int Info(S7Client client, TextWriter output, TextWriter error, string host, int rack, int slot, S7ClientOptions options)
    {
        (string Label, Func<S7Client, object> Read)[] parts =
        [
            ("order code", cl => cl.GetOrderCode()),
            ("CPU information", cl => cl.GetCpuInfo()),
            ("CP information", cl => cl.GetCpInfo()),
            ("protection", cl => cl.GetProtection()),
        ];
        var refused = new List<string>();
        var current = client;
        foreach (var (label, read) in parts)
        {
            try
            {
                output.WriteLine(read(current).ToString());
            }
            catch (Exception e) when (e is S7Exception or IOException)
            {
                error.WriteLine($"error: {label}: {Message(e)}");
                refused.Add(label);
                if (!current.Connected)
                {
                    if (current != client)
                    {
                        current.Dispose();
                    }
                    current = S7Client.Connect(host, rack, slot, options);
                }
            }
        }
        if (current != client)
        {
            current.Dispose();
        }
        if (refused.Count > 0)
        {
            error.WriteLine("error: the controller refused: " + string.Join(", ", refused));
            return 1;
        }
        return 0;
    }
}
