# RetroIO.Protocols.Econet

## What it is

**Aim.** The file server aims to answer as Acorn's Level 3 file server 1.33 does: where the Level 3 source has a rule, that rule wins. Commands and functions Level 3 does not have are RetroSrv extensions, kept apart in `src/FileServer/Commands/Extensions` and `src/FileServer/Handlers/Extensions`, each marked with its origin (`CommandOrigin`). See the docs pages ["RetroIO Econet file server compared with Acorn's Level 3 file server"](https://retrocorelabs.github.io/RetroIO/econet/level3-comparison.html) and ["RetroSrv extensions"](https://retrocorelabs.github.io/RetroIO/econet/retrosrv-extensions.html).


**Acorn Econet over AUN** — a complete Level-3 file server, plus the client side. AUN carries Econet over
UDP, so a BBC Micro, a Master or an emulator with the NFS/ANFS ROM can log in with `*I AM`, catalogue a
directory, load and save files, and be told the time.

## Install

```powershell
dotnet add package RetroIO.Protocols.Econet --prerelease
```

The package is on nuget.org as a pre-release version.

## Why you need it

A BBC Micro's ROM speaks one file protocol, and this is it. No amount of SMB or FTP will make `*CAT`
work; the machine issues a Level-3 file-server operation and expects a Level-3 reply, down to the exact
status byte. Serving that is what lets real hardware — or BeebEm — use files kept on a modern machine.

The implementation aims at being **compatible rather than reasonable**, and that distinction matters. The
Acorn file server has behaviour nobody would design today: the same command spelled four ways
(`*I AM`, `*IAM`, `*LOGIN`, `*LOGON`), metadata in the property bag of each object (extended attribute mechanism, `.xat` file as the fallback), bulk transfers that repurpose
bytes 2–4 of the packet instead of the documented fields, and `*INFO` with several MDFS sub-forms. All of
that is implemented as it is, because a
cleaner version would simply not work with the ROM.

One more thing that pushed the design: machines differ on the wire. `WireProfileResolver` picks a profile
per client station, with per-machine overrides, so one server can serve a BBC B on DNFS and a Master on
ANFS at once.

## What you can use it for

- **Serving files to real Acorn hardware** or an emulator, as a Level-3 file server.
- Logging users in against **RetroIDP** — `*I AM` resolves to a `RetroUser`, so Econet shares the identity
  system with everything else.
- Serving **several discs**, a mix of local folders and remote TNFS shares, through
  `CompositeVfsFileSystemBackend`.
- Controlling which discs a user can see (`*DISCMASK`), and System-user operations like setting another
  user's password or the server clock.
- **Being a client**: `AunFileServerClient` logs in (`*I AM`), lists directories, reads and writes files,
  deletes, renames, makes directories and sets access against somebody else's Level-3 server.
- Opening a remote Econet server as a file source, through `EconetFileSource` in `RetroIO.Storage.Providers`.
- **Analysing interop**: `EconetProtocolDiagnostics` traces requests and replies, and
  `EconetServerJsonLog` writes structured JSONL — which is how `*CAT` differences against BeebEm/DNFS were
  found.
- Watching activity: `EconetActivityLog` is a fixed-size ring of recent commands and transfers, which the
  management API exposes.

## Prerequisites

| Requirement | Needed for | Notes |
|---|---|---|
| .NET 10 or .NET 11 | Everything | |
| `RetroIO.Storage.Core` | Serving files | |
| `RetroIO.Identity` | `*I AM` | Logins are RetroIDP users |
| A free UDP port | Serving | AUN is UDP |
| `econet-config.json` | Defining discs | See `RetroIO.Server.Hosting` |
| **A BBC Micro, a Master, or BeebEm** | Any real end-to-end test | The package's own `AunFileServerClient` is not an Acorn ROM, so the check against a real NFS or ANFS ROM needs one of these |

## How a request arrives

