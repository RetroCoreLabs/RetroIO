# One storage root and its layout

Since 2026-12-01 every RetroIO file server can use **one root folder** on the storage, with the
same folders under it for every server (decided by Ronny, 2026-12-01). The storage is whatever the
server stores files on: a folder on this computer, an Azure blob container, or a composite of discs.
Every server reaches it through the same storage layer and the same rights check.

## The layout

```
<root>/users/<USER>/econet/   that user's Acorn files (the Econet home)
<root>/users/<USER>/cosmos/   that user's ND files (the COSMOS (USER) folder)
<root>/users/<USER>/tnfs/     that user's Atari and Spectrum files (the TNFS home)
<root>/users/<USER>/shared/   that user's files seen by every protocol
<root>/public/                everyone, every protocol
```

Disk images (NDFS packs, Acorn disc images) keep their own layout. This page does not apply to them.

Each user's folders are made the first time the user logs in to that server: Econet makes
`users/<USER>/econet` at `*I AM`, TNFS makes `users/<USER>/tnfs` and `users/<USER>/shared` at the
mount, the COSMOS file server makes `users/<USER>/cosmos` the first time the user is named. A COSMOS
user must be in the shared user store; a name the store does not know has no folder, as before.

## The setting

| Where | Key | What it does |
|---|---|---|
| `appsettings.json` | `FileSystem:Root` | The root, in the storage's own form: a full folder path for a folder on this computer, `/retro` in Azure. Empty: every server keeps its own folder, as before. |
| Management API | `Root` in `api/v1/storage-folders/shared` | The same setting, saved into `appsettings.json`. |

The root is read when the server starts. A change is used after a restart.

## What each server does with it

