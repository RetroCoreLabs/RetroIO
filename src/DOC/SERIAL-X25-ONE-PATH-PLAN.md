# One serial X.25 path for the runtime and the switch: plan

**Finished (2026-12-05). Nothing is outstanding; this file is kept as the record of the analysis and of Ronny's answers.**

Done, in order: the XOT header in one place (3176016); the shared line `HdlcLapbLine` (e979d2e); the runtime's
serial transport and every X.25 serial line on it (ef18df5, 40bf5d5); the switch's serial and TCP trunk ports
(5fa6c57); the runtime's TCP LAPB link (4b39b78); the old serial classes removed (d227dc2); RetroX25's serial
window (RetroX25 35c10b8); the full suite run with 0 failures. Finding 3 below, the serial port openers, was
merged on 2026-12-05 as Ronny chose: one `SerialPortOpener` in `RetroIO.Link` used by `Serial.cs`, the SLIP line
and the switch serial port; the XMSG serial bridge keeps its own (another product line).

Written 2026-12-03 as an analysis, before any code was changed; the code has been changed step by step since (see above). It builds on
[SERIAL-X25-PATHS-ANALYSIS.md](SERIAL-X25-PATHS-ANALYSIS.md), which describes the three paths as they
are today. Names used here:

- **path A**: `src/RetroIO.Link/src/Links/SerialLink.cs`, made by the link manager for the runtime;
- **path B**: `src/RetroIO.Protocols.X25.Runtime/src/Routing/SerialLapbLink.cs`, made by
  `SerialTransport.cs` for the runtime;
- **path C**: `src/RetroIO.Protocols.X25.Switch/src/Ports/HdlcSerialSwitchPort.cs` on top of
  `HdlcSwitchPortBase.cs`, the switch's serial port.

Every claim comes from the code, the git history or the tests, unless it is marked **not verified**.
Nothing in this plan removes code by itself. Taking out path A or path B is a separate question for
Ronny at the end (see "Open questions").

## Decisions already made by Ronny (2026-12-03)

- Byte-stuffed HDLC (0x7E flag, 0x7D escape, FCS-16) stays on serial lines. It feeds a hardware box
  that turns it into bit-stuffed HDLC for real machines.
- Escaping stays as it is per path: paths A and B escape every byte below 0x20 as well, path C only
  0x7E and 0x7D. So the one component needs an escaping setting per line.
- X.25 and XMSG are never on the same serial line at the same time. So the old link's per-frame
  check that tells X.25 frames from XMSG frames on one line (the code calls XMSG traffic "SINTRAN";
  the check looks for the 0x21 0x13 markers, `src/RetroIO.Link/src/Abstractions/ProtocolDetectionMode.cs:21`-`:26`)
  is not a feature to keep. This says nothing about which protocols SINTRAN uses: a SINTRAN machine
  may use X.25, X.21, XMSG and maybe IBM HDLC, and X.25 lines to SINTRAN machines are fully in scope.

## What the one component is

**One piece of code that owns a serial port and runs byte-stuffed HDLC and LAPB on it, and hands
whole X.25 packets up and takes whole X.25 packets down.** It holds no X.25 packet-layer state.

That last point is a rule, not a choice: `src/RetroIO.X25/README.md` line 19 says the X.25 project is
"the one place in RetroIO allowed to hold X.25 packet-layer state", and lines 100-101 say "nothing
else may carry X.25 packet-layer state". The runtime keeps its X.25 engine per line
(`X25Endpoint`, from `SerialEndpointFor`, `ProtocolRuntime.X25Endpoints.cs:533`), and the switch
keeps its own (`X25Layer` made in `HdlcSwitchPortBase.cs`, around line 200). The serial component only
carries their packets.

What each side does when the link comes up also stays with that side, because it is packet-layer
work:

- runtime, DCE line: drop the old engine, make a fresh one, send Restart Indication "Network
  operational" (`ProtocolRuntime.X25Endpoints.cs:586`-`:612`);
- switch: send Restart Request when LAPB is up (comment at `HdlcSwitchPortBase.cs:60`-`:63`).