```mermaid
flowchart TB
    BBC["A BBC Micro / Master / BeebEm<br/>NFS or ANFS ROM"]
    UDP["UdpAunTransport<br/>AUN over UDP"]
    MSG["EconetMessage<br/>one decoded datagram"]
    MAP["AunAddressMapper<br/>IPv4 last octet = station"]
    PROF["WireProfileResolver<br/>which dialect this machine speaks"]
    SVC["EconetFileServerService"]
    DISP{"Port 0x99?"}
    FSOP["FsOpCommandHandler<br/>direct-indexed [256] table"]
    OSCLI["OsCliCommandHandler<br/>the '*' commands"]
    SESS["FileServerSession<br/>current disc, directory, library"]
    BACK["EconetFileSystem<br/>IFileSystemBackend"]

    BBC --> UDP --> MSG --> MAP --> PROF --> SVC --> DISP
    DISP -->|"file server op"| FSOP
    DISP -->|"an OSCLI line"| OSCLI
    FSOP --> SESS
    OSCLI --> SESS
    SESS --> BACK

    classDef ext  fill:#E91E63,stroke:#AD1457,stroke-width:2px,color:#fff
    classDef sock fill:#3F51B5,stroke:#283593,stroke-width:2px,color:#fff
    classDef core fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef q    fill:#FFA726,stroke:#F57C00,stroke-width:2px,color:#000
    classDef ok   fill:#4CAF50,stroke:#2E7D32,stroke-width:2px,color:#fff

    class BBC ext
    class UDP sock
    class MSG,MAP,SVC core
    class PROF,DISP q
    class FSOP,OSCLI,SESS ok
    class BACK core
```

## Logging in and cataloguing

```mermaid
sequenceDiagram
    participant B as BBC Micro
    participant S as The file server
    participant I as RetroIDP
    participant F as The filesystem

    B->>S: *I AM user password
    S->>I: resolve the username (case-insensitive)
    I-->>S: a RetroUser, with an Acorn profile
    S-->>B: handles (bit-mask encoded), boot option
    B->>S: *CAT
    S->>F: list the current directory
    F-->>S: entries
    S-->>B: catalogue header + entries
    B->>S: *LOAD PROG
    S->>F: resolve, read metadata
    S-->>B: load metadata
    Note over B,S: the ROM then fetches the data<br/>as a bulk transfer
    B->>S: *BYE
    S-->>B: handles closed, transfers released
```

## The two dispatch tables

Operations and commands are each **one class per file**, placed into a table by the composition root.
That is deliberate: a 256-entry direct-indexed array for fsops means dispatch is an array index rather
than a switch that grows, and adding an operation does not edit a giant method.

| Table | Keyed by | Interface | Where |
|---|---|---|---|
| `FsOperationTable` | the fsop byte, `[256]` direct-indexed | `IFileServerOperation` | `FileServer/Operations/` |
| `OsCliCommandTable` | matched in order | `IOsCliCommand` | `FileServer/Commands/` |

### The OSCLI commands implemented

`*I AM` / `*IAM` / `*LOGIN` / `*LOGON`, `*BYE`, `*CAT` (and `*.`), `*CDIR`, `*COPY`, `*DIR` (and `*DIR^`),
`*LIB`, `*LOAD`, `*SAVE`, `*RENAME`, `*PASS`, `*SETPASS`, `*SDISC`, `*DISCMASK` / `*DISKMASK`, `*FSLIST`,
`*ACCESS`, `*PRIV`, `*FLOG`, plus `SetHome` and `SetLib`.

### A sample of the fsops

