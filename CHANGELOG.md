# Changelog

## 0.1.0 (2026-12-21)

First release: a .NET 8 and .NET 10 port of python-snap7, with no NuGet dependencies.

- Classic S7 client (sync and async): connect with rack/slot or TSAPs, routed connections, area and
  DB reads and writes split to the negotiated PDU, multi-item reads and writes, tags and typed values.
- SZL reads, CPU info and state, clock, protection, block listing, upload and download, PLC control.
- Server emulator (`S7Server`) and its sans-IO model.
- LOGO! client, BSEND/USEND partners, the S7-200 PPI client and PROFINET DCP discovery.
- A decoder oracle that passes all 56 kinds of the s7-lean conformance corpus.
- Typed DB access (`DbRead*`/`DbWrite*` for BOOL, BYTE, INT, UINT, WORD, DINT, UDINT, DWORD, REAL,
  LREAL, STRING and WSTRING) and process-image forcing with the force table (SZL 0x0025).
- `s7-cli` (`tools/S7.Cli`), the command-line tool of s7-lean's CLI contract.
