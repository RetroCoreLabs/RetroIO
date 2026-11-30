# One shape for "something with files in it"

Proposal, 2026-11-29, for the job Ronny gave through the RetroCommander session: RetroCommander
hard-codes nothing. Every format, server, option and file property comes from RetroIO, as
descriptions a program can build its windows from, both to show things and to change them. Status:
**agreed** with RetroCommander on 2026-11-29; built step by step (see the end).

Decided on 2026-11-29:
- **ZIP:** a ZIP file stays, as a read-only source kind (Ronny).
- **The old shapes:** everything moves to `IFileSource`, then `IVolumeProvider` and
  `IFileSystemBackend` are deleted, so there is one way only (Ronny).
- **RetroCommander:** it uses neither block access, `IVolumeProvider`, `MountInfo`, `RetroVFS` nor
  `VfsCore`. It asked for: total size and free space in `Describe()`; a general read-only list of
  information about the source (which lets it drop its NDFS-only info code); a "secret" flag on an
  option; and the inner exception kept in `FileSourceException`.

## What there is today

The catalog of 2026-11-29 found eight shapes for the same idea. Each one has its own way to name a
path, to report an error and to say what it can do:

| Shape | Used for | Who uses it |
|---|---|---|
| `IVolumeProvider` (Native, FTP, SFTP, TNFS, Econet, Azure, DiskImage, ZIP) | a mounted volume; every provider keeps its own list of mounts | the demo tool, RetroCommander, `RetroVFS` |
| `RetroVFS` + `VfsCore` + `MountRegistry` | mounts by name, paths as `urn:retrofs:...` strings | the Econet and COSMOS servers, through `VfsFileSystemBackend` |
| `IFileSystemDriver` + `IFileSystemDriverProvider` + `DriverFactory` | one disk image on a stream, plain paths | `DiskImageVolumeProvider`, DriveWire, RetroCommander's own driver adapter |
| `IBlockFileSystem` | the file system under a driver | the drivers only (this layer stays; it is not a top-layer shape) |
| `IFileSystemBackend` (Local, Azure, Vfs, CompositeVfs) | host-style paths | the TNFS and Econet servers, the management API, the COSMOS folder store |
| `IFaFileStore` | the COSMOS file server's storage, with handles and status codes | the COSMOS file server |
| the COSMOS client (`FaReadDriver`, `FaWriteDriver`, `FaCommandDriver`) | whole-file pull and push, directory walk, delete | the sync daemon and `CosmosFileSource` |
| `IExtFsPlugin` + `VfsPluginRegistry` + `VfsResolver` + `ZipFsPlugin` | archives inside a path | tests only |

What goes wrong because of that:

- **Rename never reaches a mounted volume.** Drivers can rename, but `IVolumeProvider` and `VfsCore`
  have no rename, and `VfsFileSystemBackend` throws "not implemented" for a move.
- **Properties have no description.** `IFileSystemMetadataDescriptor` has no class that implements
  it, and every one of the 14 drivers returns null. `PropertyDescriptor` has no list of allowed
  values. The only way to change a property is `WriteFileWithProperties`, which writes the whole
  file again.
- **What a source can do is found out by catching the exception.** Providers say only `IsRemote`.
- **The same code is in several places:**
  - the property block of four backends, word for word;
  - `CombinePath` in two backends;
  - "build a VfsCore, mount, wrap it" in the Econet and COSMOS hosting;
  - two config stores that are the same apart from their names;
  - `VfsCore` repeating `RetroVFS` one method at a time;
  - mount bookkeeping in every provider;
  - two URN parsers;
  - three ways of picking a disk driver (detection, the DriveWire extension switch, the
    DiskImage scheme list);
  - the rule that hides `.xat` side files in four places.
- **Connection settings are packed into a URI string**, and there is no list a program can ask for.
- **Errors differ:** "volume not found" is an argument error, sometimes with the name and sometimes
  not. "Not supported" is sometimes "not implemented". The COSMOS store returns status codes
  instead of throwing.

## The proposal

### 1. `IFileSource`: one open thing with files in it

One interface in `RetroIO.Storage.Core`, the same for a disk image, a local folder and every kind
of file server. It is one open connection or one open image. It is not a registry of mounts: the
list of what is open belongs to the program, or to one shared `MountRegistry`.

Paths:
- always `/`-separated inside the source; the root is `/`;
- no URN strings and no host paths;
- a server's own name rules (SINTRAN `(USER)NAME:TYPE`, a CP/M user area) are mapped by the
  source and shown in its description.

