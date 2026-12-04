# Two ways to run X.25 over a serial port: analysis

Written 2026-12-03 for the `src/BUGS.md` row "`SerialLink` and `SerialLapbLink`". Nothing has been
changed or removed. This file only describes what is there, so Ronny can decide.

Every statement below comes from the source, the git history or the tests, unless it is marked
**not verified**.

## The difference in one paragraph

There are three pieces of code that run X.25 on a serial port. All three put the same kind of
bytes on the wire: byte-stuffed HDLC (0x7E flag, 0x7D escape, 16-bit FCS), using the same HDLC
code and the same LAPB code. None of them sends bit-stuffed HDLC. They differ in who owns them and
how they are set up: **path A** (`SerialLink`) is the old general link, always X.25 DTE, never
starts the link itself, and can also carry XMSG traffic (the code calls it "SINTRAN"); **path B** (`SerialLapbLink`) is the
newer runtime line with a set role, a set "who starts", the DCE restart and 38 tests; **path C**
(`HdlcSerialSwitchPort`) is a port of the X.25 switch, set up as a switch port. The one byte-level
difference: paths A and B also escape every byte below 0x20 when sending, path C escapes only 0x7E
and 0x7D. Any receiver that follows the byte-stuffing rule reads both.

Ronny, 2026-12-03: byte-stuffed HDLC over serial stays supported, because it goes to a hardware
box that turns it into bit-stuffed HDLC for real machines. No backward compatibility is needed
(nothing has been released).

## The short version

- There are two code paths that run X.25 over a serial port inside the X.25 runtime
  (`ProtocolRuntime`):
  - **Path A, the link manager path:** `SerialLink` in `src/RetroIO.Link/src/Links/SerialLink.cs`.
  - **Path B, the serial transport path:** `SerialTransport` with `SerialLapbLink` in
    `src/RetroIO.Protocols.X25.Runtime/src/Routing/`.
- Underneath, both already use the **same LAPB engine** (`LapbLayer` in `src/RetroIO.Lapb`, ITU
  dialect) and the **same HDLC code** (`src/RetroIO.Hdlc`, namespace `RetroIO.Link.Hdlc`). Above, both feed the **same kind
  of X.25 engine** (`X25Endpoint` / `X25Layer`, made by `ProtocolRuntime.EndpointFor`).
- So the difference is not two protocol stacks. It is two different wrappers with different
  config, different start-up behaviour and different tests.
- Which path a serial line takes is decided by one test, `ProtocolRuntime.IsRunBySerialTransport`:
  a line with a complete `X25Link` block (role and "who sends the first SABM" both set) goes to
  path B; every other line goes to path A.
- **Path C, the switch port:** `HdlcSerialSwitchPort` in
  `src/RetroIO.Protocols.X25.Switch/src/Ports/` (added 2026-11-13 in `f0e8d77`), outside the
  runtime. Ronny asked for it to be analysed with the other two.

## What goes on the wire

All three use `HdlcEncoder` / `HdlcDecoder` from `src/RetroIO.Hdlc` with the `X25` policy
(`src/RetroIO.Hdlc/src/HdlcFramerOptions.cs:153`). That policy is:

- flag `0x7E` (`HdlcFramerOptions.cs:49`), escape `0x7D` with the next byte XORed by `0x20`
  (`HdlcFramerOptions.cs:54`, `:59`); transparency defaults to `OctetStuffed` (`:64`). Bit
  stuffing exists as an enum value (`:34`) but the options refuse it (`:196`), and none of the
  three paths asks for it;
- FCS-16 on every frame (`UseFcs = true`, `:110`): reflected CRC-16-CCITT, generator `0x8408`,
  good residue `0xF0B8` (`src/RetroIO.Hdlc/src/HdlcFcs.cs:19`, `:54`), as RFC 1662 appendix C;
- largest frame 4105 bytes before stuffing (`HdlcFramerOptions.cs:159`).

