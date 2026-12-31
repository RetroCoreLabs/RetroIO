# RetroIO.Storage.Ndfs

## What it is

**NDFS** — the Norsk Data filesystem that SINTRAN III boots from and keeps its files in. A driver for
it, plus the things only this filesystem needs: users and quotas, a three-tier permission model, the
boot sector, a deep analyser, an automated repair tool, an image creator, and the SINTRAN
initial-command buffer.

## Install

```powershell
dotnet add package RetroIO.Storage.Ndfs --prerelease
```

The package is on nuget.org as a pre-release version.

## Why you need it

If you want to do anything with a real ND-100 or ND-500 disk image — read a file off it, add a user,
find out why SINTRAN will not boot — this is the package. Nothing else reads NDFS.

It is larger than the other storage drivers because NDFS is not just a filesystem. It carries the
system's **users**, with quotas and a friend list; its **access control**, which is three-tier rather
than owner/group/other; and its **boot code**, which is machine-specific page-0 relocator and not a
generic boot block. A driver that only listed files would be almost useless for the work people
actually have.

The analyser and repair tool exist because these images are thirty years old and many are damaged.
Knowing *that* an image is broken is not enough — you need to know which pointer chain, which block,
which quota, and whether fixing it is safe. Hence `AnalysisReport` with severity and category, and
`RepairPlan` with a `RepairRisk` per action.

## What you can use it for

- Reading and writing files on an NDFS image, through the ordinary `IFileSystemDriver` surface.
- **Managing users**: `UserEntry` with quota and usage, and up to eight friends each (`UserFriend`).
- Enforcing NDFS permissions properly: `AccessControl` implements OWN / FRIEND / PUBLIC with friend
  resolution.
- **Diagnosing a damaged image**: `NdfsAnalyzer` walks block usage, pointer chains and quota tracking
  and reports inconsistencies with a severity and a category.
- **Repairing one**: `NdfsRepairTool` produces a plan of actions, each with a stated risk, rather than
  changing things silently.
- **Creating one**: `NdfsImageCreator` with templates (`NdfsImageTemplate`) sized accurately, including
  initial users.
- Identifying the **boot** arrangement: format, controller family from the IOX/IOXT instructions,
  medium addressing, and the 9-word geometry block a real page-0 relocator embeds.
- Reading and writing the **SINTRAN initial-command buffer** — the commands SINTRAN runs at every
  restart, exactly as `@LIST-INITIAL-COMMANDS` prints them.
- Reading and changing the **SINTRAN CPU number and CPU type** of a system pack
  (`ReadSintranCpuIdentity` / `WriteSintranCpuIdentity`): both disk copies of the resident data page
  (`SYSNO`, `FCPUN`, `HWINF+2`), the generation symbols `33CPN` / `33CPU`, and the directory's
  "entered by system N" stamp, which `ReleaseDirectory` clears. Addresses come from the pack's own
  symbol lists and segment numbers from the RT-loader name records, so one implementation serves
  every SINTRAN generation. Two nodes with the same number break COSMOS routing; this is the offline
  form of the DMAC `)CLOAD S3IDPIT ... SYSNO/old new` session.
- Listing, exporting and importing **SINTRAN segments** (`ListSintranSegments`, `ExportSintranSegment`,
  `ImportSintranSegment`) by name, on any of the five segment files, with the disk page of each.
- **Not losing NDFS metadata** when copying to a filesystem that has no room for it: a `.xat` JSON
  sidecar, through `IExtendedAttributeSupport`.

## Prerequisites

