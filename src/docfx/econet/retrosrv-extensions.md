# RetroSrv extensions

RetroIO's Econet file server aims to answer as Acorn's Level 3 file server 1.33 does. Where the
Level 3 source has a rule, that rule wins (see [the Level 3 comparison](level3-comparison.md)).
On top of Level 3 the server has some commands and functions Level 3 does not have. These are
the **RetroSrv extensions** (RetroSrv is the short name of RetroServer).

In the code each extension sits in `FileServer/Commands/Extensions` or
`FileServer/Handlers/Extensions`, and every command and function says where it comes from
(`CommandOrigin.Level3` or `CommandOrigin.Extension`). The command table registers the Level 3
commands first, in the order of Level 3's own table, and the extensions after them. No typed
abbreviation can pick two commands, so the order does not change which command runs
(`OsCliCommandOrderTests` lists every abbreviation to prove it).

The extensions behave as the public Pi Econet Bridge user manual describes, so users of that
system find them familiar. Their names, numbers, rules and most of their error texts follow the
Pi Econet Bridge file server.

## Commands

| Command | What it does | Admin tool setting it shares |
|---|---|---|
| `*CAT`, `*.` | Shows a folder's catalogue: the reply sends the client to function 3 (Examine) | none |
| `*EX` | The same, as Examine | none |
| `*LOAD`, `*SAVE` | Answers a load or save typed as a command; a Level 3 client does these with functions 2 and 1 | none |
| `*CREATE`, `*BUILD` | Sends the client to function 29 (create a file) | none |
| `*IAM`, `*LOGIN`, `*LOGON` | Other spellings of Level 3's `*I AM` | the user's password |
| `*DIR^` | `*DIR ^`, the parent folder | none |
| `*COPY` | Copies one file on the server; charged to the copying user's free space | the user's Econet free space |
| `*FSLIST` | Shows the server's version text (`3 RetroSrv 1.0` unless set) | the Econet version setting |
| `*PRIV name U`, `+S`, `-S`, `+L`, `-L` | Extra spellings for `*PRIV`: `U`, `-S` and `-L` give a normal user, `+S` is `S`, `+L` is `L` | the user's system and low privilege settings |

These are set in the admin tool only, not from a BBC: a user's home folder (**EconetHome**), library
folder (**EconetLibrary**) and discs (**EconetDiscs**), another user's password, and logging a station or a
user off.

## Functions

| Function | What it does | Setting |
|---|---|---|
| 0x40, 0x41 | Account and system information calls of SJ Research's MDFS servers, answered with fixed values | **MdfsFunctions** flag |
| 0x12 with argument 96 | An extra form of read object information | **MdfsFunctions** flag |
| 0x1A, the 8-byte reply | Free space as free plus size (8 bytes); Level 3 sends the 3-byte free count, which a client pinned to `Classic1983` gets | the reply format setting (`WireProfile`) |

## The account lock

Level 3 has no account lock. The lock is kept in the user's metadata as `econet.locked`; the
login checks it after the password and answers BB "Account locked". It is set only in the admin
tool (the user field **EconetLocked**). `*PRIV name L` gives low privilege, as in Level 3; it never
locks.

## History

Until 2026-11-30 RetroIO's Econet server followed the Pi Econet Bridge file server: `*PRIV name L`
locked the user out, `*PRIV` took `U`, `+` and `-`, function 30 gave a fixed answer, function 31
stored nothing, and no space was counted.
On 2026-11-30 those places were moved to Level 3, and for one day a setting called `Dialect`
could bring the old answers back. Since 2026-12-01 the server follows Level 3
wherever Level 3 has a rule, and the setting was removed. An old `econet-config.json` with a
`Dialect` key still loads; the key is ignored and one line in the log says so. The extra `*PRIV`
spellings stayed as extensions, with Level 3's meanings. The default disc name, the version text
and the sample files changed from RetroFS to RetroSrv the same day (the disc name may be up to 16
characters, Level 3's DNAMLN).