## Where it should live: `RetroIO.Link`

Verified from the project files:

| Project | References |
|---|---|
| `RetroIO.Link` | `RetroIO.Lapb`, `RetroIO.Hdlc`, `RetroIO.Protocols.X25.Common` |
| `RetroIO.Protocols.X25.Runtime` | `RetroIO.Protocols.X25.Common`, `RetroIO.Link`, `RetroIO.Protocols.X25` |
| `RetroIO.Protocols.X25.Switch` | `RetroIO.Protocols.X25.Common`, `RetroIO.X25`, `RetroIO.Link`, `RetroIO.Protocols.X25.Routing` |

Reasons for `RetroIO.Link`:

1. Both the runtime and the switch already reference it, and neither references the other. Putting
   the component there adds no new project reference anywhere.
2. It already holds the pieces the component is made of: `LapbStation` (the wrapper over the shared
   LAPB engine, used today by path A and path C, `HdlcSwitchPortBase.cs:208`) and it references the
   HDLC project.
3. It does not reference `RetroIO.X25`, so it cannot grow X.25 packet state by accident. That keeps the
   README rule above true by construction.

Not chosen:

- **the runtime project**: the switch would have to reference the whole runtime;
- **the switch project**: the runtime would have to reference the switch;
- **a new project**: possible, but it would hold one class and reference the same three projects
  `RetroIO.Link` already does. Nothing gained. (A question for Ronny below, in case he wants it
  separate anyway.)

## Its interface

Written as what it does, not as final code. Names are proposals.

### Settings, given once when it is made

| Setting | Values | Comes from today | Default |
|---|---|---|---|
| Port name | text | all three | none, required |
| Speed | number | all three | none, required |
| Data bits, parity, stop bits | 8 / none / 1 or 2 | path C allows 7 bits and parity (`HdlcSerialSwitchPort.cs:173`-`:185`) | see open question 3 |
| Flow control | RTS/CTS or none | path A (`SerialLink.cs:133`), path C (`HdlcSerialSwitchPort.cs:188`, `:217`) | none, required |
| DTR on | yes | path C (`HdlcSerialSwitchPort.cs:220`); path B's port is opened with DTR and RTS on (`PhysicalLayer.cs:139`-`:140`) | always on |
| LAPB role: DTE or DCE addresses | DTE / DCE | path B `Role` (`SerialX25LinkOptions.cs:86`); path C port mode (`HdlcSwitchPortBase.cs:208`-`:209`) | none, required |
| Who sends the first SABM | this end / the other end | path B `InitiateLinkSetup` (`SerialX25LinkOptions.cs:91`, used at `SerialLapbLink.cs:206`); path C always sends it (`HdlcSerialSwitchPort.cs:87`) | none, required |
| Escaping when sending | all bytes below 0x20 plus 0x7E/0x7D, or only 0x7E/0x7D | paths A and B: all (`HdlcFramerOptions.X25`, `SerialLapbLink.cs:74`); path C: only the two (`HdlcSwitchPortBase.cs:109`-`:112`) | none, required (Ronny: leave as it is per path, so each caller states it) |
| LAPB timers and window: T1, T2, T3, N2, k | numbers | all three | the shared LAPB defaults |
| Wait before opening again after the device went away | milliseconds | path C, 2000 ms (`HdlcSwitchPortBase.cs:95`) | 2000 |

"None, required" means: no default on purpose, as path B already does
(`SerialLapbLink.cs:119` refuses options where role or start-up is missing). A missing or unusable value
is refused at start with the setting named, as path C already does (`HdlcSerialSwitchPort.cs:173`-`:190`).

### Given for tests only

- How to open the line. Path C already takes this as a function (`HdlcSerialSwitchPort.cs:61`, the
  real one is `OpenRealDevice` at `:208`), so a test hands in an in-memory stream and can make the
  open fail.
- A clock. Path B already takes one (`SerialLapbLink.cs:112`), so LAPB timer tests run without
  waiting.

### What it offers

