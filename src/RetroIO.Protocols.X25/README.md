# RetroIO.Protocols.X25

## What it is

The X.25 **runtime and services** package, and the index for the twelve-package X.25 family. Where
[`RetroIO.Protocols.X25.PacketLayer`](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.X25.PacketLayer/README.html) is the pure packet layer with no dependencies, this is
everything built around it: the PAD and TAD services, X.3/X.28/X.29, X.121 addressing, the XOT
transports, the router, the packet-history bus, and the service registry that decides which service
answers an incoming call.

## Install

```powershell
dotnet add package RetroIO.Protocols.X25 --prerelease
```

The package is on nuget.org as a pre-release version.

## Why you need it

The packet layer gets you a circuit. It does not get you a **service**. A real X.25 network answers
calls with something: a PAD for a terminal, a TAD for a machine, XMSG for file transfer. Deciding
which one answers — from the called address and the Call User Data — is this package's job, and it
is the difference between a protocol implementation and a usable network.

It also holds the parts that are about *operating* a network rather than speaking the protocol: the
history bus that every layer announces packets on, the unified packet tracking that follows one
packet through HDLC, LAPB and X.25 under a single id, and the statistics each layer publishes.

## What you can use it for

- **Answer calls with a service.** `ProtocolServiceRegistry` routes by called address and CUD
  pattern; `TadProtocolService` and `XmsgProtocolService` are two implementations.
- **Be a terminal**: `PadClient` with X.3 parameters, X.28 commands and X.29 remote control.
- **Answer terminals**: `TadServer`, including a built-in loopback echo on address 200 for testing.
- **Route calls** Cisco-style: `X25Router` matches X.121 patterns with priority and failover.
- **Speak XOT** (RFC 1613): `XotPeerTransport` dials per call and accepts, and `XotClientTransport` dials out. In the other packages the switch speaks XOT through `XotSwitchPort` and `X25Client` through its XOT framing. `XotServerTransport` listens for incoming XOT connections; its `AcceptCall` and `RejectCall` answer a call through the protocol runtime that owns the transport, and throw `InvalidOperationException` when no runtime owns it.
- **Bridge at speed**: `XotSerialBridge` passes traffic XOT-to-serial, XOT-to-XOT or
  serial-to-serial, bypassing the routing layer for throughput.
- **Validate and parse addresses**: `X121` implements the international numbering plan.
- **Trace a packet through the whole stack** under one id, which is what the desktop packet view
  renders.

## Prerequisites

| Requirement | Needed for | Notes |
|---|---|---|
| .NET 10 or .NET 11 | Everything | |
| `RetroIO.Protocols.X25.PacketLayer` | The packet layer | All circuit state lives there, never here |
| `RetroIO.Protocols.Link`, `RetroIO.Protocols.Lapb`, `RetroIO.Protocols.Hdlc` | Links and framing | |
| `RetroIO.Protocols.X25.Common` | Logging, INI config, shared seams | |
| A reachable peer or a loopback | Anything that opens a transport | `TadServer`'s address 200 echo needs nothing |

## The X.25 family, and which package to reach for

```mermaid
flowchart TB
    CLEAN["RetroIO.Protocols.X25.PacketLayer<br/>packet layer, zero dependencies"]

    subgraph RUNTIME["This package and its runtime"]
        THIS["Protocols.X25<br/>PAD, TAD, X.121, XOT, router, history"]
        RT["Protocols.X25.Runtime<br/>ProtocolRuntime, physical layer, config"]
        COMMON["Protocols.X25.Common<br/>logger, INI, shared interfaces"]
    end

    subgraph CONSUMERS["Built on top"]
        CLIENT["Protocols.X25.Client<br/>X25Client - the clean app surface"]
        SWITCH["Protocols.X25.Switch<br/>the switching engine"]
        SWMGMT["Protocols.X25.Switch.Management<br/>CLI, machine API, telnet"]
        ROUTING["Protocols.X25.Routing<br/>X.121 routing table, hunt groups"]
        MON["Protocols.X25.Monitor<br/>X25MON/1 capture and decode"]
        NMC["Protocols.X25.Nmc<br/>network discovery over management"]
    end

    THIS --> CLEAN
    RT --> CLEAN
    THIS --> COMMON
    CLIENT --> CLEAN
    SWITCH --> CLEAN
    SWITCH --> ROUTING
    SWMGMT --> SWITCH
    MON --> CLEAN
    NMC --> SWMGMT

    classDef clean fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef run   fill:#4CAF50,stroke:#2E7D32,stroke-width:2px,color:#fff
    classDef cons  fill:#2196F3,stroke:#1565C0,stroke-width:2px,color:#fff

    class CLEAN clean
    class THIS,RT,COMMON run
    class CLIENT,SWITCH,SWMGMT,ROUTING,MON,NMC cons
```

