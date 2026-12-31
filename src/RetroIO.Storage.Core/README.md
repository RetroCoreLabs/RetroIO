# RetroIO.Storage.Core

## What it is

The storage abstractions — the interfaces and shared machinery every filesystem driver implements, plus
the **file source** contract (`IFileSource`) that presents a disk image, a folder or a server in one
shape, and the detection that works out what an unknown image actually is.

## Install

```powershell
dotnet add package RetroIO.Storage.Core --prerelease
```

The package is on nuget.org as a pre-release version.

## Why you need it

A D64 and a FAT12 floppy have nothing in common on disk. They have everything in common to a **caller**:
list a directory, open a file, read it, write it. `IFileSystemDriver` is that shared shape, and it is
what lets a file manager support thirty formats without thirty code paths.

Three problems this package solves that are easy to underestimate:

- **What is this file?** Nobody types "this is a DragonDOS VDK". `DiskImageDetector` works it out, and
  `DriverFactory` scores drivers by confidence rather than taking the first that says yes — because
  several formats are headerless and "might be" is the honest answer a driver should give.
- **Not every filesystem can do everything.** CBM DOS has no subdirectories; FAT has no CBM file types.
  `DriverCapabilities` and `FileSystemCapabilities` make that explicit, so a copy between two
  filesystems knows what it cannot carry — and `IExtendedAttributeSupport` is how the lost metadata is
  preserved rather than dropped.
- **Paths are an attack surface.** `PathNormalizer` implements RFC 3986 relative-reference resolution
  and dot-segment normalisation specifically to stop directory traversal, and `ISecurityContext` says
  who is asking.

## What you can use it for

- Writing a driver for a new format: implement `IFileSystemDriver` and a provider, and every RetroIO
  app supports it.
- **Opening anything with files in it the same way**: `IFileSource`, with each kind
  (`IFileSourceKind`) describing its own settings in a `FileSourceKindRegistry`, so a program builds its
  windows from the descriptions.
- Copying between any two sources with their properties: `FileCopy`, and a side file
  (`NAME.EXT.xat`, `SideFile`) where the target cannot hold them.
- Detecting a format and its partitions in **one call** (`DiskImageDetector`).
- Reading partitioned images: BSD disk labels, MBR and GPT (`PartitionDetector`).
- Describing a volume for a UI: `VolumeInfo` with titled sections, and `VolumeAllocationMap` for a
  "one pixel per unit" usage strip.
- Opening a ZIP file read-only as a file source: `ZipFileSource` in RetroIO.Storage.Providers.
- Persisting what was mounted: `UnifiedMountConfigStore` keeps the mounts the servers share (`mounts.json`).

## Prerequisites

| Requirement | Notes |
|---|---|
| .NET 10 or .NET 11 | |
| No other RetroIO package | This is the bottom of the storage stack |
| A disk image | For anything beyond the abstractions |

## The shape of it

```mermaid
flowchart TB
    APP["RetroCommander, RetroServer,<br/>a TNFS or Econet server"]
    SRC["IFileSource<br/>one shape for images, folders and servers"]
    REG["FileSourceKindRegistry<br/>every kind, with its settings described"]
    DRIVER["IFileSystemDriver<br/>the shape every format implements"]
    FACTORY["DriverFactory<br/>confidence-scored detection"]
    BLOCK["IBlockDevice<br/>sectors, with an addressing mode"]
    IMAGE["A disk image file"]

    APP --> REG --> SRC
    SRC --> DRIVER
    FACTORY --> DRIVER
    DRIVER --> BLOCK --> IMAGE

    classDef app   fill:#2196F3,stroke:#1565C0,stroke-width:2px,color:#fff
    classDef core  fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef q     fill:#FFA726,stroke:#F57C00,stroke-width:2px,color:#000
    classDef media fill:#9C27B0,stroke:#7B1FA2,stroke-width:2px,color:#fff

    class APP app
    class SRC,REG,DRIVER core
    class FACTORY q
    class BLOCK,IMAGE media
```

## Identifying an unknown image

```mermaid
flowchart TB
    FILE["An image file"]
    HINTS["DetectionHints<br/>filename, size, first bytes -<br/>read ONCE and given to every driver"]
    ASK["Every registered provider scores it"]
    BEST{"Highest confidence?"}
    PART{"A partition table?<br/>BSD label, MBR, GPT"}
    DRV["A driver, mounted"]
    NONE["Unrecognised"]

    FILE --> HINTS --> ASK --> BEST
    BEST -->|"a clear winner"| PART
    BEST -->|"nothing scores"| NONE
    PART -->|"yes"| DRV
    PART -->|"no"| DRV

    classDef media fill:#9C27B0,stroke:#7B1FA2,stroke-width:2px,color:#fff
    classDef core  fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef q     fill:#FFA726,stroke:#F57C00,stroke-width:2px,color:#000
    classDef ok    fill:#4CAF50,stroke:#2E7D32,stroke-width:2px,color:#fff
    classDef bad   fill:#F44336,stroke:#C62828,stroke-width:2px,color:#fff

    class FILE media
    class HINTS,ASK core
    class BEST,PART q
    class DRV ok
    class NONE bad
```

**`DetectionHints` reads the file once** and hands the same bytes to every driver. That matters: without
it, thirty providers each open and read the image, which on a large file is thirty times the I/O for the
same answer. A format whose mark lies past those bytes (the track 40 header of a 1581 CP/M disk, the
DragonDOS allocation map on track 20) reads just that sector through `DetectionHints.TryReadAt`,
which works the same for a file and for a stream. Detection from a stream also looks inside a
partition table when nothing matches at the start, so it finds what detection from a file finds.

