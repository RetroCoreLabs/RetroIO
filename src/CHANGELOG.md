# Changelog

All notable changes to RetroIO. One version per repo, so one entry covers every package.

## [Unreleased]

### Added
- **Amiga files with blocks of another file in them are told apart**: new interface `IFileDamageReport` in `RetroIO.Storage.Core`.
  `ReadFile` gives such a file as before; `GetFileDamage` says how many of its blocks belong to another file or are not in their
  place. Only disks with the Old File System note this. Tests: `AmigaDamagedFolderTests`.
- **Damaged Amiga folders say what is missing**: new interface `IDirectoryDamageReport` in `RetroIO.Storage.Core`. A program asks
  it whether the list of a folder is complete, and gets one sentence for each damaged place. `AmigaFloppyDriver` and
  `AmigaHardDiskDriver` have it. Tests: `AmigaDamagedFolderTests`.
- **Packed Amiga floppies (.dms) are read**: new driver `DmsDriver` with `DmsDriverProvider`, in `RetroIO.Storage.Formats`; register it
  beside `AmigaFloppyDriverProvider`. All methods of the Disk Masher System, from None to Heavy 2. Every checksum is checked. A file with
  a cylinder that is damaged or missing is not opened as a disk; `DmsImage.Unpack` gives what can be read of it and says what is
  wrong. Not read: files with a password, floppies of MS-DOS, and archives with files made by FMS. Nothing is written. Tests:
  `DmsTests`, also with real files in the folder `DMS_FILES`.
- **Files packed by PowerPacker are unpacked**: `PowerPackerFile.IsPacked` and `Unpack`, in `RetroIO.Storage.Formats`. Not files with a
  password (PX20), and not programs that unpack themselves. Tests: `PowerPackerTests`.
- **Files packed by Rob Northen's program (RNC) are unpacked**: `RobNorthenFile.IsPacked` and `Unpack`, in `RetroIO.Storage.Formats`. Methods 1
  and 2, also as the first versions of the program wrote them, and with more bytes after the packed data. Both checksums are
  checked; the old form has none. Not programs that unpack themselves. Files of the games Push Over, Hero Quest 2 and Walker are
  refused: what comes out has another checksum than the file says. 853 real files were compared with the program ancient; all are
  the same. Tests: `RobNorthenTests`, also with real files in the folder `RNC_FILES`.
- **.zip archives are read**: new driver `ZipDriver` with `ZipDriverProvider`. Folders, times, and names of DOS or in UTF-8; every size
  and checksum is checked. Nothing is written. Files packed with the methods Shrink and Implode of PKZIP 1, which .NET does not
  read, are unpacked too. A file with a password, or packed with another method, is listed, and opening it says why it cannot be read.
  A `.zip` file is recognised without asking; other files with the same contents, such as `.docx` and `.jar`, only get a score of
  0.7. Tests: `ZipTests`, also with real archives in the folder `ZIP_ARCHIVES`, and `ZipOldMethodTests`, also with 7-Zip.
- **.lzx archives of the Amiga are read**: new driver `LzxDriver` with `LzxDriverProvider`; register it beside `LhaDriverProvider`.
  Files, folders, dates, notes and protection bits, and files that are packed together. Every checksum is checked. Nothing is
  written. Tests: `LzxTests`, also with real archives in the folder `LZX_ARCHIVES`.
- **Files packed with lh1 in .lha archives are read**, beside lh0 and lh4 to lh7. Tests: `LhaTests`.
- **Active FTP from a guest works through the built-in NAT** (`RetroIO.Network.Nat`): on a connection to port 21 the commands `PORT` and
  `EPRT` get an address and a port of this computer, and the server's data connection goes on to the guest. Only the server may
  connect, once. `NatRouter.FtpDataConnections` counts them. Before, `get` and `ls` of an old FTP client got no data. Tests: `NatFtpTests`.
- **Commodore 1541 disks with raw tracks are read**: `.g64` images. `G64Image` gives each track and half track as it is in the file,
  with its length and its speed zone, or the speed of each byte, for a drive in an emulator. Files on tracks in the normal format are
  listed and read as on a `.d64`. A sector that cannot be read gives an error with its place and the reason (not on the disk, no data
  block, wrong checksum, bits that are no data); the other files are not affected. The file driver writes nothing, and images of the
  1571 are not opened. Provider: `G64DriverProvider`; register it beside `CommodoreDiskDriverProvider`. Tests: `G64Tests`, also with VICE's
  `c1541` in both directions, and with the disks in the folder `G64_DISKS`.
- **Raw tracks of a `.g64` are written**: `G64Image.WriteTrack` puts a track or half track in its old place, or behind the end of the
  file when it has none or does not fit there, and `G64Image.Save` writes the file. For a drive in an emulator.
- **`Display3270.LocalAttachment`**: for a display on a local 3274, not on a network. A query that comes after Enter is answered, and
  the Enter waits behind it (GA23-0061-2 Figure 1-16 part B). Off by default: then the query is refused with X'0871' as before.
- **Atari ST hard disks**: disk images with the partition table of Atari (AHDI) are read and written. Each partition is a folder with
  the letter TOS gives it, `/C`, `/D` and so on. New disks from 6 MB to 1 GB are made, and partitions are made, deleted, moved, resized
  and formatted through `IPartitionEditor`: from 5 MB to 512 MB each, up to 24. Tables made with the programs of ICD, and damaged ones,
  are read and not changed. Provider: `AtariHardDiskDriverProvider`, layouts `atari-hd-20m`, `-100m`, `-500m` and `-custom`. An image
  whose bytes are swapped in pairs, as some IDE disks have it, is not opened. No hard disk driver is put on a new disk: EmuTOS has its
  own. Tests: `AtariHardDiskTests`, also with Hatari, which starts from the disks and copies a file between partitions.
- **Atari ST floppies with copy protection are read**: `.stx` images of the program Pasti, when the disk has normal files. Nothing is
  written and no new ones are made. A file with a sector that cannot be read gives an error with the place and the reason (no data,
  wrong checksum, weak bits); the other files are not affected. A game that loads itself from the tracks has no files and is not
  opened. Provider: `AtariStxDriverProvider`. Tests: `AtariStxTests`, with images made in the test, which Hatari reads too, and
  with real disks in the folder `STX_DISKS`. Tried with ST BASIC, where each file is as in the plain image, and with a magazine disk
  for both the Amiga and the Atari.
- **Partition tables without names**: `PartitionTableDescription.NameSetting` is empty when partitions have no name, and
  `NumbersByPlace` says that they are numbered by their place on the disk. Both are so for the Atari ST.
- **Atari ST floppies**: `.st` (plain) and `.msa` (packed) are read and written, with folders, and new disks of 360, 720, 800 KB and
  1.44 MB are made. Providers: `AtariFloppyDriverProvider` and `AtariMsaDriverProvider`; register both. An `.st` file is recognised
  by its name and its contents. Games with a format of their own have no files to show and are not opened. Tests: `AtariFloppyTests`,
  also with the emulator Hatari, which starts from the disks, reads a file and writes one.
- **Unix System V disks (s5) are read**: new driver `S5Driver` with `S5DriverProvider`, for the root floppies of Amiga Unix 1.1,
  2.01, 2.03 and 2.1. Files, folders, links and devices with their Unix properties; nothing is written. `UnixTreeDriver` holds
  what read-only Unix drivers share. On the four floppies every file is the same as a separate reader gives. Tests: `S5Tests`.
- **cpio archives are read**: new driver `CpioDriver` with `CpioDriverProvider`, for the "new ASCII" archives of Unix System V
  Release 4, plain, packed with `compress`, and behind a script of 1024 bytes. That opens the files of the install tapes and the
  patch disk of Amiga Unix. Nothing is written. A damaged archive shows the files before the damage and says so. Tests: `CpioTests`.