| Path | Code | Send: which bytes are escaped | Receive |
|---|---|---|---|
| A `SerialLink` | `src/RetroIO.Link/src/Links/HdlcFramer.cs:73` (`X25` with `DeliverCorruptFrames = true`), encode at `:204` | 0x7E, 0x7D and every byte below 0x20 (`SendAccm = AccmAllControlOctets`, `HdlcFramerOptions.cs:155`) | Any escaped byte is un-escaped (`src/RetroIO.Hdlc/src/HdlcDecoder.cs:273`, `:278`). Bad-FCS frames are passed up marked bad, then counted and dropped. |
| B `SerialLapbLink` | `src/RetroIO.Protocols.X25.Runtime/src/Routing/SerialLapbLink.cs:74` (`X25` unchanged), decoder `:134`, encode `:407` | Same as A: 0x7E, 0x7D and every byte below 0x20 | Same decoder; bad FCS, runts and aborts dropped. |
| C `HdlcSerialSwitchPort` | `src/RetroIO.Protocols.X25.Switch/src/Ports/HdlcSwitchPortBase.cs:109` (`X25` with `SendAccm = AccmNone`), encode `:993` | Only 0x7E and 0x7D (the X.25 clause 2.2.2.2 minimum; the comment at `:105` says this matches the C emulator) | Same decoder; bad FCS, runts, overlong and aborts dropped (`:900`, `:907`). |

So all three send byte-stuffed (async) HDLC with FCS-16. A and B send the same bytes; C sends the
same frames with fewer escapes. A receiver that applies the rule "0x7D means: XOR the next byte
with 0x20" reads all three the same.

Extra for path C only: its serial settings allow 7 data bits and parity
(`HdlcSerialSwitchPort.cs:173`-`:185`). Byte-stuffed HDLC needs all 8 bits of every byte, so a
7-bit setting cannot carry it. **Not verified** whether anything uses 7 bits on purpose.

**Does this match the hardware converter box?** Ronny, 2026-12-04: the box does the byte stuffing by the
specification, so it decodes an escaped control byte and an unescaped one alike; whether the low bytes are
escaped does not matter to the box. Escaping the control bytes matters only where a TCP or serial path in
between might act on control codes (flow control characters, for example); there, escaping them keeps the
frame intact. The older text below is kept for the record. **Not verified (before 2026-12-04).** There is no document of the box
in this repository (search of `src` for converter notes found nothing). What would need checking
against the box's manual or a capture: (1) that it takes 0x7E / 0x7D byte stuffing, not some other
async framing; (2) whether it checks and strips the FCS-16 and makes its own CRC on the
bit-stuffed side, or passes the FCS through; (3) whether it accepts escaped bytes below 0x20 (paths
A and B send them; a box built to the RFC 1662 rule will, a box that only expects the X.25 minimum
may not); (4) the serial speed, 8 data bits, no parity.

## Why each exists

### Path A: `SerialLink`

| Date | Commit | What happened |
|---|---|---|
| 2026-09-03 | `f2fc949` | Imported with the X.25 libraries from the earlier X25Emulator project. It is one of the original link classes (`SerialLink`, `TcpLapbLink`, `XotLink`) behind the `ILink` interface, run by `LinkManager`. |
| 2026-09-06 | `5b5a75f`, `d646034` | "X.25 one-stack phase D3: every link on the one LAPB engine". Its own LAPB code (`LapbInstance`) was replaced by `LapbStation`, a thin wrapper over the shared `LapbLayer`. The comment in `src/RetroIO.Link/src/Links/Lapb/LapbStation.cs` says the old code broke X.25 2.4.5.7 (sent into a peer that had sent RNR) and ran T1 with no lock. |
| 2026-09-06 | (same work) | `HdlcFramer` in `src/RetroIO.Link/src/Links/HdlcFramer.cs` became a thin adapter over the shared HDLC engine; its comment says it was one of five HDLC framers in the repository. |
| 2026-10-17/18 | `b2b19e9`, `2b4973b`, `4b8cee9` | Comments and status-event fixes only. |
| 2026-11-13 | `f0e8d77` | `ResetStatistics` added (for the switch work). |