## Blank disks: a rule for every format that writes

A provider that says `SupportsWrite` must also implement `IBlankImageProvider`: it lists the blank
disks it can create (`BlankLayouts`, each with an id, the machine, a name, the file extension, the
size and the options the user can set), creates one (`CreateBlank`) and mounts an image as a named
layout (`Mount`). A program builds its "new image" window from that list, and a "supported formats"
list from `SupportsWrite`, `Machines` and `BlankLayouts`.

One test over every provider (`tests/RetroIO.Tests/BlankImageRuleTests.cs`) holds every format to it.
For each blank layout:

- the image is exactly `SizeBytes` long;
- detection over all providers picks this format, from the file and from a stream with no file name;
- it holds no files (folders the format always has, such as the NDFS SYSTEM user, must be empty);
- it mounts writable, takes a file and reads it back;
- when `SameBytesAs` is empty, plain detection mounts it as this same layout.

A blank disk holds what the real machine's own format program writes, taken from its source,
manual or ROM, or measured on real disks. A format whose freshly formatted contents are not known is
left out, never guessed. Where blank disks of different machines are the same bytes (a freshly
formatted CP/M disk is E5h throughout), each layout names the others in `SameBytesAs`, and the
program opens it with `Mount` and the layout the user picked.

## Who closes the image stream

The driver does. `IFileSystemDriver.Mount` and `IBlankImageProvider.Mount` hand the stream to the
driver, and its `Dispose` closes it, so a file opened for a mount is free again once the driver is
disposed. `BlankImageRuleTests` mounts every blank layout from a real file, by name and by
detection, disposes the driver and opens the file with no sharing.

## Copy conversions: text rules offered by the driver

A provider may also implement `ITransferConversionProvider`: it lists the ways a file can be changed
while it is copied out to the host or in from it (`Conversions`, each with an id, a name, a
description, the directions, whether it is the first choice for text, and options checked like a
blank disk's), and does the change (`ToHost`, `FromHost`). Copying the exact bytes is always
possible and is never listed. Today:

| Provider | Id | What it does |
|---|---|---|
| CP/M | `cpm-text` | Copy out stops at the first Ctrl-Z (1Ah); optional CR LF to LF |
| NDFS | `sintran-text` | Copy out clears bit 7; copy in leaves it clear or sets ND even parity; optional CR LF to LF |
| Commodore | `petscii-text` | PETSCII letters to ASCII and back in either character set; CR to the host line end |

A conversion follows a real rule of the machine. A byte the rule has no answer for (a PETSCII
colour code, a byte above 7Fh for SINTRAN text) is refused with a message naming it, never
replaced. One test (`tests/RetroIO.Tests/TransferConversionRuleTests.cs`) checks that plain text
comes back unchanged through copy in and copy out under every option choice.

## Contents

| Area | Types |
|---|---|
| The driver contract | `IFileSystemDriver`, `IFileSystemDriverProvider`, `IFileSystemDriverFactory`, `IBlockFileSystem` |
| Block access | `IBlockDevice`, `BlockAddress`, `BlockAddressMode`, `BlockDeviceInfo` |
| Capabilities | `DriverCapabilities`, `FileSystemCapabilities`, `IExtendedAttributeSupport` |
| Detection | `DiskImageDetector`, `DiskImageAnalysisResult`, `DetectionHints` |
| Blank disks and copy conversions | `IBlankImageProvider`, `BlankImageLayout`, `OptionDescription`, `ITransferConversionProvider`, `TransferConversion`, `TransferText` |
| Partitions | `PartitionDetector`, `PartitionMetadata`, `PartitionTableType`, `IPartitionProvider` |
| File sources | `IFileSource`, `FileSourceBase`, `IFileSourceKind`, `FileSourceKindRegistry`, `ConnectionSettings`, `FileSourceDescription`, `FileSourceException`, `DriverFileSource` |
| Copying | `FileCopy`, `FileCopyResult`, `SideFile` |
| Saved mounts | `UnifiedMountConfig`, `UnifiedMountConfigStore` |
| Naming and safety | `UrnIdentifier`, `UrnContext`, `PathNormalizer`, `PathCleaner`, `FileSystemScheme` |
| Security | `ISecurityContext`, `AnonymousSecurityContext`, `UserSecurityContext`, `SystemSecurityContext` |
| Metadata | `FileMetadata`, `DirectoryEntry`, `PropertyDescriptor` |
| Describing a volume | `VolumeInfo`, `VolumeInfoSection`, `VolumeInfoField`, `VolumeAllocationMap`, `IVolumeInfoProvider`, `VolumeInfoBuilder` |

## Three details worth knowing

**`IVolumeInfoProvider` is optional.** `VolumeInfoBuilder` uses a driver's own rich description when it
implements the interface, and assembles a generic one from what every driver must expose when it does
not. Callers must handle both — a driver without it is not broken.

**URNs are the addressing scheme.** `urn:retrofs:` plus a `FileSystemScheme` (`bsd:///path`,
`d64:///path`) names a filesystem explicitly when detection should not be trusted to guess.

**Two detectors find `RetroIO.Storage.Formats` by name, at run time.** `DiskImageDetector` and
`PartitionDetector` load the assembly `RetroIO.Storage.Formats` and the types
`RetroIO.Storage.Formats.DriverFactory` and `RetroIO.Storage.Formats.Sun.Partitions.SunPartitionManager` by
their names through reflection, because that package references this one. Both detectors therefore need
the package `RetroIO.Storage.Formats` beside the program: without it `DiskImageDetector` answers "Unknown"
and `PartitionDetector` throws.