- **The boot floppy of Amiga Unix is read**: new driver `AmigaUnixBootDriver` with `AmigaUnixBootDriverProvider`. The floppy has no
  file system; the programs on it are shown as `loader` and `kernel`, the kernel unpacked. Works for 1.1, 2.01, 2.03 and 2.1.
  `ReadOnlyTreeDriver` holds what drivers share that only read. Tests: `AmigaUnixBootTests`.
- **A whole install tape of Amiga Unix opens through its `index.tape`**: new driver `AmigaUnixTapeDriver` with
  `AmigaUnixTapeDriverProvider`. Each tape file is a folder, in the order of the tape, and is read when its folder is opened. New
  interface `IImagePathReceiver` in `RetroIO.Storage.Core`: a program that mounts drivers itself calls `SetImagePath` before
  `Mount` on a driver that has it. Tests: `AmigaUnixTapeTests`.
- **.lha archives are read**, such as the installs of WHDLoad: new driver `LhaDriver` with `LhaDriverProvider`. Header levels 0, 1
  and 2, the methods lh0 and lh4 to lh7, and the note and protection bits of the Amiga. Every checksum is checked. Nothing is
  written. A file packed with another method is listed, and opening it names the method. Tests: `LhaTests`.
- **New Commodore disks for GEOS**: the option `geos` ("GEOS disk", off by default) of the 1541, 1571 and 1581 layouts, and
  `CbmImageFactory.CreateBlank` with `geos`. GEOS opens such a disk without asking to convert it. The mark is the one of
  SetGEOSDisk in the GEOS 2.0 source; no GEOS program is on the disk. Tests: `CbmGeosDiskTests`.
- **Partitions of a CMD hard disk (.dhd) can be changed**: native, 1541, 1571 and 1581 partitions are made, deleted,
  resized, renamed and formatted. A partition keeps its number. When one is deleted, the later ones move down with their
  files, as CMD's HD-TOOLS does it; a check says which (`PartitionCheck.MovesFiles`), and `WritePartitions` reports its
  progress. Tests: `CmdHdPartitionEditorTests`, with c1541 and a copy of a disk made by HD-TOOLS.
- **New CMD hard disk**: layout `cmd-hd`, 2 MB to 2 GB, with one native partition. It holds no HD DOS, so a CMD HD cannot
  start from it until CMD's REWRITE DOS has put it there; files can be written to it at once.
- **Partitions of a 1581 floppy (.d81) can be changed**: made, deleted, moved, resized, renamed and formatted, beside the
  files on the disk. Same `IPartitionEditor`; new `PartitionPiece.IsTaken` for room that files use, and
  `PartitionTableDescription.NamesInUse`. Only partitions that a 1581 can open are made. Checked with c1541, which finds
  nothing to correct and formats to the same bytes. Tests: `CbmPartitionEditorTests`.
- **Partitions of an Amiga hard disk can be changed**: made, deleted, moved, resized, renamed and formatted, and made
  bootable or not. New interface `IPartitionEditor` for any kind of partition table: the table is described with its free
  room and its limits, a plan is checked without writing, and written in one step. What RetroIO does not know in the
  table is kept, a table with a damaged part is not changed, and writing that stops halfway leaves the old table in use.
  New flag `DriverCapabilities.ChangePartitions`. Checked with rdbtool and xdftool. Tests: `AmigaPartitionEditorTests`.
- **Size of a new disk before it is made**: `IBlankImageProvider.SizeOf`, for a layout with its options.
- **Amiga hard disks of any size**: two new blank disks, with a partition table (`amiga-hd-rdb-custom`) and of one
  partition (`amiga-hd-custom`), with the size typed in MB, from 2 MB to 2 GB (option `sizeMegabytes`).
- **Folders can be deleted**: `IFileSystemDriver.DeleteDirectory`, for an empty folder on FAT, Amiga, OS-9
  and native CMD hard disk partitions. On a Norsk Data disk it deletes a user without files.
  `DriverFileSource.DeleteFolderAsync` uses it.
- **Dragon and Color Computer disks**: folders can be made and deleted on OS-9 disks, through all three
  drivers (.vdk, .dsk, .dmk). DragonDOS and DECB disks have one level of files and refuse it.
- **Norsk Data disks**: files can be renamed (`NdfsDriver.RenameFile`). A name and type in use, another
  user, a name that is too long and a file kept in several versions are refused.
- **What a driver reports is what it does**: a program can offer its functions by
  `IFileSystemDriver.Capabilities` alone. Commodore, CMD hard disk and Dragon drivers now report delete and
  rename; dates, file properties, folder rename and block writing are reported where they were missing.
  New `CapabilitiesAt(path)` gives the answer for one folder, for example a CMD hard disk partition that
  cannot hold folders. `DriverCapabilities.AllChanges` is everything a read-only disk cannot do. Tests:
  `DriverCapabilityRuleTests`, for the blank disks of every provider that writes.
- **Bootable Amiga disks**: a ready-made Amiga 500 floppy (880 KB, OFS) that asks only for the name, a
  bootable option for the other floppies, and new hard disks of 20, 100 and 500 MB with a partition table
  and one bootable partition, DH0. The floppy boot program is byte for byte the one on real Workbench 2 and
  3 disks. The disks hold no Workbench files.
- **Protected Amiga files**: a file or folder whose delete flag is off is no longer deleted, and a file whose
  write flag is off no longer written over. The message says which one it is.
- **Amiga hard disks (.hdf)**: new driver `AmigaHardDiskDriver` with `AmigaHardDiskDriverProvider`. On a
  disk with a partition table (Rigid Disk Block) every partition is a folder; in an image of one
  partition the files are on the first level. The table is read by `AmigaPartitionTable`. New
  images of one partition: 20, 100 and 500 MB. The disk is read from the file as needed
  (`StreamBlockDevice`), not held in memory. The code that shows partitions as folders is shared with
  `CmdHdDriver` (`PartitionedDiskDriver`). Checked both ways with rdbtool and xdftool. Tests:
  `AmigaHardDiskTests`.
- **Amiga floppies (.adf)**: new driver `AmigaFloppyDriver` with `AmigaFloppyDriverProvider`, on the
  AmigaDOS file system `AmigaDosFileSystem`: OFS and FFS, with international names, directory cache or
  long names (DOS\0 to DOS\7), double and high density. Files and folders are read, written, renamed,
  moved and deleted, with comment, date, protection bits and owner. Hard links are followed; links are
  not made. New disks are data disks, without a boot program. Checked both ways with xdftool of
  amitools, and with 88 Workbench disks from 1.0 to 3.1. Tests: `AmigaFloppyTests`.
- **Raw floppy tracks**: new interface `IFloppyTrackImage` for an emulated floppy drive, with one turn of
  a track as raw bits (`FloppyTrack`). `AdfTrackImage` gives it for any .adf, also one without a file
  system, and takes written tracks back; `AmigaTrackCoder` makes the MFM track and finds the sectors in
  it. A written track that an .adf cannot hold is refused. Tests: `AmigaTrackTests`.
- **CMD hard disks (.dhd)**: new driver `CmdHdDriver` with `CmdHdDriverProvider`. Every partition is a
  folder: native ones, with their own folders, and those laid out as a 1541, 1571 or 1581. Files are
  listed, read, written, renamed and deleted with type, record length and date; folders in a native
  partition are made too. Checked both
  ways with c1541 of VICE 3.9 and with disks written by HD DOS 1.92. Tests: `CmdHdTests`.
- Commodore .d81 disks: **1581 partitions formatted as sub-directories are opened as folders**: files
  in `/PART/FILE` are listed, read, written, renamed and deleted, in a partition inside a partition too.
  A partition that was never formatted is listed as a file of type CBM, no longer as a folder, and is
  not opened. Tests: `CbmPartitionTests`.
- Commodore disks: **REL files (relative files) are copied with their record length** and written with
  their side sectors, on a D81 with the super side sector; a delete frees them. Until now a delete
  left the side sectors marked used and a copy stopped with an error or lost the record length. New
  property `cbm.record_length`, 0 for other file types. A REL file can be locked but not changed into
  another type. Tests: `CbmRelativeFileTests`.
