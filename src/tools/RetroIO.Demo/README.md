# retroio-demo

<!-- A still screenshot of RetroIO.Demo doing its job. PNG, under 10 MB. Uncomment when
     the capture exists; keep the alt text, it is all a screen reader gets.
![RetroIO.Demo in use.](../../docs/images/readme/RetroIO.Demo.png)
-->

## What it is

An interactive console program that opens anything with files in it (a disk image, a folder, a ZIP file,
a TNFS, FTP, SFTP or Econet server, an Azure container), browses it, reads a file or a raw block, and
copies files out and in with their properties. It is a **worked example** of the RetroIO file sources.

## Why you need it

**As a reader**: it is the shortest path from "RetroIO has many packages" to "this is how you open a source
and read a file". It is also the proof of the main rule: the program names no format and no kind of
storage. The list of things to open is the registry of kinds, each kind's questions are its own setting
descriptions, and the formats are the driver factory's. A new kind or driver shows up without a change to
the demo.

**As a user**: it is a quick way to look inside an image without a file manager. When a format driver is
suspected of misreading something, the `block` command reads the raw sectors to check it by hand.

## What you can use it for

- Learning the library by reading one small program.
- Looking inside an image or an archive without installing anything larger.
- **Checking a driver** against the raw blocks it claims to have read.
- Seeing which properties a format keeps for a file (`props`), labelled by the source itself.
- Trying a copy between two sources, and seeing what went into a side file.

## Prerequisites

| # | Requirement | Why | How to check |
|---|---|---|---|
| P1 | .NET SDK as pinned in `global.json` | To build or run | `dotnet --info` |
| P2 | Something to open | There is nothing to show without it | A disk image, a folder or a ZIP file |

## Usage

```powershell
# From src
dotnet run --project tools\RetroIO.Demo
```

The main menu:

| Choice | What it does |
|---|---|
| 1. Open a source | Lists every kind, then asks that kind's own settings |
| 2. List open sources | Name, kind, read-only, and free space where the source knows it |
| 3. Browse a source | A small command line inside one source, see below |
| 4. Close a source | Closes it |
| 5. Formats the drivers know | The driver factory's formats |

Inside a source:

| Command | What it does |
|---|---|
| `ls`, `cd NAME`, `cd ..` | List and move between folders |
| `cat NAME`, `hex NAME` | Show a file as text or as a hex dump |
| `props NAME` | The file's properties, with the labels the source gives them |
| `get NAME HOSTFOLDER` | Copy a file to a folder on this computer, properties included |
| `put HOSTFILE` | Copy a file from this computer into the source |
| `mkdir NAME`, `rm NAME` | Make a folder, delete a file |
| `block N`, `block T S` | A raw block of a disk image, by number or by track and sector |
| `q` | Back to the main menu |

A refusal from a source (read-only, not found, wrong password) is shown with its reason, and the demo
carries on.

## What it exercises

```mermaid
flowchart TB
    DEMO["retroio-demo"]
    REG["FileSourceKindRegistry<br/>every kind, with its settings"]
    SRC["IFileSource<br/>list, read, write, properties"]
    COPY["FileCopy<br/>copies with properties"]
    DRIVER["IFileSystemDriver<br/>behind a disk image source"]
    BLOCK["Raw blocks<br/>the block command"]

    DEMO --> REG --> SRC
    DEMO --> COPY --> SRC
    SRC --> DRIVER
    DEMO -->|"block"| BLOCK --> DRIVER

    classDef app   fill:#2196F3,stroke:#1565C0,stroke-width:2px,color:#fff
    classDef core  fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef media fill:#9C27B0,stroke:#7B1FA2,stroke-width:2px,color:#fff

    class DEMO app
    class REG,SRC,COPY core
    class DRIVER,BLOCK media
```

## Example session

Opening a Kaypro CP/M image read-only and listing it (shortened):

```
Kind 1-9> 1
Disk image: The disk image file on this computer.
Disk image> cpm22-rom149.img
Format: The format to open it as. Leave it empty to have it found from the image.
Format>
Partition: Empty or raw for the whole image, a letter a to h for a BSD or Sun label, a number 0 to 3 for an MBR entry.
Partition>
Read-only: Open without changing anything: writes, deletes and renames are refused.
Read-only [false]> true
Opened cpm22-rom149.img (CPM, read-only).
...
/> ls
      9728                    MOVCPM.COM
      7424                    PIP.COM
      1280                    SUBMIT.COM
```
