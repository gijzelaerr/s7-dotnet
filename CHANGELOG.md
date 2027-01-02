# Changelog

## 0.2.1 (2027-01-02)

- `TagAddress.RenderPlc4x` keeps the number of elements of a BOOL array. `DB1.DBX9.4:BOOL[6]` was written as
  `DB1.DBX9.4:BOOL`, which reads back as a single bit.

## 0.2.0 (2026-12-25)

- Reading is up to 3 times as fast on an S7-1200 or S7-1500, for reads that take several requests. The client sends up
  to 8 read requests before it waits for the first reply; the new `S7ClientOptions.MaxParallel` changes that, and the
  PLC grants at most its own number (an S7-1215C and an S7-1512SP: 3). It asks for a PDU length of 960 instead of 480,
  which halves the requests of a long read or write on an S7-1500. Writes still go one at a time.
- The client's timeout bounds a whole reply. Before, every byte or fragment that arrived restarted it, so a PLC that
  trickled its reply could hold a call for minutes.
- `S7Partner.BRecvAsync` that times out or is cancelled in the middle of a block goes on with that block when it is
  called again; before, the rest of the block was taken for a new one.
- `S7Partner.BSendAsync` that fails, times out or is cancelled during the transfer closes the connection; before, the
  late acknowledgement made every later send fail.
- `ReadMultiVarsAsync` with the optimizer returns whole elements for items with a word length other than BYTE; before,
  it took their element count for a byte count.
- A tag whose DB number or offset does not fit is refused instead of being cut off to another address.
- Server: an exception in an event handler or callback no longer ends the server or makes `StopAsync` throw, and a
  failed accept no longer ends the server.
- Breaking: `ReadForceTableAsync`, `ReadForceTable`, `ParseForceTable` and `ForceEntry` are gone. SZL 0x0025 is not a
  force table: Siemens defines it as the assignment of process image partitions to OBs, with 4-byte records, and no
  S7 CPU reports forced bits through an SZL. `ReadProcessImagePartitionsAsync(ob)` (SZL 0x0025, or 0x0225 for one
  OB), its blocking form and `ParseProcessImagePartitions` read it as python-snap7's `read_process_image_partitions`
  does, and throw `S7ProtocolException` when the CPU refuses it, as S7-1200 and S7-1500 CPUs do.
- Native Snap7 features: `S7Client.ExecTime` (the last area or multi-item read or write, as `Cli_GetExecTime`) and
  `S7Pdu.DecodePgBlockInfo` (an uploaded block's info without a PLC, as `Cli_GetPgBlockInfo`). The client's `*Async`
  methods already cover Snap7's asynchronous calls.
- Server: Snap7's event set and queue (`SetEventsCallback`, `SetReadEventsCallback`, `TryPickEvent`, `ClearEvents`,
  `SrvEvent.Text`), event and log masks (`GetMask`, `SetMask`), per-area `LockArea`/`UnlockArea` (requests to other
  areas go on), `SetRwAreaCallback` and `MaxClients`. `ClientEvent` and `LockAsync` are unchanged.
- Server: SZL 0x0000 lists its IDs with the SZL header and SZL 0x00A0 returns one diagnostic buffer entry, as
  native Snap7's client expects.
- Server: an uploaded block ends with Snap7's 56-byte footer, so Snap7's `Cli_GetPgBlockInfo` and `Cli_Download`
  accept it, and a downloaded block (header, MC7 code, footer) stores its MC7 code, so an upload downloads back.
  A download of plain bytes is stored as before.
- `S7Client.UploadAsync` returns the MC7 code the block header declares.
- Cancelling an `S7Client` call no longer breaks the calls after it: their replies are found however many cancelled
  requests came before, and a frame that was partly read is finished instead of being taken for a new one. Cancelling
  `ExchangePduAsync`, or a download that waits for its first reply, closes the connection.
- `integration/snap7_compat.py` (in CI) runs native Snap7's client against the .NET server and `s7-cli` against
  Snap7's server.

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