- `CommodoreDiskDriver.IsGeosConvertFile`: whether a write would take the bytes as a .CVT file.
- `PathCleaner.SplitPartition`: the file path and the partition in an image address. **A `#` in a file
  or folder name is kept**: "Game #1.d64" could not be opened. Tests: `PathCleanerPartitionTests`.
- Commodore disks (.d64, .d71, .d81): **a GEOS file is read as one .CVT file**, and a .CVT file
  written to a disk becomes the GEOS file it holds (info block, VLIR records, date and type). Until
  now a copy gave only the first chain of blocks, and a delete left the other blocks marked used.
  New property `cbm.geos`; with `false` a write keeps a .CVT file as plain bytes. GEOS names show
  their small letters, which were shown as `?`. Tests: `CbmGeosTests`.
- The COSMOS Ethernet hub (`RetroIO.Protocols.Xmsg.Hub`) has **a TLS port with a login before
  joining it**, off by default (`TlsEnabled`, `TlsPort` 5012, `TlsBindAddress` 127.0.0.1,
  `TlsCertificatePath` and `TlsCertificatePassword`, a .pfx file). The plain port (5010) is not
  changed. On the TLS port a member may send the same `XLG1` login the XMSG node takes on a TLS
  HDLC line (`HubLogin`), checked with RetroServer's users (the XMSG console right); a member from
  another computer must, one from 127.0.0.1 need not. A TLS port on another address with no users
  stops the hub at start with the reason. The uplink to another hub can run TLS too:
  `host:port tls` or `host:port tls:PIN`, with `UplinkLoginUser` and `UplinkLoginPassword`
  (`HubUplink`). In `xmsghub-config.json`, `--XmsgHub:*` and the management API (the two
  passwords only as "is set" flags and new values). Tests: `HubTlsTests`.
- RetroServer's XMSG node takes **a list of HDLC lines over TCP, machines that dial in and machines
  it dials out to, any number of both at once** (setting `HdlcLinks`, such as
  `in 100, in 101, out 103 10.0.0.5:10362`; `XmsgHdlcLinks`). Before, the one HDLC line over TCP
  either dialled or waited, so a relay could not be set up. Once a dial-in line is listed only the
  listed machines may dial in, and a dialled machine must be the one named. Only plain TCP is built
  as the link security; `tls`, `ssh` and `telnet` are refused by name. In `xmsgnode-config.json`,
  `--XmsgNode:HdlcLinks` and the management API.
- New package `RetroIO.Sdlc`: **IBM SDLC** on top of `RetroIO.Hdlc`. A decoder that names every
  SDLC command and response, modulo 8 and 128 (address kind, poll/final, N(S)/N(R), FRMR field
  decoded, plain-words text), and primary and secondary station logic in normal response mode
  (connect, window, RR/RNR/REJ, checkpoint retransmission, reply time-out and retry, XID, TEST,
  SIM/RIM, DISC/RD/DM, FRMR), driven by a time the caller passes in: no threads, no timers. Per IBM
  GA27-3093-3.
- New package `RetroIO.Protocols.Sna`: **IBM SNA decoding**. Transmission headers (FID2 and FID4
  field by field, FID0/1/3/F read), request/response headers with every bit named, the names of
  every request and response in the manual's code tables, sense codes, XID formats 0 to 3, BIND
  fields (RU sizes, LU names, LU 2 screen size), and a plain-words text form of a whole PIU. Per IBM
  GA27-3136-5 (XID format 3 per GA27-3136-10).
- Management API: **the dial-up settings can be read and changed** (`GET` and `PUT`
  `/api/v1/dialup/settings`, `ManagementApiClient.GetDialUpSettingsAsync` and
  `UpdateDialUpSettingsAsync`, `DialUpSettingsDto`): every key of `dialup-config.json`, applied at
  the next start, with the same administrator rule as the DriveWire calls.
- RetroServer's XMSG node can **record every raw frame it sends and receives, on every link**
  (`XmsgFrameLog`, recorded in `MultiPathLink`): one line per frame with the time, the link
  (`ethernet`, `hdlc-tcp`, `hdlc-serial`), the direction and the bytes in hex. Settings
  `FrameLogEnabled` (off by default), `FrameLogPath`, `FrameLogMaxBytes` and `FrameLogFiles` (size
  limit with roll-over) in `xmsgnode-config.json`, `--XmsgNode:*` and the management API. Written
  by a background thread from pooled copies, so the links do not wait for the disc.
- RetroServer's XMSG node (`XmsgNodeService`) runs **Ethernet, an HDLC line over TCP and an HDLC
  line on a serial port, each switched on on its own, any number at once**, all as paths to the
  same peer under one node, file server and program port (`MultiPathLink`): it sends on the first
  path that is up (Ethernet, then HDLC over TCP, then serial) until it goes down, takes frames from
  every path, and moves waiting frames to the next path that is up. Settings `EthernetEnabled`,
  `HdlcTcpEnabled`, `HdlcTcpMode` (`tcp_client`, `tcp_server`), `HdlcSerialEnabled`, `HdlcHost`,
  `HdlcPort`, `SerialPort`, `SerialSpeed` in `xmsgnode-config.json`, `--XmsgNode:*` and the
  management API. With no link on the node does not start. They apply at the next start.
- `RetroIO.Storage.Core`: **`IFileSource`, one shape for anything with files in
  it**: describe, list, read, write, delete, rename, folders, and properties read and
  changed as text; every failure is one `FileSourceException` that keeps its cause.
  `DriverFileSource` puts any mounted disk driver behind it.
- `RetroIO.Storage.Core`: **file property descriptions** (`FileSystemCapabilities.PropertyDescriptions`)
  on every driver with properties: label, meaning, kind, choices with labels, limits, and whether it
  can be changed. **One general change call**, `IExtendedAttributeSupport.SetFileProperties`, which
  changes properties in place and refuses a bad change before touching the disk. The CP/M password
  is changed through it too. Checked for every blank layout by `PropertyDescriptionRuleTests`.
  A driver can give the form a person reads (`IPropertyTextForm`): NDFS dates come out as dates
  (empty when not set) and NDFS access is shown and changed in SINTRAN's PUBLIC,FRIEND,OWN letters,
  while the side file keeps the stored words. `OptionDescription` gains `Hint` and `FormCheck`.
- `RetroIO.Storage.Core`: **kinds of source as metadata** (`IFileSourceKind`, `FileSourceKindRegistry`):
  id, name, group (local, server, disk image), whether a file manager offers it, and the
  connection settings as option descriptions (`ConnectionSettings` holds the shared ones: host,
  port, user, password marked secret, folder, read-only). Opening a kind connects at once, so a
  wrong host or password shows when the user presses Connect.
- `RetroIO.Storage.Providers`: **FTP, FTPS and TNFS as file sources** (`FtpFileSource`,
  `TnfsFileSource`) with their kinds. TNFS now deletes, renames and makes and removes folders
  (UNLINK, RENAME, MKDIR, RMDIR), which the old provider refused; checked against RetroIO's own
  TNFS server (`TnfsFileSourceTests`). The old FTP and TNFS providers run on them.
- `RetroIO.Storage.Providers`, `RetroIO.Storage.Azure`: the rest of the source kinds:
  `LocalFolderFileSource`, `SftpFileSource` (password or key, host key checked, a pinned key or
  "trust the first time"), `EconetFileSource` (list and read only), `AzureBlobFileSource`, and
  `FileSourceKinds.AddTo` / `AzureBlobFileSourceKind.AddTo` to fill a registry. Azure is marked not
  offered in a file manager.
- `RetroIO.Storage.Core`: **choosing a layout when opening** (`ILayoutChoice`, `LayoutCandidate`,
  `LayoutCertainty`): the layouts that fit an image with how sure each is and why, opening with one,
  and a layout typed in from described settings. The CP/M provider has it: a 200 KB plain image
  lists Kaypro II, Osborne 1 and TIKI-100.