Operations, all async, each taking a cancellation token:

| Operation | What it does |
|---|---|
| `ListAsync(path)` | the entries of a folder |
| `GetEntryAsync(path)` | one entry, or null |
| `OpenReadAsync(path)` | a stream to read |
| `WriteAsync(path, stream, properties)` | create or replace a file; the properties are optional |
| `DeleteAsync(path)` | delete a file |
| `RenameAsync(from, to)` | rename or move inside the source |
| `CreateFolderAsync(path)`, `DeleteFolderAsync(path)` | folders, where the source has them |
| `SetPropertiesAsync(path, changes)` | **the one general way to change a property**, without rewriting the file |
| `Describe()` | what this source is and can do (below) |

An entry has a name, a path, folder or file, a size, three times, and a property dictionary whose
keys are the source's described keys.

**Errors:** one exception type, `FileSourceException`. It carries a reason a program can act on
(not found, already exists, read-only, not supported, disk or directory full, access refused,
password needed, protocol error), the path, and the source's own message and code (for example the
SINTRAN error number) for showing to the user. The exception underneath is kept as the inner
exception.

### 2. Descriptions a program builds its windows from

`Describe()` gives:

- **What it can do:** read, write, delete, rename, folders, set properties, block access. A program
  greys out a menu item from these instead of catching an exception.
- **Total size and free space**, each optional (a server that cannot tell leaves it out).
- **Information about the source:** a list of read-only label and value pairs. Examples: the NDFS
  directory name, users and quotas, whether the disk can boot, the checksum state, the CP/M layout,
  whether passwords are switched on. A program shows them as they are, with no code of its own for
  the format.
- **Its property descriptions.** These replace `IFileSystemMetadataDescriptor`, which nothing
  implements. For each key:
  - a label and what it means;
  - its kind: yes/no, text, number, date or choice;
  - the allowed values of a choice, each with a label (Commodore file types, the CP/M password
    mode);
  - its limits (length, smallest and largest value);
  - whether it can be changed, and its own value check.

Every driver must describe every key it declares. One rule test holds them all to it, the way
`ExtendedAttributeRuleTests` does today.

**One option description is shared everywhere.** It covers blank-disk options, connection options,
a typed-in disk layout and property descriptions alike: the old `BlankImageOption`, made general
and renamed (`OptionDescription`), with an id, a label, a kind, a default, limits, choices and its
own check. It also has a **secret** flag, for a password: the window hides what is typed and never
saves it. One window-building routine in RetroCommander then serves all four.

### 3. Source kinds: how a program finds and opens one

`IFileSourceKind` is a description plus a factory, the way `IBlankImageProvider` describes blank
disks:

- an id, a name and a group: disk image, local, or server;
- a flag saying whether a file manager should offer it. Azure is not offered in RetroCommander, as
  Ronny asked; it stays available to RetroServer.
- **its connection options**, as option descriptions: host, port, user, password, path, the SFTP
  server key fingerprint, "trust a new server the first time", the COSMOS node and system name, and
  so on, each with its kind, default and value check;
- `OpenAsync(options)`, which gives an `IFileSource`.

One registry lists them all: FTP, FTPS, SFTP, TNFS, Econet, COSMOS, the local disk, Azure (marked),
and one kind per disk-image driver.

**Disk images, and choosing a layout (part 2f).** The disk-image kind adds:
- `Candidates(image)`: the layouts that fit an image, each with an id, the machine and how sure
  detection is;
- `OpenAsync(image, layoutId, options)` to open with the layout the user chose;
- an optional typed-in layout, given as option descriptions.

This is the same for every driver, not a CP/M call. Blank disks stay where they are
(`BlankLayouts`), described with the same option description.

### 4. Shared base classes, so the code is written once

- `DriverFileSource`: any `IFileSystemDriver` as an `IFileSource`. It is written once, in RetroIO.
  It replaces `DiskImageVolumeProvider`'s file part and RetroCommander's own driver adapter, which
  then goes away. It brings rename and folders through, and properties through
  `IExtendedAttributeSupport`.
- `FileSourceBase`: what every source repeats:
  - path checking and joining;
  - the error mapping to `FileSourceException`;
  - the read-only check;
  - "not supported" from the capability list;
  - the async wrappers for code that is synchronous underneath.

  FTP, SFTP, TNFS, Econet, local, Azure and COSMOS derive from it. The per-provider mount lists go.