| fsop | Operation | What it does |
|---|---|---|
| `0x04` | `CatHeader` | The catalogue header for a directory; missing is `0xD6 Not found` |
| `0x08` / `0x09` | `GetByte` / `PutByte` | One byte, honouring the AUN retransmit sequence bit |
| `0x0A` / `0x0B` | `GetBytes` / `PutBytes` | The bulk halves of `*LOAD` and `*SAVE` / OSGBPB |
| `0x0C` / `0x0D` | Get/SetRandomAccessInfo | Cursor and extent, 24-bit little-endian |
| `0x0F` | `ReadLoggedOnUsers` | Who is logged on, from a caller-supplied index |
| `0x10` / `0x1C` | `ReadTime` / `SetRtc` | The server clock; setting it is System-only |
| `0x11` | `EndOfFile` | `0x80` at or past EOF |
| `0x12` / `0x13` | Get/SetObjectInfo | The metadata behind `*INFO`, `*EX` and `*CAT`; writes go to the property bag |
| `0x15` | `ReadUserEnv` | Current disc, directory and library |
| `0x16` | `SetBootOpt` | The `*OPT 4` value; above 7 is `0xBD Bad option` |
| `0x18` | `ReadUserInfo` | Where a named user is logged on |
| `0x1A` / `0x1E` / `0x1F` | Free space | Disc free space, the user stub, and setting a quota (System-only) |
| `0x20` | `ReadClientId` | The caller's own username, raw ASCII, `0x0D`-terminated, **no status bytes** |
| `0x40` / `0x41` | SJ opcodes | Compatibility stubs |
| `0x60` | Remote management | RetroSrv extension, off unless the setting `RemoteManagement` is on |

## Bulk transfers

A Level-3 bulk opcode **repurposes bytes 2–4** of the request instead of using the URD/CWD/LIB fields —
`FileServerBulkPacketLayout` is where that is written down, matching Acorn DFS. Transfers are
managed by `BulkTransferManager` with `OutboundLoadTransfer` and `InboundSaveTransfer`, and AUN's
unreliability is handled by `AunOutboundRetryQueue` and `AunReplyRetransmitter`.

## Privacy in the logs

`EconetLogRedaction` removes private details from file-server bytes **before** they reach any log. A
protocol trace of a login otherwise contains a password in clear, and a diagnostic feature that leaks
credentials is a defect rather than a feature.

## Contents, by area

| Area | Types |
|---|---|
| Service and transport | `EconetFileServerService`, `EconetFileServerOptions`, `ITransport`, `UdpAunTransport`, `InMemoryAunTransport` |
| AUN wire | `AunPacket`, `AunPacketType`, `AunAddressMapper`, `AunOutboundSequence`, `EconetPorts` |
| Dispatch | `FsOperationTable`, `IFileServerOperation`, `FsOpCall`, `OsCliCommandTable`, `IOsCliCommand`, `OsCliCall`, `OsCliCommandRegistry`, `OsCliCommandMatcher` |
| Sessions and handles | `FileServerSession`, `FileServerSessionManager`, `FileServerHandleManager`, `OpenFileHandle`, `AcornFileHandles` |
| Paths and discs | `AcornPath`, `PathResolver`, `AcornDirectoryNavigation`, `DiscCatalog`, `DiscEntry`, `DiscNameEntry` |
| Users | `EconetUserDirectory`, `EconetUserProfile`, `EconetUserBootstrap`, `EconetMetadataKeys` |
| Metadata | `AcornAttributeStore` (the property bags, `.xat` fallback), `EconetAccess` |
| Wire profiles | `WireProfile`, `WireProfileResolver`, `MachineOverride` |
| Bulk | `BulkTransferManager`, `BulkPacket`, `OutboundLoadTransfer`, `InboundSaveTransfer`, `FileServerBulkPacketLayout` |
| Errors | `FileServerErrors`, `FileServerErrorNames`, `FileServerOpcode`, `FileServerOpcodeNames` |
| Diagnostics | `EconetProtocolDiagnostics`, `EconetServerJsonLog`, `EconetActivityLog`, `EconetActivityRecorder`, `FileServerPacketFormatter`, `EconetLogRedaction` |
| Client | `AunFileServerClient`, `AunDirectoryEntry`, `EconetClientConstants` |
| Clock and config | `FileServerClock`, `FileServerConfiguration`, `EconetSampleCatalog`, `FileServerBootstrap` |

## Sources

The Acorn DFS and MDFS documentation and captures of real traffic. When extending this, match what real clients and servers do rather than the reasonable behaviour — the ROM is the specification, and it cannot be changed.

The RetroSrv extensions follow the file server of [Pi Econet Bridge](https://github.com/cr12925/PiEconetBridge) by Chris Royle (GPL-3.0-or-later): their names, numbers, rules and most of their error texts were learned from its source and its user manual. The code of the extensions is written for this server.
