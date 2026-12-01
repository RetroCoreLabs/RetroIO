# Names that every protocol can use

> **Accepted by Ronny on 2026-12-01 and built.** Every server refuses a name that breaks this rule
> when it is made in `shared` or `public`.

The folders `users/<USER>/shared` and `public` are seen by Econet, COSMOS and TNFS at once (see
[One storage root and its layout](layout.md)). A name made by one protocol must be readable and
writable by the other two. Each protocol has its own limits, so names in those two folders follow
one rule. Inside a protocol's own area (`econet`, `cosmos`, `tnfs`) each protocol keeps its own rules.

## What each protocol allows

| | Econet (Acorn Level 3) | COSMOS (SINTRAN) | TNFS (FujiNet, Spectranet) |
|---|---|---|---|
| Name length | 10 characters per name; this server can be set to 10 to 79 (`FileServerConfiguration.MinFilenameLength`, `MaxFilenameLength`) | 16 characters for the name (`FaDirectoryEntry.NameLength`), up to 4 for the type (`FaFileName.MaxTypeLength`) | The TNFS protocol text (`tnfs-protocol.md` in the FujiNet tnfsd repository, checked 2026-12-01) gives **no length limit and no character set**. It has an error for a name that is too long (`ENAMETOOLONG`, 0x15), and leaves the limit to the server. |
| Type | No type; an extension is written `NAME/EXT` | `NAME:TYPE`, for example `LETTER:SYMB` | `NAME.EXT` |
| Case | Kept as written, matched without regard to case | Matched without regard to case, shown in capitals | The protocol text mentions case only for the sort order of a listing; otherwise whatever the server's folder does |
| Separator | `.` between folders | `(USER)` in front; no folders | `/` between folders |

## The rule

1. **Stored form**: `NAME.TYPE` on the storage, or `NAME` with no type.
2. **Shown form**: Econet `NAME/TYPE`, COSMOS `NAME:TYPE`, TNFS `NAME.TYPE`. The same file, three spellings.
3. **Length**: `NAME` at most 10 characters, `TYPE` at most 4. Every Level 3 client can then see it
   (the type is shown as `/TYPE` after the 10, which needs the server's name length raised to at least 15).
4. **Characters**: letters `A`-`Z`, `a`-`z`, digits `0`-`9`, `-` and `_`. One `.` only, before the type.
   No space and none of `/ \ : * ? " < > | # $ & @ ^ % ' ( )`.
5. **Case**: kept as written; two names that differ only in case cannot be in the same folder.
6. **A name that breaks the rule** is refused when it is made in `shared` or `public`, or in any folder
   below them. A file put there by other means is still listed, but only by the protocols that can
   show its name.

The files a server keeps beside a file for its own work (a `.xat` side file, a `.tmp` file while one
is written, an Econet `.econet-save` file while a save runs) are judged by the name they belong to.

## The error each server gives

| Server | A name that breaks the rule |
|---|---|
| Econet | `0xCC` "Bad file name" |
| COSMOS | the file server's bad-name status |
| TNFS | `ENAMETOOLONG` (0x15) when only the length is wrong, else `EINVAL` (0x0E) |

## Examples

| Stored | Econet | COSMOS | TNFS | Allowed? |
|---|---|---|---|---|
| `LETTER.SYMB` | `LETTER/SYMB` | `LETTER:SYMB` | `LETTER.SYMB` | yes |
| `GAME.ATR` | `GAME/ATR` | `GAME:ATR` | `GAME.ATR` | yes |
| `README` | `README` | `README` | `README` | yes |
| `ELITE-128K.TAP` | `ELITE-128K/TAP` | `ELITE-128K:TAP` | `ELITE-128K.TAP` | yes: the name is exactly 10 characters |
| `ELITE-128KB.TAP` | | | | no: the name is 11 characters, Econet shows 10 |
| `MY FILE.TXT` | | | | no: a space |
| `DATA.BASIC` | | | | no: the type is 5 characters, COSMOS holds 4 |
| `A.B.C` | | | | no: two dots |
| `readme` beside `README` | | | | no: they differ only in case |

## Where it is checked

The check sits in the storage layer, behind the rights check, when `FileSystem:Root` is set. So every
server on the storage, and the management file browser, keeps the same rule. Without a root nothing
is checked, as before.
