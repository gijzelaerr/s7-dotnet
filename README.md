# s7-dotnet

[![CI](https://github.com/gijzelaerr/s7-dotnet/actions/workflows/ci.yml/badge.svg)](https://github.com/gijzelaerr/s7-dotnet/actions/workflows/ci.yml)

A pure C# implementation of the classic Siemens S7 protocol: S7-300 and S7-400 PLCs, and PUT/GET
access on S7-1200 and S7-1500. It is a port of
[python-snap7](https://github.com/gijzelaerr/python-snap7) with no native dependencies, targeting
.NET 8 and .NET 10. Its codecs are checked against the conformance corpus of
[s7-lean](https://github.com/gijzelaerr/s7-lean).

> [!WARNING]
> This is an unofficial implementation, not a Siemens product. Work in progress: the codecs and
> the server emulator's job handling are in place, the network client is being ported. Use it only
> with an isolated, non-safety-critical controller.

## Install

Not on NuGet yet. Build from source:

```console
dotnet build S7.slnx -c Release
```

## Documentation

- `src/S7`: the library (namespace `S7` and its sub-namespaces `Tags`, `Values`, `Util`, `Logo`, `Partner`,
  `Ppi`, `Discovery` and `Server`).
- `tools/S7.Oracle`: `s7-dotnet-decode`, the decoder oracle for s7-lean's conformance corpus. CI checks it
  against every corpus kind in `CORPUS_KINDS` at the s7-lean commit in `CORPUS_PIN`:

  ```console
  git clone https://github.com/gijzelaerr/s7-lean .corpus && git -C .corpus checkout "$(cat CORPUS_PIN)"
  python .corpus/integration/conformance.py check-oracle --kinds "$(cat CORPUS_KINDS)" \
    tools/S7.Oracle/bin/Release/net8.0/s7-dotnet-decode
  ```

## Related projects

This project is one of a family of open-source Siemens S7 libraries and tools:

**Classic S7 (S7-300/400, and PUT/GET on S7-1200/1500)**

- [python-snap7](https://github.com/gijzelaerr/python-snap7): Python client, server emulator and tools (`pip install python-snap7`).
- [s7-lean](https://github.com/gijzelaerr/s7-lean): Lean 4 implementation with machine-checked codec properties; its conformance corpus checks python-snap7.
- [s7-go](https://github.com/gijzelaerr/s7-go): Go client.

**S7CommPlus (S7-1200/1500)**

- [s7commplus-python](https://github.com/gijzelaerr/s7commplus-python): Python client and server emulator (`pip install s7commplus`); the behavioural reference for the other implementations.
- [s7commplus-lean](https://github.com/gijzelaerr/s7commplus-lean): Lean 4 implementation with machine-checked codec properties; its conformance corpus checks the other implementations.
- [s7commplus-go](https://github.com/gijzelaerr/s7commplus-go): Go client.
- [s7commplus-c](https://github.com/gijzelaerr/s7commplus-c): C11 client with a header-only C++17 wrapper.
- [s7commplus-rust](https://github.com/gijzelaerr/s7commplus-rust): Rust client.
- [s7commplus-java](https://github.com/gijzelaerr/s7commplus-java): Java client.

**Applications, research and test material**

- [ha-s7](https://github.com/gijzelaerr/ha-s7): Home Assistant integration built on python-snap7 and s7commplus-python.
- [s7-ground-truth](https://github.com/gijzelaerr/s7-ground-truth): TIA Portal test project with expected values, for checking S7 client libraries against real PLCs.
- [s7commplus-research](https://github.com/gijzelaerr/s7commplus-research): Research behind the V1 SessionKey implementation of s7commplus-python.

## License

MIT; see [LICENSE](LICENSE).