| Towards the caller | What it does |
|---|---|
| Start | Opens the port; if it cannot, keeps trying every "wait before opening again" ms (path C behaviour). Sends SABM only if "who sends the first SABM" is this end. |
| Stop | Sends DISC if the link is up, closes the port, stops trying to open it (path B `SerialLapbLink.cs:221`, path A `SerialLink.cs` `Stop`). |
| Send packet | One X.25 packet out as one LAPB I frame. Answers "sent / not sent" (path B `SerialLapbLink.cs:305`). |
| Packet received (event) | One in-order I frame up as one packet (path B `SerialLapbLink.cs:140`). |
| Link state changed (event) | Up / down, raised outside the lock (path B `:146`; path C queues events and works them off on its tick). |
| Status and counters | Is the port open, is LAPB up, the LAPB state, HDLC counters, bad-address frames, open attempts, open failures, last error, last up and down times. This is the union of path B (`:151`, `:174`, `:182`) and path C (`HdlcSwitchPortBase.cs:306`-`:364`, `GetLinkSnapshot` at `:375`). |

### How the runtime uses it

`SerialTransport` makes one component per line instead of a `SerialLapbLink`, and listens to the same
two events it listens to today. `SerialTransport` keeps its public `LinkRole` and `IsLinkUp`
(`SerialTransport.cs:390`, `:398`), because RetroX25 reads them (see below). The runtime stops opening
these ports through its physical layer (`ProtocolRuntime.cs:1321`-`:1350`): the component opens its
own port.

### How the switch uses it

This is the harder side. Today the switch base class does framing, LAPB **and** X.25 in one class,
shared by the serial port and the TCP port (`HdlcSwitchPortBase.cs:40`-`:44`, `:85`; the serial
port only supplies a stream, `:253`-`:272`). Two ways:

1. **Serial only.** The serial switch port uses the component; the base class keeps its own framing and
   LAPB for the TCP port. Small change, but then framing and LAPB are wrapped twice again (once in the
   component, once in the base class for TCP), which is the kind of copy this work is meant to end.
2. **Split the base class (recommended).** Make the component work on any byte stream, with "open a
   serial port" as one way of getting the stream. The base class keeps only the X.25 side and talks to
   the component for both its serial and its TCP port. One framing-and-LAPB wrapper for everything.
   Bigger change: it touches the TCP switch port too, which has 18 tests
   (`HdlcTcpSwitchPortTests`).

Ronny decides (open question 1).

## Behaviour to keep, and what to drop

### Keep

| Behaviour | Where today |
|---|---|
| Byte-stuffed HDLC, FCS-16, the shared HDLC code | all three; `src/RetroIO.Hdlc/src/HdlcFramerOptions.cs:153` |
| Escaping per line: all control bytes, or only flag and escape | A and B: `SerialLapbLink.cs:74`; C: `HdlcSwitchPortBase.cs:109`-`:112` |
| Bad FCS, too short and aborted frames dropped and counted | B (2.3.5.3 b, d, f); C (`HdlcSwitchPortBase.cs:900`, `:907`); A counts bad-FCS frames (`HdlcFramer.cs:75` delivers them marked bad) |
| Frames with an address other than A or B dropped and counted (X.25 2.3.5.3 e) | B `SerialLapbLink.cs:392`, counter `:174` |
| LAPB role set in config, no default | B `SerialLapbLink.cs:119`; C `HdlcSwitchPortBase.cs:208`-`:209` |
| Who sends the first SABM set in config, no default | B `SerialLapbLink.cs:206`; C always sends it (`HdlcSerialSwitchPort.cs:87`) and will state it |
| DISC on stop when the link is up | B `SerialLapbLink.cs:221`; A `SerialLink.cs` `Stop` |
| The one shared LAPB engine | `LapbStation` (A, C) and `LapbLayer` direct (B) |
| Port reopened after the device goes away, every 2000 ms | C `HdlcSerialSwitchPort.cs:122`-`:155`, `HdlcSwitchPortBase.cs:95`. Not in A or B: I did not find any reopen in `SerialLink.cs` or `PhysicalLayer.cs` (**not verified** that no other code reopens them) |
| Serial settings checked at start, bad value refused with the key named | C `HdlcSerialSwitchPort.cs:173`-`:190` |
| RTS/CTS flow control as a choice; DTR on | A `SerialLink.cs:133`; C `:217`, `:220`; B port opened with DTR and RTS on (`PhysicalLayer.cs:139`-`:140`) |
| One lock, events raised after it is released | A (`LapbStation`); B (`SerialLapbLink`, queued writes and events) |
| Counters and link snapshot for monitoring | B `:151`-`:182`; C `HdlcSwitchPortBase.cs:306`-`:375` |
| Clock and line-opening hooks for tests | B `SerialLapbLink.cs:112`; C `HdlcSerialSwitchPort.cs:61` |