| Requirement | Needed for | Notes |
|---|---|---|
| .NET 10 or .NET 11 | Everything | |
| `RetroIO.Storage.Core` | The contracts | |
| `RetroIO.Storage.Formats` | `GenericBlockDevice` | The driver is a thin composition over it |
| An NDFS image | Anything real | |
| **A copy of the image** | Anything that writes | `repair`, `set-initial-commands` and `WriteSintranCpuIdentity` write **in place** |
| The research notes | The boot and buffer internals | [`DISC-BOOT-SECTOR-ANATOMY.md`](https://github.com/RetroCoreLabs/NDInsight/blob/main/tools/boot-floppy/DISC-BOOT-SECTOR-ANATOMY.md) in the NDInsight repository |

## What is on an NDFS volume

```mermaid
flowchart TB
    BOOT["Block 0<br/>boot code, page-0 relocator,<br/>geometry, extended info"]
    MASTER["MasterBlock<br/>the directory entry and pointers<br/>to the three main structures"]
    OBJ["ObjectFile<br/>every file entry"]
    USER["UserFile<br/>every user, quota, friends"]
    BIT["BitFile<br/>allocation bitmap,<br/>one bit per page"]
    DATA["File data, reached by<br/>32-bit BlockPointers<br/>(type in the top 2 bits)"]

    BOOT --> MASTER
    MASTER --> OBJ
    MASTER --> USER
    MASTER --> BIT
    OBJ --> DATA
    BIT --> DATA

    classDef media fill:#9C27B0,stroke:#7B1FA2,stroke-width:2px,color:#fff
    classDef core  fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef ok    fill:#4CAF50,stroke:#2E7D32,stroke-width:2px,color:#fff

    class BOOT media
    class MASTER core
    class OBJ,USER,BIT core
    class DATA ok
```

## Analyse, then repair — in that order

```mermaid
flowchart TB
    IMG["An NDFS image"]
    AN["NdfsAnalyzer<br/>blocks, pointer chains, quotas"]
    REP["AnalysisReport<br/>issues with severity and category"]
    OK{"Any issues?"}
    PLAN["RepairPlan<br/>actions, each with a RepairRisk"]
    REVIEW{"Is the risk acceptable?"}
    FIX["NdfsRepairTool applies it<br/>IN PLACE - work on a copy"]
    RESULT["RepairResult"]
    DONE["Nothing to do"]

    IMG --> AN --> REP --> OK
    OK -->|"no"| DONE
    OK -->|"yes"| PLAN --> REVIEW
    REVIEW -->|"yes"| FIX --> RESULT
    REVIEW -->|"no"| DONE

    classDef media fill:#9C27B0,stroke:#7B1FA2,stroke-width:2px,color:#fff
    classDef core  fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef q     fill:#FFA726,stroke:#F57C00,stroke-width:2px,color:#000
    classDef ok    fill:#4CAF50,stroke:#2E7D32,stroke-width:2px,color:#fff
    classDef bad   fill:#F44336,stroke:#C62828,stroke-width:2px,color:#fff

    class IMG media
    class AN,REP,PLAN core
    class OK,REVIEW q
    class RESULT,DONE ok
    class FIX bad
```

The [`ndfs-analyzer`](https://github.com/RetroCoreLabs/RetroIO/blob/main/src/tools/RetroIO.Tools.NdfsAnalyzer/README.md) tool is this pipeline on a
command line.

## The three-tier permission model

NDFS does not have owner/group/other. It has:

| Tier | Who |
|---|---|
| **OWN** | The file's owner |
| **FRIEND** | A user on the owner's friend list — up to eight, each with its own permissions |
| **PUBLIC** | Everybody else |

`AccessControl` resolves a request through those tiers; `FileAccessType` and `FileOperationType` are
what it is asked about.

## Contents

| Area | Types |
|---|---|
| Driver | `NdfsDriver`, `NdfsDriverProvider`, `NdfsFileSystem`, `INdfsFileSystem`, `NdfsFileHandle` |
| Geometry | `NdfsBlockDeviceDescriptor`, `NdfsControllerType` |
| On-disk structures | `MasterBlock`, `ObjectFile`, `ObjectEntry`, `UserFile`, `UserEntry`, `UserFriend`, `BitFile`, `BlockPointer` |
| Boot | `NdfsBootCode`, `NdfsBootLoader`, `NdfsBootFormat`, `NdfsBootControllerType`, `NdfsBootMediaAddressing`, `NdfsBootGeometry` |
| Access control | `AccessControl`, `AccessPermissions`, `FileAccessType`, `FileOperationType`, `FileOperation` |
| Analysis | `NdfsAnalyzer`, `AnalysisReport`, `AnalysisIssue`, `IssueSeverity`, `IssueCategory`, `BlockInfo`, `PointerInfo`, `BlockType` |
| Repair | `NdfsRepairTool`, `RepairPlan`, `RepairAction`, `RepairActionType`, `RepairRisk`, `RepairResult` |
| Creation | `NdfsImageCreator`, `NdfsImageCreationOptions`, `NdfsImageTemplate`, `NdfsUserCreationInfo` |
| SINTRAN initial commands | `SintranInitialCommands`, `SintranInitialCommandBuffer` |
| SINTRAN CPU identity and segments | `SintranCpuIdentity`, `SintranCpuIdentityInfo`, `SintranDpitCopy`, `SintranSymbolAddresses`, `SintranCpuIdentityException`, `SintranSegmentList`, `SintranSegment`, `SintranSegmentFile` |
| Metadata preservation | `NdfsPropertyBagKeys`, `NdfsPropertyBagSerializer`, `NdfsXatSerializer` |
| Other | `FileTypes`, `NdDateTime`, `NdfsObjectBlocks`, `ObjectBlockInfo`, `ChecksumValidationState` |

## The initial-command buffer is not a file

Worth stating because it surprises everyone: the SINTRAN initial-command buffer **has no file form**. It
lives at the kernel symbol `INIBU` inside the SINTRAN command segment, whose disk image is held in the
segment file. Reading it means walking the segment table; that pipeline is the device-independent half in
`SintranInitialCommands`, with the device-bound read and write entry points on the filesystem.

Related: the [`ndfs-password`](https://github.com/RetroCoreLabs/RetroIO/blob/main/src/tools/RetroIO.Tools.NdfsPassword/README.md) tool, for the passwords
in the user file.
