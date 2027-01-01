# RetroIO.Storage.Formats

## What it is

**The format drivers.** The largest package in RetroIO, and the one that knows a D64 from a DragonDOS
VDK from a SunOS FFS partition. Every filesystem and container RetroIO can read or write is implemented
here, over a block-device layer with caching, partitioning and copy-on-write overlays.

## Install

```powershell
dotnet add package RetroIO.Storage.Formats --prerelease
```

The package is on nuget.org as a pre-release version.

## Why you need it

This is the actual work. A format is documented in a manual that is thirty years old, contradicts itself
in two places, and omits the thing you need; the implementation that matches real images is the only
useful artefact. Doing it once, here, is why a file manager, a TNFS server and an Econet server all read
the same thirty formats.

Two design decisions shape the whole package, and both were corrections:

- **Geometry is data, not code.** There were once separate `D64Device`, `D71Device`, `D81Device` and PC
  floppy classes that differed only in numbers. `BlockDeviceDescriptor` plus `GenericBlockDevice`
  replaced all of them: track/sector with zone bit recording, CHS, or plain LBA, described rather than
  coded.
- **A driver is a thin composition.** `V7Driver` is "GenericBlockDevice + V7FileSystem" and nearly
  nothing else. The filesystems deliberately do **not** implement `IBlockFileSystem`, to avoid a circular
  dependency — the driver is what joins the two halves.

## What you can use it for

- Reading and writing vintage disk images — the table below is the real list.
- **Never touching the original**: `DeltaBlockDevice` overlays a delta file, so every write goes to the
  overlay and the base image is preserved byte for byte.
- Making **blank, valid** images: `CbmImageFactory` produces c1541-valid D64/D71/D81 by formatting
  through the real `Format` path; `PcImageFactory` does the same for FAT.
- **Directory art on Commodore disks**: `CommodoreDiskDriver.ReadRawDirectory`, `WriteRawName`,
  `InsertDelEntry`, `ReadRawDiskName`, `ReadRawDiskId` and `WriteRawDiskHeader` read and write names,
  the disk name and the disk id as the raw PETSCII bytes, and put a DEL entry at any place in the
  listing.
- Reading a partition out of a larger image: BSD disk labels, MBR, GPT and **Sun VTOC**.
- Caching for speed: `LruBlockCache` uses `ArrayPool` for zero-copy, with selectable write strategy.

## Prerequisites

| Requirement | Needed for | Notes |
|---|---|---|
| .NET 10 or .NET 11 | Everything | |
| `RetroIO.Storage.Core` | The contracts | |

## The formats

| Family | Driver | Filesystem | Read / write |
|---|---|---|---|
| Commodore disk | `CommodoreDiskDriver` | `CbmDosFileSystem` (2.x, 3.0, 10.0) | read/write — D64, D71, D81 |
| Commodore 1541 disk with raw tracks | `CommodoreDiskDriver` (.g64) | `CbmDosFileSystem` | read-only — files on tracks in the normal format; `G64Image` reads and writes the raw tracks |
| CMD hard disk | `CmdHdDriver` | `CbmDosFileSystem` in each partition (native, 1541, 1571, 1581) | read/write — DHD; partitions can be changed |
| Amiga floppy | `AmigaFloppyDriver` | `AmigaDosFileSystem` (OFS, FFS and their variants) | read/write — ADF, 880 KB and 1.76 MB |
| Amiga floppy, packed | `DmsDriver` (.dms) | `AmigaDosFileSystem` | read-only — every method; not with a password |
| Amiga hard disk | `AmigaHardDiskDriver` | `AmigaDosFileSystem` in each partition | read/write — HDF, with or without a Rigid Disk Block; partitions can be changed |
| Atari ST floppy | `PcFloppyDriver` (.st), `AtariMsaDriver` (.msa, packed) | `Fat12FileSystem` | read/write — 360, 720, 800 KB and 1.44 MB |
| Atari ST floppy with copy protection | `AtariStxDriver` (.stx) | `Fat12FileSystem` | read-only — disks that have normal files |
| Atari ST hard disk | `AtariHardDiskDriver` | `Fat16FileSystem` in each partition | read/write — images with the partition table of Atari (AHDI); partitions can be changed |
| ZIP archive | `ZipDriver` | container, folders | read-only — not with a password; also files packed with Shrink and Implode of PKZIP 1 |
| Amiga archive | `LhaDriver` (.lha, .lzh), `LzxDriver` (.lzx) | the files in the archive, with notes and protection bits | read; LhA methods lh0, lh1 and lh4 to lh7 |
| A single packed file of the Amiga | `PowerPackerFile` (PP20), `RobNorthenFile` (RNC) | none; they give the bytes | unpack; not with a password, and not programs that unpack themselves |
| Commodore tape archive | `T64Driver` | container, no track/sector | read |
| Commodore tape signal | `TapDriver` | one blob, presented as `TAPE.RAW` | read |
| Commodore cartridge | `CrtDriver` | each CHIP packet as an entry | read |
| Commodore program | `ProgramFileDriver` | PRG (load address + bytes), P00 (`C64File` wrapper) | read |
| Dragon 32/64, Color Computer | `DragonVdkDriver`, `DragonDskDriver`, `DragonDmkDriver` | `DragonDosFileSystem`, `DecbFileSystem`, `Os9RbfFileSystem` | read/write; folders on OS-9 disks |
| Tandy CoCo | — | `DecbFileSystem` | read |
| PC | `PcFloppyDriver` | `Fat12FileSystem`, `Fat16FileSystem`, `Fat32FileSystem` | read/write, subdirectories at any depth |
| UNIX V7 (1979) | `V7Driver` | `V7FileSystem` | read |
| 4.2BSD / SunOS | `FfsDriver` | `FfsFileSystem` | read |
| 2.11BSD | — | `BsdInode`, `BsdDirectoryEntry`, `BsdDiskLabel` | read |
| CP/M 2.2 and CP/M 3 | `CpmDriver` | `CpmFileSystem` (one file system, a layout per machine) | read/write, CP/M 3 date stamps and passwords, new blank disks |

