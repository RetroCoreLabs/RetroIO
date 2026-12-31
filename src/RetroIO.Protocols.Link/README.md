# RetroIO.Protocols.Link

## What it is

A **link** is an established connection that carries opaque payloads. This package is the idea of a
link, plus every concrete kind RetroIO has: a serial port, TCP with LAPB, and XOT — all behind one
`ILink` interface.

It also owns the framing codecs (SLIP, HDLC, XOT), the transports underneath them, a link manager
that holds several at once, and the protocol detector that decides whether what arrived is X.25 or
SINTRAN.

## Install

```powershell
dotnet add package RetroIO.Protocols.Link --prerelease
```

The package is on nuget.org as a pre-release version.

## Why you need it

Because "connect to the machine" means four different things depending on the machine, and nothing
above should care which. A switch port, a PAD client and a diagnostic tool all want the same thing:
hand me the payloads, tell me when the link goes up or down, and take payloads I give you.

The second reason is that **each link needs its own independent LAPB state machine**. Sharing
one works until you have two links — and then a timer expiring on one resets
the other. Each `TcpLapbLink`, and each HDLC serial line the runtime and the switch run, owns its own
`HdlcLapbLine` (framing plus LAPB over any byte stream).

The third is the XOT exception, and it is a real interoperability matter: XOT has **no LAPB**, by
RFC 1613. But Cisco equipment can be configured to put a whole LAPB frame inside the XOT envelope,
so `XotLinkConfig` has both modes and you must pick the one the peer uses.

## What you can use it for

- Opening a link to a machine without writing socket or serial code.
- Holding **many** links at once and routing between them (`LinkManager`).
- Deciding what a payload is: `ProtocolDetector` identifies SINTRAN frames by the `0x21 0x13`
  marker. It classifies; it does not parse.
- Testing without hardware: `TestLink` processes frames entirely in memory, and `Serial` has a mock
  mode.
- Choosing a framing independently of a transport — `CodecLink` is any codec over any byte stream.

## Prerequisites

| Requirement | Needed for | Notes |
|---|---|---|
| .NET 10 or .NET 11 | Everything | |
| `RetroIO.Protocols.Lapb` | The LAPB-capable links | The engine lives there, the event surface here |
| A serial port or USB-serial adapter | SLIP serial links (`SerialLinkTransport`) | Use `TestLink` or mock mode otherwise. HDLC serial lines are run by the runtime's serial transport and the switch on `HdlcLapbLine` |
| A reachable TCP peer | `TcpLapbLink`, `XotLink` | |

## The link kinds

| Kind | Framing | LAPB? | Transport | Use for |
|---|---|---|---|---|
| `TcpLapbLink` | HDLC byte stuffing | **yes**, its own `HdlcLapbLine` | TCP | A trunk over TCP; testing a serial link without a cable |
| `XotLink` | XOT length header | **no** (RFC 1613) | TCP | Cisco and DTE interop. One connection per circuit |
| `XotLink` with `UseLapbFraming` | XOT header + a whole LAPB frame | inside the envelope | TCP | A Cisco configured that way |
| `CodecLink` | SLIP or HDLC, your choice | yes | any byte transport | Anything that does not fit the above |
| `TestLink` | none | no | none | Unit tests, frame injection |

## How it fits together