- `CosmosFileSource` (part 2c, kind id `cosmos`, in `RetroIO.Protocols.Xmsg.Hosting`): `/` lists
  the machines in the nearest machine's name table, `/D100` lists that machine's files for the
  login user. Read, write and delete work; tested live on D100 over HDLC. The link (our system
  number, HDLC or Ethernet and its fields) is one separate description, `CosmosLinkSettings`,
  given to the kind before it opens. A login is per machine (`SetLogin`), SYSTEM with no password
  by default; a refused login is `FileSourceError.LoginRefused`. COSMOS cannot list a machine's
  users (a walk of `(*)` is refused with SINTRAN error 37), so the user is chosen by the login.
  Left: the Ethernet link types are not yet run against a machine.
- **Servers serve any source.** One adapter puts an `IFileSource` behind what the TNFS, Econet and
  COSMOS servers read from today. A server can then serve a disk image, a folder or another server
  with no extra code. The four copies of the property block and the two "build a VfsCore and wrap
  it" copies go with it.

### 5. Side files for extended attributes, in one place

`XatSidecar` (today in `RetroIO.Server.Core`) and the naming rule in `NdfsXatSerializer` move to
`RetroIO.Storage.Core` as one shared piece:
- the name rule;
- "hide side files in a listing";
- read and write a side file;
- `CopyWithProperties(fromSource, fromPath, toSource, toPath)`.

The copy writes a side file next to a file copied out to a place that cannot hold the properties,
and reads it back on the way in. Every RetroIO copy path uses it (the servers, the tools), and
RetroCommander's Core uses the same code instead of its own copy.

### 6. What is removed

| Removed | Why |
|---|---|
| `IFileSystemMetadataDescriptor` | nothing implements it; replaced by the property descriptions |
| `VfsResolver`, `VfsPluginRegistry` | nothing uses them |
| the Storage.Local `MountConfigStore` | nothing uses it; `UnifiedMountConfigStore` is the one kept |
| the mount methods `VfsCore` repeats from `RetroVFS` | one mount API, not two |
| the second URN parser | one is enough |
| the DriveWire extension switch | DriveWire picks the driver through the registry like everyone else |
| the per-provider mount dictionaries | one `MountRegistry` |

`IVolumeProvider` and `IFileSystemBackend` are retired once everything has moved to `IFileSource`
(steps below), not kept as a second way.

**ZIP archives:** `ZipFsPlugin` becomes a read-only source kind: a ZIP file opens like a disk image
(Ronny, 2026-11-29). `RetroVFS` and `VfsCore` go once the servers no longer use them.

## Built

Step 1, 2026-11-29, in `src/FileSources/` and the drivers:
- `IFileSource`, `FileSourceDescription`, `FileSourceException` with `FileSourceError`, and
  `FileSourceBase` (one path form, the ability check, the error mapping that keeps the cause).
- `DriverFileSource`: any mounted driver as an `IFileSource`. Folder delete answers "not supported",
  because the driver contract has no folder delete yet.
- `OptionDescription` (was `BlankImageOption`): adds a meaning, a secret flag, "can be changed",
  labels for choices, a date kind, and `ToText`, the one text form of a value.
- `FileSystemCapabilities.PropertyDescriptions`, and `IExtendedAttributeSupport.SetFileProperties`,
  the one general change call. `ExtendedAttributeValues.CheckChanges` refuses a bad change before
  anything is touched.
- Descriptions on every driver with properties. Changed in place:
  - Commodore: type and lock;
  - CP/M: the three attributes, and the password with its mode;
  - FAT: the four attributes;
  - OS-9: attributes and owner;
  - DragonDOS: protect;
  - NDFS: the access word.

  Shown but not changed in place: Unix (read-only drivers), the DECB type and ASCII flag (there is
  no call that rewrites them without writing the file again), and the NDFS facts the disk decides.
- Tests: `PropertyDescriptionRuleTests` (every key described once, real values pass their own check,
  every changeable key changes and stays changed on the saved image, refusals leave the file as it
  was) and `DriverFileSourceTests`.

Step 2, 2026-11-29:
- `IFileSourceKind`, `FileSourceKindRegistry` and `ConnectionSettings` (the shared host, port,
  user, password, folder and read-only settings, and `Resolve`, which refuses an unknown or bad
  setting before anything is sent). `FileSourceKinds.AddTo` in Storage.Providers adds local, FTP,
  FTPS, SFTP, TNFS and Econet; `AzureBlobFileSourceKind.AddTo` adds Azure, marked not offered in a
  file manager.