- `RetroIO.Storage.Providers`: **`FileSourceFileSystemBackend`**, so RetroIO's file servers can
  serve any file source (a disk image, FTP, SFTP, Azure), not only a host folder.
- `RetroIO.Protocols.Tnfs`: **fix** - the server's delete, rename, make-folder and remove-folder
  went to the host's disk directly instead of through its backend.
- `RetroIO.Storage.Core`: **fix** - a disk image source now gives an entry for its top folder "/".
- **Removed (breaking)**: `VfsResolver`, `VfsPluginRegistry`, `IExtFsPlugin`, `ZipFsPlugin` (use
  `ZipFileSource`), the Storage.Local `MountConfigStore` (use `UnifiedMountConfigStore`), and
  `IFileSystemMetadataDescriptor` with `IFileSystemDriver.GetMetadataDescriptor` (use the property
  descriptions in `FileSystemCapabilities`).
- **Removed (breaking)**: the old storage layer, now that everything runs on file sources:
  `RetroVFS`, `VfsCore` and its caches, `MountRegistry`, `IVolumeProvider` with `MountInfo`, the
  volume providers (`NativeVolumeProvider`, `TnfsVolumeProvider`, `FtpVolumeProvider`,
  `SftpVolumeProvider`, `EconetVolumeProvider`, `DiskImageVolumeProvider`,
  `AzureBlobVolumeProvider`), `VfsFileSystemBackend` and `VfsWriteBackFileStream`. Use the file
  source of each kind, `FileSourceFileSystemBackend` to serve one, and `DiskImageFileSource` for an
  image.
- `RetroIO.Storage.Local`: **`DiskImageFileSource`** and the `diskimage` kind: an image file opened
  with its format found or named, and a partition picked (`raw` or empty for the whole image, `a` to
  `h` for a BSD or Sun label, `0` to `3` for an MBR entry); the format choice lists the factory's
  formats. This is the opening rule of the removed disk image provider, kept whole.
- `RetroIO.Protocols.DriveWire`: an image's format is found from its contents by the drivers'
  detection, not from its file name; a VDK image saved as `.dsk` now opens as VDK. A file no format
  knows is refused. **Breaking** for a file the old rule opened only because of its name.
- `RetroIO.Storage.Core`: **a copy onto a disk gets back the properties a write there puts back**
  (`FileCopy.CopyWithPropertiesAsync` and `FileCopy.CarryPropertiesAsync`): the target's
  `WritablePropertyKeys`, for NDFS the access word and the created, last read and last written
  dates, from another disk or from a side file. The disk's own write rules still apply (where the
  file goes, its size, its owner from the folder). A side file now holds only the keys the source
  names.
- `RetroIO.Storage.Ndfs`: a write with properties takes the readable form back (a date as text, or
  the stored number); a date word with no exact date form (hour 24, say) is shown as its number, so
  a copy keeps every stored word unchanged.
- `RetroIO.Protocols.Econet`: **fix** - the disc free-space answer (`*FREE`) read the drive of the
  path the server computed, so a disc served from a file source got the server's "unknown" answer
  or a drive of this computer. It now asks the disc's own storage (`IFileSystemBackend.TryGetSpace`,
  new, with a "not known" default).
- `RetroIO.Demo`: rewritten on file sources. Every menu comes from the kind descriptions and the
  driver factory, so it names no format and no kind; it browses, shows properties, reads raw blocks,
  and copies with properties in both directions.
- `RetroIO.Storage.Providers`: **ZIP files as a read-only source** (`ZipFileSource`, kind `zip`,
  added by `FileSourceKinds.AddTo`).
- `RetroIO.Server.Hosting`: the Econet discs and the COSMOS file server are served through file
  sources (`ServedSources`); **breaking** - `EconetVfsDiscs.BuildComposite` returns the sources
  instead of a `VfsCore`, `XmsgFileServerStore.Build` gives an `IDisposable`, and
  `XmsgFileServerStore.VolumeId` is gone. **Fix**: that storage is now closed at shutdown.
- `RetroIO.Storage.Providers`: `TnfsFileSourceKind.SettingsFromAddress` reads a TNFS address;
  **fix** - a port that is not a number is refused instead of becoming the default.
- `RetroIO.Storage.Core`: `FileCopy.CarryPropertiesAsync`, the property half of a copy on its own.
- `RetroIO.Storage.Core`: **side files and copying with properties** (`SideFile`, `FileCopy`,
  `FileCopyResult`): one rule for the .xat file beside a file, and a copy between any two sources
  that keeps a file's properties, on the file or in its side file. `NdfsXatSerializer` and
  `XatSidecar` use the same name rule.
- **Breaking:** `BlankImageOption` is now `OptionDescription` and `BlankImageOptionKind` is
  `OptionKind` (with a new `Date` kind); it gains a meaning, a secret flag, "can be changed",
  choice labels and `ToText`. `ExtendedAttributeValues.ReadOnly` takes the descriptions.
- `RetroIO.Storage.Local`: **CP/M 3 passwords**, read, shown and written. `CpmFile.PasswordMode`
  (read, write or delete protection) and `Password` (unscrambled: the key is stored beside it, so it
  is a scramble, not a hash), `CpmFileSystem.PasswordsEnabled` and `LabelPassword`; `SetPassword`,
  `SetLabelPassword` and `SetPasswordsEnabled` write them as Digital Research's CP/M 3 BDOS does
  (BDOS30.ASM, released source), including the mode copy in the stamp slot. The driver gives
  `cpm.password_mode` and `cpm.password`. Checked on the only two protected disks found in 739 real
  Amstrad disks: setting the password again gives the bytes the disk holds (`Cpm3PasswordTests`).
- `RetroIO.Storage.Local`: **Epson QX-10 CP/M disks** in ImageDisk files: two system cylinders of
  256-byte sectors, then 2 KB blocks, 190 of them, 128 entries, two extents an entry; measured on four
  real disks, read and written (`EpsonQx10CpmTests`).
