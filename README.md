# RetroIO

**Storage, filesystems and communications for retro computing** — the library half of
[RetroCore Labs](https://github.com/RetroCoreLabs). Sixty-four NuGet packages that read and write
the disk formats, and speak the network protocols, of machines built between roughly 1975 and 1995.

[![build](https://github.com/RetroCoreLabs/RetroIO/actions/workflows/build.yml/badge.svg)](https://github.com/RetroCoreLabs/RetroIO/actions/workflows/build.yml)
[![packages](https://github.com/RetroCoreLabs/RetroIO/actions/workflows/publish.yml/badge.svg)](https://github.com/RetroCoreLabs/RetroIO/actions/workflows/publish.yml)
[![licence](https://img.shields.io/github/license/RetroCoreLabs/RetroIO)](LICENSE)

[Packages](#the-package-families) · [Prerequisites](#prerequisites) · [Tools](#the-tools) · [Building](#building) · [About the formats and protocols](#about-the-formats-and-protocols) · [API reference](https://retrocorelabs.github.io/RetroIO/)

```powershell
dotnet add package RetroIO.Storage.Ndfs
```
## How this code was written

Some of the code in this repository was written with the help of AI, mostly Claude (Anthropic).
Ronny Hansen directs the work, tests it against real hardware and emulators, and is responsible for
what is in the repository. We say so plainly so you know what you are using.

## Why it exists

Retro hardware is reachable in two ways: through its **storage** and through its **wire**. A
Norsk Data ND-100 keeps its files in NDFS; a Commodore 64 in D64; a BBC Micro talks Econet; an
ND machine talks X.25 and XMSG. Each of those formats and protocols is described somewhere, but
there was nothing you could install that implements them, and the real machines differ from
their manuals in the details.

RetroIO is where that work is done once. Before it, the same NDFS reader existed three times
in three projects, each with different bugs, and the X.25 stack could not be used by anything but
the program it was written inside. Now a file manager, a server, a switch and a diagnostic
tool all use the same packages, so a fix to the XMSG code reaches all of them.

It is also the split between **library and application**. No package has a `Main`; the programs
are in `src/tools/` and in the app repositories. That is what lets an X.25 conformance test drive
the packet layer with no sockets, and lets the same code run in a desktop app, a Windows service
and a console tool.

## What you can use it for

- **Read and write old disk images**: NDFS, D64/T64/TAP/CRT/PRG/P00, DragonDOS, FAT12/16/32,
  V7, FFS, DECB, OS-9 RBF, CP/M, IBM CKD disk images (2311 to 3390) and more, without knowing
  their on-disk layouts. Make blank disks of every format that writes, and copy text in and out
  with the machine's own rules (CP/M Ctrl-Z, ND parity, PETSCII).
- **Serve files to a real 8-bit machine** over **TNFS**, to a BBC Micro over **Econet/AUN**, or
  to a Dragon or CoCo emulator over **DriveWire**.
- **Build an X.25 network**: packet layer, LAPB, a switch, routing, monitoring, and XOT
  (X.25 over TCP, RFC 1613). Faults found by running it against a Cisco router are kept as tests
  (`SwitchOverXotTests`, `TadOverXotQBitTests`).
- **Talk to a SINTRAN machine** with **XMSG**: file access, chat, the XROUT name service, the
  request/response library, the kernel API a SINTRAN program would have called, and a node with
  HDLC lines and an Ethernet hub.
- **Talk to IBM systems**: SNA and SDLC decoding, the 3270 display station (TN3270), and a
  z/OSMF client for data sets and jobs.
- **Network an emulated machine**: put its network card on a built-in NAT, a real host adapter, a
  TCP link or a hub, and answer dial-up calls with a login and SLIP.
- **Put a management API on any of it**: REST plus SignalR push, with users, groups and a firewall.

---

## Status

Version `0.1.0`. A `v*` tag publishes the packages to GitHub Packages (the latest tag is
`v0.1.0-alpha.7`); for local work they go to the local folder feed as `0.1.0-local.<timestamp>`.
Nothing is on nuget.org yet, and `src/CHANGELOG.md` has only an `[Unreleased]` section so far.

- **Sixty-four packages and six programs.** The build treats every warning as an error
  (`TreatWarningsAsErrors` in `src/eng/build/Directory.Build.props`), so a build that passes has
  no warnings.
- **8,458 tests in 30 test projects**, run on 13 December 2026 with `dotnet test RetroIO.slnx -c Release`
  on Windows: 8,112 passed, 0 failed, 346 skipped.
- **Not measured:** the speed of any driver or protocol. No speed is claimed here because none
  has been measured.

### Known problems

The full list, with what is known about each, is `src/BUGS.md`. The ones a user meets first:

- **Some tests assert nothing.** Nine places in the tests call `Assert.Pass`; several only pass
  a message such as "Concept documented" (`NdfsSparseFileTests`) or "Iterator architecture
  successfully implemented" (`PacketDisplayIteratorTests`). Those count in the test total and
  prove nothing. `X25VectorTests` also passes a shared X.25 vector that is marked as a known
  failure.
- **Many real-image tests need images that are not in git.** Apart from the downloaded test set, they
  find their images through environment variables (see `src/eng/test-env.example.bat`) and skip when
  those are not set, so FFS and V7 have no active real-image test on GitHub.
- **Some tests fail now and then** in a full run; each is a row in the Tests part of `src/BUGS.md`.
- **DragonDOS is unchecked.** Its free-block count and extent handling were not compared with a real
  disk.
- **The Azure blob storage cannot delete folders or move anything.** Those calls throw
  `NotImplementedException` on purpose.

---
## Prerequisites

| # | Requirement | Needed for | How to check |
|---|---|---|---|
| P1 | .NET SDK as pinned in `src/global.json` | Everything | `dotnet --info` |
| P2 | PowerShell 7+ | `build.ps1` and the `eng\` scripts | `$PSVersionTable.PSVersion` |
| P3 | Nothing else | Building the libraries | There are no native dependencies |
| P4 | `src\eng\setup-test-data.ps1` run once | The tests that read the NDInsight XMSG notes, X.25 captures and the older image folder. It makes directory junctions one level above this repository, never inside it | `dir ..\demo\test-images` from the repository root |
| P4a | `src\eng\fetch-test-images.ps1` (or `src/eng/fetch-test-images.sh`) run once after cloning | The tests that need the real NDFS packs and the C64 images. The images are not in git; this downloads them and checks the SHA-256 in `src/eng/test-images.sha256`. Without them those tests are skipped | `dir src\tests\demo\test-images` |
| P5 | The image folder at `Documents\RetroFS\test-images` (under your user profile), or `RETROIO_DRAGON_TEST_IMAGES` | The Dragon and PC image tests | `dir` it — those images exist only there |
| P6 | Python 3 | `src\eng\gen-*.py` (the code generators in this repository), and `src\eng\check-docs.py` (the documentation checker) | `python --version` - on Windows the command is `python`; `python3` may not exist |
| P7 | A real machine or emulator | Only the live tests | See the app repos' manual test documents |

**CP/M test images** (for the CP/M driver, `src/PLAN.md` item 1) go in a `cpm` folder of the image
folder, one folder per machine (`c128`, `kaypro`, `amstrad`, `pcw`, `cpm86`, `osborne`, `tiki100`, `ibm3740`, `cpm3stamps`, `qx10`, `passwords`). Where
they come from:

| Machine | Source | What is there |
|---|---|---|
| Commodore 128 | [Funet CP/M archive](https://ftp.funet.fi/pub/cpm/) (file list: [ALLFILES](https://ftp.funet.fi/pub/cpm/ALLFILES)) | C128 CP/M programs as gzipped `.d64`, `.d71` and `.d81` images (Turbo Pascal, WordStar, MBASIC, HI-TECH C, Infocom games) |
| Kaypro II / 4 | [izkaypro on GitHub](https://github.com/ivanizag/izkaypro/tree/main/disks) | raw Kaypro images: CP/M 2.2 system disks, blank disks, applications and games (204800 bytes single-sided, 409600 double-sided, some with extra bytes at the end) |
| Amstrad CPC | [archive.org](https://archive.org) (the Infocom "cpm version" items, such as `Enchanter_1984_Infocom_cpm_version`) | CPC `.dsk` images (both the standard and the extended container) of CP/M games; take game and data disks only, the licence of CP/M system disks there is unclear |
| Amstrad PCW | [PCW 8256 games archive](https://8bitchip.info/oub/Amstrad%20PCW/) (linked from the cpcwiki forum) | PCW games as CPC-container `.dsk` images, 180 KB single-sided; some are copy-protected and do not follow the standard layout |
| IBM PC CP/M-86 | [archive.org item `cpm-86`](https://archive.org/details/cpm-86) | CP/M-86 1.00 for the IBM PC, 160 KB, as a raw `.IMG` and an ImageDisk `.IMD` of the same disk |
| IBM PC-XT CP/M-86 | [WinWorld, CP/M-86 1.x](https://winworldpc.com/product/cp-m-86) | CP/M-86 1.10 for the IBM PC-XT, 320 KB double-sided, raw `.IMG` and ImageDisk `.IMD` |
| Osborne 1 | [archive.org item `wizard-of-osz-osborne-imd-disks`](https://archive.org/details/wizard-of-osz-osborne-imd-disks) | Osborne user group disks, double density, as ImageDisk `.IMD` files |
| 8-inch IBM 3740 | [z80pack on GitHub](https://github.com/udo-munk/z80pack/tree/master/cpmsim/disks/library) (MIT licence) | `cpm22-1.dsk`, `cpm22-2.dsk`, `cpm3-1.dsk`, `cpm3-2.dsk`: CP/M 2.2 and CP/M 3 disks of the z80pack simulator, raw 256256 bytes |
| CP/M 3 date stamps | made here, 28 November 2026, with Digital Research's CP/M 3 in the z80pack simulator | `stamped-create-update.dsk`, `stamped-after-era-ren-pip.dsk`, `stamped-access-update.dsk`: blank 8-inch disks prepared with INITDIR and SET, files copied with PIP; what each holds is in `Cpm3StampTests` |
| CP/M 3 passwords | [archive.org PCWGotekUSB](https://archive.org/details/PCWGotekUSB) (`PCWGotekCollection1.2.zip`, no licence stated) | `living-daylights.dsk` (Domark's The Living Daylights, PCW, `Games/L/Living Daylights, The.dsk`) and `control-dentista-a.dsk` (a dental practice program, CPC data format, `Productivity/Databases/Control Dentista A.dsk`): the only two of its 739 disks protected with CP/M 3 passwords |
| Epson QX-10 | [electrickery.nl QX-10 disk library](https://electrickery.nl/comp/qx10/diskimages/) (`dunfield_qx10cpm.zip`) | Dave Dunfield's ImageDisk copies: `CPM2.IMD`, `CPMWS.IMD`, `C80BASIC.IMD`, `UNIFORM.IMD` (CP/M) and `TPM.IMD` (TPM-III, not CP/M) |
| TIKI-100 | [Tiki-100-emulator on GitHub](https://github.com/ovesennet/Tiki-100-emulator) (`src/plater`) | TIKO 4.01 boot disk, games disks, empty 90/200/400/800 KB disks and two 8 MB hard disks; an 800 KB disk with files (FD0054) comes from a private TIKI-100 disk library |

## Building

```powershell
# from the repository root
.\src\build.ps1                                # build, test, publish the programs in src/tools
powershell -File src\eng\publish-local.ps1     # pack to ../localfeed as 0.1.0-local.<stamp>
```

`build.ps1` runs the tests and **stops before publishing if any fail**. Useful switches:
`-SkipTests` when you know why, `-Clean`, `-FrameworkDependent` for small exes that need .NET
installed, `-Runtime linux-x64`. By default each program is published as one self-contained exe.

Every `dotnet` call it makes passes `-nodeReuse:false`. Do the same by hand: node reuse leaves
MSBuild workers behind that lock DLLs, and the next build then keeps the old binary without a
word while the tests report green against old code.

---

## Repository layout

| Folder | What is in it |
|---|---|
| `src/RetroIO.*/` | One folder per published package; inside each, `src/` is the code and `tests/` its own tests |
| `src/tests/` | Test projects that span several packages and so belong to none of them |
| `src/tools/` | The programs, never shipped as packages |
| `src/eng/` | Shared MSBuild files (`src/eng/build/`), the package icon, and the dev scripts |
| `src/DOC` | A tracked folder of **copies** of the public part of the NDInsight XMSG research notes (protocol registry, captured file-server traffic) that the XMSG tests read. The source of truth is NDInsight; see `src/DOC/README.md` |
| `src/tests/demo/test-images` | The disk-image test set. Not in git (listed in `.gitignore`); `src/eng/fetch-test-images.ps1` downloads it |
| `src/PLAN.md`, `src/BUGS.md` | The work still to do, and the known faults |

The repository root holds only `README.md`, `LICENSE` and the GitHub files. The solution
(`src/RetroIO.slnx`), the shared build settings (`Directory.*.props`), `global.json`,
`nuget.config` and `build.ps1` live in `src/`, so run `dotnet` from `src/`.

---

## The package families

Two sides of I/O, which is what the product is named for: **Storage** and **Protocols**. Everything
else supports them.

```mermaid
flowchart TB
    subgraph STORAGE["RetroIO.Storage.* - the disk side"]
        SCore["Storage.Core<br/>block devices, the<br/>filesystem abstraction"]
        SLocal["Storage.Local<br/>the format drivers"]
        SNdfs["Storage.Ndfs<br/>Norsk Data NDFS"]
        SProv["Storage.Providers"]
        SAzure["Storage.Azure"]
        SUtil["Storage.Utilities"]
    end

    subgraph PROTO["RetroIO.Protocols.* - the wire side"]
        Tnfs["Protocols.Tnfs"]
        DriveWire["Protocols.DriveWire"]
        Econet["Protocols.Econet"]
        X25["Protocols.X25.*<br/>ten packages"]
        Xmsg["Protocols.Xmsg.*<br/>seventeen packages"]
        Slip["Protocols.Slip"]
    end

    subgraph NET["RetroIO.Network.* - emulated networks"]
        Eth["Network.Ethernet"]
        Nat["Network.Nat"]
        Pcap["Network.Pcap"]
        Router["Network.Router"]
        DialUp["Network.DialUp"]
    end

    subgraph LINK["Link layer - shared by the wire protocols"]
        Hdlc["Hdlc"]
        Lapb["Lapb"]
        Link["Link"]
    end

    subgraph CROSS["Cross-cutting"]
        Ident["Identity"]
        Sec["Security.*"]
        Mgmt["Management.*"]
        Server["Server.*"]
    end

    X25 --> Link
    Xmsg --> Link
    Link --> Lapb --> Hdlc
    Tnfs --> SCore
    Econet --> SCore
    DriveWire --> SLocal
    SLocal --> SCore
    SNdfs --> SCore
    SProv --> SCore
    SAzure --> SCore
    Mgmt --> Ident
    Mgmt --> Sec
    Server --> SCore
    Nat --> Eth
    Pcap --> Eth
    DialUp --> Slip
    DialUp --> Nat
    DialUp --> Router

    classDef store fill:#9C27B0,stroke:#7B1FA2,stroke-width:2px,color:#fff
    classDef proto fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef link  fill:#4CAF50,stroke:#2E7D32,stroke-width:2px,color:#fff
    classDef net   fill:#1E88E5,stroke:#1565C0,stroke-width:2px,color:#fff
    classDef cross fill:#FFA726,stroke:#F57C00,stroke-width:2px,color:#000

    class SCore,SLocal,SNdfs,SProv,SAzure,SUtil store
    class Tnfs,DriveWire,Econet,X25,Xmsg,Slip proto
    class Eth,Nat,Pcap,Router,DialUp net
    class Hdlc,Lapb,Link link
    class Ident,Sec,Mgmt,Server cross
```

The diagram shows the main families; the IBM packages, `Storage.Ckd`, `Storage.Compression`
and `Telemetry` are in the tables below.

### Storage — the disk side

| Package | What it is | README |
|---|---|---|
| `RetroIO.Storage.Core` | The abstractions: block devices, volumes, directories, files. Everything else implements these | [README](src/RetroIO.Storage.Core/README.md) |
| `RetroIO.Storage.Compression` | Our own decoders for the compression old disk and tape image files use (bzip2), written from the published format | [README](src/RetroIO.Storage.Compression/README.md) |
| `RetroIO.Storage.Local` | The format drivers — the largest package here, and the one that knows D64 from DragonDOS | [README](src/RetroIO.Storage.Local/README.md) |
| `RetroIO.Storage.Ndfs` | Norsk Data NDFS: the filesystem an ND-100 boots from | [README](src/RetroIO.Storage.Ndfs/README.md) |
| `RetroIO.Storage.Ckd` | IBM count-key-data disk images, plain and compressed (CCKD), for 2311, 2314, 3330, 3340, 3350, 3375, 3380 and 3390 disks | [README](src/RetroIO.Storage.Ckd/README.md) |
| `RetroIO.Storage.Providers` | Mounting and provider resolution | [README](src/RetroIO.Storage.Providers/README.md) |
| `RetroIO.Storage.Azure` | Blob-backed storage, for serving images that are not on this machine | [README](src/RetroIO.Storage.Azure/README.md) |
| `RetroIO.Storage.Utilities` | Shared helpers the storage packages need | [README](src/RetroIO.Storage.Utilities/README.md) |

### Protocols — the wire side

| Package | What it is | README |
|---|---|---|
| `RetroIO.Protocols.Tnfs` | TNFS: filesystem-over-UDP, what an 8-bit machine with a network adapter speaks | [README](src/RetroIO.Protocols.Tnfs/README.md) |
| `RetroIO.Protocols.DriveWire` | DriveWire 4: Dragon and CoCo disk images served as virtual drives over TCP, for an emulator's Becker port | [README](src/RetroIO.Protocols.DriveWire/README.md) |
| `RetroIO.Protocols.Econet` | Acorn Econet over AUN, including a Level-3 file server and its `*` commands | [README](src/RetroIO.Protocols.Econet/README.md) |
| `RetroIO.Protocols.Slip` | SLIP (RFC 1055): line bytes to whole IP packets and back, for dial-up lines | [README](src/RetroIO.Protocols.Slip/README.md) |
| `RetroIO.Protocols.Telnet` | The telnet byte layer: commands, option negotiation (RFC 1143), subnegotiation; no socket of its own | [README](src/RetroIO.Protocols.Telnet/README.md) |
| `RetroIO.Protocols.Tn3270` | The IBM 3270 display station as a library, with no window and no network of its own | [README](src/RetroIO.Protocols.Tn3270/README.md) |
| `RetroIO.Protocols.Sna` | IBM SNA decoding: transmission and request/response headers, sense codes, XID and BIND, with a plain-words text form | [README](src/RetroIO.Protocols.Sna/README.md) |
| `RetroIO.Protocols.Zosmf` | A client for the z/OSMF REST data set and job routes, as served by mvsMF on MVS 3.8J | [README](src/RetroIO.Protocols.Zosmf/README.md) |
| **X.25 — ten packages** | Packet layer, client, common, host, switch, switch management, routing, monitor, NMC, runtime | [family index](src/RetroIO.Protocols.X25/README.md) |
| **XMSG — seventeen packages** | The ND messaging system: codec, kernel API, file access, chat, sync, Ethernet, HDLC, hub, node | [family index](src/RetroIO.Protocols.Xmsg/README.md) |

### Network — emulated network cards and dial-up

| Package | What it is | README |
|---|---|---|
| `RetroIO.Network.Ethernet` | The host side of an emulated network card: the backend interface, the registry that makes a backend from a setting, TCP, UDP-multicast and TAP links | [README](src/RetroIO.Network.Ethernet/README.md) |
| `RetroIO.Network.Nat` | The built-in NAT: DHCP, a gateway and a name server, internet through ordinary host sockets, port forwards; no administrator rights | [README](src/RetroIO.Network.Nat/README.md) |
| `RetroIO.Network.Pcap` | Puts an emulated card on a real host adapter through SharpPcap (Npcap, libpcap) | [README](src/RetroIO.Network.Pcap/README.md) |
| `RetroIO.Network.Router` | A small IPv4 router for an emulated dial-up provider: one point-to-point link per call | [README](src/RetroIO.Network.Router/README.md) |
| `RetroIO.Network.DialUp` | The answering side of a dial-up call: an optional text login, then SLIP to the NAT or the router | [README](src/RetroIO.Network.DialUp/README.md) |

### Link layer

| Package | What it is | README |
|---|---|---|
| `RetroIO.Hdlc` | HDLC framing: flags, transparency, frame check sequence | [README](src/RetroIO.Hdlc/README.md) |
| `RetroIO.Lapb` | LAPB, the X.25 data link layer, with both dialects | [README](src/RetroIO.Lapb/README.md) |
| `RetroIO.Sdlc` | IBM SDLC on top of `RetroIO.Hdlc`: a decoder that names every command and response, and primary and secondary station logic | [README](src/RetroIO.Sdlc/README.md) |
| `RetroIO.Link` | Links as a concept: serial and TCP-LAPB behind one interface (`XotLink` carries XOT) | [README](src/RetroIO.Link/README.md) |

### Cross-cutting

| Package | What it is | README |
|---|---|---|
| `RetroIO.Identity` | RetroIDP: GUID-based users, groups and external identity mapping | [README](src/RetroIO.Identity/README.md) |
| `RetroIO.Security` | The security abstractions | [README](src/RetroIO.Security/README.md) |
| `RetroIO.Security.Implementation` | Their concrete implementation | [README](src/RetroIO.Security.Implementation/README.md) |
| `RetroIO.Security.Firewall` | Rule-based access control for the protocol servers | [README](src/RetroIO.Security.Firewall/README.md) |
| `RetroIO.Management.Contracts` | The API's DTOs, depending on nothing | [README](src/RetroIO.Management.Contracts/README.md) |
| `RetroIO.Management.Api` | The REST API and the SignalR hub | [README](src/RetroIO.Management.Api/README.md) |
| `RetroIO.Management.Client` | A typed client for both of those | [README](src/RetroIO.Management.Client/README.md) |
| `RetroIO.Server`, `.Server.Core`, `.Server.Hosting` | Hosting a protocol server as a service | [Core](src/RetroIO.Server.Core/README.md) |
| `RetroIO.Telemetry` | One shape for the counters and the log of every RetroServer part, on a .NET Meter, ready for OpenTelemetry | [README](src/RetroIO.Telemetry/README.md) |
| `RetroIO.X25` | The clean X.25 codec: parse and build packets, no transport | [README](src/RetroIO.X25/README.md) |

---

## The tools

The programs in `src/tools/`, published by `build.ps1` to `src\publish\win-x64\`. Each has its own
README.

| Tool | What it is for |
|---|---|
| [ndfs-analyzer](src/tools/RetroIO.Tools.NdfsAnalyzer/README.md) | Inspect, verify and repair a Norsk Data NDFS image |
| [ndfs-password](src/tools/RetroIO.Tools.NdfsPassword/README.md) | Read, set and clear the passwords inside an NDFS image |
| [tnfs-stress](src/tools/RetroIO.Tools.TnfsStress/README.md) | Load and soak a TNFS server |
| [xmsg-echo](src/tools/RetroIO.Tools.XmsgEcho/README.md) | The smallest XMSG server and client, plugged into RetroServer's XMSG node over its program port: checks that a node is up and that programs can reach it |
| [xmsg-sync](src/tools/RetroIO.Tools.XmsgSync/README.md) | Copies files to and from a SINTRAN machine through RetroServer's XMSG node, and sends batch jobs |
| [retroio-demo](src/tools/RetroIO.Demo/README.md) | A worked example of the library surface |

---

## How the apps use it

Nothing references RetroIO by project. The app repos take it as **packages**, which keeps the
library honest: if an app needs a type that is not public, the package is wrong, not the app.

```mermaid
flowchart LR
    RIO["RetroIO<br/>64 packages"]
    PACK["src\eng\publish-local.ps1"]
    FEED["../localfeed<br/>0.1.0-local.&lt;stamp&gt;"]

    SRV["RetroServer<br/>server + RetroAdmin"]
    CMD["RetroCommander<br/>file manager"]
    X25["RetroX25<br/>X.25 apps"]

    RIO --> PACK --> FEED
    FEED --> SRV
    FEED --> CMD
    FEED --> X25

    classDef core fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef feed fill:#FFA726,stroke:#F57C00,stroke-width:2px,color:#000
    classDef app  fill:#2196F3,stroke:#1565C0,stroke-width:2px,color:#fff

    class RIO core
    class PACK,FEED feed
    class SRV,CMD,X25 app
```

---

## How it is tested

Thirty test projects and one shared-fixture project. Twenty-seven live beside the package they
test, in `src/<Package>/tests/`; the two that span packages live in `src/tests/`, and xmsg-sync's
tests in `src/tools/RetroIO.Tools.XmsgSync.Tests`.

| Project | Covers |
|---|---|
| `src/RetroIO.Storage.Local/tests` | The format drivers, against real disk images |
| `src/<Package>/tests` for the other packages | That package (Management.Api, DriveWire, Network.*, Sna, Sdlc, Tn3270, Telnet, Storage.Ckd, Zosmf and more) |
| `src/RetroIO.Protocols.Xmsg*/tests` | The XMSG codec, kernel API, Ethernet, hosting, hub, live, NDFS, node, plug-ins, programs, sync |
| `src/tests/RetroIO.Protocols.X25.Tests` | The X.25 stack across packages |
| `src/tests/RetroIO.Tests` | Everything that belongs to no single package |
| `src/tests/RetroIO.Protocols.Xmsg.TestSupport` | Shared fixtures, not a test project itself |

### One file, two implementations

`src/tests/x25-vectors/x25-vectors.json` holds X.25 conformance vectors shared by this stack and
the C emulator `x25emu`. When the two have to agree about bytes on a wire, add a vector there
rather than a test on one side only: a disagreement then fails a test instead of showing up on
a trunk between them.

---

## About the formats and protocols

If none of the names above mean anything, this is what they are.

Between roughly 1975 and 1995 every machine kept its files in its own on-disk format and
talked its own protocol, and almost none of them agreed. A **Norsk Data** ND-100 - a
Norwegian minicomputer used by universities, hospitals, banks and the military across
Scandinavia - stored files in **NDFS** and talked **XMSG** under the SINTRAN III operating
system, and **X.25** to reach other sites. A **Commodore 64** used **D64** floppy images. A
**BBC Micro** used **ADFS** and talked **Econet** on a school network. **TNFS** is the
modern protocol a retro machine with a network adapter uses to reach files over IP.

Much of that hardware still exists and some of it still runs. The formats are described in
manuals that are often wrong in detail, and handled by tools that are lost, tied to one
platform, or wrong in other ways. RetroIO has one implementation of each, and where the manual
and the real media disagree, the code comments say so, so the next person does not have to find
it out again.

---
## Conventions

- **Naming** is governed by `NAMING.md` in the workspace root, one level above this repository (so a path, not a link): package id = root namespace = folder
  name; `RetroIO.Storage.*` and `RetroIO.Protocols.*` are the two sides; nothing sits directly
  under `RetroIO.` unless it belongs to neither.
- **Diagrams** follow `MERMAID_COLOR_STANDARDS.md`, also in the workspace root. `python src/eng/check-docs.py` checks every link and diagram here.
- **The org is RetroCoreLabs.** `HackerCorpLabs` is retired and must not appear in anything new.
- Packages ship with **SourceLink** enabled through the shared `src/eng/build` props. Never disable it
  in an individual csproj.

## Contributing

See [CONTRIBUTING.md](.github/CONTRIBUTING.md) for how to get a build running, what the code is
expected to look like, and what will get a change sent back. A security problem goes through
[SECURITY.md](.github/SECURITY.md) and never a public issue.

## Licence

MIT. See [LICENSE](LICENSE).
