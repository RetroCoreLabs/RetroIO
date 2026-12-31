# RetroIO.Protocols.Xmsg

## What it is

**XMSG** — the Norsk Data inter-process and inter-machine messaging system that SINTRAN III and COSMOS are
built on. This package is the wire layer: the frame format, the codec, and the decoded vocabulary of every
service, function, error and status code. It is also the index for the seventeen-package XMSG family.

## Install

```powershell
dotnet add package RetroIO.Protocols.Xmsg --prerelease
```

The package is on nuget.org as a pre-release version.

## Why you need it

Almost everything interesting an ND machine does between processes or between systems goes through XMSG.
File transfer, terminal sessions, the name service, remote procedure calls: all of them are XMSG
messages with a different service number. So this is not one feature — it is the bus.

The package is large because the vocabulary is large and **naming it is most of the work**. `XmsgError`,
`XroutError`, `XmsgFunction`, `XroutService`, `XmsgMessageType`, `SintranErrors` and a dozen more are the
real code tables, generated from the documentation
([`gen-xmsg-enums.py`](https://github.com/RetroCoreLabs/RetroIO/blob/main/src/eng/gen-xmsg-enums.py),
[`gen-sintran-errors.py`](https://github.com/RetroCoreLabs/RetroIO/blob/main/src/eng/gen-sintran-errors.py))
rather than typed by hand — because a mistyped error number produces a bug that looks like a protocol
mystery.

The codec is **deliberately stateless**. `XmsgCodec` parses one information field into a packet and raises
it, or serialises a packet and sends it. It holds no session and no reliability state; that lives one layer
up in [`RetroIO.Protocols.Xmsg.Node`](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.Xmsg.Node/README.html). Keeping them apart is what
lets a captured frame be parsed with no node, no link and no sequence state at all.

## What you can use it for

- Parsing or building any XMSG frame, including from a capture.
- Reading a SINTRAN header, an XMSG sub-header, an XROUT letter body and its TLV parameters.
- **File access**: the FA conversation — connect, open, read, write, list, delete — as codecs and a
  client/server conversation pair.
- **The name service**: XROUT `XSGSY` "get routing info for system N", both client and server, over an
  `IRoutingTable`.
- Decoding **TAD** message chains (protocol `0xDD`) and ROUTING commands (`0xDE`).
- Reading **QFORM** bodies — the tagged parameter format.
- Looking up what a status or error code actually means, including SINTRAN's own file-system error numbers
  with ND's recovery advice.

## Prerequisites

| Requirement | Needed for | Notes |
|---|---|---|
| .NET 10 or .NET 11 | Everything | |
| `RetroIO.Protocols.Lapb`, `RetroIO.Protocols.Hdlc` | A live link | Not needed to parse a captured frame |
| The research notes | Understanding any of it | The [NDInsight XMSG notes](https://github.com/RetroCoreLabs/NDInsight/tree/main/SINTRAN/XMSG) are cited throughout the code |

## A frame

```mermaid
flowchart TB
    FRAME["XmsgFrame - one complete wire frame"]
    SH["SintranHeader<br/>addressing; subtype at offset 3"]
    XSH["XmsgSubHeader<br/>the XMCSM service word, frame flags"]
    BODY{"Frame kind?"}
    XROUT["XroutMessage - the 'letter'<br/>4-byte header + even-aligned TLV parameters"]
    CTRL["Trailing control bytes<br/>short and control frames"]

    FRAME --> SH
    FRAME --> XSH
    FRAME --> BODY
    BODY -->|"data frame"| XROUT
    BODY -->|"short / control"| CTRL

    classDef core  fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef frame fill:#FFA726,stroke:#F57C00,stroke-width:2px,color:#000
    classDef ok    fill:#4CAF50,stroke:#2E7D32,stroke-width:2px,color:#fff

    class FRAME core
    class SH,XSH frame
    class BODY frame
    class XROUT,CTRL ok
```

`XmcsmService` is the 32-bit control/service word that selects what the message **is** — a connect letter,
a session setup, terminal data, a notification — and for XROUT letters carries the service number.

## The codec seam

```mermaid
flowchart TB
    NODE["The node: sessions, sequences,<br/>reliability (Xmsg.Node)"]
    CODEC["IXmsgCodec / XmsgCodec<br/>STATELESS: parse up, encode down"]
    TRANS["IXmsgTransport<br/>one complete information field"]
    LINK["A link: HDLC over serial,<br/>TCP bridge, or Ethernet"]

    NODE -->|"XmsgPacket"| CODEC
    CODEC -->|"PacketReceived(linkId, packet)"| NODE
    CODEC --> TRANS --> LINK

    classDef ok    fill:#4CAF50,stroke:#2E7D32,stroke-width:2px,color:#fff
    classDef core  fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef frame fill:#FFA726,stroke:#F57C00,stroke-width:2px,color:#000
    classDef sock  fill:#3F51B5,stroke:#283593,stroke-width:2px,color:#fff

    class NODE ok
    class CODEC core
    class TRANS frame
    class LINK sock
```

## The XMSG family

```mermaid
flowchart TB
    WIRE["Protocols.Xmsg<br/>frame format, codec, code tables"]
    API["Xmsg.Api<br/>the kernel API a SINTRAN task calls"]
    APINODE["Xmsg.Api.Node<br/>the kernel as a server"]
    NODE["Xmsg.Node<br/>sessions, sequences, relay, TAD"]
    SERVERS["Xmsg.Servers<br/>TAD terminal server, FA file server"]
    HOSTING["Xmsg.Hosting<br/>run a node: topology, builder, state, shutdown, sync"]

    HDLC["Xmsg.Hdlc<br/>pcap to LAPB frames"]
    LIVE["Xmsg.Live<br/>a live node over a byte duplex"]
    ETH["Xmsg.Ethernet<br/>ND link layer over Ethernet"]
    HUB["Xmsg.Hub<br/>the Ethernet hub machines join over TCP"]

    SYNC["Xmsg.Sync<br/>folder synchronisation daemon"]
    NDFS["Xmsg.Ndfs<br/>SINTRAN directory and file store"]
    DIAG["Xmsg.Diagnostics<br/>dump and JSON"]

    API --> WIRE
    APINODE --> API
    NODE --> WIRE
    SERVERS --> NODE
    HOSTING --> SERVERS
    HOSTING --> LIVE
    HOSTING --> SYNC
    HDLC --> WIRE
    HUB --> ETH
    LIVE --> NODE
    ETH --> NODE
    SYNC --> WIRE
    NDFS --> WIRE
    DIAG --> WIRE

    classDef core fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef ok   fill:#4CAF50,stroke:#2E7D32,stroke-width:2px,color:#fff
    classDef sock fill:#3F51B5,stroke:#283593,stroke-width:2px,color:#fff
    classDef app  fill:#2196F3,stroke:#1565C0,stroke-width:2px,color:#fff

    class WIRE core
    class API,APINODE,NODE,SERVERS,HOSTING ok
    class HDLC,LIVE,ETH sock
    class SYNC,NDFS,DIAG app
```

| Package | Reach for it when you want to |
|---|---|
| `Protocols.Xmsg` (this file) | Parse or build a frame; look up a code |
| [`.Xmsg.Api`](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.Xmsg.Api/README.html) | Call XMSG the way a SINTRAN task would; RR-LIB; XROUT |
| [`.Xmsg.Api.Node`](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.Xmsg.Api.Node/README.html) | Expose the kernel as a server |
| [`.Xmsg.Node`](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.Xmsg.Node/README.html) | Run a node: sessions, sequences, relay, TAD sessions |
| [`.Xmsg.Servers`](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.Xmsg.Servers/README.html) | Answer `connect-to`; serve files |
| [`.Xmsg.Hosting`](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.Xmsg.Hosting/README.html) | Run a node in a program or a service: topology, state files, clean shutdown, sync |
| [`.Xmsg.Hub`](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.Xmsg.Hub/README.html) | The COSMOS Ethernet hub: a shared segment over TCP, hub chaining, pcap capture, recent frames, a hosted service |
| [`.Xmsg.Hdlc`](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.Xmsg.Hdlc/README.html) | Turn a pcapng capture into LAPB frames |
| [`.Xmsg.Live`](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.Xmsg.Live/README.html) | Run a live node over a TCP bridge or serial |
| [`.Xmsg.Ethernet`](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.Xmsg.Ethernet/README.html) | Carry ND datagrams over Ethernet |
| [`.Xmsg.Sync`](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.Xmsg.Sync/README.html) | Synchronise folders with a SINTRAN machine |
| [`.Xmsg.Ndfs`](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.Xmsg.Ndfs/README.html) | SINTRAN directory entries and a file store |
| [`.Xmsg.Diagnostics`](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.Xmsg.Diagnostics/README.html) | Dump a frame, or round-trip it through JSON |
| [`.Xmsg.Plugins`](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.Xmsg.Plugins/README.html) | Let separate plug-in server programs, in any language, use the node over gRPC |
| [`.Xmsg.Plugins.Client`](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.Xmsg.Plugins.Client/README.html) | Write a C# plug-in server program that connects to a node |
| [`.Xmsg.Plugins.Contracts`](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.Xmsg.Plugins.Contracts/README.html) | The gRPC contract (`.proto` and generated code) between a node and a plug-in server |
| [`.Xmsg.Programs`](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.Xmsg.Programs/README.html) | The toolkit every XMSG program shares: command framework and the machinery around it |

## Contents, by area

| Area | Types |
|---|---|
| Frame | `XmsgFrame`, `SintranHeader`, `XmsgSubHeader`, `XroutMessage`, `XroutParameter` |
| Codec | `IXmsgCodec`, `XmsgCodec`, `XmsgCodecBase`, `IXmsgTransport`, `XmsgPacketReceived` |
| Build and parse | `XmsgFrameBuilder`, `XroutMessageBuilder`, `XmsgPacketBuilder`, `XmsgPacketParser`, `XmsgPacket`, `XmsgPacketInfo`, `XmsgDataFields`, `XmsgEnvelope` |
| Code tables | `XmsgError`, `XmsgFunction`, `XmsgMessageType`, `XmsgOption`, `XmsgCrashCode`, `XmsgDriverFunction`, `XmcsmService`, `XmcsmMask`, `XmsgFrameFlags`, `XroutService`, `XroutError`, `XmfidoStatus`, `SintranErrors` |
| File access (FA) | `FaConnectLetter`, `FaClientConversation`, `FaServerConversation`, `FaOpenFileCodec`, `FaTransferCodec`, `FaListFilesCodec`, `FaDeleteFileCodec`, `FaReadLadder`, `FaWriteLadder`, `FaSintranError` |
| Name service | `IRoutingTable`, `InMemoryRoutingTable`, `ListRoutingClient`, `ListRoutingServer`, `RoutingTableEntry` |
| TAD and ROUTING | `TadChain`, `TadMessage`, `TadOpcodes`, `RoutingCommandInfo` |
| QFORM | `QformReader`, `QformWriter`, `QformField`, `QformValue`, `QformTagByte`, `QformClass` |
| Fragments | `SintranFragmentReassembler`, `SintranMessageFragment` |
| Secure datagrams | `SecureDatagramSession`, `SecureDatagramReceiver`, `SecureDatagramState` |
| Helpers | `NdEndian`, `SintranName`, `XmsgPortWordAllocator`, `XmsgRandomGenerator` |

## Tests

The tests are in the repository: [`RetroIO.Protocols.Xmsg/tests`](https://github.com/RetroCoreLabs/RetroIO/tree/main/src/RetroIO.Protocols.Xmsg/tests),
with shared fixtures in [`RetroIO.Protocols.Xmsg.TestSupport`](https://github.com/RetroCoreLabs/RetroIO/tree/main/src/tests/RetroIO.Protocols.Xmsg.TestSupport).
The codec tests run against **real captured frames** — which is the only way to be sure about a format whose
documentation is partial. `XmsgFrameFlags` says so plainly in its own summary: the byte is only partially
decoded, and the safe normative rule is to mirror the captured value per frame type.
