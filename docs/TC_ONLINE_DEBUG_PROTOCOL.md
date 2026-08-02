# TwinCAT/CODESYS Online Debug Protocol — Reverse-Engineered Notes

Goal: understand the wire mechanism TwinCAT XAE uses for online debugging (breakpoints,
stepping, application state, callstack) well enough to eventually drive a real PLC
runtime's debugger without needing Visual Studio / TcXaeShell at all.

Method: live packet capture (Wireshark, cleartext ADS on a non-secure connection) +
static decompilation (`ilspycmd`) of the managed .NET assemblies that implement TwinCAT's
PLC engineering tooling, which turned out to be a licensed/embedded build of 3S Smart
Software Solutions' CODESYS IDE engine. Both approaches converged on the same answer,
confirmed by an exact byte match between a decompiled constant and a live-captured packet
(see below) — this is not speculative, it's confirmed against real wire traffic.

## Architecture summary

- TwinCAT's PLC engineering environment (`TwinCATPlcControlx64.dll`, loaded inside
  `devenv.exe`/TcXaeShell) is a thin UI shell around 3S's CODESYS engine.
- VS commands (breakpoint toggle, step, etc.) route through `Beckhoff.TwinCAT.VS.
  CDSCmdTools.Exec(Guid cmdGuid)` → `_3S.CoDeSys.Core`'s `ICommandManager.ExecuteCommand`
  → a plugin-registered handler resolved by GUID (see `Beckhoff.TwinCAT.VS.CDSCmdGuids`
  for the full list of command GUIDs: ToggleBreakpointCommand, StepIntoCommand,
  StepOverCommand, StepOutCommand, RunToCursorCommand, LoginActiveApplicationCommand,
  StartActiveApplicationCommand, etc).
- The actual breakpoint/online logic is NOT in the interface assemblies (`Core.dll`,
  `Breakpoints.dll`, `Online.dll` — these only declare interfaces like `IBPManager8`,
  `IOnlineApplication`). The real implementations are loaded as **plugins** at runtime:
  - `Components\Plc\Build_<ver>\PlugIns\a228b750-.../Breakpoints.plugin.dll`
    (`_3S.CoDeSys.Breakpoints.BPManager`, `BreakpointToggler`)
  - `Components\Plc\Build_<ver>\PlugIns\06f73429-.../OnlineManager.plugin.dll`
    (`_3S.CoDeSys.OnlineManager.OnlineApplication`, `OnlineDevice`)
- `OnlineDevice` is the class that actually talks to the runtime. Locally (same machine
  as the runtime), this goes through a private kernel-mode driver device object,
  `\Device\TCROUTER` (confirmed via `handle64.exe` — both `devenv.exe` and the runtime
  process hold many open handles to it), which is why none of this is visible to a
  network capture when both ends are on the same box. For a genuinely remote target
  (or a non-secure remote connection), the same protocol travels as real ADS/AMS traffic
  over TCP port 48898, visible in Wireshark with its native AMS dissector.

## The service/tag protocol

`OnlineDevice.CreateService(long commandGroup, int command)` builds a
`TaggedServiceWriter` — a self-describing, tag-based (TLV) binary message. This is what
actually goes out. Confirmed live: the writer is constructed with a fixed protocol
signature word:

```csharp
new TaggedServiceWriter(_channel.CommunicationBufferSize, 52565 /* = 0xCD55 */,
    _channel.ByteOrder, lCommandGroup, (ushort)nCommand, dwSessionId);
```

**Exact match confirmed against a live capture**: the very first packet we captured on
ADS index group `0x2a` (42) had write-data starting `55 CD 10 00 ...` — little-endian
`0xCD55` = 52565. This is not a guess; the decompiled constant and the live wire bytes
are the same value. All TaggedService traffic rides on a single generic ADS ReadWrite
command: **IndexGroup = 0x0000002A, IndexOffset = 0x0000002A** (yes, both equal 42),
against AMS port 851 (the PLC runtime).

### Message envelope (after the 0xCD55 signature word)

