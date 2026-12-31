# RetroIO.Storage.Providers

## What it is

**File sources** for everything that is not a disk image: a folder on this computer, a TNFS server, an
Econet file server, an FTP or FTPS site, an SFTP host, and a ZIP file (read-only). Each is an
`IFileSource`, and each has a kind (`IFileSourceKind`) that describes its own settings, so a program
builds its "connect" window from the descriptions and names no kind itself. `FileSourceKinds.AddTo`
puts every kind of this package into a registry.

## Install

```powershell
dotnet add package RetroIO.Storage.Providers --prerelease
```

The package is on nuget.org as a pre-release version.

## Why you need it

Because "where are the files?" has more than one answer, and a file manager should not care. Once a
TNFS server and a D64 image are both file sources, copying between them is the same operation as
copying within one.

The less obvious value is the **reverse** direction: `FileSourceFileSystemBackend` lets any file
source be the backend for a *server*, and `CompositeVfsFileSystemBackend` puts several of them under one
root. So an Econet file server can serve several discs, one of them a real folder, another a disk image,
a third a remote TNFS share, as one filesystem to a BBC Micro that knows nothing about any of it.

## What you can use it for

- Opening a **folder on this computer** as a source (`LocalFolderFileSource`).
- Opening a **remote** filesystem: TNFS, Econet/AUN, FTP, FTPS or SFTP.
- Reading the files inside a **ZIP file** (`ZipFileSource`).
- **Serving** any file source through a protocol server (`FileSourceFileSystemBackend`).
- Putting several discs under one root for the Econet file server (`CompositeVfsFileSystemBackend`).
- Copying between any two sources with `FileCopy` (in RetroIO.Storage.Core), properties kept where the
  target can hold them and in a side file where it cannot.

## Prerequisites

| Requirement | Needed for | Notes |
|---|---|---|
| .NET 10 or .NET 11 | Everything | |
| `RetroIO.Storage.Core` | `IFileSource`, the kinds and their registry | |
| `RetroIO.Protocols.Tnfs` | `TnfsFileSource` | |
| `RetroIO.Protocols.Econet` | `EconetFileSource` | |
| A reachable server | Any remote source | FTP, SFTP, TNFS or AUN |
| Credentials | FTP, SFTP, and Econet `*I AM` | |

## Both directions

```mermaid
flowchart TB
    subgraph OPEN["Opening: these become file sources"]
        NAT["LocalFolderFileSource<br/>a folder on this computer"]
        IMG["DiskImageFileSource<br/>in Storage.Formats"]
        TNFS["TnfsFileSource"]
        ECO["EconetFileSource<br/>Acorn Level-3 over AUN"]
        FTP["FtpFileSource"]
        SFTP["SftpFileSource"]
        ZIP["ZipFileSource<br/>read-only"]
    end

    SRC["IFileSource<br/>one shape for all of them"]

    subgraph SERVE["Serving: a source becomes a backend"]
        BACK["FileSourceFileSystemBackend"]
        COMP["CompositeVfsFileSystemBackend<br/>several discs as one"]
        SRV["An Econet, TNFS or COSMOS server"]
    end

    NAT --> SRC
    IMG --> SRC
    TNFS --> SRC
    ECO --> SRC
    FTP --> SRC
    SFTP --> SRC
    ZIP --> SRC
    SRC --> BACK --> COMP --> SRV

    classDef media fill:#9C27B0,stroke:#7B1FA2,stroke-width:2px,color:#fff
    classDef sock  fill:#3F51B5,stroke:#283593,stroke-width:2px,color:#fff
    classDef core  fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef ok    fill:#4CAF50,stroke:#2E7D32,stroke-width:2px,color:#fff

    class NAT,IMG,ZIP media
    class TNFS,ECO,FTP,SFTP sock
    class SRC core
    class BACK,COMP core
    class SRV ok
```

Note the symmetry, and that it is the useful part: RetroIO can be a **client** of TNFS and Econet, and a
**server** of them, over the same file sources.

## Contents

| Type | Role |
|---|---|
| `LocalFolderFileSource` | A folder on this computer, passthrough, on Windows/Linux/macOS |
| `TnfsFileSource` | A TNFS server |
| `EconetFileSource` | An Acorn Level-3 file server over UDP AUN |
| `FtpFileSource` | FTP (RFC 959), and FTPS with explicit TLS |
| `SftpFileSource` | SFTP over SSH (RFC 4251). Checks the server's host key, see below |
| `ZipFileSource` | The files inside a ZIP file, read-only |
| `FileSourceKinds` | Adds every kind of this package to a registry |
| `SftpHostKeyPolicy` | Decides whether to trust the host key an SFTP server presents |
| `FileSourceFileSystemBackend` | A file source presented as an `IFileSystemBackend` for a server |
| `CompositeVfsFileSystemBackend` | Several discs presented to the Econet server as one |
| `DiscMount` | One disc within such a composition |

### SFTP host keys

An SFTP source **refuses a server whose host key it does not know**. Without that check anyone who can
intercept the connection could pose as the server and read the password or the files. The SFTP kind's
settings say how the key is checked:

| Setting | Effect |
|---|---|
| Host key (`host_key`) | Pin the key. The fingerprint is the one `ssh-keygen -lf` prints. Several, separated by commas, are allowed |
| Host key check (`host_key_check`) = Trust the first time | Trust a host the first time you see it and remember its key |
| Host key check = Off | No check at all. Only for a network you fully control |

Remembered keys live in `.retroio/sftp-known-hosts` in your user profile folder. A program that opens
`SftpFileSource` itself can pass an `SftpHostKeyPolicy` with another file.

A server whose key **changes** is always refused, whatever the mode, and the file is never overwritten.
The refusal message tells you the fingerprint the server presented and what to add.
