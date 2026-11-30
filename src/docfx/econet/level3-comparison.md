# RetroIO Econet file server compared with Acorn's Level 3 file server

Source read: the Level 3 file server source **1.33** (stardot/Acorn-Fileservers,
`FileServer/adfs/FileServer-133src-BBC.adl`, files Uade01, Uade02, Uade0DA, Uade0E, Uade0EA,
Uade0F, Uade0FA, Uade10, Uade11A, Uade15, Uade17, Uade17A, Uade18, Uade20, Uade20A, Rman01, Form00).
The program that ran under BeebEm was **1.25**; this source is a later version and has not been
checked against 1.25 byte by byte.

"Source" means checked in the Level 3 source. The Acorn Level 2/3 user guide was **not read** for
this report, so nothing here comes from the manual alone.

RetroIO paths are under `src/RetroIO.Protocols.Econet/src/`.

Updated 2026-11-30: the lock, the error numbers, `*NEWUSER`, `*REMUSER`, `*PRIV` and the per-user
space now work as in Level 3 and are listed under "Same".

## Missing in RetroIO

| What | Level 3 (source) | RetroIO |
|---|---|---|
| Functions 33 and 34 | User list and single user info with job/task number (Uade15 FNTAB) | Not handled: answered FF "FS Error" |
| B3 "Dir. full" | A folder has a size limit (Uade20A ERRTAB) | RetroIO folders have no size limit, so it is never sent |
| D4 "Write only" | A handle opened for writing only (ERRTAB) | RetroIO never opens a handle for writing only, so it is never sent |

## Different

| What | Level 3 (source) | RetroIO |
|---|---|---|
| Space counted in | Whole 256-byte disc blocks (Uade10 MPCRSP, Uade11A MPGTSZ) | Exact byte length; random-access growth, folders and moves between users are not charged (BUGS.md) |
| `*REMUSER` | Clears the password file entry | Removes the user from the shared user store, so from every protocol, not only Econet |
| Users at once | 80 (Uade01 Maxuse) | 256 sessions (`FileServer/Sessions/FileServerSessionManager.cs`) |
| Extra commands | Not in Level 3's table | CAT, ., EX, LOAD, SAVE, COPY, CREATE, BUILD, FSLIST, SETLIB, SETHOME, SETPASS, FLOG, LOGOFF, DISCMASK, IAM, LOGIN, LOGON, DIR^ (`FileServer/Dispatch/OsCliCommandTable.cs`) |
| Password and name length | Password at most 6, user id 10 (group.user 21) (Uade02 MAXPW, MAXID) | Checked for `*NEWUSER` names only; passwords not checked |
| Free space reply | 3-byte count | 8 bytes by default (free + size), 3-byte form by setting (`FileServer/Handlers/FreeSpaceCommandHandler.cs`) |
| Disc full during the data of a save | C6 "Disc full" | C6 only when the storage reports a full disc as the file is opened; during the data blocks it is not sent |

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
| Per-user free space, 4 bytes, default 263,172 (04 04 04 00, ATNWUS and Form00); save refused with 5C "Insufficient space" (Uade10 MPCRSP); delete gives it back (Uade11A MPFRAD); function 30 reads it, function 31 sets it for a system user (Uade18 RDFREE/WRFREE, Uade0FA ATWRIT); also in the management API | `FileServer/Users/EconetUserDirectory.cs`, `FreeSpaceCommandHandler.cs`, `SetUserFreeSpaceOperation.cs` |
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
