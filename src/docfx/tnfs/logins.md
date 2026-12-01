# Who may log in to the TNFS server

TNFS sends the user name and the password as plain text in the mount request, and the protocol
has no way to protect them: the TNFS protocol text (`tnfs-protocol.md`, MOUNT) defines only the
plain strings, and the FujiNet and Spectranet clients cannot encrypt anything. Anyone who can see
the network traffic can read the password. RetroIO therefore limits what that password is worth
and who may use it (decided by Ronny, 2026-12-01).

## A TNFS password of its own

Each user can have a **TNFS password**, separate from the main password.

- A login by name over TNFS is checked against the TNFS password **only**. The main password is
  never tried, so someone who reads a TNFS login off the network learns nothing that opens the
  management pages, Econet or COSMOS.
- **A user with no TNFS password cannot log in over TNFS by name**, not even with the right main
  password. Set one first.
- A user name sent with no password is refused. (Before 2026-12-01 it was let in as anonymous.)
- The TNFS password is stored hashed (Argon2id) in the shared user store, the same way as the main
  password, and is never sent back by the management API.
- The user must still have TNFS allowed and be active.

## Allowed address ranges

Ranges work like firewall rules, written in CIDR form, IPv4 or IPv6: `192.168.1.0/24` for a local
network, `10.0.0.5/32` (or just `10.0.0.5`) for one machine, `fd00::/8` for IPv6. An IPv4 client
seen through an IPv6 socket (`::ffff:192.168.1.5`) is checked as its IPv4 address.

There are two lists, and a client must be inside both:

| List | Applies to | Empty means |
|---|---|---|
| The server's ranges | every mount, named or anonymous | every address |
| The user's ranges | logins by that user | every address |

**A UDP sender address can be faked on the local network.** The ranges keep the wider world out,
but they do not prove who a client is. For use over the internet, put the server behind a VPN.

## Anonymous mounts

A mount with no user name is anonymous.

- The server setting **AllowAnonymous** allows or forbids it. The default is allowed.
- An anonymous session is **read-only**: it may list folders and read files. Opening a file for
  writing (or with create, truncate, exclusive or append), WRITE, UNLINK, RENAME, MKDIR and RMDIR
  are refused.
- A server with no user store has no way to check a name, so every mount there is anonymous.

**Change for existing setups:** before 2026-12-01 an anonymous session could write, rename and
delete like anyone else. Now it is read-only. A client that saves files must log in with a user
that has a TNFS password.

## The refusal code

Every refusal above (a mount from outside the ranges, a failed login, anonymous switched off, a
change from an anonymous session) answers **EACCES, 0x09, "Permission denied"**, from the list of
return codes at the end of the TNFS protocol text. The protocol has no code of its own for a refused
mount.

## What a session is tied to

After MOUNT, a session is tied to its session number and to the client's IP address. A request with
the right number from another address is refused with EBADSESSION. The UDP port is not checked: the
reference server tnfsd does not check it either, and FujiNet opens a new socket for each request, so
its port can change. This means someone on the network who can fake a logged-in client's address can
use that client's session. TNFS has nothing else to tie a session to, so keep a TNFS server with
logins on a network you trust.

## Where it is set

| Setting | `tnfs-config.json` | Start-up override | Management API |
|---|---|---|---|
| Server ranges | `AllowedAddresses` (a list) | `--Tnfs:AllowedAddresses=192.168.1.0/24,fd00::/8` | `AllowedAddresses` in `GET`/`PUT /api/v1/settings/tnfs` |
| Anonymous on or off | `AllowAnonymous` (default `true`) | `--Tnfs:AllowAnonymous=false` | `AllowAnonymous` in the same call |
| A user's TNFS password | in the user store | - | `TnfsPassword` when creating a user; `NewTnfsPassword` or `ClearTnfsPassword` in `PUT /api/v1/users/{id}`; `TnfsPasswordSet` in the reply |
| A user's ranges | in the user store | - | `TnfsAllowedAddresses` when creating or changing a user |

The server settings are read when the TNFS server starts. A user's password and ranges are read at
each login. A range that cannot be read is refused by the management API and stops the start when
given as an override; one that got into the file by hand matches nothing, so it refuses rather than
lets in.