### Stays with the caller, not the component

| Behaviour | Where |
|---|---|
| Fresh X.25 engine on link up and down; DCE sends Restart Indication and runs T10 | runtime `ProtocolRuntime.X25Endpoints.cs:586`-`:612` |
| Restart Request when LAPB comes up; switch routing | switch `HdlcSwitchPortBase.cs:60`-`:63` |
| SLIP framing on a serial line (a `CodecLink`, not HDLC) | runtime `ProtocolRuntime.cs:535`-`:563`. Not X.25-over-HDLC; untouched by this plan |

### Drop, with the reason

| Behaviour | Where | Why |
|---|---|---|
| Telling X.25 frames from XMSG frames on one serial line (the code names XMSG traffic "SINTRAN") | A, via `ProtocolMode` (`ProtocolRuntime.cs:583`, detector at `:2826`) | Ronny: X.25 and XMSG are never on one line at the same time. SINTRAN machines using X.25 are not affected |
| Serial line always X.25 DTE, role cannot be set | A: `SerialLinkConfig` built without an X.25 role (`ProtocolRuntime.cs:567`-`:584`) | a role is now required |
| Line never starts LAPB itself | A: nothing calls `Connect` (see the paths analysis) | "who sends the first SABM" is now required |
| Two owners chosen by whether `X25Link` is present | `ProtocolRuntime.cs:527`, `:1310`-`:1313` | one component, one way |

Dropping a behaviour here means the new component does not do it. It does not mean deleting path A or
path B: that is open question 2.

## What changes

### RetroIO, runtime (`src/RetroIO.Protocols.X25.Runtime`)

- `SerialTransport.cs`: uses the component instead of `SerialLapbLink`; keeps `LinkRole`, `IsLinkUp`,
  `LinkStateChanged`.
- `ProtocolRuntime.cs`: every enabled HDLC serial line goes to a serial transport; the split at
  `:527` and the physical-layer opening at `:1321`-`:1350` are no longer used for these lines.
- `RuntimeConfig.cs` (`SerialInterfaceConfig`, line 533): the role, who starts, escaping and flow
  control become required for an HDLC line; a line missing one fails at start with the setting named.
  The flat LAPB fields (`LapbWindowSize`, `LapbT1TimeoutMs` and so on) and the `X25Link` block become
  one set. `IsPrimary` and `ProtocolMode` no longer matter for HDLC serial lines (SLIP still uses
  them).

### RetroIO, switch (`src/RetroIO.Protocols.X25.Switch`)

- `HdlcSerialSwitchPort.cs`: built on the component. Its public constructor that takes a port config
  stays, because RetroX25's tests call it.
- `HdlcSwitchPortBase.cs`: depends on open question 1.
- The switch port config gains an escaping key (today fixed at "only flag and escape") and a "who
  starts" key (today fixed at "this end").
- Done that way (2026-12-04): the keys are `starts_link = yes|no` and `escape_control = yes|no`, read
  only for `hdlc-serial`, with no default; a serial port without them is refused with the key named, and so
  is a serial port with other than 8 data bits or no parity. The TCP switch port has no keys for them and
  keeps what it always did, stated in its constructor: a DTE port starts the link, a DCE port waits, and
  only the flag and the escape are escaped. In RetroX25, `SerialHdlcLoopbackTests` and the two refusal
  tests (`EmbeddedSwitchRefusalTests`, `SwitchProgramRefusalTests`) build `hdlc-serial` ports without the
  two keys: the refusal tests now stop on the missing key before they reach the device; step 5 writes the
  keys in.

