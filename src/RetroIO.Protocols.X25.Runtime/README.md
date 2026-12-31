# RetroIO.Protocols.X25.Runtime

## What it is

The assembled X.25 runtime: a physical layer that owns the serial port, the TCP connections and the
XOT transports, a central `ProtocolRuntime` that ties the layers together with timers, routing and
packet history, and the full configuration model — including Cisco-style routing, known hosts and
PVC bindings.

This is the **composition** package. The protocol work is elsewhere; this decides what is wired to
what.

## Install

```powershell
dotnet add package RetroIO.Protocols.X25.Runtime --prerelease
```

The package is on nuget.org as a pre-release version.

## Why you need it

A packet layer, a link and a router are three objects. Something has to own them, give them a clock,
keep the history they all announce into, and hold the configuration that says which serial port and
which XOT destination. Doing that ad hoc in each application is how four applications end up with
four slightly different stacks.

It is also where the **synchronous, thread-based** choice lives: the physical layer does not use
async/await. That is deliberate for a protocol stack driven by timers, where an `await` in the wrong
place reorders events that the specification says are ordered.

`ProtocolRuntime` is kept small on purpose — `HistoryManager` and `TimerManager` are separate classes
that the runtime holds. Worth knowing before adding anything new to it.

## What you can use it for

- Standing up a complete stack from a configuration file, rather than by hand.
- **Cisco-style routing configuration**: `X25RoutingConfig` mirrors `interface Serial0` and
  `x25 route`, so a configuration from a real router translates.
- Declaring **known hosts** — which machines are reachable through which interface or gateway,
  including multi-hop.
- Binding permanent virtual circuits (`PvcBinding`).
- Driving a GUI: `PacketDisplayManager` filters and collapses the packet list, and
  `PacketDisplayUpdateEventArgs` carries real-time updates with relationship visibility.
- Running without hardware: the serial port has a mock mode (`MockSerialEventArgs`).
- **A telnet PAD.** `TelnetPadServer` listens for telnet connections and gives each one its own
  `PadClient`, so a person with a telnet program can act as an X.28 terminal on the network. It is
  switched by `RuntimeConfig.TelnetPad` (`Enabled`, `Port`, `BindAddress`, `MaxSessions`). It is off
  by default, listens on `127.0.0.1` port 2323, and has no login, so bind it wider only on purpose.
  `ProtocolRuntime.TelnetPadStatus` says off, listening or failed (for example port in use), and a
  failed listen does not stop the runtime. `ProtocolRuntime.ApplyTelnetPadConfig()` applies a changed
  setting.

## Prerequisites

| Requirement | Needed for | Notes |
|---|---|---|
| .NET 10 or .NET 11 | Everything | |
| `RetroIO.Protocols.X25.PacketLayer` | The packet layer | |
| `RetroIO.Protocols.X25` | Services, PAD/TAD, XOT transports | |
| `RetroIO.Protocols.X25.Common` | Logger, INI, the timer seams | |
| A serial port | The serial interface only | Mock mode otherwise |
| A configuration | Any real use | `RuntimeConfig` and the `*Config` types below |

## What it assembles

```mermaid
flowchart TB
    CONF["RuntimeConfig<br/>LapbConfig, X25Config, TimerConfig,<br/>LoggingConfig, X25RoutingConfig"]
    RT["ProtocolRuntime<br/>timers, routing, history"]
    TM["TimerManager<br/>named timers, thread-safe"]
    HM["HistoryManager<br/>packets + relationships"]
    PHYS["PhysicalLayer<br/>serial, TCP, XOT - synchronous, thread-based"]
    X25["RetroIO.Protocols.X25.PacketLayer<br/>packet layer"]
    DISP["PacketDisplayManager<br/>filtering and collapse for a GUI"]

    CONF --> RT
    RT --> TM
    RT --> HM
    RT --> X25
    RT --> PHYS
    HM --> DISP

    classDef conf fill:#FFA726,stroke:#F57C00,stroke-width:2px,color:#000
    classDef core fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef sock fill:#3F51B5,stroke:#283593,stroke-width:2px,color:#fff
    classDef app  fill:#2196F3,stroke:#1565C0,stroke-width:2px,color:#fff

    class CONF conf
    class RT,TM,HM,X25 core
    class PHYS sock
    class DISP app
```

## Address-based transport selection

`PhysicalLayer` routes a call by its address — the defaults in the code are `100` to serial, `300` to
TCP and `200` to the local TAD loopback. That is a development convenience, not a specification: it is
what makes a three-way test possible on one machine without configuring anything.

```mermaid
flowchart LR
    CALL["An outgoing call"]
    ADDR{"Called address"}
    SER["Serial port"]
    TCP["TCP"]
    LOOP["Local TAD loopback"]

    CALL --> ADDR
    ADDR -->|"100"| SER
    ADDR -->|"300"| TCP
    ADDR -->|"200"| LOOP

    classDef core  fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef q     fill:#FFA726,stroke:#F57C00,stroke-width:2px,color:#000
    classDef media fill:#9C27B0,stroke:#7B1FA2,stroke-width:2px,color:#fff
    classDef sock  fill:#3F51B5,stroke:#283593,stroke-width:2px,color:#fff
    classDef ok    fill:#4CAF50,stroke:#2E7D32,stroke-width:2px,color:#fff

    class CALL core
    class ADDR q
    class SER media
    class TCP sock
    class LOOP ok
```

## Contents

| Area | Types |
|---|---|
| The runtime | `ProtocolRuntime`, `RuntimeConfig`, `TimerManager` |
| Physical layer | `PhysicalLayer`, `PhysicalLayerConfig`, `PhysicalLayerStatistics`, `StationType` |
| Serial | `SerialTransport`, `SerialTransportConfig`, `SerialInterfaceConfig`, `MockSerialEventArgs`; the line itself is `HdlcLapbLine` and `HdlcLapbLineOptions` in `RetroIO.Protocols.Link` |
| Configuration | `LapbConfig`, `X25Config`, `TimerConfig`, `LoggingConfig` |
| Routing configuration | `X25RoutingConfig`, `X25RouteEntry`, `RouteType`, `TcpLapbInterfaceConfig` |
| Reachability | `KnownHostEntry`, `HostReachability` |
| Permanent circuits | `PvcBinding` |
| GUI support | `PacketDisplayManager`, `PacketDisplayItem`, `PacketDisplayStatistics`, `PacketDisplayUpdateEventArgs` |

## A note before extending it

`ProtocolRuntime` is the largest thing here. If you are
adding behaviour, look first at whether it belongs in a new small class that the runtime holds, the way
`TimerManager` and `HistoryManager` do.