CP/M layouts: C128 on 1541, 1571 and 1581 images and C64 CP/M 2.2 (Commodore's CXDISK and the C128
Z80 ROM); CP/M-86 on 160 and 320 KB IBM PC floppies; Kaypro II and 4 (ROM 81-232); Osborne 1 double
density; Amstrad CPC (system and data) and PCW 180K in DSK files; TIKI-100 90, 200, 400 and 800 KB and
the 8 MB hard disk (the TIKO kernel); the 8-inch IBM 3740 (Digital Research's CP/M 2.2 Alteration
Guide); Epson QX-10 in ImageDisk files. CP/M has no signature: a disk is found by trying each layout
that fits its size and keeping one whose directory makes sense, or by a mark the machine leaves (the
"CBM" boot sector, the "CP/M PLUS" header on a 1581, the DSK header). The source of each layout is in
its code comments, and every one is tested on real disks, most also by cpmtools. CP/M 3 passwords are
read, shown unscrambled and written (`SetPassword`, `SetLabelPassword`, `SetPasswordsEnabled`).

Containers: `ImdDiskImage` reads and writes ImageDisk (.IMD) files, keeping each sector's marks and
sizes; `AmstradCpmRecordMap` finds the sectors in a plain or extended CPC DSK file.

PC floppy sizes: 360 KB, 720 KB, 1.2 MB, 1.44 MB, 2.88 MB, plus arbitrary FAT partitions.
`PcHddPreset` carries the classic IBM fixed BIOS drive-type geometries (all 17 sectors per track).

PC hard-disk files: raw `.img` and `.hdd` (every byte a disk byte), and fixed VHD `.vhd` (the same
bytes followed by a 512-byte footer, Microsoft's VHD spec 1.0). `Images/DiskImageFile` recognises a
fixed VHD by its footer (the `conectix` cookie, disk type fixed, a correct checksum), not by its name,
and hands every driver only the bytes before the footer, so a write can never change it. A damaged,
dynamic or differencing VHD is refused with the reason. `Images/DiskImageConverter` converts raw to
fixed VHD and back, always into a new file; the disk shape for the footer comes from the partition
table or boot sector, or from the caller. Raw to VHD to raw gives the same file byte for byte.

## The block-device stack

```mermaid
flowchart TB
    FS["A filesystem:<br/>CbmDos, Fat12, V7, Ffs, DragonDos ..."]
    DRV["A driver<br/>thin: device + filesystem"]
    PART["PartitionBlockDevice<br/>offsets every LBA"]
    DELTA["DeltaBlockDevice<br/>writes go to an overlay;<br/>the base image is untouched"]
    CACHE["CachedBlockDevice<br/>LruBlockCache, ArrayPool"]
    GEN["GenericBlockDevice<br/>geometry from a BlockDeviceDescriptor"]
    FILE["The image file"]

    FS --> DRV --> PART --> DELTA --> CACHE --> GEN --> FILE

    classDef core  fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef ok    fill:#4CAF50,stroke:#2E7D32,stroke-width:2px,color:#fff
    classDef q     fill:#FFA726,stroke:#F57C00,stroke-width:2px,color:#000
    classDef media fill:#9C27B0,stroke:#7B1FA2,stroke-width:2px,color:#fff

    class FS,DRV core
    class PART,DELTA ok
    class CACHE q
    class GEN,FILE media
```

Each wrapper is optional and composable — that is the point. A read-only mount of one partition of a
cached image is three wrappers and no special case.

## Writing without risking the original

```mermaid
flowchart LR
    W["A write"]
    D{"Is the block<br/>already in the delta?"}
    DF["DeltaFileWriter<br/>full-block or diff-only"]
    BASE["The base image<br/>READ ONLY, never written"]
    R["A read"]

    W --> DF
    R --> D
    D -->|"yes"| DF
    D -->|"no"| BASE

    classDef core  fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef q     fill:#FFA726,stroke:#F57C00,stroke-width:2px,color:#000
    classDef ok    fill:#4CAF50,stroke:#2E7D32,stroke-width:2px,color:#fff
    classDef media fill:#9C27B0,stroke:#7B1FA2,stroke-width:2px,color:#fff

    class W,R core
    class D q
    class DF ok
    class BASE media
```

## Partition tables

| Manager | Format | Where the label lives |
|---|---|---|
| `BsdPartitionManager` | BSD disk label | sector 1 |
| `SunPartitionManager` | Sun VTOC | **sector 0** — unlike BSD |
| `MbrPartitionManager` | MBR | sector 0 |
| `PartitionDetectionService` | detects a Sun label, then BSD, then MBR (GPT is not read), from a file or a stream | |

`BsdEndianHelper` handles **PDP-11 middle-endian** 32-bit values (high word first, each word
little-endian) as well as big-endian for SunOS and SPARC. That is not a quirk to work around; it is what
the bytes are.

## Tests

The tests are in the repository: [`RetroIO.Storage.Formats/tests`](https://github.com/RetroCoreLabs/RetroIO/tree/main/src/RetroIO.Storage.Formats/tests).
They run against **real disk images**, which is the only test that means
anything for a format driver. A synthetic image proves the code reads what the code wrote.

## Licence

MIT. Names and descriptions of the BSD disk structures come from the header files of BSD (BSD-3-Clause,
The Regents of the University of California). See `THIRD-PARTY-NOTICES.txt` in the package.