- Sources: `LocalFolderFileSource`, `FtpFileSource` (FTP and FTPS), `SftpFileSource` (host key
  checked by `SftpHostKeyPolicy`, password or key), `TnfsFileSource` (now with delete, rename and
  folders), `EconetFileSource` (read-only: the AUN client cannot save yet) and `AzureBlobFileSource`
  (no rename; folders are kept by an empty `.keep` marker blob, the rule the old Azure storage
  used, added 2026-11-30 so the TNFS server on Azure still makes and removes folders).
- The old FTP and TNFS providers run on their sources; the other old providers are left for step 6.
- Tested: TNFS against RetroIO's own TNFS server, Econet against RetroIO's own Econet server, Azure
  on the Azurite emulator, the local folder. FTP and SFTP have no server on this computer: the SFTP
  server tests skip unless `RETROIO_TEST_SFTP_*` name one, and FTP has no server test yet.

Step 3, 2026-11-29:
- `ILayoutChoice` in Core: `FindLayouts` (id, machine, name, how sure: sure, likely or possible,
  and why), `MountWithLayout`, and `CustomLayoutOptions` with `MountWithCustomLayout` for a layout
  typed in. Any driver provider can take it; the CP/M provider is the first.
- CP/M: the list uses the same checks as a normal open, one layout at a time. Disks with their own
  mark (Amstrad, C128, C64, 1581) have one sure layout; plain images list every machine of that
  size whose directory is in place. The typed-in layout takes sector size, sectors per track,
  tracks, system tracks, block size, directory entries and skew.
- Fixed with it: opening an ImageDisk file with given CP/M parameters read the file's own bytes,
  and a save wrote flat sectors over it. Tests: `CpmLayoutChoiceTests`.

Step 5, 2026-11-29 (built before step 4, which is larger):
- `SideFile` in Core: the name rule (NAME.EXT.xat, the older NAME.xat still read, .xat.bad for a
  damaged one), "is this a side file", the JSON form, and read and write beside a file on any
  source. A value is written in its description's kind (number, true or false, text), the same
  JSON the NDFS side files hold. `NdfsXatSerializer` and the servers' `XatSidecar` now take the
  name rule from it.
- `FileCopy.CopyWithPropertiesAsync(from, fromPath, to, toPath)`: properties travel on the file
  into a source that holds them (set through `SetPropertiesAsync`, so each is checked), and in a
  side file into one that does not. It reports which properties could not be carried.
- Not done yet: the servers' copy paths still call `XatSidecar` on `IFileSystemBackend`; they move
  to `SideFile` with step 6, when the servers run on `IFileSource`. Tests: `FileCopyTests`.
- `FileCopy.CarryPropertiesAsync`: the property half alone, for a caller that writes the content
  itself (RetroCommander: progress, text conversion, the name the target really stored).

Step 6, first part, 2026-11-29:
- `FileSourceFileSystemBackend` (Storage.Providers): any `IFileSource` served by a server written
  on `IFileSystemBackend`. Reads and writes go through temporary files that are deleted when the
  stream closes; properties stay on the file when the source holds them, else in the side file.
- Found by its test and fixed: the TNFS server deleted, renamed and made or removed folders with
  the host's own calls, not its backend, so it could do those only in a host folder. And a disk
  image source gave no entry for its top folder "/", so a server refused to serve it.
- Tests: `FileSourceFileSystemBackendTests` (a CP/M disk served over TNFS).

Step 6, second part, 2026-11-29:
- The start-up code of the Econet discs and of the COSMOS file server opens file sources
  (`ServedSources` in Server.Hosting) and serves them through `FileSourceFileSystemBackend`;
  neither builds a `VfsCore` any more. A TNFS address is read by one shared rule,
  `TnfsFileSourceKind.SettingsFromAddress`, which the old TNFS provider now also uses; a port that
  is not a number is refused instead of quietly becoming the default.
- Fixed on the way: the storage handed to the service container at start-up was never closed at
  shutdown (the container disposes only what it creates); it is now registered by a factory.
- `ZipFileSource` and the `zip` kind: a ZIP file on this computer, read-only. A folder is there
  with or without its own entry; a backslash in a name is a folder. Tests: `ZipFileSourceTests`.
- Removed, 2026-11-29: `VfsResolver`, `VfsPluginRegistry`, `IExtFsPlugin` and `ZipFsPlugin` (the
  ZIP source replaces them), the Storage.Local `MountConfigStore`, and `IFileSystemMetadataDescriptor`
  with `IFileSystemDriver.GetMetadataDescriptor` (every driver returned null; the property
  descriptions in `FileSystemCapabilities` do that job).