1. `0xCD55` (uint16, magic/protocol signature)
2. a further uint16 field (observed value `0x0010` = 16 in captures — likely a
   version/sub-protocol id, not yet fully characterized)
3. `CommandGroup` (the `lCommandGroup` argument — seen values: 0, 1, 2, 8, 34)
4. `Command` (uint16 — the `nCommand` argument, e.g. 19 = set breakpoint, 4/6/7 =
   operating mode / config, 24/37 = list applications/states, 38/39 = start/stop
   application by name, 1/3 = login/logoff-adjacent, 34.x = X.509 cert management for
   Secure ADS)
5. `SessionId` (uint32, `dwSessionId` — a per-login session identifier)
6. The tagged body itself (see below)

### Tag encoding (confirmed from `ServiceTagReader`/`ServiceTagWriter`)

Each tag is: **MBUI(TagId) + MBUI(ContentLength) + ContentLength bytes**.

MBUI = "multi-byte unsigned integer", a 7-bit-per-byte varint with the top bit (`0x80`)
as a continuation flag (classic LEB128-style encoding) — same technique used all over
low-level binary protocols.

`IsDataTag = (TagId & 0x80) == 0`. If the top bit of the TagId is clear, it's a leaf
"data tag" holding raw typed content (read via `ReadUShort`/`ReadInt`/`ReadUInt`/
`ReadLong`/`ReadString`/`ReadBytes`, all presumably little-endian per the
`_channel.ByteOrder` the writer was constructed with). If the top bit is set, it's a
"complex" container tag holding nested child tags (enumerable, `AddComplexTag`).

### Known tag IDs (response/status side — `AppReadStatusTags` enum, confirmed source)

```
ReadStatusApplications = 129   (0x81, container)
Application             = 17
Reply                    = 130  (0x82, container)
Result                   = 19   (ushort resultCode; if 0: uint appState, uint opState)
ExecutionPosition        = 20   (ushort area, int offset)
BPHitCount               = 21   (uint hitCount)
InstancePosition         = 22   (ushort area, int offset)
DebugTaskIndex           = 23   (short)
Version                  = 24
UserNotify               = 25
TaskIndex                = 26
LastChangeOfStatus       = 27
DataBPPosition           = 28   (ushort area, ushort ?, int offset)
BPHitCountEx             = 32   (ushort area, ushort flags [bit0=reached,bit1=executed],
                                  uint offset, int hitCount)
DeviceOperatingState     = 50
```

This is almost certainly what's carried in the responses to the constantly-polling
`0x2a` ReadWrite traffic we saw firing ~10x/second in every capture (application status
poll) — the IDE polls this continuously to keep its UI (current line, hit counts,
run/stop state) in sync, independent of whether any debug action is in flight.

### Set-breakpoint request (confirmed source, `OnlineApplication.SetBreakpoint`)

`CreateService(commandGroup: 2, command: 19)`, then:

```
ComplexTag(129)
  DataTag(17): uint32 SessionId
  DataTag(18): [non-data breakpoint]
      uint16 Area                (compiled code memory area, e.g. 1 = code)
      uint16 SuccessorCount      (breakpoint.AssemblySuccessors.Length)
      int32  TemporaryFlag       (1 = temporary/run-to-cursor style, 0 = permanent)
      uint32 Offset              (cpou.CompiledCode.Location.Offset + breakpoint.Offset —
                                   a genuine COMPILED MEMORY OFFSET, not a source line)
      uint32 SuccessorOffset[]   (one per successor, same base-offset math)
  DataTag(26): [data breakpoint variant, mutually exclusive with tag 18]
      uint16 Area, uint16 Length, int32 Offset
  DataTag(19, optional — only if instance path / hit-count-condition / tasks / expr given):
      int32  HitCount
      uint16 HitCountCondition
      uint16 InstanceArea
      int32  InstanceOffset
      int32  DataLocationOffset
      uint32 TaskBitmask
```

