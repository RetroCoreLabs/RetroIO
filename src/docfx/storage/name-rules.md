# Names that every protocol can use (proposal)

> **This is a proposal, not built.** It waits for Ronny's answer (asked 2026-12-01). Nothing in the
> servers checks these rules yet.

The folders `users/<USER>/shared` and `public` are seen by Econet, COSMOS and TNFS at once (see
[One storage root and its layout](layout.md)). A name made by one protocol must be readable and
writable by the other two. Each protocol has its own limits; this page proposes one rule for names
in those two folders. Inside a protocol's own area (`econet`, `cosmos`, `tnfs`) each protocol keeps
its own rules.

## What each protocol allows today

| | Econet (Acorn Level 3) | COSMOS (SINTRAN) | TNFS (FujiNet, Spectranet) |
|---|---|---|---|
| Name length | 10 characters per name; this server can be set to 10 to 79 (`FileServerConfiguration.MinFilenameLength`, `MaxFilenameLength`) | 16 characters for the name (`FaDirectoryEntry.NameLength`), up to 4 for the type (`FaFileName.MaxTypeLength`) | Not limited by the protocol text as far as RetroIO's code shows; **not verified** against the FujiNet and Spectranet clients |
| Type | No type; an extension is written `NAME/EXT` | `NAME:TYPE`, for example `LETTER:SYMB` | `NAME.EXT` |
| Case | Kept as written, matched without regard to case | Matched without regard to case, shown in capitals | Whatever the host folder does |
| Separator | `.` between folders | `(USER)` in front; no folders | `/` between folders |

## The proposed rule

1. **Stored form**: `NAME.TYPE` on the storage, or `NAME` with no type.
2. **Shown form**: Econet `NAME/TYPE`, COSMOS `NAME:TYPE`, TNFS `NAME.TYPE`. The same file, three spellings.
3. **Length**: `NAME` at most 10 characters, `TYPE` at most 4. Every Level 3 client can then see it
   (the type is shown as `/TYPE` after the 10, which needs the server's name length raised to at least 15).
4. **Characters**: letters `A`-`Z`, `a`-`z`, digits `0`-`9`, `-` and `_`. One `.` only, before the type.
   No space and none of `/ \ : * ? " < > | # $ & @ ^ % ' ( )`.
5. **Case**: kept as written; two names that differ only in case cannot be in the same folder.
6. **A name that breaks the rule** is refused when it is made in `shared` or `public` (each protocol
   with its own "bad name" error). A file put there by other means is still listed, but only by the
   protocols that can show its name.

## Examples

| Stored | Econet | COSMOS | TNFS | Allowed? |
|---|---|---|---|---|
| `LETTER.SYMB` | `LETTER/SYMB` | `LETTER:SYMB` | `LETTER.SYMB` | yes |
| `GAME.ATR` | `GAME/ATR` | `GAME:ATR` | `GAME.ATR` | yes |
| `README` | `README` | `README` | `README` | yes |
| `ELITE-128K.TAP` | | | | no: the name is 10 letters too long for Econet |
| `MY FILE.TXT` | | | | no: a space |
| `DATA.BASIC` | | | | no: the type is 5 characters, COSMOS holds 4 |
| `readme` beside `README` | | | | no: they differ only in case |

## Open points for the decision

- Is 10 characters enough, or should `shared`/`public` allow 16 (the SINTRAN length) and Econet show
  longer names only to clients that raise the name length?
- Should a name that breaks the rule be refused, or stored and given a short form for the protocols
  that cannot show it?
