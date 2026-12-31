# RetroIO.Protocols.Sdlc

## What it is

IBM Synchronous Data Link Control (SDLC), the data link under SNA on 3270 control units, 3705
communication controllers and other IBM equipment of the 1970s and 1980s. It has two parts:

- **A frame decoder** that names every SDLC command and response, modulo 8 and modulo 128: the
  address (single station, group or broadcast), poll/final, N(S) and N(R), the information field, a
  decoded FRMR field, and a plain-words text form of the whole frame.
- **Primary and secondary station logic** in normal response mode: connect (SNRM/SNRME, UA),
  information transfer with a window, RR/RNR/REJ, checkpoint retransmission, reply time-out and
  retry, XID, TEST, SIM/RIM, DISC/RD/DM, FRMR, and group/broadcast addressing.

The stations are pure logic. They have no threads, no timers and no sleeps: you give them frames
and the time, and they give you frames back through an event. That makes them deterministic and
lets them run over any transport.

## Install

```powershell
dotnet add package RetroIO.Protocols.Sdlc --prerelease
```

The package is on nuget.org as a pre-release version.

## Where it sits

```mermaid
flowchart TB
    SNA["RetroIO.Protocols.Sna<br/>TH, RH, RU, BIND, XID"]
    SDLC["RetroIO.Protocols.Sdlc<br/>frames and stations"]
    HDLC["RetroIO.Protocols.Hdlc<br/>flags, escapes, FCS"]
    BYTES["A byte stream:<br/>serial line, TCP bridge, capture"]

    SNA --> SDLC
    SDLC --> HDLC
    HDLC --> BYTES
```

`RetroIO.Protocols.Sdlc` depends on `RetroIO.Protocols.Hdlc` only, and uses it unchanged (`SdlcHdlcLink`). The
station classes do not depend on it at all: they take and produce whole frames (address, control,
information, no flags or frame check).

## Prerequisites

| Requirement | Notes |
|---|---|
| .NET 10 or .NET 11 | |
| `RetroIO.Protocols.Hdlc` | for `SdlcHdlcLink` only |

## How to use it

### Decode a frame

```csharp
using RetroIO.Protocols.Sdlc;

// A frame as it comes off the line, without flags or frame check.
byte[] frame = { 0xC1, 0x93 };   // address C1, SNRM with poll
if (SdlcFrame.TryDecode(frame, isCommand: true, SdlcModulus.Modulo8, out SdlcFrame f))
{
    Console.WriteLine(f.Describe());   // "X'C1' command SNRM (set normal response mode), poll"
    if (f.TryGetFrameReject(out SdlcFrameReject reject)) Console.WriteLine(reject);
}
```

Whether a frame is a command or a response cannot be told from the frame itself in SDLC: commands
go from the primary, responses from the secondary. The caller says which.

### Run a secondary station (for example a control unit)

```csharp
SdlcSecondaryStation station = new SdlcSecondaryStation(new SdlcSecondaryOptions { Address = 0xC1 });
station.FrameReady += frame => link.SendFrame(frame);          // frames to send
station.InformationReceived += (address, data) => Handle(data); // I-frame data from the primary
link.FrameReceived += frame => station.Receive(frame);           // frames from the line
station.Send(piuBytes);                                          // sent at the next poll
```

The secondary has no clock: in SDLC every time-out is the primary's (GA27-3093-3 page 28).

### Run a primary station (for example a communication controller)

```csharp
SdlcPrimaryStation primary = new SdlcPrimaryStation(new SdlcPrimaryOptions
{
    ReplyTimeout = 3_000_000,   // in your own time units
    RetryLimit = 3,
});
primary.AddSecondary(0xC1);
primary.FrameReady += frame => link.SendFrame(frame);
primary.Connect(0xC1, identifyFirst: true);   // XID, then SNRM
// In your loop:
primary.Advance(now);                          // polls, time-outs
primary.Receive(frameFromLine, now);
```

Time is a plain `long` in whatever unit you like (ticks, microseconds, emulated cycles), as long
as `ReplyTimeout` and `PollInterval` use the same unit.

### Over a byte stream

`SdlcHdlcLink` puts frames into byte-stuffed HDLC framing and takes them out again, with the
framing options you pass (`HdlcFramerOptions`); the other end must use the same options.

## Manuals

| Manual | Used for |
|---|---|
| IBM GA27-3093-3, *IBM Synchronous Data Link Control: General Information* | frame format (pages 31-32), commands and responses (Figure 18), FRMR field (page 41, Figure 19), busy and its clearing (page 41), checkpoint retransmission (Figure 24), time-outs (page 28) |
| IBM GA27-3136-5, *SNA Reference Summary* | the SDLC command/response profile in the XID field (pages 4-197 and 4-198) |

## Points the manuals do not settle

- **FRMR status bit order.** Figure 19 draws the status byte as `wxyz 0000`. The same figure puts
  N(S) before N(R) in the byte drawn next to it, which is only right if the figure is drawn with
  the first-sent (low-order) bit on the left. So w is X'01', x X'02', y X'04', z X'08'. Code that
  reads the drawing left to right as high-order first gets X'80', X'40', X'20', X'10' instead.
- **Clearing a busy condition.** GA27-3093-3 page 41 says a station leaves busy with RR, REJ, or an
  I frame with poll. Other IBM product manuals word it as "RR or I with poll". This package follows
  the SDLC manual.
- **HDLC-only frames.** SREJ, SARM and SABM/SABME are HDLC, not SDLC. They are named by the decoder
  and flagged as not SDLC (`IsSdlc` false); the secondary answers them with FRMR (invalid command).
- **CFGR and BCN** are loop commands. The decoder names them; the secondary passes CFGR to a
  handler you supply and answers FRMR without one; BCN is decoded only.