| Server | With `FileSystem:Root` set |
|---|---|
| TNFS | Serves the root. `/` shows `home` (the user's `tnfs` area), `shared`, `public` and the mapped folders. A client with no user sees `public` and the mapped folders. |
| Econet | Serves the root as **one disc** (named by the Econet disc name, `RetroSrv` by default) whose `$` is the root. The home of each user is `$.users.<USER>.econet`. Like a real Acorn file server, `$` and the other users' folders can be reached; the rights decide what may be done there. `$.SHARED` is the user's own `users/<USER>/shared`: each user who opens it reaches their own. A real folder called `SHARED` at the top of the root is hidden for every named user. |
| COSMOS file server | PACK-ONE is the shared layout: `(BOB)FILE` is `users/BOB/cosmos/FILE`. Its users are the shared user store's users, with their passwords. The pseudo-user `(SHARED)` is the caller's own `users/<USER>/shared`: `(SHARED)LETTER:SYMB` written by BOB is `users/BOB/shared/LETTER.SYMB`. A real user called SHARED cannot be reached there. The other packs (`Packs`) are unchanged. |
| Management file browser | Shows the root. |

Names made in `shared` and `public` (and every folder below them) must keep one rule, so all three
servers can show them: see [Names that every protocol can use](name-rules.md).

## The old settings still work

Each server's own folder setting is kept and **wins** where it is given:

- `Tnfs:RootDirectory` on the command line or in `appsettings.json`: TNFS serves that folder, as before.
- `Econet:RootDirectory` on the command line or in `appsettings.json`, or an Econet server with its
  own discs (`Discs` in `econet-config.json`): Econet keeps its disc folders, as before.
- A COSMOS file server with its own single folder (`FileServerProvider`, `FileServerUri` or
  `FileServerMountRef`): PACK-ONE is that folder, as before.

The folders saved in `tnfs-config.json` and `econet-config.json` are used only when
`FileSystem:Root` is empty.

## Econet homes changed for everyone

Before 2026-12-01, every Econet user without a home of their own (no `econet.home`, no home folder
pattern) got the **same** folder, `<disc>/USER`. Every such user could read and change the others'
files. Now each user's home is `users/<USER>/econet` on the disc, made at the first login. This is
true with and without `FileSystem:Root`. The user's own `econet.home` (`*SETHOME`) and the storage's
home folder pattern still win, as before.

The discs of `Discs` in `econet-config.json` follow the same rule when the disc is a folder (provider
`native`, `tnfs`, `ftp` or `sftp`): each user gets `users/<USER>/econet` on that disc, at the first
login and at `*SDISC`. A disc that is a disk image (provider `ndfs`) keeps its own native layout and
the rule from before: the disc's `USER` folder when it has one, else the disc root. Nothing is made
on a disk image.

The old shared `<disc>/USER` folder is **left as it is**. The server does not move it, and neither
does the move action, which lists it as not moved. Its files have no owner, so with rights checked
only an administrator may change them. An administrator can delete it, or show it to users as a
mapped folder in the storage's folder settings.

## Rights are checked by default

From 2026-12-01 the rights check is **on** unless a storage's settings say `CheckRights: false`. An
existing setup gets it after the update, with no change to its files:

- A file or folder with no rights of its own gets the SINTRAN defaults: **everyone may read**, friends
  may read, write and add to it, and **the owner may do everything**.
- The owner of a file is the user who made it. A file from before has the owner of the user folder it
  is in (`users/<USER>/...`, or the home folder pattern); a file in no user's folder has **no owner**,
  so only administrators may change it.
- A storage with no place for an owner stores none: a disk image of a CP/M, Commodore, DragonDOS,
  Disk BASIC or FAT disk. There the user whose home folder the file lies in counts as its owner, whoever
  made it, and a file in no user's folder has no owner. Nothing extra is written into the image.
- Administrators and the server's own work pass every check.

To keep the old behaviour (everyone may do everything), switch the check off for the storage in the
management tool.

An old `"CheckRights": false` is ignored. Earlier versions wrote every value into a volume's record
(`mounts.json`) and an Econet disc's record (`econet-config.json`) whether the admin chose it or not,
so a saved false cannot be trusted. Since the update, every save through the management tool also
writes `"CheckRightsChosen": true`, which marks the value as chosen after the update. A
`CheckRights` of false counts only with that mark; without it the storage checks rights. So every
storage checks after the update, and an admin who then switches the check off keeps it off.

By hand in `appsettings.json`, switching it off takes both keys:
`"FileSystem": { "Folders": { "CheckRights": false, "CheckRightsChosen": true } }`.

## Renaming a user

The owner of a file is stored as the user's **name**, and each user's folders are `users/<NAME>`. So a
user must be renamed with the management action `POST api/v1/users/{userId}/rename` (body:
`{ "NewName": "..." }`; in the client, `RenameUserAsync`), never by changing the name in the user
store alone. The action:

1. refuses the new name when any user already has it, in any case (answer 409), and changes nothing;
2. renames the user in the user store (a display name that was just the old name follows it), and in
   the user's saved Econet home and library paths changes each path element that is the old name, in
   any case, to the new name (`:RetroFS.$.users.bob.econet` becomes `:RetroFS.$.users.robert.econet`;
   `$.Library.bobby` is left alone);
3. on every storage (the shared storage, each volume, each Econet disc, each COSMOS pack) moves
   `users/<OLD>` to `users/<NEW>`, unless `users/<NEW>` is already there. In a COSMOS folder pack,
   whose users are the folders at its top, the top folder `<OLD>` moves to `<NEW>` as well; a pack
   that is a disk image keeps its own layout;
4. on the same storages gives every file and folder whose owner is the old name the new name, in the
   `.xat` side file on a folder of this computer, or in the property store of any other storage.

Each file is changed in one write, so each file is either changed or left as it was. Nothing stops at
a problem: the answer lists the folders moved, how many owners were changed, and under `NotChanged`
every file, folder or storage that could not be changed, with the reason, so an administrator can fix
it by hand. A file on a SINTRAN disk image belongs to that image's own user and is not changed.

## Moving today's files

The servers never move files by themselves. The management action `POST api/v1/storage-layout/move`
maps the old folders into the layout. It runs only when asked, and **a dry run** (the default) lists
every move and changes nothing.

| From | To |
|---|---|
| TNFS: a user's home from the home folder pattern | `users/<USER>/tnfs` |
| TNFS: the public folder | `public` |
| TNFS: everything else at the top of its folder | `public/<name>` |
| Econet, disc 0: a user's home from the home folder pattern | `users/<USER>/econet` |
| Econet, disc 0: everything else at the top of the disc, except `USER` | `<root>/<name>`, so `$.Library` stays `$.Library` |
| COSMOS: each user folder of the single folder store and of each folder pack | `users/<USER>/cosmos` |

Not moved, and listed with the reason:

- `<disc>/USER`: it belongs to every user at once, so there is no one user to give it to.
- Econet discs other than disc 0: the layout serves one disc.
- A move whose target is already there: nothing is overwritten.
- A folder on a different storage from the root (for example a COSMOS folder pack on this computer
  when the root is in Azure).
- Disk images.
