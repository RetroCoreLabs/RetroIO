# Two ways to run X.25 over a serial port: analysis

Written 2026-12-03 for the `src/BUGS.md` row "`SerialLink` and `SerialLapbLink`". Nothing has been
changed or removed. This file only describes what is there, so Ronny can decide.

Every statement below comes from the source, the git history or the tests, unless it is marked
**not verified**.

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
- A third serial X.25 path exists outside the runtime: the switch port `HdlcSerialSwitchPort` in
  `src/RetroIO.Protocols.X25.Switch/src/Ports/`. It is not part of the BUGS row, but it belongs in
  the same decision (see "Open questions").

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
X.25 from SINTRAN payloads by `ProtocolMode`) works on it the same way as on a TCP LAPB link or an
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
   detector decides X.25 or SINTRAN from `ProtocolMode`; X.25 goes to the engine from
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

## What each can do that the other cannot

| Point | Path A `SerialLink` | Path B `SerialLapbLink` |
|---|---|---|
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
| SINTRAN (non-X.25) payloads | Yes, via `ProtocolMode` and the detector. | No: every I frame is treated as an X.25 packet. |
| SLIP framing | Yes, as a sibling (`CodecLink`). | No. |
| Monitoring | `ILapbCapable`: LAPB state, sequence numbers, LAPB statistics, frame events, inject/send raw frames. | `IsUp`, HDLC counters, wrong-address count, transport counters. |
| Opens the port | Itself. | Runtime physical layer. |
| Thread safety | One lock in `LapbStation`, events after release. | One lock in `SerialLapbLink`, writes/packets/state queued and sent after release. |
| Tests | `LinkContractTests.SerialLink_RepeatedStatus_RaisesNoEvent`, `LinkManagerTests.CreateSerialLink_ValidConfig_ReturnsLink` (construction and status only). The LAPB engine itself is covered by `LapbStationTests` and the HDLC adapter by `HdlcFramerTests`. No test runs X.25 calls over a `SerialLink`. | `SerialIncomingCallTests`: 38 tests (`[Test]`/`[TestCase]` lines) covering framing, FCS, roles, link set-up, restart, T10, incoming and outgoing calls over an in-memory line. |
| Who uses it | Any serial line in the runtime config without a complete `X25Link` block. That is the default, since `X25Link` is null when not set. | Only lines whose config has `X25Link` with both `Role` and `InitiateLinkSetup`. |

**Not verified:** whether any config file in use actually sets `X25Link`. A search of the JSON
files under `src` found no `SerialInterfaces` or `X25Link` entries.

## What merging would gain and what would be lost

### Merge into path B (drop `SerialLink` from the runtime)

Gain:
- One serial X.25 path, with the stated role, the stated link set-up, the DCE restart, the address
  check and the 38 tests.
- The "DTE always" problem on serial lines goes away.

Lost unless carried over:
- SINTRAN payloads over a plain serial HDLC line (`ProtocolMode`).
- The `ILink` / `ILapbCapable` view of the line: anything that lists links, reads LAPB state or
  injects frames through `LinkManager` would no longer see serial lines. **Not verified** which
  callers (management, CLI, monitor) depend on that for serial lines.
- Config compatibility: a line that today works from the flat fields would need an `X25Link`
  block, and `Role`/`InitiateLinkSetup` have no default by design, so old configs would stop
  running X.25 until edited.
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

Recommendation, not a decision: make **path B the one X.25 serial path**, but only after:

1. Path B (or the runtime) can carry SINTRAN payloads on a serial line, or Ronny confirms nobody
   runs SINTRAN over a plain serial HDLC line in the runtime.
2. The serial line shows up in the same link list and LAPB status that `LinkManager` gives for
   other links, or Ronny confirms that is not needed.
3. Old configs without `X25Link` get a clear start-up error naming the missing role and set-up
   choice (not a silent default, since X.25 does not decide them).

Reasons: path B is the one with the explicit X.25 rules and the tests that failed first; path A on a
serial line can only be DTE and never starts the link itself.

## Open questions for Ronny

1. Does anyone run SINTRAN (not X.25) traffic over a plain serial HDLC line through the runtime?
   If yes, path A's protocol detection must be kept or moved.
2. Should a serial line still appear in the link manager's list and LAPB status (management,
   monitor, CLI) after a merge?
3. An old config with no `X25Link` block: should it fail at start-up with a clear message, or keep
   working on path A?
4. Should the switch's `HdlcSerialSwitchPort` (a third serial X.25 path, added 2026-11-13 in
   `f0e8d77`) be part of the same merge, or stay separate as a switch port?
5. Is `SerialLink` used by any program outside this repository? If so, it stays as a class even if
   the runtime stops using it.