Why it exists: it is the serial member of the `ILink` family. Everything the link manager offers
(`ILink` payload events, `ILapbCapable` LAPB state, counters, the protocol detector that tells
X.25 from XMSG payloads (called SINTRAN in the code) by `ProtocolMode`) works on it the same way as on a TCP LAPB link or an
XOT link.

### Path B: `SerialTransport` + `SerialLapbLink`

| Date | Commit | What happened |
|---|---|---|
| 2026-09-03 | `f2fc949` | `SerialTransport` imported as an `ITransportInterface` for the X.25 router. Before 2026-10-20 it only reported raw bytes; it had no LAPB and no X.25 engine. |
| 2026-10-18 | `60fefe3` | Its `PlaceCall`, `AcceptCall` and `RejectCall` were changed to throw `NotSupportedException` instead of claiming success with nothing sent. |
| 2026-10-20 | `5bfaedc` | `SerialLapbLink` and `SerialX25LinkOptions` added. Commit text: "take the serial line apart (HDLC framing, FCS, LAPB) and feed the X.25 packets to the line's own engine, so a serial incoming call is raised and answered once". The same commit added the `X25Link` config field and the first "skip" in the link manager loop. The `X25Link` comment in `RuntimeConfig.cs` says in so many words: "This is a second way to run X.25 over the same port ... the two must not be enabled on one port: both would open it." |
| 2026-11-17 | `c195d6c` | "open the configured serial lines at start-up": the test was made one function, `IsRunBySerialTransport`, used both by the link manager loop and by `OpenSerialPortsRunByTransports`, so the two can never both claim one port. |
| 2026-11-17/18 | `05ec844`, `6fb551f`, BUGS history line for 2026-11-18 | Serial calls, restart cause, "the program may answer incoming calls", and the DCE Restart Indication with T10 when the data link comes up. |

Why it exists, as far as the evidence shows: the X.25 router talks to `ITransportInterface`
objects, and the serial transport was the one transport whose incoming calls nothing could answer
(the replaced log line in `5bfaedc` read "that transport has no X.25 engine yet"; a removed comment
said "it gets an endpoint in Phase E"). Path B gave that transport its own LAPB and engine.

**Not verified:** why path B was built new instead of making the router use path A's
`SerialLink`. No commit message, comment or design doc says. The commit only states the goal
(raise and answer a call once).

No design document under `src/DOC` or `src/docfx` covers either path; `src/docfx/api` holds only
the generated API pages (`RetroIO.Link.SerialLink.yml` and others).

## What each does, step by step

### Path A: `SerialLink`

1. At runtime start, `ProtocolRuntime.InitializeLinksFromConfig` walks `Routing.SerialInterfaces`.
   For an enabled line that path B does not own:
   - with `Framing = Slip` it builds a `CodecLink` over `SerialLinkTransport` (SLIP framing, not
     HDLC; not part of this question);
   - otherwise it builds a `SerialLinkConfig` from the flat fields (port, baud, `LapbWindowSize`,
     `LapbMaxRetries`, `LapbT1TimeoutMs`, `LapbT2TimeoutMs`, `LapbT3TimeoutMs`, `IsPrimary`,
     `ProtocolMode`) and calls `LinkManager.CreateSerialLink`.
2. `SerialLink` makes an `HdlcFramer` and a `LapbStation` (ITU dialect, `isDte = IsPrimary`, its
   own tick timer, events raised after its lock is released).
3. `Start()` opens the port itself with `System.IO.Ports.SerialPort` (RTS/CTS optional).
4. Bytes read go to the framer. A frame with a bad FCS is logged, counted and dropped; a good
   frame goes to `LapbStation`.
