# RetroIO.Protocols.X25.Switch

## What it is

The **switching engine**: the thing that makes a network out of links. It watches every attached
port, routes an incoming call to an egress port, **stitches** the two circuits together, forwards
data both ways, and tears the pair down on clear — while keeping per-port counters, per-subscriber
accounts and Call Detail Records.

## Install

```powershell
dotnet add package RetroIO.Protocols.X25.Switch --prerelease
```

The package is on nuget.org as a pre-release version.

## Why you need it

An X.25 virtual circuit is not a point-to-point link. A caller places a call to an **address**, and
something has to decide which port that address lives behind, allocate a logical channel on it, and
then join the two halves for the life of the call.

That joining is the idea the whole package is built around, and it is worth being precise about:
there are **two circuits**, not one. A call in on one port and a call out on another, each with its
own logical channel number, tied together by a `VcStitch`. Packets are translated from one to the
other in both directions. A switch that tried to use one circuit end to end could not renumber
channels per hop, and per-hop channel numbering is what lets every link use its own small range.

## What you can use it for

- Building a switch, a transit node, or a gateway between two networks.
- **Accounting**: `SwitchAccount` accumulates per-subscriber totals as calls complete, and `Cdr`
  summarises each finished circuit.
- Holding data a slow leg will not take yet, rather than dropping it — that is `QueuedPacket`.
- **Testing a whole switch with no network at all**: `LoopbackSwitchPort` captures outward operations
  and lets inward stimuli be injected, so the engine can be driven deterministically.
- Reading live state for a management surface: `SwitchNode` is the shared model the engine mutates
  and the management packages read.

## Prerequisites

| Requirement | Needed for | Notes |
|---|---|---|
| .NET 10 or .NET 11 | Everything | |
| `RetroIO.Protocols.X25.PacketLayer` | The packet layer | |
| `RetroIO.Protocols.X25.Routing` | Route lookup | |
| `RetroIO.Protocols.X25.Common` | `IniConfig`, for the configuration loader | |
| An INI configuration | Any real switch | `SwitchConfigLoader` parses it |
| Free TCP ports | Real ports, not loopback ones | One per listening port |

## A call through the engine

```mermaid
flowchart TB
    IN["INCOMING CALL on an ingress port"]
    ROUTE{"Route lookup<br/>on the called address"}
    FREE{"A free logical channel<br/>on the egress port?"}
    OUT["CALL REQUEST on the egress port"]
    WAIT["Wait for CALL ACCEPTED"]
    STITCH["VcStitch created -<br/>the two circuits are tied together"]
    FWD["Data forwarded both ways,<br/>channel numbers translated"]
    DOWN["CLEAR on either side"]
    CDR["Stitch torn down,<br/>a Cdr produced, accounts updated"]
    NOROUTE["Clear: not obtainable"]
    BUSY["Clear: number busy"]

    IN --> ROUTE
    ROUTE -->|"no route"| NOROUTE
    ROUTE -->|"a port"| FREE
    FREE -->|"none"| BUSY
    FREE -->|"yes"| OUT --> WAIT --> STITCH --> FWD --> DOWN --> CDR

    classDef core fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef q    fill:#FFA726,stroke:#F57C00,stroke-width:2px,color:#000
    classDef ok   fill:#4CAF50,stroke:#2E7D32,stroke-width:2px,color:#fff
    classDef bad  fill:#F44336,stroke:#C62828,stroke-width:2px,color:#fff

    class IN,OUT,WAIT core
    class ROUTE,FREE q
    class STITCH,FWD,CDR ok
    class NOROUTE,BUSY,DOWN bad
```

## Ports are abstract on purpose

```mermaid
flowchart TB
    CORE["SwitchCore<br/>the engine"]
    IPORT["ISwitchPort<br/>transport-agnostic"]
    XOT["XotSwitchPort<br/>real XOT over TCP"]
    HDLC["HdlcTcpSwitchPort, HdlcSerialSwitchPort<br/>LAPB over 0x7E HDLC framing"]
    LOOP["LoopbackSwitchPort<br/>in memory, for tests"]

    CORE --> IPORT
    IPORT --> XOT
    IPORT --> HDLC
    IPORT --> LOOP

    classDef core fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef ok   fill:#4CAF50,stroke:#2E7D32,stroke-width:2px,color:#fff
    classDef test fill:#FFA726,stroke:#F57C00,stroke-width:2px,color:#000

    class CORE core
    class IPORT core
    class XOT,HDLC ok
    class LOOP test
```

`ISwitchPort` decouples the engine from the medium — XOT, HDLC over TCP, serial, or nothing at all.
`LoopbackSwitchPort` is what makes the engine testable: no sockets, no timing, no ports to collide.

## Contents

