# Plan: outstanding work only

Next: item 2 (RetroCommander's job from Ronny, 2026-11-29). The servers stay on IFileSystemBackend on purpose (Ronny, 2026-11-30; see FILE-SOURCES.md).

Proof level for all items: lean. One full suite run after a merge, a mutation check for the key new rule only.

## RetroCore (the sibling RetroCore repository)

RetroCore master (local, not pushed; the user pushes RetroCore) has the Dragon 64 and CoCo 3 boot work, the MOOH cartridge, the Becker port and `Nuget/BUGS.md`. The Dragon items (quick load for `.cas`, Dragon 32 graphics bands with Juxtaposition) are in `Machines.Dragon/TODO.md`; the Becker port is on all five 6809 machines (CoCo 1/2/3, Dragon 32/64); the CoCo 1/2 has a cartridge slot and boots HDB-DOS from the port (`Coco2BeckerDiskBasicTests`). DriveWire is done; the bit-banger serial line is not being built (owner's decision, 2026-10-31).

CP/M machines (moved here from the RetroIO CP/M item, decided by Ronny 2026-11-29): RetroIO reads and writes Kaypro, Osborne and Amstrad CP/M disks, but RetroCore cannot boot them. RetroCore has one simple 8080 CP/M machine, the C128 and an x86 machine for CP/M-86. Each new Z80 machine (CPU there, plus its video, keyboard and floppy controller, from its manuals and ROM) is days of work, planned and done in RetroCore. Nothing in RetroIO waits on it.

## RetroIO

1. **CP/M disks: what is left.** Reading and writing is done for every planned machine (C128 and C64
   on Commodore images, CP/M-86 160/320 KB, Kaypro, Osborne, Amstrad CPC and PCW, TIKI-100, the
   8-inch IBM 3740, Epson QX-10), with CP/M 3 date stamps and new blank disks; each layout's source is
   in its code comments and tests. One piece is open: 1c. (RetroCommander was told on 2026-11-29.)

   **1c. CP/M 3 passwords: one point not measured.** Reading, showing, decoding, setting and the
   delete and rename fix are done (2026-11-29, `Cpm3PasswordTests`, on two real protected Amstrad
   disks). Open: when SET [PROTECT=NONE] removes a password, does CP/M 3 free the password entry (as
   RetroIO does) or keep it with mode 0 (as function 103 in BDOS30.ASM does)? Both read as no
   password. Settle it on z80pack's banked CP/M 3 only if a disk turns up where it matters.

2. **RetroCommander's job** (from Ronny through the RetroCommander session, 2026-11-29). His rule:
   RetroCommander hard-codes nothing. Every format, server, option and file property comes from
   RetroIO metadata, so its windows can be built from that metadata, both to show things and to
   change them. Tell RetroCommander when each part is pushed.
   - The shape is agreed and written down in `RetroIO.Storage.Core/FILE-SOURCES.md`, which also
     says what is built. Its "Order of work" is the order of the parts below.
   - **2i. Econet: attributes and one red test.** Saving, deleting, renaming and folders are done
     (2026-11-29, 0b9cec1 and 576adcc, tested against RetroIO's own server). Left: changing a
     file's attributes (Set object info, function 19) and the folder-or-file defect in BUGS.md,
     which needs a real Acorn file server's Examine reply before it is fixed.
   - **2c. COSMOS source, what is left**: the Ethernet link types are described and built but
     have not been run against a machine. RetroIO's own COSMOS file server reads the password but
     does not check it, so a wrong password can only be tested on a real machine (the live D100
     test). See BUGS.md for reading an older file version.
   - **2g. Coded numbers still shown as bare numbers** (RetroCommander's rule, 2026-11-29: a
     value people read in another form is not a bare number). Done: the Unix mode (rwxr-xr-x)
     and the OS-9 attributes (os9.access letters beside the number). Left, blocked on a source:
     the NDFS entry header word and the numeric type code. The System Supervisor manual
     (ND-30.003.007, appendix F.6, Figure 56) names the header's flags (U entry used, V opened for
     write, R reserved peripheral file, M modified since last backup, C opened for common access),
     but the OCR copy has lost the bit positions, and the code marks bit 14 UNVERIFIED and bit 13
     UNKNOWN (FaObjectHeaderFlags). The manual does not give the 0 DATA, 1 PROG, 2 SYMB, 3 TEXT
     codes. Needs the original scan of that figure, or a SINTRAN listing that sets the bits.

3. **Server security: the front-end user secures the back end** (Ronny, 2026-11-30). Measured
   today: every server passes its user (ID, name, groups) with each storage call through
   `IFileSystemBackend`; nothing checks it yet. The path escapes are closed (68d6180). Every
   storage has folder settings (home pattern, public, mapped folders, default user): the shared one
   in `FileSystem:Folders`, each mounts.json volume and each Econet disc with its own record. TNFS
   shows them at `/`, Econet takes the home from the pattern. The design, approved by
   Ronny 2026-11-30:
   - RetroIO never acts as a Windows, Linux or Azure user; the service account does the storage
     access and the check is made above it.
   - Rights check (step 3): the word, the friend lists (read once per user-store change), the check
     in front of the storage, Econet (access byte is the rights; owner through the home folder,
     public from `$`) and the SINTRAN access word read from a pack are built (`RightsCheckingFileSystemBackend`,
     on with `FileSystem:Folders:CheckRights`). Left: writing rights to a pack and the COSMOS listing
     word (both in BUGS.md); management endpoints (RetroServer asked for:
     list a folder's entries on a storage id from GET api/v1/storage-folders, each with name,
     folder or file and a rights summary; GET and PUT owner/friend/other R W A C D and the lock per
     entry, admin only; friend endpoints in UsersController; every field with a plain-words
     description), then pack Contracts and Client and tell RetroServer. Not confirmed: what a
     system user may override, on either machine.
   - Users come from the shared user list for every server; COSMOS checks passwords from now on.
   - Econet: like a real Acorn, `$` and other discs reachable, rights decide. COSMOS: `(BOB)FILE`
     opens when BOB's rights allow it.
   - COSMOS packs (step 4), what is left. Built: `(PACK:USER)` parsing, the pack list
     (`FaPackSet`), `Packs[]` settings (folder, image, archive MD5, read-only, name override,
     security), the NDFS driver in the servers, `.img.gz` cache, the archive client. Still to do:
     (a) PASSWORDS on a secure pack (Ronny 2026-11-30: build it): fold rule acc = ROL16(acc,3) +
     toupper(c) (a-z only, no 7-bit cut, not proven), vectors "secret" 0x6D2A, "ORANGE" 0x382A;
     store the 16-bit word beside the hash whenever a password is set (`RetroUser`, `JsonRetroIDP`,
     both being changed by the rights work, so wait for it to commit); the reserve's password word
     must equal it, else error 48 WRONG PASSWORD; a user with no stored word cannot log in to a
     secure pack. The fold is written, not yet in the tree. (b) Management: `CosmosPackModels`,
     `CosmosPacksController` (list, add, remove, rename, read-only, security), `ArchiveController`
     (search, mount by MD5), client methods, packages to the local feed, tell RetroServer. The live
     pack list is the `FaPackSet` singleton; adding uses `XmsgFileServerStore.OpenPack`. (c) A
     secure pack shows ALL of an image's users; rights decide (Ronny 2026-11-30); check this once
     the rights decorator lands. (d) Friend access on packs comes from the rights work.
     Waiting on a machine: the write-protect refusal code (BUGS.md, general refusal until measured).
   - Management endpoints for all of it live in RetroIO (Management.Api controllers,
     Management.Contracts, Management.Client), never in RetroServer, which builds the admin UI and
     docs on top: packs (list, add, remove, rename, read-only or
     read/write, security); archive search (md5, id, pack name, image name, product, size, kind)
     and mount by md5; rights view AND change per file or folder (Ronny chose this). Every setting
     carries a plain-words description. Tell RetroServer the commit and package version for each.

   **3b. Safer TNFS logins (low priority).** TNFS sends the user name and password as plain text
   in the mount request over UDP, and later requests are tied to the login only by a session
   number anyone on the network can see. To think through and propose: a way that stays usable
   by FujiNet and Spectranet (which send the plain mount request) while making the password
   useless to someone listening, for example a one-time or per-client token set up out of band,
   limiting a login to the client address it came from, or a protected tunnel in front.
   Proposed (2026-11-30, research only): a token per device used as the password (limited to a
   folder, read-only if wanted, revocable), plus binding a session to the client's port, a reply
   cache on the sequence number, and no anonymous fallback when a name and password are given
   but no login checker is set; a WireGuard tunnel documented for use over the internet. First
   measure whether FujiNet and Spectranet keep one UDP port for a whole session.

4. **FFS free and total space: no SunOS-made disk tested.** The space (fs_cstotal and fs_dsize) is
   built and tested on a big-endian FFS made by NetBSD (the NetBSD 9.3 sparc miniroot,
   `DiskSpaceTests`, 2026-11-30). No disk made by SunOS is tested for it yet; test one when a
   SunOS image is on this computer.
