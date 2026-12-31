# RetroIO.Protocols.Sna

## What it is

A decoder for IBM Systems Network Architecture (SNA) traffic: the path information units (PIUs)
that 3705 communication controllers, 3274 control units and host access methods exchange,
usually inside SDLC I frames. It reads:

- **Transmission headers (TH):** FID2 and FID4 field by field; FID0, FID1, FID3 and FID F
  recognised and read too.
- **Request/response headers (RH):** every bit of the three bytes, by name.
- **Request and response names:** every DFC, NC and SC request code and every FMD NS header listed
  in the manual (131 entries), so ACTPU, DACTPU, ACTLU, DACTLU, BIND, UNBIND, SDT, CLEAR, RQR,
  STSN, CHASE, SHUTD, SHUTC, RSHUTD, LUSTAT, SIG (SIGNAL), NOTIFY, INIT-SELF, TERM-SELF, CINIT and
  the rest. Positive and negative responses are named from the code they echo.
- **Sense data:** category, modifier and title for every code the manual lists.
- **XID information fields:** formats 0, 1, 2 and 3.
- **BIND:** every field of the fixed part, the RU sizes, the cryptography byte, the LU names, user
  data, and for LU type 2 the screen size.

Each part has a plain-words text form (`ToString()` or `Describe()`), so a whole PIU can be
written to a log in one line per header.

It only decodes. It keeps no session state and sends nothing.

## Install

```powershell
dotnet add package RetroIO.Protocols.Sna --prerelease
```

The package is on nuget.org as a pre-release version.

## Where it sits

```mermaid
flowchart TB
    SNA["RetroIO.Protocols.Sna<br/>TH, RH, RU, BIND, XID"]
    SDLC["RetroIO.Protocols.Sdlc<br/>frames and stations"]
    HDLC["RetroIO.Protocols.Hdlc<br/>flags, escapes, FCS"]

    SNA -. "PIU bytes from I frames<br/>XID fields from XID frames" .-> SDLC
    SDLC --> HDLC
```

The package has **no dependencies**. It takes bytes: a PIU from the information field of an I
frame, or an XID field from an XID frame, from whatever link carried them.

## Prerequisites

| Requirement | Notes |
|---|---|
| .NET 10 or .NET 11 | |
| **No dependencies** | Not on other RetroIO packages, not on anything external |

## How to use it

```csharp
using RetroIO.Protocols.Sna;

// A whole PIU: TH, RH, RU.
if (SnaPiu.TryDecode(iFrameInformation, out SnaPiu piu))
{
    Console.WriteLine(piu.Describe());
    // TH: FID2, only segment, expedited, DAF' 0, OAF' 0, SNF 1
    // RH: request, SC, FI, only in chain, definite response (DR1)
    // RU: ACTPU (ACTIVATE PHYSICAL UNIT), 10 bytes

    if (piu.TryName(out SnaRequestInfo request)) Console.WriteLine(request.Name + " page " + request.Page);
}

// The parts on their own.
SnaTransmissionHeader.TryDecode(bytes, out SnaTransmissionHeader th);
SnaRequestHeader rh = new SnaRequestHeader(0x6B, 0x80, 0x00);
SnaRequestCodes.TryLookup(SnaRuCategory.SessionControl, 0x31, out SnaRequestInfo bind);
Console.WriteLine(new SnaSense(0x08010000));   // X'08010000' request reject: resource not available

if (SnaBind.TryDecode(ru, out SnaBind b)) Console.WriteLine(b.Describe());
if (SnaXid.TryDecode(xidField, out SnaXid xid)) Console.WriteLine(xid.Describe());
```

`SnaBind`, `SnaXid` and `SnaPiu` are `ref struct`s over your bytes: they copy nothing, and must not
outlive the buffer.

## Manuals

| Manual | Used for |
|---|---|
| IBM GA27-3136-5, *SNA Reference Summary* | TH formats (chapter 2), RH (chapter 3, pages 3-1 to 3-7), request code tables (pages 4-10 to 4-13), every RU format page (chapter 4), BIND (pages 4-19 to 4-28), response RUs (page 4-169), XID formats 0, 1 and 2 (pages 4-195 to 4-202), sense codes (chapter 8, pages 8-3 to 8-27) |
| IBM GA27-3136-10, *SNA Formats* | XID format 3 (pages 2-4 to 2-7), and the name ODAI for FID2 byte 0 bit 6 |
| IBM GA23-0061-2, *IBM 3270 Information Display System: 3274 Control Unit Description and Systems Programmer's Guide* | LU type 2 screen size bytes of the BIND (Figure 1-11) |

Every request in the table carries the page of GA27-3136-5 that gives its format (`SnaRequestInfo.Page`).

## Points the manuals do not settle

- **No complete BIND as bytes.** None of the manuals at hand (GA27-3093-3, GA27-3136-5, GA23-0061-2
  and GG66-0217, *Demystifying the SNA Bind*) prints a whole BIND byte by byte. The test BIND is the one an
  LU 2 on a 3274 receives (`31 01 03 03 B1 90 30 80 00 00 87 87 00 00 02 ... 02 00 00`), and every
  field of it is checked against the layout on pages 4-19 to 4-27, bit by bit, in the test.
- **XID format 2** is described for subarea-to-subarea exchanges in GA27-3136-5; GA27-3136-10
  marks format 2 reserved. It is decoded as the -5 edition describes it.
- **XID format 3** is not in GA27-3136-5 at all; it is decoded from GA27-3136-10.
- **Sense code titles only.** The long descriptions are not carried. Codes the manual marks
  reserved are not in the table; an unknown modifier is shown by number.
- **EBCDIC names** are decoded only for the characters SNA names may use (letters, digits, space,
  `$`, `#`, `@`); other bytes show as a dot.