### RetroIO, tests

| Test file | Today | After |
|---|---|---|
| new, `tests/RetroIO.Protocols.X25.Tests` | - | the component on an in-memory line: both escape modes byte for byte, bad FCS, bad address, SABM choice, DISC on stop, reopen after the line goes away, settings refused by name, events outside the lock |
| `SerialIncomingCallTests.cs` | 38 cases; makes `SerialLapbLink` directly twice and the runtime twice | the two direct ones move to the component; the runtime cases stay and must pass unchanged |
| `HdlcSerialSwitchPortTests.cs` | 11 cases | must pass unchanged |
| `SwitchPortFactoryTests.cs` | 12 cases | must pass; new cases for the new keys |
| `HdlcTcpSwitchPortTests.cs` | 18 cases | must pass unchanged (only touched by way 2 of question 1) |
| `LapbStationTests.cs`, `HdlcFramerTests.cs` | 21, 11 cases | must pass unchanged |
| `LinkContractTests.cs`, `LinkManagerTests.cs` | build a `SerialLink` | unchanged while path A stays in the code |

### RetroX25 (read-only here; sibling repository)

- **Its serial line dialog never sets a role or a start-up choice.**
  `src/RetroX25.Desktop/ViewModels/SerialInterfaceEditDialogViewModel.cs` lines 176-188 fill name,
  port, speed, data bits, parity, stop bits, framing, remote machine and description only. So every
  serial line made in the RetroX25 desktop today goes to path A (DTE, never starts the link). The
  dialog needs fields for role, who starts, escaping and flow control.
- `MainWindowViewModel.cs` lines 479-492 and 581-584, `LinkStatusWindowViewModel.cs` lines 150-151
  and 383-385, and `Services/StatisticsReader.cs` line 525 read `SerialTransport.LinkRole` and
  `IsLinkUp`. They keep working if those two stay. The text "no LAPB link configured (raw bytes only)"
  (`MainWindowViewModel.cs:485`) can no longer happen for an HDLC line.
- `LinkStatusWindowViewModel.cs:365` shows a link's protocol mode; for serial lines that goes away.
- `src/tests/RetroX25.Tests/SerialHdlcLoopbackTests.cs` lines 556-633 make the switch serial port
  from a port config on two real COM ports. Category `SerialLive`; it ignores itself when the ports are
  missing (line 67). Unchanged if the constructor stays; it can only be proved on a machine with the
  two ports (**not verified** which machine has them).
- Config files: all eight samples under `src/docs/config-samples` and `src/demo/x75-countries` have
  `"SerialInterfaces": []`, so none need editing. No switch `.ini` under `src/demo` or `src/docs` uses
  a serial transport (searched for `transport =` lines: only `xot` and `hdlc-tcp` found).

## Order of steps

Each step builds and its tests pass before the next starts. One suite run per step.

1. **Add the component to `RetroIO.Link`, used by nothing.** New test file as in the table above;
   write the tests first and see them fail. Proof: the new tests, plus the full
   `RetroIO.Protocols.X25.Tests` run unchanged.
2. **Switch serial port on the component** (way 1 or way 2 of question 1). Escaping key defaults to
   nothing; the existing port configs get "only flag and escape" and "this end starts" written in.
   Proof: `HdlcSerialSwitchPortTests` (11), `SwitchPortFactoryTests` (12 plus new),
   `HdlcTcpSwitchPortTests` (18), and in RetroX25 `RetroX25.Tests` builds; `SerialHdlcLoopbackTests`
   on a machine with the COM pair.
3. **Runtime serial transport on the component.** `SerialTransport` swaps `SerialLapbLink` for the
   component and opens its own port. Proof: `SerialIncomingCallTests` (38), with its two direct cases
   moved to the component.
4. **Every HDLC serial line in the runtime goes to the serial transport; missing settings fail at
   start.** New test: a line with no role, or no start-up choice, or no escaping, fails at start with
   that setting named. Proof: that test, the whole `RetroIO.Tests` and `RetroIO.Protocols.X25.Tests`.
   After this step path A is no longer chosen for X.25 lines but is still in the code.
