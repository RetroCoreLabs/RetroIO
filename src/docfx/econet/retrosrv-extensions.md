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

## Credit

The extensions follow the file server of [Pi Econet Bridge](https://github.com/cr12925/PiEconetBridge)
by Chris Royle (GPL-3.0-or-later), so users of that system find them familiar. Their names,
numbers, rules and most of their error texts were learned from its source and its user manual.
The code of the extensions is written for this server.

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
| `*SETHOME` | A system user stores a user's home folder, used from the next login | the user's **EconetHome** (`econet.home`) |
| `*SETLIB` | A user stores a library folder (a system user also another user's) | the user's **EconetLibrary** (`econet.lib`) |
| `*SETPASS` | A system user sets another user's password | the admin tool's password reset |
| `*FLOG`, `*LOGOFF` | A system user logs a station or a user off | the admin tool's Econet log-off action (one shared routine) |
| `*DISCMASK`, `*DISKMASK` | A system user sets which discs a user may see | the user's **EconetDiscs** (`econet.discMask`) |
| `*PRIV name U`, `+S`, `-S`, `+L`, `-L` | Extra spellings for `*PRIV`: `U`, `-S` and `-L` give a normal user, `+S` is `S`, `+L` is `L` | the user's system and low privilege settings |

`*SETHOME` and `*SETLIB` answer Level 3's numbers for a bad folder: D6 "Not found", or BE "Not a
directory" for a file.

## Functions

| Function | What it does | Setting |
|---|---|---|
| 0x60, remote management | Version (`RetroSrv 1.0`), user lookup, read and set the server's file settings, shut the file server down, log stations off. Sub-code 1 (shut down the computer) answers success and does nothing: a server inside RetroServer never switches its computer off | **RemoteManagement**, off by default (`econet-config.json`, `--Econet:RemoteManagement`, the admin tool's Econet settings). Off: answered 0x85 "F.S. Error 85", as Level 3 answers a function it does not have. On: every sub-code needs a logged-on system user (BF "Who are you?" without a login, BA "Insufficient privilege" for other users) |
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
stored nothing, no space was counted, and `*SETHOME` and `*SETLIB` answered A8 for a bad folder.
On 2026-11-30 those places were moved to Level 3, and for one day a setting called `Dialect`
could bring the old answers back. Since 2026-12-01 the server follows Level 3
wherever Level 3 has a rule, and the setting was removed. An old `econet-config.json` with a
`Dialect` key still loads; the key is ignored and one line in the log says so. The extra `*PRIV`
spellings stayed as extensions, with Level 3's meanings. The default disc name, the version text
and the sample files changed from RetroFS to RetroSrv the same day (the disc name may be up to 16
characters, Level 3's DNAMLN).
