# Econet file server dialects: Level 3 and Pi Econet Bridge

The Econet file server answers most commands the same way whatever it is set to. In a few places
two well known file servers answer differently, and RetroIO can copy either one. The choice is
made per server with one setting, the **command dialect**:

| Where it is set | Name | Values |
|---|---|---|
| `econet-config.json` | `Dialect` | `Level3` (the default) or `PiEconetBridge` |
| Management API, `GET`/`PUT /api/v1/settings/econet` | `Dialect` | the same two names; anything else is refused |
| Code | `FileServerConfiguration.Dialect` | `FileServerDialect.Level3` or `FileServerDialect.PiEconetBridge` |

The setting is read when the server starts.

**Level 3** copies Acorn's Level 3 file server, version 1.33 source (see
[the Level 3 comparison](level3-comparison.md)). **Pi Econet Bridge** copies the file server in the
Pi Econet Bridge (github.com/cr12925/PiEconetBridge), as its user manual `docs/README-v2.1`
describes it. Until 2026-11-30 RetroIO followed that server only; on that day these places were
moved to Level 3, and the earlier answers are kept here as the second dialect.

## What differs

| Item | What it is and does | Where it came from | Level 3 dialect | Pi Econet Bridge dialect |
|---|---|---|---|---|
| `*PRIV name U` | Makes the user a normal user | Pi Econet Bridge manual, `*PRIV` entry: "U - Unlocked (normal) user". RetroIO's first version of `*PRIV` (2026-09-03) said it followed that server | 8C "Bad privilege letter"; a normal user is `*PRIV name` with no letter | Normal user, not locked |
| `+` or `-` before a letter | `+` sets, `-` clears. `-S` and `-L` give a normal user | Same manual: "Those marked '+' can be prefixed + or - to turn on/off", and for S and L "(- variant returns to U)" | 8C "Bad privilege letter" | `+S`, `-S`, `+L`, `-L` work; a sign alone is FE "Bad Command" |
| `*PRIV name L` | Two different meanings | Level 3 1.33 source (STPRIV, ATSPRV): low privilege. Pi Econet Bridge manual: "L - Locked user - cannot log in" | Low privilege: may log in, but `*PASS` and the boot option answer BA "Insufficient privilege" | Locked: the password is checked, then the login is refused with BB "Account locked" |
| Other Pi letters (D, N, C, R, H, V, A, B, O) | Deleted user, no password change, home as `$`, hide other users, ANFS name rule, no boot option change | Same manual | 8C "Bad privilege letter" | Not modelled: FF "Unsupported privilege", as RetroIO answered before |
| Function 30, read user free space | Tells how much a user may still save | Pi Econet Bridge manual: "One function not implemented is user quotas. READFREE will return something, but it will be erroneous." RetroIO's old comment said the server it followed "also returns a constant" | The user's own free space, 4 bytes, low byte first | Fixed bytes `00 00 00 00 00 10`, exactly what RetroIO sent before. RetroIO's old comment called this 16 MB; read as 4 bytes low byte first it is 0x10000000 = 268,435,456 bytes |
| Function 31, set user free space | A system user sets another user's space | Same manual: "SETFREE will appear to complete but achieve nothing" | Stores the space; BC "User not known" for an unknown name | Success, nothing stored |
| Space taken by a save, a copy, a file open for update or a new folder | What does not fit is refused | Level 3 source (MPCRSP, MPCHSZ, MPFRAD, RDEXSZ, MAKDIR) | 5C "Insufficient space"; a delete gives the space back | Not counted (that server has no quotas) |
| Function 27, make a folder, with a size of 0 or more than 26 blocks | Level 3 refuses those sizes | Level 3 1.33 source, CDIRFN in Uade17A (DRERRP, measured as "F.S. Error 41" on Level 3 1.25). RetroIO made the folder whatever the size before 2026-12-01 | 41 "F.S. Error 41", no folder made | The folder is made, as before |
| `*SETHOME` and `*SETLIB` to a missing folder or a file | Level 3 has neither command; the Pi Econet Bridge has both | The A8 number is what RetroIO sent since its first version, which said it followed that server. Its public manual lists no error numbers, so the number rests on RetroIO's earlier behaviour only | D6 "Not found" or BE "Not a directory" (Level 3's numbers for those conditions) | A8 "Bad directory" (`*SETHOME`) or A8 "Bad library" (`*SETLIB`) |

## The account lock in either dialect

Level 3 has no account lock. The lock is kept in the user's metadata as `econet.locked`, and the
login check reads it whatever the dialect is. It can be set in two ways:

- `*PRIV name L` or `+L`, when the server's dialect is Pi Econet Bridge (cleared by `U`, `-L`,
  `-S`, `S` or `+S`);
- the management API, in either dialect: the user field **EconetLocked** on `UserDto`,
  `CreateUserRequest` and `UpdateUserRequest`.

In the Level 3 dialect `*PRIV` leaves the lock as it is.

## Sources searched

- RetroIO history: `git log -S` on `PrivCommand.cs`, `FileServerReply.UserFreeSpaceDummy` and
  `FileServerErrors.BadDirectory`. All four items were in RetroIO's first import (2026-09-03),
  whose comments said they followed the Pi Econet Bridge file server.
- Pi Econet Bridge, `docs/README-v2.1`: the `*PRIV`, `*REMUSER`, `*SETHOME` and `*SETLIB` entries
  and the "PiFS vs Acorn Level 3 vs MDFS" section.
- Acorn Level 3 file server 1.33 source, as listed in [the Level 3 comparison](level3-comparison.md).
- Not read for this page: SJ Research MDFS manuals, the Acorn Level 4 file server, the RISC OS
  Programmer's Reference Manual and the Acorn Level 2/3 user guide. None of the four items needed
  them, since each was found in the Pi Econet Bridge manual or in RetroIO's own history.