| Type | Role |
|---|---|
| `SwitchCore` | The engine: route, stitch, forward, tear down |
| `SwitchNode` | The runtime state — config, ports, stitches, accounts, uptime |
| `VcStitch` | The mapping that ties an ingress circuit to an egress one |
| `ISwitchPort` | A port, independent of its transport |
| `SwitchPortFactory` | The one place that turns a `PortConfig` into a port by its `Transport` (`xot`, `hdlc-tcp`/`hdlc-ppp`, `hdlc-serial`). A transport it cannot run throws `NotSupportedException` naming the port and the transport; it never runs the port as something else. Use `SwitchPortFactory.Create(config, logger)` instead of `new XotSwitchPort(...)` |
| `HdlcTcpSwitchPort`, `HdlcSerialSwitchPort` | A trunk as a leased line: X.25 over LAPB over 0x7E byte-stuffed HDLC framing (CRC-16 FCS), on one TCP connection or on a serial device. Both derive from `HdlcSwitchPortBase`, which holds the framing, a `LapbStation`, the X.25 layer and the restart after the link comes up. `GetLinkSnapshot()` gives the link counters (link ups, link resets, frames, retransmissions, REJ, FCS errors, wire bytes). See "Trunk transports" below |
| `IMonitoredSwitchPort` | What a monitor reads from a port that has a line: `PacketCaptured`, connection counts, `LastError`, `RedialDelay`. Implemented by `XotSwitchPort` and the HDLC ports |
| `XotSwitchPort`, `LoopbackSwitchPort` | A real one and a test one. `XotSwitchPort` also shows a monitor what crosses it: `PacketCaptured` (every packet, both directions), the byte totals in `PortCounters`, and `ConnectAttempts`, `LastConnectedMs` and `LastDisconnectedMs`. It takes an optional `ILogger`, and a listening port binds the address in `PortConfig.Host` |
| `SwitchConfig`, `SwitchConfigLoader` | The parsed configuration, and the INI loader with its defaults |
| `PortConfig`, `PortType`, `PortTransport`, `PortMode` | One port's configuration. `PortMode`: `1 = DTE`, `0 = DCE` |
| `SwitchAccount`, `AccountConfig` | Per-subscriber accounting, configuration and lifetime counters |
| `Cdr` | A Call Detail Record for one completed circuit |
| `QueuedPacket` | A packet held because the egress leg would not take it |
| `PortCounters` | Per-port lifetime counters (calls, packets and X.25 packet bytes), safe to read from another thread |

## Routing

The switch decides every call with the one route table of `RetroIO.Protocols.X25.Routing`
(`X121RoutingTable.Resolve`, asked through `SwitchCallRouter`), the same table and lookup the desktop
runtime uses. The lookup takes the most exact route first, whatever order the routes are written in: a
number or hunt group, a pattern, the longest prefix, a network with its fifth digit, a network, a country,
the default route. A route back out of the arrival port is never used; a route that is off is skipped; a
route whose port is out of order tries its `backup_ports` in their order; a hunt group skips a member that
is down. The full rules and their X.121 and X.25 sources are in
[X121-ADDRESSING.md](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.X25/X121-ADDRESSING.html).

`SwitchConfigLoader` reads the own network from `[network]` (`own_dnic`, `international_prefix`) or, without
it, from `[switch] dnic`, and each `[route.N]` either the easy way, with one key for what it takes:

```ini
[route.1]
name = Datapak
dnic = 2402
port = x75-gw
backup_ports = nordic
```

(`number`, `prefix`, `dnic`, `dcc`, `default = yes`, `regex`, `hunt` with `hunt_group`), or the old way with
`type`, `address`, `prefix_len`, `dnic` and `backup_port`, which still loads as it did. `port` and the backups
take a `[port.N]` name or number. A route type it does not know, a route that names no match, a port the switch
does not have, or a bad DNIC stops the load with the section and line. `[port.N] called_address`
(`as_received`, `international`, `national`) sets the form of the called number sent on that port; a trunk
defaults to the full international number. The tariff file's `home_dnic` is separate: it prices calls and
does not route them.

## Defaults worth knowing

`PortConfig` follows the switch configuration specification: window size **2**, packet size **128**,
LCI base **1** and count **16**, TCP port **1998**. A configuration that omits a field gets these,
so a file shorter than you expect is not necessarily incomplete.

## Trunk transports

`transport` in a `[port.N]` section chooses the family. Both ends of a trunk must use the same one.

| `transport` | Port class | Notes |
|---|---|---|
| `xot` (default when the key is missing) | `XotSwitchPort` | RFC 1613, one TCP connection per call, for routers such as a Cisco |
| `hdlc-tcp`, `hdlc-ppp` (same thing) | `HdlcTcpSwitchPort` | A DCE port listens, a DTE port dials (and redials every 2 s) and sends the SABM |
| `hdlc-serial` | `HdlcSerialSwitchPort` | `device`, `baud`, `databits` (8 only), `parity` (`none` only), `stopbits` (1 or 2), `flow` (`rtscts` or `none`); `starts_link = yes` (this end sends the first SABM) or `no` (it waits for the peer's), and `escape_control = yes` (escape every byte below 0x20 too) or `no` (only 0x7E and 0x7D), both required with no default; the device is opened again every 2 s if it goes away. What goes on the wire is in the [RetroIO.Protocols.Link README](https://retrocorelabs.github.io/RetroIO/RetroIO.Protocols.Link/README.html) |

A written transport that is none of these makes `SwitchConfigLoader` throw `InvalidDataException`. The HDLC ports
also read `lapb_t1`, `lapb_t2`, `lapb_t3`, `lapb_n2` and `lapb_k` (defaults T1 3000 ms, T2 0, T3 30000 ms, N2 10,
K 7; modulo 8 only). Values that cannot work are refused when the port is made, naming the port and the key.
`HdlcSerialSwitchPort` has a second constructor that takes the function that opens the line, so a test can give it
an in-memory stream in place of a UART. The real serial device is not exercised by the tests of this package; the [RetroX25](https://github.com/RetroCoreLabs/RetroX25) repository tests it on two real USB serial ports (`SerialHdlcLoopbackTests`, which skip themselves without the ports).

The link layer is `LapbStation` from `RetroIO.Protocols.Link`, over `LapbLayer`. `LapbLayer` counts `LinkResets` (a SABM or an
FRMR received on a link that was up, and our own re-establish after N2 tries) and raises `OnLinkReset`.