Step 6, third part, 2026-11-29:
- `DiskImageFileSource` and the `diskimage` kind (Storage.Local): the old disk image provider's
  opening rule (format named or detected, partition raw, a to h or 0 to 3, a fixed VHD without its
  footer, the FFS image path), with the image streams closed after the driver, because not every
  driver closes its own. Tests: `DiskImageFileSourceTests`, and `FixedVhdTests` moved onto it.
- The demo program rewritten on file sources, built only from the kind descriptions and the
  driver factory.
- Removed: `RetroVFS`, `VfsCore` and its caches, `MountRegistry`, `IVolumeProvider`, `MountInfo`,
  every old provider, `VfsFileSystemBackend`, `VfsWriteBackFileStream`, and their tests. Tests of
  things that still exist were moved onto file sources: the Econet server over a folder source,
  the two-disc composite, the COSMOS folder store over a served source, the host folder path
  rules, the FTPS certificate rule, the SFTP host key rules against a real server and the key file
  checks, and the Azure bulk test (now reading every file back byte for byte).
- DriveWire picks the driver by the drivers' own detection among the Dragon/CoCo formats, not by
  the file extension. Test: a VDK saved as `.dsk` opens as VDK (fails on the old rule).
- With this, every row of section 6 is done and `IVolumeProvider` is gone.
- The Econet free-space answer (`*FREE`) comes from the disc's own storage
  (`IFileSystemBackend.TryGetSpace`: a host folder's drive, a served source's `Describe()`, the
  disc a path is on in the composite), no longer from the drive of whatever path the server
  computed. Test: `DiscFreeSpace_IsTheSourcesOwn_NotTheHostDrives` (fails on the old code, which
  answered its "unknown" value).
- A copy onto a disk gets back what a write there puts back (Ronny, 2026-11-29): `FileCopy`
  writes the content together with the target's `WritablePropertyKeys` (for NDFS the access word
  and the three dates), so the disk's own write rules decide the rest; `CarryPropertiesAsync`,
  for a caller that wrote the content itself, writes the file once more with them. A side file
  holds only the keys the source names. NDFS takes its readable form back on a write, and shows a
  date word with no exact date form as its number. Tests in `FileCopyTests` (each fails on the
  old code).

Step 6, fourth part, 2026-11-30:
- The TNFS server and the COSMOS file server (`FolderFileStore`, `FaUserFolders`) call
  `IFileSource` directly. `ServedFile` (Storage.Core) holds what they need for it: the wait for an
  answer (the same wait the bridge used), the path rules (`Inside` takes out `.` and `..` and keeps
  a client inside its root) and the stream a server seeks in (a temporary copy that goes back to
  the source when it closes).
- The TNFS server serves a folder in its source; RetroServer gives it its root folder as a folder
  source on this computer, or the Azure container with the root as a folder in it
  (`ServedStorage`, Server.Hosting), so the blobs it wrote before are found again.
- Tests moved onto sources: `MockFileSource` (in memory) for the TNFS tests that used the
  in-memory backend, `LocalFolderFileSource` for those on a host folder, the disk source itself for
  the CP/M disk over TNFS.
- The management API's volume browser reads the volumes folder as a file source (`VolumeFolder`);
  the API still gives and takes paths on this computer.
- Not done yet: the Econet server (11 files, the two-disc composite and the Acorn property bags)
  is still written on `IFileSystemBackend`, so it and `FileSourceFileSystemBackend` stay. See the
  order of work.

## Order of work

Each step ships with its tests, and RetroCommander moves with it:

6. Retire `IFileSystemBackend`: TNFS, COSMOS and the volume browser are done. Left: the Econet
   server (its paths, its property bags and the disc composite); then
   `IFileSystemBackend`, `LocalFileSystemBackend`, `AzureBlobFileSystemBackend`,
   `CompositeVfsFileSystemBackend` and `FileSourceFileSystemBackend` are deleted.
7. Free and total space from every disk driver, counted from its own allocation table (the BAM,
   the FAT, the bit map), given by `DriverFileSource.Describe()`. RetroCommander asked for it.
   Done (2026-11-29, `ISpaceReport`, `DiskSpaceTests`): Commodore D64/D71/D81, FAT12/16/32, NDFS,
   CoCo Disk BASIC, OS-9, CP/M, BSD V7 (2026-11-29, a real 2.11BSD root). Left, each blocked:
   Sun FFS (fs_cstotal and fs_dsize) has no disk image on this computer to test against;
   DragonDOS has its free count but no document yet for its total. Tapes, cartridges and
   program files (TAP, T64, CRT, PRG) have no free space to give.