| Package | Reach for it when you want to | README |
|---|---|---|
| `RetroIO.Protocols.X25.PacketLayer` | Encode, decode or drive the packet layer itself | [README](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.X25.PacketLayer/README.html) |
| `RetroIO.Protocols.X25` | Answer calls with a service; PAD, TAD, routing, XOT | this file |
| `.X25.Client` | Write an application: open, call, send, clear | [README](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.X25.Client/README.html) |
| `.X25.Common` | The logger, INI config and seams the others share | [README](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.X25.Common/README.html) |
| `.X25.Runtime` | The full runtime with physical layer and configuration | [README](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.X25.Runtime/README.html) |
| `.X25.Switch` | Build a switch: ports, stitching, accounting | [README](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.X25.Switch/README.html) |
| `.X25.Switch.Management` | A management CLI or machine API on a switch | [README](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.X25.Switch.Management/README.html) |
| `.X25.Routing` | An X.121 routing table with hunt groups | [README](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.X25.Routing/README.html) |
| `.X25.Monitor` | Capture, decode and stream traffic to a viewer | [README](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.X25.Monitor/README.html) |
| `.X25.Nmc` | Discover and walk a whole network | [README](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.X25.Nmc/README.html) |
| `.X25.Host` | Answer calls as a fake X.25 machine, described in text files or written in JavaScript | [README](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.X25.Host/README.html) |
| `.X25.Switch.Hosting` | Start a whole running switch from one configuration | [README](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.X25.Switch.Hosting/README.html) |

## How an incoming call finds its service

```mermaid
flowchart TB
    CALL["An INCOMING CALL arrives"]
    ADDR{"Called address"}
    CUD{"Call User Data pattern"}
    REG["ProtocolServiceRegistry"]
    PAD["TadProtocolService<br/>terminal access, X.29"]
    XMSG["XmsgProtocolService<br/>COSMOS file transfer, RPC"]
    NONE["No service matches:<br/>clear the call"]

    CALL --> REG
    REG --> ADDR
    REG --> CUD
    ADDR --> PAD
    CUD --> PAD
    CUD --> XMSG
    REG --> NONE

    classDef core fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef q    fill:#FFA726,stroke:#F57C00,stroke-width:2px,color:#000
    classDef ok   fill:#4CAF50,stroke:#2E7D32,stroke-width:2px,color:#fff
    classDef bad  fill:#F44336,stroke:#C62828,stroke-width:2px,color:#fff

    class CALL,REG core
    class ADDR,CUD q
    class PAD,XMSG ok
    class NONE bad
```

`X25ProtocolDetectionService` is what reads the CUD: the first octets of Call User Data identify the
protocol (PAD, TAD, XMSG, IP, CLNP and others), which is how one switch answers several kinds of
caller on one address range.

## Key areas in this package

| Area | Types |
|---|---|
| PAD and TAD | `PadClient`, `TadServer`, `LocalTadProtocol`, `IPadTransport`, `RuntimePadTransport` |
| Triple-X | `X3`, `X3Parameters` (all 22), `X28`, `X29`, `X29Messages` |
| Addressing | `X121`, `X121AddressInfo` |
| XOT | `XotClientTransport`, `XotServerTransport`, `XotPeerTransport` (dials per call and accepts, mode `Both`), `XotListenerRegistry` (one listening socket per port), `XotSerialBridge`, `XotInterfaceConfig` |
| Routing | `X25Router`, `X25Route`, `X25RoutingLayer` |
| Services | `IProtocolService`, `ProtocolServiceRegistry`, `X25ProtocolDetectionService` |
| History and statistics | `X25PacketHistory`, `HistoryManager`, `UnifiedPacketInfo`, the per-layer `*Statistics` |
| XMSG over X.25 | `LocalXMSGProtocol`, `XMSGServiceRegistry` |

## Specifications

X.121 addresses and how a call is routed: [X121-ADDRESSING.md](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.X25/X121-ADDRESSING.html).

The specifications followed: X.25 (10/96), X.3, X.28, X.29, X.75, RFC 1613, RFC 1662, ISO 13239. Read
the clause rather than citing it from memory.

## Tests

The tests are in the [RetroIO.Protocols.X25.Tests folder](https://github.com/RetroCoreLabs/RetroIO/tree/main/src/tests/RetroIO.Protocols.X25.Tests),
which spans this package and `RetroIO.Protocols.X25.PacketLayer`. `X25VectorTests` runs
[x25-vectors.json](https://github.com/RetroCoreLabs/RetroIO/blob/main/src/tests/x25-vectors/x25-vectors.json) —
**the same file a second implementation of the stack, written in C, reads**, so the two
implementations cannot drift apart silently.

## Licence

MIT. The Altos chat follows Altos CHAT 3.1 by Hans Korneder, to whom all credit for it goes. See `THIRD-PARTY-NOTICES.txt` in the package.