5. Each in-order I frame comes up as an opaque payload (`PayloadReceived`). The runtime's protocol
   detector decides X.25 or XMSG (called SINTRAN in the code) from `ProtocolMode`; X.25 goes to the engine from
   `EndpointForLink`, whose X.25 role comes from `LinkManager.GetX25Role`.
6. Sends go `SendData` -> LAPB I frame -> framer (FCS, byte stuffing) -> port.
7. When LAPB changes state the runtime only logs it and raises a status event
   (`OnLinkLapbStateChanged`). It does not build a fresh engine or send a Restart.

### Path B: `SerialTransport` + `SerialLapbLink`

1. For a line with a complete `X25Link` block, `CreateSerialTransport` builds a `SerialTransport`
   and the router registers it. `OpenSerialPortsRunByTransports` opens the port through the
   runtime's physical layer (not inside the transport).
2. The transport makes a `SerialLapbLink` with the `X25Link` options and a 250 ms tick timer
   (`LinkTickMs`). Tests can pass their own clock.
3. `Start()` sends a SABM with P=1 only when `InitiateLinkSetup` is true (X.25 2.4.4.1); otherwise
   it waits for the peer.
4. Bytes read go to `Feed` -> `HdlcDecoder` with `HdlcFramerOptions.X25`. Bad FCS, too short and
   aborted frames are dropped with no action (X.25 2.3.5.3 b, d, f); a frame whose address is not
   A or B is dropped and counted (2.3.5.3 e).
5. Each in-order I frame comes out of `PacketReceived` as one X.25 packet, to the line's own
   engine (`SerialEndpointFor`), whose role is `X25Link.Role`.
6. When the data link comes up, `OnSerialLinkStateChanged` builds a fresh engine and, on a DCE
   line, sends Restart Indication "Network operational" and runs T10 (X.25 4.6.5, 3.3.2, Table D.1).
7. `Stop()` sends DISC if the link is set up and drops it without waiting (the line is closing).

### Path C: `HdlcSerialSwitchPort`

1. Built by the switch from a `PortConfig` (`SwitchPortFactory`); it opens the serial device
   itself when the port starts and checks data bits, parity and stop bits.
2. Framing, LAPB and X.25 live in `HdlcSwitchPortBase`, shared with the TCP switch port
   `HdlcTcpSwitchPort`; only the line differs.
3. LAPB is `LapbStation` (the same wrapper path A uses), primary unless the port is DCE
   (`HdlcSwitchPortBase.cs:208`-`:209`). The X.25 side is DTE unless the port is DCE or between
   networks (`:180`).
4. If the device cannot be opened the port stops; if the line drops it tries again every
   `RedialDelay` ms.
5. Packets go to the switch's routing, not to the runtime's X.25 engines.

## What each can do that the other cannot