The breakpoint hit callback comes back through the same status-poll `Reply`/`BPHitCountEx`
tag, which `OnlineApplication` reads and forwards to
`((IBPManager4)APEnvironment.BPMgr).UpdateBreakpointHitCount(applicationGuid, area, offset,
reached, executed, hitCount)`.

### Other `CreateService` call sites found in `OnlineDevice.cs` (39 total, partial catalog)

| Group | Cmd | Purpose (inferred from call site) |
|---|---|---|
| 0 | 0 | Raw address-info read (most primitive; takes an `IAddressInfo`) |
| 1 | 1 | Device/session identify (`uiRequestedType`, `uiRequestedId`) |
| 1 | 3 | Logoff / session-reset (`dwSessionId`) |
| 1 | 4 | Configuration read/write |
| 1 | 5 | Payload/file transfer (chunked, `AvailableBytes` math) |
| 1 | 6 | Mode set (tag 84) |
| 1 | 7 | **UpdateOperatingMode** — async w/ callback, almost certainly Run/Config/Stop system state |
| 1 | 8 | Device commands incl. `Wink()` (LED identify blink) |
| 1 | 11 | Runtime-version-gated feature (needs >= 3.5.16.20) |
| 2 | 4 | App-name-keyed operation |
| 2 | 19 | **Set breakpoint** (see above) |
| 2 | 24 | List applications (`nStartIndex`, `nMaxCount`) |
| 2 | 37 | List application states |
| 2 | 38 | Start application by name |
| 2 | 39 | Stop application by name |
| 8 | 20 | App-name-keyed (tag 4) |
| 34 | 1–9 | Secure ADS / X.509 certificate management (trust level, thumbprint, key generation) — this is the TLS layer we saw on port 8016 in the earlier secure-connection capture |

Monitoring (watch/online-view value polling) uses a **separate** writer,
`IMonitoringServiceWriter` (`MonitoringServiceWriterNew`/`Old.cs`,
`EMonitoringServiceCmd.ERead`/`EWrite`), not the generic tagged-service path above — not
yet decompiled in detail.

## What this means for a standalone (no-VS) implementation

In principle, a standalone client could:
1. Open a normal ADS connection to the target (port 851, or via the AMS router on
   48898/851 for a networked target).
2. Send an `AdsReadWrite` with IndexGroup/IndexOffset = `0x2A`, write-data = the
   TaggedService envelope (`0xCD55` signature + subfield + CommandGroup + Command +
   SessionId + tag body) described above.
3. Poll the same channel to read back `Reply`/`BPHitCountEx` status.

Missing pieces before that's actually buildable:
- The exact meaning of the second uint16 field in the envelope (observed `0x0010`).
- How a session is established / `dwSessionId` obtained in the first place (presumably
  part of the login/handshake sequence — not yet traced).
- The **compiled memory offset** for a breakpoint isn't something you can get from
  source code alone — `cpou.CompiledCode.Location.Offset + breakpoint.Offset` is a
  build-output artifact (from TC's own IEC compiler). This likely means a standalone
  tool would need either (a) the compiler's own build metadata (already normally
  written out alongside the boot project — worth checking whether it's in a
  human-readable file we already have access to via the existing REST API's build
  output), or (b) to replicate enough of the compile pipeline to compute it, which is a
  much bigger undertaking.
- The monitoring/watch-value protocol (separate from this tagged-service channel) is
  unexplored.

## Verification status

- **Confirmed live**: `0xCD55` signature constant, IndexGroup/Offset `0x2A`, `BPHitCountEx`
  tag existing and firing (breakpoint toggled and hit during a real cdb/SOS-observed
  session against local devenv).
- **Confirmed via decompilation only, not yet re-verified on the wire**: full tag
  layout for `SetBreakpoint`, the other `CreateService` call sites in the table above.
- Source: Beckhoff TwinCAT 3.1 Build 4026.25, PLC component. Decompiled with
  `ilspycmd` (ILSpy) for research/interoperability purposes against locally-installed,
  licensed software — this document records factual protocol structure, not
  redistributed source code.