5. **RetroX25 desktop**: dialog fields for role, who starts, escaping, flow control; status texts.
   Proof: `RetroX25.Desktop.Tests` (window smoke tests) and `RetroX25.Tests`.
6. **Only if Ronny says so**: take out path B's `SerialLapbLink` (then unused) and path A's
   `SerialLink` with `LinkManager.CreateSerialLink` and `ProtocolRuntime.CreateSerialLink`
   (`ProtocolRuntime.cs:387`). Not part of this plan's work without his word.

## Not verified

(The hardware box question is settled: Ronny, 2026-12-04, says the box decodes byte stuffing by the
specification, with or without escaped low bytes. Escaping control bytes only matters where a TCP or
serial path in between might act on control codes, which is why the per-line escaping setting stays.)


- Whether anything uses 7 data bits or parity on purpose on a switch serial port.
- Whether any program outside RetroIO and RetroX25 makes a `SerialLink` or a `SerialLapbLink`.
- That no code reopens a path A or path B port after the device goes away (not found in the code read).
- How `SerialHdlcLoopbackTests` behave on real COM ports after step 2.

## Open questions for Ronny

1. **Switch side.** The switch keeps its framing and LAPB in the same class as its X.25 code, shared by
   its serial port and its TCP port. Should the one component replace that for the **serial port
   only** (smaller, but framing-and-LAPB code stays twice: once for serial, once for the switch's TCP
   port), or for **both the switch's serial and TCP ports** (recommended: one copy everywhere, but the
   TCP switch port is changed too)?
2. **Removing the old serial code.** Once the runtime and the switch both use the one component, the
   old link-manager serial link (path A) and the runtime's own serial LAPB class (path B) are unused.
   Should they be taken out, or left in place?
3. **7 data bits and parity.** The switch's serial port accepts 7 data bits and parity today, but
   byte-stuffed HDLC needs all 8 bits of every byte. Should the one component refuse anything but
   8 data bits, no parity, or keep accepting them?
4. **Where it lives.** The plan puts the component in the existing link project, which both the
   runtime and the switch already use. Is that right, or do you want it in a project of its own?

## Other code that does the same job twice

Ronny asked, 2026-12-03, for other doubled code to be found while doing this. Found by listing every
place that makes a LAPB engine, an HDLC encoder or decoder, an XOT header or a serial port, then
reading each one. Nothing has been changed.

### 1. The XOT header is built by hand in four places, though a shared encoder exists

XOT (X.25 over TCP, RFC 1613) puts a 4-byte header in front of each packet: version 0x0000, then the
length. A shared encoder exists: `src/RetroIO.Link/src/Links/Framing/XotFrameCodec.cs` (version
constant line 37, header write line 147). The old link (`XotLink.cs:70`) and the switch
(`XotSwitchPort.cs:2309`) use it. The runtime's router does not. It builds and reads the header by hand in:

- `src/RetroIO.Protocols.X25/src/Routing/XotClientTransport.cs` (write :795, read and version check :826-:843);
- `src/RetroIO.Protocols.X25/src/Routing/XotServerTransport.cs` (write :884-:887);
- `src/RetroIO.Protocols.X25/src/Routing/XotPeerTransport.cs` (write :287, read :331-:332);
- `src/RetroIO.Protocols.X25.Runtime/src/Layers/PhysicalLayer.cs` (header length :711, reader :745-:769).

This doubling has already cost a bug: `tests/RetroIO.Protocols.X25.Tests/XotTransportHeaderTests.cs`
explains that two of the transports used to read on after a bad header, from the wrong place, "and
every packet after it was rubbish". The router's project already references `RetroIO.Link`, so it can
use the shared encoder with no new reference. **Recommended first clean-up**: small, low risk, with
tests already in place.

### 2. LAPB over TCP is the same twin as LAPB over serial