| Point | Path A `SerialLink` | Path B `SerialLapbLink` |
|---|---|---|
| Bytes on the wire | Byte-stuffed HDLC, FCS-16, escapes 0x7E, 0x7D and all bytes below 0x20. | Same as A. |
| HDLC framing and FCS | Shared HDLC engine through the `HdlcFramer` adapter. Bad FCS dropped. | Shared HDLC engine directly (`HdlcDecoder`, `HdlcFramerOptions.X25`). Bad FCS, runts, aborts dropped. |
| Wrong-address frames | **Not verified** whether they are dropped; no address test in `SerialLink`. | Dropped and counted (2.3.5.3 e). |
| LAPB engine | Shared `LapbLayer`, ITU, through `LapbStation`. | Shared `LapbLayer`, ITU, directly. |
| LAPB role | `IsPrimary` (default true = DTE addresses). | `X25Link.Role`, no default on purpose. |
| Who starts the link | Nothing in the runtime calls `Connect`: `LinkManager.ConnectLapb` has no caller outside its own class (grep of `src`). `LapbAutoConnect` is not passed to `SerialLinkConfig`. So the line only comes up if the peer sends SABM. **Not verified** on a real line. | `InitiateLinkSetup`, required, no default. |
| Timers | Own `Timer` in `LapbStation`. T1/T2/T3/N2/k from flat fields with defaults (3000/1500/0 ms, 10, 7). | 250 ms tick from the transport. T1/T2/T3/N2/k optional; left out means `LapbOptions` defaults. |
| X.25 engine | Runtime engine per link (`EndpointForLink`). | Runtime engine per line (`SerialEndpointFor`), one restart state and channel range for calls in and out. |
| X.25 role | `LinkManager.GetX25Role`, but the runtime builds `SerialLinkConfig` without `X25Role`, so it is always **DTE**; the config file cannot change it. BUGS already has "DTE cause on a link manager link". | `X25Link.Role`, set in config. |
| Restart when link comes up | None. | Fresh engine; DCE sends Restart Indication with T10. |
| Outgoing calls | Through the link payload send. **Not verified** end to end on a serial line. | `PlaceCallOnSerial` through the line's engine; the transport's own `PlaceCall` throws `NotSupportedException`. |
| XMSG payloads (called SINTRAN in the code) | Yes, via `ProtocolMode` and the detector. | No: every I frame is treated as an X.25 packet. |
| SLIP framing | Yes, as a sibling (`CodecLink`). | No. |
| Monitoring | `ILapbCapable`: LAPB state, sequence numbers, LAPB statistics, frame events, inject/send raw frames. | `IsUp`, HDLC counters, wrong-address count, transport counters. |
| Opens the port | Itself. | Runtime physical layer. |
| Thread safety | One lock in `LapbStation`, events after release. | One lock in `SerialLapbLink`, writes/packets/state queued and sent after release. |
| Tests | `LinkContractTests.SerialLink_RepeatedStatus_RaisesNoEvent`, `LinkManagerTests.CreateSerialLink_ValidConfig_ReturnsLink` (construction and status only). The LAPB engine itself is covered by `LapbStationTests` and the HDLC adapter by `HdlcFramerTests`. No test runs X.25 calls over a `SerialLink`. | `SerialIncomingCallTests`: 38 tests (`[Test]`/`[TestCase]` lines) covering framing, FCS, roles, link set-up, restart, T10, incoming and outgoing calls over an in-memory line. |
| Who uses it | Any serial line in the runtime config without a complete `X25Link` block. That is the default, since `X25Link` is null when not set. | Only lines whose config has `X25Link` with both `Role` and `InitiateLinkSetup`. |

**Not verified:** whether any config file in use actually sets `X25Link`. A search of the JSON
files under `src` found no `SerialInterfaces` or `X25Link` entries.

Path C, `HdlcSerialSwitchPort`, on the same points:

| Point | Path C `HdlcSerialSwitchPort` |
|---|---|
| Bytes on the wire | Byte-stuffed HDLC, FCS-16, escapes only 0x7E and 0x7D. |
| HDLC framing and FCS | Shared HDLC engine directly; bad FCS, runts, overlong and aborted frames dropped and counted. |
| LAPB engine | Shared `LapbLayer` through `LapbStation` (same wrapper as A). |
| LAPB and X.25 role | From the port's `Mode` (DTE / DCE) and `BetweenNetworks`. |
| Opens the port | Itself; reopens every `RedialDelay` ms after the device goes away. |
| Line settings | Baud, data bits (7 or 8), parity, stop bits checked at start. |
| X.25 engine | The switch's own, with the switch routing table; not the runtime's. |
| Monitoring | `IMonitoredSwitchPort`, `GetLinkSnapshot` (link ups, resets, counters). |
| Tests | `HdlcSerialSwitchPortTests` (11 `[Test]`/`[TestCase]` lines) and `SwitchPortFactoryTests`. |
| Who uses it | A switch config port of the serial HDLC kind (`SwitchPortFactory.cs:69`). |

