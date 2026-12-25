# s7-dotnet

[![CI](https://github.com/gijzelaerr/s7-dotnet/actions/workflows/ci.yml/badge.svg)](https://github.com/gijzelaerr/s7-dotnet/actions/workflows/ci.yml)

A pure C# implementation of the classic Siemens S7 protocol: S7-300 and S7-400 PLCs, and PUT/GET
access on S7-1200 and S7-1500. It is a port of
[python-snap7](https://github.com/gijzelaerr/python-snap7) with no native or NuGet dependencies,
targeting .NET 8 and .NET 10: the client, the server emulator, the LOGO! client, peer-to-peer
partners, the S7-200 PPI client and PROFINET DCP discovery. Its codecs are checked against the
conformance corpus of [s7-lean](https://github.com/gijzelaerr/s7-lean).

> [!WARNING]
> This is an unofficial implementation, not a Siemens product. It has been tested against the python-snap7
> emulator and, for reads only, against real S7-1200 and S7-1500 CPUs with PUT/GET enabled. Use it only with
> an isolated, non-safety-critical controller.

## Install

```console
dotnet add package Gijzelaerr.S7
```

Or build from source with `dotnet build S7.slnx -c Release`. See [docs/releasing.md](docs/releasing.md)
for how releases are published.

## Quick start

```csharp
using S7;

await using var client = await S7Client.ConnectAsync("192.168.0.1", rack: 0, slot: 1);

byte[] data = await client.DbReadAsync(1, 0, 4);         // four bytes of DB1
await client.DbWriteAsync(1, 0, [1, 2, 3, 4]);
var value = await client.ReadTagAsync("DB1.DBW10:INT");   // PLC4X or nodeS7 tag syntax
CpuStatus state = await client.GetCpuStateAsync();
```

Every operation also has a blocking form (`client.DbRead(1, 0, 4)`). Typed DB access
(`DbReadIntAsync`, `DbWriteRealAsync`, `DbReadStringAsync`, ...) and process-image forcing
(`ForceBitAsync`, `CancelForceAsync`) and process image partitions (`ReadProcessImagePartitionsAsync`, SZL 0x0025)
follow python-snap7's `db_read_*`, `db_write_*`, `force_bit`, `cancel_force` and `read_process_image_partitions`.

`tools/S7.Cli` builds `s7-cli`, the command-line tool of s7-lean's CLI contract
([docs/CLI.md](https://github.com/gijzelaerr/s7-lean/blob/main/docs/CLI.md)). It is read-only unless
`--allow-write` is given:

```console
s7-cli --host 192.168.0.1 --slot 1 read db 1 0 --as i16
s7-cli --host 192.168.0.1 --slot 1 state
```

| Namespace | What it has |
|---|---|
| `S7` | `S7Client` (areas, multi-item reads and writes, tags, blocks, upload and download, SZL, clock, password, PLC control, routed connections) and the PDU codecs |
| `S7.Server` | `S7Server`, a PLC emulator on TCP, and its job handling; native Snap7's events, masks, area locks, read/write callback and client limit |
| `S7.Logo` | `LogoClient` and VM addresses (`V10.3`, `VW20`) |
| `S7.Partner` | `S7Partner`: BSEND and USEND, active or passive |
| `S7.Ppi` | `PpiClient` for S7-200 over a serial port |
| `S7.Discovery` | PROFINET DCP Identify; bring your own raw Ethernet link (`IEthernetLink`) |
| `S7.Tags`, `S7.Values`, `S7.Util` | tag addresses, tag values and date/time types, DB specifications |

## Documentation

Every public type and member has XML documentation, shipped with the package. The behaviour follows
python-snap7; where they differ, the s7-lean model decides (see the conformance corpus below).

## Testing

- `dotnet test S7.slnx`: unit tests, and the client against this library's own server.
- `python integration/run.py`: the client and partner against python-snap7's emulator and partner
  (install python-snap7 at the commit in `SNAP7_PIN`).
- `python integration/python_client.py`: python-snap7's client against this library's server.
- `python integration/cli.py`: `s7-cli` against s7-lean's CLI contract, on python-snap7's emulator.
- `python integration/snap7_compat.py` (Linux and macOS, needs git and a C++ compiler): builds
  [Snap7](https://github.com/davenardella/snap7) at a pinned revision with the harness in `integration/native_snap7/`
  and runs Snap7's client against this library's server and `s7-cli` against Snap7's server; every check must pass.
- `python integration/stress.py -- dotnet tools/S7.Stress/bin/Release/net8.0/s7-stress.dll`: the client behind a proxy that
  delays, drops, repeats and damages the replies of python-snap7's emulator. It must never hang, crash or return data of
  the wrong size, and must recover. CI runs it once a week, not on pull requests.
- `tools/S7.Oracle` builds `s7-dotnet-decode`, the decoder oracle for s7-lean's conformance corpus.
  CI checks it against every corpus kind in `CORPUS_KINDS` at the s7-lean commit in `CORPUS_PIN`:

  ```console
  git clone https://github.com/gijzelaerr/s7-lean .corpus && git -C .corpus checkout "$(cat CORPUS_PIN)"
  python .corpus/integration/conformance.py check-oracle --kinds "$(cat CORPUS_KINDS)" \
    tools/S7.Oracle/bin/Release/net8.0/s7-dotnet-decode
  ```

## Feedback

Tried it on a real PLC? [Tell us how it went](https://github.com/gijzelaerr/s7-dotnet/issues/new?template=plc-report.yml),
also when everything worked: it shows which CPUs and firmware versions the library works with. For anything that
fails, open a [bug report](https://github.com/gijzelaerr/s7-dotnet/issues/new?template=bug.yml).

## Related projects

This project is one of a family of open-source Siemens S7 libraries and tools:

**Classic S7 (S7-300/400, and PUT/GET on S7-1200/1500)**

- [python-snap7](https://github.com/gijzelaerr/python-snap7): Python client, server emulator and tools (`pip install python-snap7`).
- [s7-lean](https://github.com/gijzelaerr/s7-lean): Lean 4 implementation with machine-checked codec properties; its conformance corpus checks the other implementations.
- [s7-c](https://github.com/gijzelaerr/s7-c): C11 client, server and tools with a header-only C++17 wrapper.
- [s7-go](https://github.com/gijzelaerr/s7-go): Go client, server and tools.
- [s7-rust](https://github.com/gijzelaerr/s7-rust): Rust client, server and tools.
- [s7-java](https://github.com/gijzelaerr/s7-java): Java client, server and tools.
- [s7-node](https://github.com/gijzelaerr/s7-node): TypeScript client, server and tools for Node.js.

**S7CommPlus (S7-1200/1500)**

- [s7commplus-python](https://github.com/gijzelaerr/s7commplus-python): Python client and server emulator (`pip install s7commplus`); the behavioural reference for the other implementations.
- [s7commplus-lean](https://github.com/gijzelaerr/s7commplus-lean): Lean 4 implementation with machine-checked codec properties; its conformance corpus checks the other implementations.
- [s7commplus-c](https://github.com/gijzelaerr/s7commplus-c): C11 client with a header-only C++17 wrapper.
- [s7commplus-go](https://github.com/gijzelaerr/s7commplus-go): Go client.
- [s7commplus-rust](https://github.com/gijzelaerr/s7commplus-rust): Rust client.
- [s7commplus-java](https://github.com/gijzelaerr/s7commplus-java): Java client.
- [s7commplus-dotnet](https://github.com/gijzelaerr/s7commplus-dotnet): C# client for .NET.
- [s7commplus-node](https://github.com/gijzelaerr/s7commplus-node): TypeScript client for Node.js.

**Applications, research and test material**

- [ha-s7](https://github.com/gijzelaerr/ha-s7): Home Assistant integration built on python-snap7 and s7commplus-python.
- [s7-ground-truth](https://github.com/gijzelaerr/s7-ground-truth): TIA Portal test project with expected values, for checking S7 client libraries against real PLCs.
- [s7commplus-research](https://github.com/gijzelaerr/s7commplus-research): Research behind the V1 SessionKey implementation of s7commplus-python.

## License

MIT; see [LICENSE](LICENSE).
