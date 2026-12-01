# RetroIO Econet file server compared with Acorn's Level 3 file server

Source read: the Level 3 file server source **1.33** (stardot/Acorn-Fileservers,
`FileServer/adfs/FileServer-133src-BBC.adl`, files Uade01, Uade02, Uade03, Uade06A, Uade0C, Uade0DA,
Uade0E, Uade0EA, Uade0F, Uade0FA, Uade10, Uade10A, Uade11, Uade11A, Uade13, Uade15, Uade16, Uade17,
Uade17A, Uade18, Uade19, Uade20, Uade20A, Rman01, Rman02, Rman02A, Rman03, Rman04, Form00).
The program that ran under BeebEm was **1.25**; this source is a later version and has not been
checked against 1.25 byte by byte.

"Source" means checked in the Level 3 source. The Acorn Level 2/3 user guide was **not read** for
this report, so nothing here comes from the manual alone.

RetroIO paths are under `src/RetroIO.Protocols.Econet/src/`.

Updated 2026-11-30: the lock, the error numbers, `*NEWUSER`, `*REMUSER`, `*PRIV` and the per-user
space now work as in Level 3 and are listed under "Same". Updated 2026-12-01: what files open for
update, new folders and copies take of a user's space, and a full disc during a save. Later the same
day: functions 11 and 13, a save over an old file, the function 27 size limits and a folder that grows.

## Missing in RetroIO

| What | Level 3 (source) | RetroIO |
|---|---|---|
| Functions 33 and 34 | User list and single user info with job/task number (Uade15 FNTAB) | Not handled: answered FF "FS Error" |
| D4 "Write only" | A handle opened for writing only (ERRTAB) | RetroIO never opens a handle for writing only, so it is never sent |

## Different

| What | Level 3 (source) | RetroIO |
|---|---|---|
| A folder not made through the Econet file server | Every folder has a size, given back when it is deleted (Uade13 MPGTSZ) and grown when full (Uade0EA CHZSZE) | No stored size: its delete gives nothing back and it is not grown (BUGS.md) |
| Save over an old file: its access | The old file's access is kept (Uade0EA RETAIN) | The default file access is written (BUGS.md) |
| Function 11 replies | First reply: data port and buffer size; final reply byte 2 left unset (Uade19 PBYTES) | First reply: return code only; final reply byte 2 is 0 (BUGS.md) |
| Function 12 with 2 | The space the file holds, RTFSZE (Uade19 CPRDAR) | The file's length (BUGS.md) |
| `*REMUSER` | Clears the password file entry | Removes the user from the shared user store, so from every protocol, not only Econet |
| Users at once | 80 (Uade01 Maxuse) | 256 sessions (`FileServer/Sessions/FileServerSessionManager.cs`) |
| Extra commands | Not in Level 3's table | CAT, ., EX, LOAD, SAVE, COPY, CREATE, BUILD, FSLIST, SETLIB, SETHOME, SETPASS, FLOG, LOGOFF, DISCMASK, IAM, LOGIN, LOGON, DIR^ (`FileServer/Dispatch/OsCliCommandTable.cs`) |
| Password and name length | Password at most 6, user id 10 (group.user 21) (Uade02 MAXPW, MAXID) | Checked for `*NEWUSER` names only; passwords not checked |
| Free space reply | 3-byte count | 8 bytes by default (free + size), 3-byte form by setting (`FileServer/Handlers/FreeSpaceCommandHandler.cs`) |

## Same