Path C is not a copy of A or B: it is a switch port, and the switch has its own TCP twin
(`HdlcTcpSwitchPort`) on the same base class. Merging it with the runtime paths would mean merging
the switch and the runtime, which is a bigger question than this one.

## What merging would gain and what would be lost

### Merge into path B (drop `SerialLink` from the runtime)

Gain:
- One serial X.25 path, with the stated role, the stated link set-up, the DCE restart, the address
  check and the 38 tests.
- The "DTE always" problem on serial lines goes away.

Lost unless carried over:
- XMSG payloads over a plain serial HDLC line, told apart from X.25 frame by frame (`ProtocolMode`).
- The `ILink` / `ILapbCapable` view of the line: anything that lists links, reads LAPB state or
  injects frames through `LinkManager` would no longer see serial lines. **Not verified** which
  callers (management, CLI, monitor) depend on that for serial lines.
- Config: a line set up from the flat fields would need an `X25Link` block. No old configs need
  to keep working (Ronny, 2026-12-03: nothing released, no backward compatibility).
- `SerialLink` itself is public in `RetroIO.Link` and may be used outside the runtime. **Not
  verified** (nothing in this repository other than the runtime and tests constructs it).

### Merge into path A (drop `SerialLapbLink`)

Gain: one serial class in the `ILink` family, same view as TCP LAPB and XOT links.

Lost unless carried over: the configurable X.25 role, the explicit link set-up choice, the DCE
restart on link up, the address check, the per-line engine for outgoing calls, and the tested
behaviour in `SerialIncomingCallTests`. Path A would need all of those added and tested first.

### Keep both

Gain: nothing breaks. Cost: two wrappers to keep in step; a user picks one by whether `X25Link` is
present, which is not obvious from the config.

## Recommendation

Recommendation, not a decision: make **path B the one X.25 serial path in the runtime**, and leave
**path C as the switch's serial port**. Before path A stops being used for X.25:

1. Path B (or the runtime) can carry XMSG payloads on a serial line, or Ronny confirms nobody
   runs XMSG over a plain serial HDLC line in the runtime.
2. The serial line shows up in the same link list and LAPB status that `LinkManager` gives for
   other links, or Ronny confirms that is not needed.
3. A serial line with no `X25Link` block fails at start-up with a clear message naming the missing
   role and set-up choice (no silent default; no old configs to keep, so no fallback to path A).
4. All three paths keep byte-stuffed HDLC, as Ronny said. Choose one escape rule for sending (all
   control bytes, as A and B, or only 0x7E/0x7D, as C) once the hardware box's needs are known, so
   that every path sends what the box accepts.

Reasons: path B is the one with the explicit X.25 rules and the tests that failed first; path A on a
serial line can only be DTE and never starts the link itself. Path C already has a set role and its
own tests, and belongs to the switch, not the runtime.

## Plan for one path

The plan for one serial X.25 component shared by the runtime and the switch, with other doubled code
found on the way, is in [SERIAL-X25-ONE-PATH-PLAN.md](SERIAL-X25-ONE-PATH-PLAN.md).

## Open questions for Ronny

1. Answered 2026-12-03: X.25 and XMSG are never on one line at the same time, so the frame-by-frame check that tells them apart is dropped. This says nothing against SINTRAN machines using X.25: a SINTRAN machine may use X.25, X.21, XMSG and maybe IBM HDLC.
   If yes, path A's protocol detection must be kept or moved.
2. Should a serial line still appear in the link manager's list and LAPB status (management,
   monitor, CLI) after a merge?
3. Answered 2026-12-04: the hardware box decodes byte stuffing by the specification, escaped low bytes or not.
   It decides whether it takes escaped bytes below 0x20 (A and B send them, C does not), what it
   does with the FCS, and which serial settings it needs.
4. Should path C stay a separate switch port (recommended above), or be part of the same merge?
5. Is `SerialLink` used by any program outside this repository? If so, it stays as a class even if
   the runtime stops using it.