`src/RetroIO.Link/src/Links/TcpLapbLink.cs` (761 lines, used by the runtime through the link
manager) and `src/RetroIO.Protocols.X25.Switch/src/Ports/HdlcTcpSwitchPort.cs` (249 lines, plus the
switch base class) both run byte-stuffed HDLC and LAPB over a TCP connection. It is the same split as
paths A and C on serial. If the one component works on any byte stream (way 2 of question 1), it
covers these two as well, with no extra design work.

### 3. Five pieces of code open a serial port

`src/RetroIO.Link/src/Links/SerialLink.cs` (path A), `src/RetroIO.Link/src/Physical/Serial.cs` (used by
the runtime's physical layer for path B), `src/RetroIO.Link/src/Links/SerialLinkTransport.cs` (SLIP),
`HdlcSerialSwitchPort.cs` (path C) and `src/RetroIO.Protocols.Xmsg.Live/src/SerialBridgeTransport.cs`
(XMSG). Each sets up the port slightly differently: DTR on or not, RTS/CTS or not, reopen or not
(see the "Keep" table). One "open this serial port with these settings, and open it again if it
goes away" piece in `RetroIO.Link` would serve all of them. The XMSG one belongs to another product
line, and moving it is a separate choice.

### Looked at and NOT doubled

- `src/RetroIO.Link/src/Links/HdlcFramer.cs` and `src/RetroIO.Link/src/Links/Framing/HdlcFrameCodec.cs`
  both wrap the shared HDLC code, but they do different jobs: the framer adds and checks the FCS
  itself, the codec frames only (`HdlcFramerOptions.FramingOnly`, line 54) because its link owns the
  FCS.
- The XMSG code makes its own LAPB engines (`CosmosLink.cs`, `XmsgNodeService.cs`), but on the one
  shared engine (`LapbLayer`). That is use, not a copy.

## Insight

- **The protocol rules are not doubled. The wrappers are.** HDLC, LAPB and X.25 each exist once. What
  is doubled is the layer that joins "a port or socket" to "LAPB" and passes packets up. Today the
  runtime and the switch each have their own version of that layer, for serial and for TCP, and the
  router has a third way of framing XOT. Every bug found so far in this area (DTE always, no SABM,
  XOT read-on after a bad header) lived in one copy and not in the others.
- **The right line to cut at is "bytes in, packets out".** Below it: port or socket, framing, FCS,
  LAPB. Above it: X.25, which by the project's own rule may live only in `RetroIO.X25`. A component
  cut there can be shared by the runtime and the switch without either one knowing the other.
- **The RetroX25 desktop has never used path B.** Its serial dialog cannot set a role, so every
  serial line it makes is a path A line: always DTE, never starts the link. The tested path is the one
  its users cannot reach.

## Options and suggestion

| Option | What happens | Cost |
|---|---|---|
| **A. Serial only** | One serial component in `RetroIO.Link`; runtime and switch serial use it | Smallest. TCP LAPB stays doubled (finding 2) |
| **B. Any byte stream (suggested)** | One "HDLC + LAPB over a stream" component; serial and TCP are only ways to get the stream; runtime serial, runtime TCP, switch serial and switch TCP all use it | Larger. Touches the switch's TCP port and its 18 tests, and the runtime's TCP link. Removes both twins at once |
| **C. Leave the three paths** | Nothing changes | Path A keeps being what RetroX25 users get |

Suggestion: **do finding 1 (XOT header) first** as a warm-up: it is small, has tests, and fixes a
known source of bugs. **Then option B**, in the order of steps above, with the RetroX25 dialog fix
(step 5) brought forward if Ronny wants RetroX25 users on the tested path soon.

## Ronny's answers (2026-12-03)

1. Scope: **serial and TCP**. One component runs framing and LAPB over any byte stream, for the
   runtime and the switch (option B, way 2 of question 1).
2. Old code: **remove** the old link-manager serial link and the runtime's own serial LAPB class
   once everything passes on the new component (step 6).
3. Data bits: **8 data bits, no parity only**. Anything else is refused at start with the setting named.
4. XOT header: **fix first**. The four hand-built copies use the shared encoder before the serial
   work starts.