| What | Where |
|---|---|
| Functions 0-32 dispatched | `Server/FileServer/FileServerCommandHandler.cs`, `FileServer/Handlers/FileIoCommandHandler.cs`, `FileServer/Operations/` |
| Unknown `*` command handed back for the client to run (reply code 8) | `FileServer/Handlers/OsCliCommandHandler.cs` |
| Level 3 commands DELETE, INFO, DIR, SDISC, CDIR, ACCESS, PASS, I AM, BYE, PRIV, LIB, RENAME, NEWUSER, REMUSER, with abbreviation by "." | `OsCliCommandTable.cs` |
| A locked object refuses delete, rename (of or onto) and save over with C3 "Entry locked" (Uade0DA DELCHK, Uade0EA RETAIN, Uade18 RNAMLK) | `FileIoCommandHandler.cs`, `FileServer/Commands/RenameCommand.cs` |
| A new folder is made locked (Uade0E MAKDIR; Examine access 30h measured on 1.25) | `ObjectOwnership.SetOwnerOfNewFolder` |
| A folder with entries refuses delete with B4 "Dir. not empty" (DELCHK) | `FileIoCommandHandler.cs` |
| `*NEWUSER name`: system only, empty password, B1 "Already a user", AC "Bad user name", no home folder (Uade17A NEWUSE, Uade0F ATNWUS) | `FileServer/Commands/NewUserCommand.cs` |
| `*REMUSER name`: system only, BC "User not known" (Uade17A REMUSE, Uade0F ATDLUS) | `FileServer/Commands/RemUserCommand.cs` |
| `*PRIV name S` system, `L` low privilege, no letter normal, other letters 8C (Uade17A STPRIV, Uade0F ATSPRV) | `FileServer/Commands/PrivCommand.cs` |
| Low privilege: `*PASS` and the boot option answer BA "Insufficient privilege" (SETPW, CPSOPT) | `PassCommand.cs`, `FileServer/Operations/SetBootOptOperation.cs` |
| A system-only command or function answers BA "Insufficient privilege" (Uade0FA CHKPRV) | `OsCliCommandHandler.cs`, `FileServer/Handlers/FsOpCommandHandler.cs` |
| Per-user free space, 4 bytes, default 263,172 (04 04 04 00, ATNWUS and Form00); save refused with 5C "Insufficient space" (Uade10 MPCRSP); function 30 reads it, function 31 sets it for a system user, BC "User not known" for an unknown name (Uade18 RDFREE/WRFREE, Uade0FA ATWRIT and FDUSID); also in the management API | `FileServer/Users/EconetUserDirectory.cs`, `FreeSpaceCommandHandler.cs`, `SetUserFreeSpaceOperation.cs` |
| Space counted in exact bytes, not whole blocks (Uade10 MPCRSP subtracts the byte length; Uade13 MPGTSZ works a chain's size back to bytes) | `EconetUserDirectory.TryTakeSpace`, `TryChangeSpace` |
| A delete gives the space back to the user who deletes, whoever made the object (Uade0EA DELB passes the call's user info; Uade11A MPFRAD) | `FileIoCommandHandler.cs` |
| A rename or move between users charges nothing (Uade18 RENAME never calls MAPMAN) | `FileServer/Commands/RenameCommand.cs` |
| A file open for update: a new one takes 1024 bytes (Uade18 FICRFL, FIFLSZ); a write past the end takes the end rounded up to 256 plus 1024 (Rman04 RDEXSZ), for a single byte and for each block of function 11; a pointer past the end takes exactly the pointer (Rman02 RDSTAR); the close keeps exactly the length (Rman01 RDSFSZ); 5C when it does not fit (Uade10A MPCHSZ) | `FileServer/Users/RandomAccessSpace.cs`, `PutByteOperation.cs`, `SetRandomAccessInfoOperation.cs`, `BulkTransferHandler.cs` |
| A new folder: all the blocks asked for must fit (2 for `*CDIR`, the first byte for function 27), then only the formatted size is kept, 512 bytes for `*CDIR`; its delete gives that back (Uade0E MAKDIR and FORMAT, Uade17A CDIR) | `FileServer/Users/FolderSpace.cs`, `CdirCommand.cs`, `FileIoCommandHandler.cs` |
| A full disc is C6 "Disc full" at the start of a save, before the first reply (Uade10 MPCRSP takes the whole length from the disc); a disc write that fails during the data is kept and sent after the data as the final reply, and the save's space goes back (Uade16 SAVE, DSCERR) | `FileIoCommandHandler.cs`, `BulkTransferHandler.cs` |
| Function 11: written at the pointer or the offset given, the pointer moved past the data, final reply return code 0 and the 3-byte count, the file's directory entry not touched; no bytes gets the final reply at once (Uade19 PBYTES, Rman03 RDSUBO, Rman04 RDPBTS) | `FileServer/Operations/PutBytesOperation.cs`, `FileServer/Handlers/BulkTransferHandler.cs` |
| Function 13: byte 1 0 sets the pointer, 1 the extent, other values 6D "F.S. Error 6D"; bytes 2-4 the value. A pointer past the end of a file open for update grows it to the pointer; the extent sets the length, C1 on a file open for reading (Uade19 CPSTAR, Rman02 RDSTAR, Rman02A RDCHSZ) | `FileServer/Operations/SetRandomAccessInfoOperation.cs` |
| A save, a create and `*COPY` over an old file keep the old one until the data is in, then replace it and give its length back (Uade16 SAVE, Uade0EA RETAIN, Uade20A OBJCLR); an open that may create replaces it at once, taking 1024 (Uade18 FIND, FICRFL) | `FileServer/Handlers/PreserveFile.cs`, `FileIoCommandHandler.cs`, `FileServer/Commands/CopyCommand.cs` |
| Function 27 with 0 or more than 26 blocks: 41 "F.S. Error 41" (Uade17A CDIRFN), in the Level 3 dialect | `FileIoCommandHandler.cs` |
| A full folder grows by its whole blocks plus one, cut to its last entry, charged to the user who adds the entry (save, create, open, `*CDIR`, function 27, rename, copy); B3 "Dir. full" past 0x1A00 bytes (Uade0EA RETAIN and CHZSZE, Uade0E FORMAT, Uade02 MAXDIR) | `FileServer/Users/FolderSpace.cs` |
| Error numbers and texts: BB "Wrong password", BC "User not known", BF "Who are you?", FE "Bad Command", DE "Channel", C3 "Entry locked", C0 "Too many open files", 85 for an unknown function, B0, B1, B4, B5, B7, BA, C1, C6, AC, 8C, 5C (Uade01, Uade20A ERRTAB) | `Protocol/FileServer/FileServerErrors.cs` |
| Five open files per station (8 handles, 1-3 for folders) | `FileServer/Handles/FileServerHandleManager.cs`; Level 3 Rman01 GETHND |
| File name 10 characters | `FileServer/Configuration/FileServerConfiguration.cs`; Level 3 NAMLNT |
| Date counted from 1981 | `Common/AcornPath.cs`; Level 3 Baseyr |
| Login returns URD, CSD and library handles and the boot option | `FileServer/Commands/LoginCommand.cs` |

Not in Level 3, but kept as a second dialect: the `U` letter of `*PRIV`, a `+` or `-` before a
`*PRIV` letter, `*PRIV name L` locking the account, a fixed answer to function 30 with no free space
counted, and error A8 "Bad directory"/"Bad library" from `*SETHOME`/`*SETLIB`. They come from the
Pi Econet Bridge file server, which RetroIO followed until 2026-11-30. The default answers as Level 3
(D6 "Not found" or BE "Not a directory" for the folder errors); the server setting `Dialect` set to
`PiEconetBridge` gives the old answers. See [Econet file server dialects](server-dialects.md). The
account lock can also be set through the management API (`EconetLocked`) in either dialect.

Not compared: Filestore-only commands (FSFORMAT, FSMODE and others, built only for the Filestore).