```mermaid
flowchart TB
    UP["X.25 or SINTRAN above"]
    DET["ProtocolDetector<br/>classifies the payload"]
    MGR["LinkManager<br/>holds many links, routes between them"]

    subgraph LINKS["ILink implementations"]
        TCP["TcpLapbLink"]
        XOT["XotLink"]
        TEST["TestLink"]
    end

    LAPB["LapbStation / RetroIO.Protocols.Lapb<br/>one per LAPB-capable link"]
    CODEC["Framing codecs<br/>SLIP, HDLC, XOT"]

    subgraph TRANS["ILinkTransport"]
        ST["SerialLinkTransport"]
        TT["TcpLinkTransport"]
    end

    UP --> MGR --> DET
    MGR --> TCP
    MGR --> XOT
    MGR --> TEST
    TCP --> LAPB
    LAPB --> CODEC
    XOT -->|"no LAPB"| CODEC
    CODEC --> ST
    CODEC --> TT

    classDef core  fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef link  fill:#4CAF50,stroke:#2E7D32,stroke-width:2px,color:#fff
    classDef frame fill:#FFA726,stroke:#F57C00,stroke-width:2px,color:#000
    classDef sock  fill:#3F51B5,stroke:#283593,stroke-width:2px,color:#fff

    class UP,DET,MGR core
    class TCP,XOT,TEST link
    class LAPB link
    class CODEC frame
    class ST,TT sock
```

## X.25 on a serial line: what goes on the wire

Every HDLC serial line, in the runtime and in the switch, runs on one `HdlcLapbLine`. What it sends:

- **Byte-stuffed (asynchronous) HDLC**, never bit-stuffed: flag `0x7E`, escape `0x7D` with the next
  byte XORed by `0x20`, and an FCS-16 on every frame (`HdlcFramerOptions.X25`, `HdlcFcs`). The
  framer options refuse bit stuffing. The largest frame is 4105 bytes before stuffing.
- Why byte-stuffed: these lines feed a hardware box that turns byte-stuffed HDLC into bit-stuffed
  HDLC for real machines. The box undoes the byte stuffing by the specification,
  so it reads a frame the same whether the bytes below `0x20` are escaped or not.
- **Escaping is a setting per line**, with no default: every byte below `0x20` as well as `0x7E` and
  `0x7D` (the RFC 1662 rule), or only `0x7E` and `0x7D` (the X.25 clause 2.2.2.2 minimum; the real ND
  machines send only that in every XMSG capture we have). Escaping the low bytes matters only where a TCP or serial hop
  in between might act on control codes such as flow-control characters.
- **8 data bits, no parity.** Every byte of a frame, the FCS too, uses all 8 bits; anything else is
  refused at start with the setting named.
- **One protocol per line.** X.25 and XMSG are never on the same serial line at the same time, so a line does not sort frames into the two.
- The LAPB role (DTE or DCE addresses), who sends the first SABM, and the escaping must all be set;
  none has a default. In the runtime they are `X25Link.Role`, `X25Link.InitiateLinkSetup` and
  `X25Link.EscapeControlOctets` on the serial interface; in the switch they are the port's mode,
  `starts_link` and `escape_control`.
- X.25 packet-layer state is not kept here: the line hands whole packets up and takes whole packets
  down. What happens when the link comes up (a fresh engine and a Restart) is done by the runtime or
  the switch above it.
- Serial ports are opened by one `SerialPortOpener` (DTR on; RTS on when there is no flow control).
  The XMSG serial bridge opens its own port.

## Key types

| Type | Role |
|---|---|
| `ILink` | The seam: opaque payload up, opaque payload down. Knows nothing about X.25 or SINTRAN |
| `ILapbCapable` | Implemented by the links that have a LAPB state machine. `XotLink` does not |
| `ILinkTransport` | The raw byte stream beneath a codec: a socket or a serial port |
| `IFrameCodec` | SLIP, HDLC or XOT framing, selectable |
| `LinkManager` | Several links at once, with combined statistics |
| `ProtocolDetector` | X.25 or SINTRAN, by the `0x21 0x13` marker |
| `CodecLinkBridge` | Joins a codec below to a LAPB instance above, owning the frame check sequence |

## A note on `ILink` and classification

`ILink` deliberately delivers an **opaque** payload and does not say what it is. Protocol
discrimination happens above it, because a link that decided for you could not carry anything new
without being edited. `LinkBinding` in `RetroIO.Protocols.Xmsg.Node` is the same idea on the XMSG
side, and its documentation says so explicitly.