- `RetroIO.Storage.Local`: **CP/M 3 date stamps**, read and written. `CpmFile.Created`, `Accessed`
  and `Updated` (and the driver's file times) come from the stamp entries INITDIR makes; a file
  written to a disk that keeps stamps is stamped from `CpmFileSystem.Clock` in the slot of its first
  extent, as CP/M 3 does. Checked on disks Digital Research's CP/M 3 stamped itself, and CP/M 3's
  DIR [FULL] lists a RetroIO-written file with its stamps (`Cpm3StampTests`).
- `RetroIO.Storage.Local`: **8-inch IBM 3740 CP/M disks** (77 tracks of 26 sectors of 128 bytes, raw
  256256-byte images): the DPB Digital Research's CP/M 2.2 Alteration Guide gives, skew 6 as measured
  on the z80pack CP/M 2.2 and 3 disks; read and write, checked by cpmtools (`Ibm3740CpmTests`).
- `DetectionHints.Reader` and `TryReadAt`: a detector can read past the header bytes, for a file or
  a stream. **Detection from a stream now finds what detection from a file finds** (checked for
  every blank layout in `BlankImageRuleTests`): it looks inside a Sun, BSD or PC partition table when
  nothing matches at the start (`PartitionDetectionService` has stream forms), a new C128 CP/M 1581
  disk is found by its track 40 header, and a DragonDOS disk with no file name by the geometry in its
  allocation map (track 20 sector 1, bytes FCh to FFh, as ddos12.asm checks it) and its size.
- `RetroIO.Storage.Local`: **new blank CP/M disks** for the C128 on 1541, 1571 and 1581 images, C64
  CP/M 2.2 on a 1541 image, the Amstrad CPC data format and the PCW 180K format (DSK files), and
  CP/M-86 on 160 KB and 320 KB IBM PC floppies. The C128, C64 and CP/M-86 disks hold the bytes
  Commodore's C128 FORMAT program (FORMAT.ASM, 08 June 1987) writes. The C128 disks are checked byte
  for byte against real disks; the C64 disk is not (no real freshly formatted one found); for CP/M-86
  the side-count byte matches the real IBM disks (`C128CpmBlankTests`, `AmstradCpmBlankTests`). Each
  new disk opens empty, takes a file, and is found again by detection: a new C64 or 1581 CP/M disk by
  the marks FORMAT writes (C64: "KMBE" and an all-E5h directory; 1581: an all-E5h directory and the
  "CP/M PLUS" header on track 40, which tells it from a TIKI-100 800 KB disk of the same size).
- `IBlankImageProvider.CreateBlank(layoutId, options, stream)`: writes a blank image to a stream.
  NDFS writes its pages straight out and keeps only the pages it fills in memory, so the 630 MB
  SCSI disk (601 MB) is written with less than 64 MB allocated, where the array form allocated
  630 MB (measured in `BlankImageStreamTests`); it ran a RetroCommander test run out of memory. `NdfsImageCreator.CreateImage` and the new `NdfsImageCreator.WriteImage` use
  the same path. Other formats keep the default, which makes the array and writes it.
- `RetroIO.Storage.Ndfs`: **a new 1.2 MB floppy boots, and FLOMON starts its program.**
  Measured on nd100x with the TPE floppy 210523I01-XX-01D: FLOMON is in page 0, in bytes 2000-2015
  of page 0, and in the bit file page after the map. The copy RetroIO carried came from the X.25
  install floppies, which do not boot; the 616 page floppy now gets all three parts from the TPE
  floppy. FLOMON loads and starts the one file of type BPUN on the floppy, whatever its name; with
  none or two it stops at `FLOPPY-MON-H02`. Proven on nd100x and on the RetroCore ND-100.
- `RetroIO.Storage.Ndfs`: **writing the bit file wiped the rest of its page.** It built each page
  from zeros; it now changes only the map bytes, so a file write no longer breaks a FLOMON floppy.
- `RetroIO.Storage.Ndfs`: **zero pages are stored.** A plain write made every all-zero page a hole,
  and FLOMON cannot load a file with holes. Now every page is stored, unless the write carries an
  `ndfs.holes` list (from a `.xat` file), which makes those pages holes again.
- `RetroIO.Storage.Ndfs`: a path with a doubled slash (`/SYSTEM//TPE:BPUN`) stored the name
  `/TPE:BPUN`.
- The Clear key puts the inbound reply mode back to field mode, as GA23-0059-4 Table C-1 (p. C-1) says.
- **`StatusLine3270` draws line 25 in IBM's columns, not wc3270's** (SY27-2512-6 p. 2-3, figures 2-4 to 2-12): the 4 at position 1, A or B at 2 (B under TN3270E, A only while connected), the My Job, Unowned or System Operator box at 3, the Do Not Enter X at 9 with its reason in 11 to 17 using IBM's symbols (clock for TWAIT, `SYSTEM`, Go Elsewhere, More Than, `-f`), and the insert caret at 52 with extended data stream or 41 without. **Breaking:** `Build` no longer takes an LU name and no longer draws the LU name or the cursor; the new form is `Build(display, connection, tn3270e, extendedDataStream, line)`, the line must be at least 64 columns, and `Message` returns IBM's symbols instead of x3270's texts ("X Wait", "X Protected", "X Overflow", "X Not Connected", "X [TCP]" are gone). New `Display3270.CursorRow` and `CursorColumn` (from 1) so a program can show the cursor in its own status bar.
- `KeyboardLock.MinusFunction` and `Display3270.RefuseFunction`: a key whose function is not available now locks the keyboard with Minus Function, shown as "X -f", until Reset (x3270 KL_OIA_MINUS; GA27-2890-4 p. 3-32). Used for Attn on a TN3270E connection with no SNA session bound.
- `Display3270.Erase`: erase left, the PC Backspace of wc3270. The cursor moves one place left and that character is deleted the way `Delete` does it; at the first position of a field nothing happens. Follows x3270's `Erase` action step by step.
- **Five network packages, moved from RetroCore**: `RetroIO.Network.Ethernet` (the backend interface for an emulated network card, the backend registry, TCP, hub, UDP-multicast and TAP links), `RetroIO.Network.Nat` (the built-in NAT, on any subnet), `RetroIO.Network.Pcap` (a real host adapter through SharpPcap), `RetroIO.Network.Router` (the dial-up router; new `IpRouter.TryAddLink`) and the new `RetroIO.Network.DialUp` (`SlipDialUpSession`: an optional text login with a quick or a slow check, then SLIP to `NatDialUpSide` or `RouterDialUpSide`).
- Copy conversions in `RetroIO.Storage.Core`: `ITransferConversionProvider`, `TransferConversion`, `TransferText`. A driver says, as data, how a file can be changed on copy out and copy in. CP/M (`cpm-text`, cut at the first Ctrl-Z), NDFS (`sintran-text`, bit 7 cleared on copy out, clear or ND even parity on copy in) and Commodore (`petscii-text`, either character set) offer one each. A byte with no meaning under a rule is refused.
- Raw directory names on Commodore disks, for directory art: `CommodoreDiskDriver.ReadRawDirectory`, `WriteRawName`, `InsertDelEntry`, `ReadRawDiskName`, `ReadRawDiskId`, `WriteRawDiskHeader`.
- `IRawDirectoryNames` draws and encodes names: `RawDirectoryLayout` gains `GlyphIndex` (for each byte, its glyph in a character set of the machine's character ROM), `GlyphWidth`, `GlyphHeight`, `CharacterRomSize`, `CharacterSets` and `CharacterRomDescription`, so a program can draw names from a ROM file the user has (none ships); and `EncodeText` turns typed text into the bytes the disk stores, by the driver's own rule for file names. The Commodore driver fills them in (PETSCII to screen code by sta.c64.org/cbm64pettoscr.html, the 4096-byte C64 character ROM with two sets).
- Trunks as leased lines in `RetroIO.Protocols.X25.Switch`: `HdlcTcpSwitchPort` (`transport = hdlc-tcp`, alias `hdlc-ppp`) and `HdlcSerialSwitchPort` (`transport = hdlc-serial`) carry X.25 over LAPB over 0x7E byte-stuffed HDLC framing on a TCP connection or a serial device, with DCE and DTE roles, redial, X.25 restart after the link comes up, and link counters (`HdlcSwitchPortBase.GetLinkSnapshot()`: link ups, link resets, frames, retransmissions, REJ, FCS errors, wire bytes). New port keys: `device`, `baud`, `databits`, `parity`, `stopbits`, `flow`, `lapb_t1`, `lapb_t2`, `lapb_t3`, `lapb_n2`, `lapb_k`. The real serial device is not exercised by the tests (no virtual serial pair was available); the serial port is tested over an in-memory line.
- `SwitchPortFactory.Create(PortConfig, ILogger)`: the one place that turns a port configuration into a port by its transport. A transport it cannot run throws `NotSupportedException` naming the port and the transport. `IMonitoredSwitchPort`: the monitor view of a port with a line (`PacketCaptured`, connection counts, `LastError`), implemented by `XotSwitchPort` and the HDLC ports.
- `LapbLayer.LinkResets` and `OnLinkReset` (also `LapbStation.LinkReset` and `LapbStatistics.LinkResets`): count of times a link that was up was reset (SABM or FRMR received, or set up again after N2 tries).
- A telnet PAD in `RetroIO.Protocols.X25.Runtime` (`TelnetPadServer`, switched by the new `RuntimeConfig.TelnetPad` section: `Enabled`, `Port`, `BindAddress`, `MaxSessions`; off by default, loopback and port 2323). Every telnet connection gets its own `PadClient` and acts as an X.28 terminal. `ProtocolRuntime.TelnetPadStatus` says off, listening (with the session count) or failed with the reason (for example port in use); a failed listen never stops the runtime. `ProtocolRuntime.ApplyTelnetPadConfig()` restarts it after a settings change.
- RetroServer's own XMSG node (`XmsgNodeService`, in `RetroIO.Protocols.Xmsg.Plugins`): it joins an Ethernet segment, normally RetroServer's hub, and opens a gRPC port (default 127.0.0.1:5011) that client and server programs connect to. Settings in `xmsgnode-config.json` and `--XmsgNode:*`; off by default.
- Programs connected to RetroServer can send log lines (`Log` request, `PluginLoggerProvider`); they are kept under the category `XmsgProgram.<name>` and filtered by `ProgramLogMinimum`.
- The connection carries a protocol revision and a feature list both ways (`Hello.protocol_revision`, `NodeInfo`), so it can grow without breaking older programs.
- Developer documents for XMSG programs: `docfx/xmsg/` (guide, protocol reference, logging, versioning).
- `ChatClient(IXmsgKernel, IXroutNames, nickname)`, so a chat client can run on a connection to RetroServer.
- **`RetroIO.Protocols.Xmsg.Hosting`**, a new package with everything a program needs to run an
  XMSG node: the topology file, a node builder, the state-file names, the clean-shutdown steps (TAD
  logouts, LAPB DISC), the restart announcer, the folder sync daemon and the file push and pull
  drivers. It was internal code inside `xmsgrunner` (RetroXmsg); it moved so RetroServer and the
  runner share one copy. The state files now go in a folder the caller names, not beside the exe.
  The topology check also refuses a duplicate id or alias, a via chain naming an unknown node, an
  unknown transport and a `self` that is not listed.
- **`RetroIO.Protocols.Xmsg.Hub`**, a new package with the COSMOS Ethernet hub that ND machines
  join over TCP. It was the `xmsghub` program in RetroXmsg; that program now uses this package.
  New in the move: a listen address, counters per member, a buffer of recent frames (each kept
  once, from its sender to the hub, with what the hub did with it), a buffer of log lines, a pcap
  writer that writes to any stream, and `XmsgHubService`, a hosted service that reports `Failed`
  instead of stopping its host when the port is taken.
- RetroServer hosts the hub: `xmsghub-config.json` with the `XmsgHub:` keys, off by default
  (`RetroServerOptions.EnableXmsgHub` leaves it out entirely). The management API has
  `api/v1/xmsghub/` status, members, log, frames (JSON with the bytes) and `frames.pcap`, plus
  settings to read and write. `ManagementApiClient` has a call for each. The server manager starts
  and stops it with the other protocols.
- **XMSG plug-in servers over gRPC**, three new packages. A plug-in is a separate program, in any
  language, that runs only server code and dials the node over one two-way gRPC stream.
  `RetroIO.Protocols.Xmsg.Plugins.Contracts` holds the `.proto` file. `RetroIO.Protocols.Xmsg.Plugins`
  is the node's side: `PluginServerHost` does each request on the node's pump thread, and
  `PluginConnectionService` is the gRPC service. `RetroIO.Protocols.Xmsg.Plugins.Client` is the C#
  plug-in's side: `PluginConnection` gives the XMSG kernel and XROUT name calls carried over the
  stream. The C# chat server runs on it, tested over a real in-memory gRPC stream.
- `RetroIO.Protocols.Xmsg.Api`: `IXroutNames`, the XROUT name calls as an interface, and
  `XroutDirectory.For(kernel)` for the in-process table. `IXmsgKernel.SystemNumber`. `XroutLetter`
  builds and takes apart a letter. `XroutDirectory.ForwardLetter` forwards a letter that already
  carries its header.
- `RetroIO.Protocols.Xmsg.Node`: `IXmsgNameOwner`, so a bridge server can answer letters for names
  in its own name table.
- `RetroIO.Protocols.Xmsg.Chat`: `ChatServer(IXmsgKernel, IXroutNames)`, so the chat server runs
  inside a node or as a plug-in.
- `RetroIO.Protocols.Xmsg.Node`: `XmsgNodeHost.DeliverInboundOnPump`. When on, payloads from the
  link are queued and handled inside `Pump()`, so a link that delivers on its own thread (the
  Ethernet backends) no longer runs server code at the same time as the pump thread. Off by
  default; the HDLC path is unchanged.
- X.25 switch, end-to-end interrupt confirmation (X.25 4.3.7, X.75 3.3.5): `X25Config.ConfirmInterruptsFromFarEnd`, `X25Layer.ConfirmInterrupt`, `ISwitchPort.InterruptConfirmed` / `ConfirmInterrupt`. The switch passes the far end's confirmation back across the call instead of confirming at once; a second interrupt before it is a procedure error (reset, diagnostic 44).

### Changed
- **Color Computer disks: a new file goes where Disk BASIC would put it.** The search for free space follows the ROM: it starts at
  granule 33, looks at the lower granule of each track first, and goes up a track before it goes down one. Before, it started at 34 and
  went down first. Existing disks are read as before. Tests: `DecbGranuleSearchTests`.
- **TNFS server: the code that compares names with the lines of a `.ignore` file is new**, with the same answers. The time no longer
  grows out of hand with many stars in a line. Tests: `TnfsIgnoreGlobTests`.
- **Six packages have new names**, with their folders, projects and assemblies: `RetroIO.X25` is now `RetroIO.Protocols.X25.PacketLayer`, `RetroIO.Hdlc` is `RetroIO.Protocols.Hdlc`, `RetroIO.Lapb` is `RetroIO.Protocols.Lapb`, `RetroIO.Sdlc` is `RetroIO.Protocols.Sdlc`, `RetroIO.Link` is `RetroIO.Protocols.Link` and `RetroIO.Storage.Local` is `RetroIO.Storage.Formats`. The namespaces `RetroIO.Sdlc`, `RetroIO.Link` and `RetroIO.Storage.Local` changed in the same way; the namespace `RetroIO.Link.Hdlc` of the HDLC package and the namespaces of the LAPB and X.25 packet layer packages are as before.
- **FAT12, FAT16 and FAT32 share one class**, `FatFileSystem`. The attribute text of FAT12 files is now hexadecimal, as for the others.
- The XMSG node's single link choice `Link` / `HdlcMode` (added earlier in this release) is
  replaced by the three switches above. A file or command line that still says `Link` and
  `HdlcMode` keeps its one link; the management API no longer has the two fields.
- `SwitchConfigLoader` now throws `InvalidDataException` for a `transport` value it does not know (it was read as XOT). A missing `transport` key still means XOT. `x25switch` and the Desktop built-in switch build their ports through `SwitchPortFactory` and stop with a message naming the port and the transport when one cannot be run, instead of running every port as XOT.
- `RetroIO.Protocols.Xmsg.Live`: `LapbLayerAdapter` and `EthernetLink` no longer write to the
  console. Their lines (a refused send, a link failure, a shutdown handler that threw) go to the
  new `Log` property, and are dropped when it is not set.
- **SFTP mounts now check the server's host key and refuse an unknown one.** An existing `sftp://`
  mount that worked before stops working until you give it `?hostKey=SHA256:...` (the fingerprint
  from `ssh-keygen -lf`), or `?hostKeyCheck=accept-new` to remember the key on the first
  connection. `?hostKeyCheck=off` restores the old behaviour. See `RetroIO.Storage.Providers`.
- X.25 / X.75 (2026-11-23, matched with x25emu):
  - At an STE, a short data packet with M=1 and D=0 resets the circuit with diagnostic 103 (X.75 3.3.4).
  - An STE no longer times out an unanswered incoming call; X.75 Annex D has no T11.
  - A reset or clear for a local procedure error goes to the other leg of the call as remote procedure error, reset 0x03 and clear 0x11 (X.25 Table C-4).
  - The owner of the circuit is told about a procedure-error reset when the reset is sent, not when it is confirmed.
  - A transit network that refuses a call adds its own DNIC to the transit list in the refusal (X.75 5.3.1).

### Fixed
- **The file server waits for a file that another program holds for a moment.** Opening it is tried again every 20 ms for up to 2
  seconds, and then gives the same error as before. A virus scanner often holds a file that was just written. Tests:
  `LocalOpenWhileHeldTests`.
- **An Amiga file that is written with its properties gets the date that is given**, also when that is a whole second in the second of the
  writing. It kept the time of writing then. Tests: `AmigaFloppyTests`.
- **A `.msa`, `.stx` or `.dmk` image that is refused, or replaced by another one in the same driver, is closed.** It stayed open, and the
  file was locked. Tests: `ReadOnlyDriverCloseTests`.
- **Amiga disks: four faults in reading damaged and oddly made disks.** One bad entry no longer hides the other files of its folder.
  A file whose header has the number of blocks of the whole file is read. A folder that is listed inside itself is left out, so that
  a program which walks the folders comes to an end. Two files of one name in one folder are both read: the second has the path
  `NAME{number}`, and so has a file that stands in the wrong place of its folder. 58,824 files on 1,057 floppies were compared with
  amitools 0.11.0; all are the same. Tests: `AmigaDamagedFolderTests`.
- **A backslash in a file name stays a letter on Amiga, Unix and CP/M disks.** `DriverFileSource` took it as a folder sign, so the
  properties of a file such as `#?+-\` were not found, and a new file lost the backslash from its name. Each disk now says it with
  `FileSystemCapabilities.BackslashInNames`, and `FileSourceBase.NormalizePath` has a second form that takes the answer. Folders of
  this computer and servers are as before. Tests: `DriverFileSourceTests`.
- **The last block of a Commodore file is no longer left out when its end mark is 0.** All 254 bytes of the block are given, as a 1541
  does; the drive then repeats blocks without end, and here the file ends. Found on a Sky Travel disk. Empty files stay empty.
- **File servers give the right one of files with the same name** on a Commodore disk. The list made by `FileSourceFileSystemBackend` (TNFS,
  Econet, COSMOS) now has the last part of each file's path, such as `NAME{5}`, where it had the shown name twice; the first file was
  read for both. Names that are there once are as before. Tests: `ServedSameNamesTests`.
- **Commodore files that are listed with the same name are told apart.** Names with graphics characters are all shown with question marks,
  and some disks have the same name more than once; reading, renaming or deleting then took the first of them. `FileMetadata.Path` of
  such a file now ends with its place in the directory, as in `/NAME{5}`, which stays the same when other files are deleted. The
  name that is shown, and the path of a name that is there once, are as before. Files with such names can now also be renamed,
  deleted and changed. A file that is written over keeps its place and its name on the disk. A directory that goes in a circle is
  listed once, and does not take all memory. For D64, D71, D81, G64 and CMD hard disks. Tests: `CbmSameNameTests`.
- **A `.g64` disk with a bad track opens**: `G64Image.TrackAt` gives nothing for that track, `G64Image.ProblemAt` says why, and only files
  on it cannot be read. Before, the whole disk was refused.
- **PC, Atari `.st` and Norsk Data disks save each change at once.** A changed, renamed or deleted file was kept in memory until the disk
  was closed, so it was lost when the program stopped before that. The Norsk Data functions for users and object blocks had the
  same fault. A rule test now checks this on the blank disks of every driver.
- **New PC disks are accepted by other programs**: the boot sector now has the sectors per track, the heads, the sectors before the
  partition, a serial number and the label, and floppies have the media byte of their size. mtools refused every new disk before.
- **FAT files have dates**: they are shown, set when a file is written, and kept when it is moved. A new file no longer takes over
  the date of a deleted one.
- **FAT files are not lost when a folder is full**: moving a file into a full folder deleted it, and making a folder there lost a
  cluster. A folder cannot be moved into itself, and a folder whose chain is a loop is refused; it took all memory before.
  Disks made by earlier versions open as before. Tests: `FatDiskRepairTests`.
- **The drivers S5, CPIO, LHA, AMIX-BOOT, T64, TAP, CRT, PRG and P00 close their file when they are disposed.** They kept it
  open, so on Windows the file stayed locked after the archive or disk was closed. The first four are new in 0.1.0-alpha.10; the
  drivers for C64 files had this fault before that too. Tests: `ReadOnlyDriverCloseTests`.
- **Norsk Data disks: same name, different type**: writing `A:SYMB` replaced the contents of `A:TEXT`, and
  deleting `A:PROG` deleted `A:TEXT`. Writing, deleting and making a contiguous file now look at the name
  and the type together. A name without a type is a file of its own.
- PC partitions are **shown from 1**, as PC systems count them; two of the three lists showed them
  from 0. The id that opens one (`#0`) still counts from 0. PC and BSD partitions are now found by
  one piece of code each, so `PartitionDetectionService` also reports a read error instead of giving
  no partitions, and an image that is not a whole number of 512-byte sectors (a .d64) no longer stops
  the search with an error. `PartitionDetectionService.GetMbrPartitionTypeName` is gone; use
  `MbrPartitionEntry.GetPartitionTypeName`.
- `RetroIO.Storage.Local`: opening an ImageDisk (.IMD) CP/M disk with given parameters read the
  file's own bytes as sectors, and a save wrote flat sectors over the ImageDisk file.
- `RetroIO.Protocols.Econet`: the AUN client bound its socket to the loopback address, so it
  could only reach a file server on the same computer. It now binds to every interface.
- `RetroIO.Protocols.Tnfs`: the client called every refusal from the server "Invalid response"
  (EIO) on open, open folder, stat and write, because it wanted the success answer's length before
  reading the status; an error answer is only the 5-byte header with its status. A missing file is
  now ENOENT, as the server sent it.
- `RetroIO.Storage.Local`: CP/M delete and rename left a CP/M 3 password entry behind; it is now
  freed or renamed with the file, as the CP/M 3 BDOS does, and the mode copy in the stamp slot is
  zeroed on delete. Writing over a file removes its password, as a delete does.
- `RetroIO.Storage.Local`: an extended CPC DSK file whose last tracks are unformatted (track size 0,
  which the Extended DSK format allows) was not recognised as an Amstrad disk.
- The V7 detector took the first FAT of a FAT12 disk for a V7 superblock (an inode area of 65528
  blocks in a file system of 16711680, on a disk of 10404); a superblock must now fit the image.
- `RetroIO.Storage.Local`: **Commodore file names written from the host showed as graphics on a C64.** Host capitals A-Z were stored as C1h-DAh (copied from VICE c1541); they are now 41h-5Ah, as are a-z, the bytes a C64 stores when the name is typed in its start-up character set. Measured: the four real C64 disks in the test images use only 41h-5Ah for letters. Reading is unchanged; disks written before keep their bytes. `c1541` finds these names when given in lower case (`-read hello`).
- `IndFileTransfer` (`RetroIO.Protocols.Tn3270`) never ended a transfer on a real host: it waited for a Close of the message file, which neither IBM's figures nor TK5 send. It now ends on the Data ack for the host's TRANSxx message, and cuts the message at its `$` end mark (TK5 sends `TRANS03   File transfer complete$` and blanks, in ASCII). Measured on TK5, 23 November 2026; a test replays the recorded upload.
- `RetroIO.Network.Pcap` dropped every unicast frame for a card until the card had sent its first frame, so a host with the card's address in its ARP cache got no ping replies. New optional `IEthernetGuestAddresses` (`AddGuestAddress`, `RemoveGuestAddress`) in `RetroIO.Network.Ethernet`, implemented by `PcapEthernetBackend`, takes the address up front; learning from sent frames stays as the fallback.
- A driver now closes the stream it was mounted from when it is disposed, as `IFileSystemDriver.Mount` now says. CP/M, Dragon DSK, DMK and VDK, and PC hard disks left it open, so an image file stayed locked until the program quit. A rule test covers every blank layout.
- FAT12, FAT16 and FAT32 `WriteFile` now refuse a file that does not fit BEFORE the disk changes, with an `IOException` that names the file and says how much room it needs and how much is free. An overwrite used to free the old file's clusters first and then run out part way, so the old file was lost and a broken chain was left behind; a new file that did not fit kept the clusters it had taken. The check counts the room the old file gives back and the cluster a sub-directory needs to grow; a full FAT12/16 root directory is also refused before any data is written. Tests: `FatWriteDiskFullTests`.
- `X25Layer` no longer resets a circuit because a complete packet sequence is long. It used to reset with cause 0, diagnostic 39 after 64 KB of full packets with the M bit set (a Cisco router's PAD sends an endless run of them to a fast sender). X.25 (4.3.4, 4.3.5) sets no length limit on a sequence and names no reset for one. `MessageReceived` now has a `moreData` argument: a long sequence is handed on in parts of about 64 KB, every part but the last with `moreData` true. `DataReceived` is unchanged and still gives every packet with its own M bit. The delegate `X25MessageReceived` gained the argument (a breaking change for a subscriber of that event); `X25Vc.MaxReassembly` is now `X25Vc.MaxMessagePart`.
- `XotSwitchPort`: a call placed on a connection the port dialled for it now connects when the peer answers on another channel number than the Call Request used (RFC 1613 section 6: the number has no significance). x25emu does this (a call sent on channel 16 is answered on channel 1); the port cleared such a call at once with diagnostic 20. The peer's number is bound to the one call of that connection, and our Clear and data go out on it.
- A chat member whose program died kept its seat and nickname until the server restarted. The chat server now sends to members secure and removes a member when a message to it comes back, as the SINTRAN chat server does. The kernel's returned message now names the port it could not reach in its sender field (measured on D100), and the program connection carries returned messages (`Arrived.return_reason`).
- `XmsgKernelServer` now sends and reads a task's port-to-port data as a SINTRAN task does on the wire: frame flags 0x82, role 0x84, XMCSM = the length, the data at offset 28, split into fragments when long. Measured from D100's own chat Welcome. It used a layout of its own before (offset 32, control service 0x01080000), which no machine was seen to use.
- XMSG letters to a name. The node found the target server by scanning the frame for the first
  text starting with `*`; it now reads the letter's name parameter (XSLET parameter 1, COSMOS guide
  appendix B), so a name without a star can be reached. The in-process XROUT name table handed a
  server the letter's data alone; it now hands over the whole letter with its XSLET header, as XROUT
  does on a SINTRAN machine, and the chat server and the RR library find their data behind the
  header, as the SINTRAN chat server does. A letter from the wire to a name a task claimed reached
  nobody; with `XmsgKernelServer.Directory` set it now reaches that task.
- `RetroIO.Storage.Ndfs`: **new files get a date.** The write paths stamped
  `ToNdDateOrUnset(DateTime.Now)`, which is 0 from 2014 on, so SINTRAN showed every file RetroIO
  wrote as created `?0, 1950`. New `NdDateTime.FitNdRange` and `NdDateTime.Now` move a date into
  the 1950-2013 range: before 1950 becomes the same day in 1950, after 2013
  moves back 30 years until it fits (2026-11-07 becomes 1996-11-07). A contiguous file now gets
  only the creation date, as `@CREATE-FILE` gives it (measured); it also got a last-write date.
- `RetroIO.Protocols.Xmsg.Ndfs`: the COSMOS file server's listing dates use the same rule
  (`FaFolderEntry.ToListingDate` calls `NdDateTime.FitNdRange`). It had its own 64-year fold, so a
  file modified in 2026 was listed as 1962 while the pack writers gave 1996. The three
  `FaFolderEntry.NdDate*` constants are gone; nothing else used them.
- `RetroIO.Storage.Ndfs`: **an empty file owns no page, as SINTRAN writes one.** It used to get
  one data page and one index block. Measured on nd100x (a copy of `SMD0.IMG`):
  `@CREATE-FILE E0:SYMB,0` and `@COPY-FILE "C0:SYMB",E0:SYMB` store 0 pages, file pointer 0,
  bytes 0xFFFFFFFF and the indexed flag, and the free page map does not move. `WriteFile` now does
  the same, charges nothing, and gives all pages back when a file is overwritten with nothing.
- `RetroIO.Storage.Ndfs`: **`ReadFile` threw "Invalid file pointer" on an empty file SINTRAN had
  made**, because such a file has pointer 0. A 0 pointer with 0 bytes now reads as an empty file;
  with bytes recorded it is still an error. The `ndfs.holes` property is left out for every
  0-byte file, whether or not an older tool gave it a page.
- `RetroIO.Storage.Ndfs`: **rewriting an object page turned every empty file on it into a 1-byte
  file.** SINTRAN stores "bytes in file" as bytes minus one, so an empty file holds 0xFFFFFFFF
  (measured on nd100x `SMD0.IMG`: ten SINTRAN-made entries such as `(SYSTEM)SINTRAN:DATA`).
  `ObjectEntry.ToBytes` wrote 0 for it, which reads back as 1 byte; it now writes 0xFFFFFFFF. A
  pack rewritten by an older version may hold 1-byte files that were empty; nothing repairs them.
  The norskdata-ndfs C, Python and TypeScript writers had the same mistake and are fixed the same
  way.
- `RetroIO.Storage.Ndfs`: a new file gets its owner's default file access, indexed and contiguous
  alike, as SINTRAN gives it (measured on nd100x: with SYSTEM's default set to `N,RW,RWACD`,
  `@CREATE-FILE` stored 0x007F for both kinds). It was a fixed 0x03FF.

### Added
- `RetroIO.Storage.Ndfs`: the SINTRAN access and friend commands on `INdfsFileSystem`:
  `ListFriends` (`@LIST-FRIENDS`), `AddFriend` (`@CREATE-FRIEND`, RWA by default),
  `RemoveFriend` (`@DELETE-FRIEND`), `SetFriendAccess` (`@SET-FRIEND-ACCESS`),
  `SetFileAccess` / `GetFileAccess` (`@SET-FILE-ACCESS`) and `SetDefaultFileAccess` /
  `GetDefaultFileAccess` (`@SET-DEFAULT-FILE-ACCESS`). Each change is written to the device at
  once. `Security.SintranAccessForm` reads and writes SINTRAN's own form (`PUBLIC,FRIEND,OWN`, each
  field `N` or letters `RWACD`, an empty field keeps that part). The same calls exist in the
  norskdata-ndfs C, Python and TypeScript libraries and in ndtool. Checked against SINTRAN on
  nd100x: `@LIST-FRIENDS`, `@FILE-STATISTICS` and `@USER-STATISTICS` show what was written.
- `RetroIO.Storage.Ndfs`: the SINTRAN CPU number and CPU type of a system pack can be read and
  changed (`ReadSintranCpuIdentity`, `WriteSintranCpuIdentity`): both disk copies of the resident
  data page (`SYSNO`, `FCPUN`, `HWINF+2` in the segments `S3IDPIT` and `S3SDPIT`), the generation
  symbols `33CPN` / `33CPU` rewritten in place with the list's parity, and the directory's "entered
  by system N" stamp (`ReleaseDirectory`). Word addresses come from the pack's own symbol lists and
  segment numbers from the RT-loader name records, so nothing is hard-coded per SINTRAN version.
  Also `ListSintranSegments` / `ExportSintranSegment` / `ImportSintranSegment` (segment files from the
  kernel's `DBLST` / `ABLPAGE` / `MASSNO` tables) and raw page access (`TotalPages`, `ReadDiskPage`,
  `WriteDiskPage`). The volume info shows the identity on a system pack. Ported from norskdata-ndfs
  (`sintran_identity.c`, `sintran_segments.c`); tests mirror its cases and run on copies of a K and
  an L pack named by `RETROIO_SINTRAN_K_IMAGE` / `RETROIO_SINTRAN_L_IMAGE`.
- First import: the RetroFS, X25Emulator and NDInsight XMSG libraries, moved in by
  a script and split into one package per project.

