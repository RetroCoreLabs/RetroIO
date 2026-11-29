# Plan: outstanding work only

Next: item 2 (RetroCommander's job from Ronny, 2026-11-29), part 2a first: catalog and one proposed shape, sent to RetroCommander before building. Then the Amstrad check (1b).

Proof level for all items: lean. One full suite run after a merge, a mutation check for the key new rule only.

## RetroCore (the sibling RetroCore repository)

RetroCore master (local, not pushed; the user pushes RetroCore) has the Dragon 64 and CoCo 3 boot work, the MOOH cartridge, the Becker port and `Nuget/BUGS.md`. The Dragon items (quick load for `.cas`, Dragon 32 graphics bands with Juxtaposition) are in `Machines.Dragon/TODO.md`; the Becker port is on all five 6809 machines (CoCo 1/2/3, Dragon 32/64); the CoCo 1/2 has a cartridge slot and boots HDB-DOS from the port (`Coco2BeckerDiskBasicTests`). DriveWire is done; the bit-banger serial line is not being built (owner's decision, 2026-10-31).

CP/M machines (moved here from the RetroIO CP/M item, decided by Ronny 2026-11-29): RetroIO reads and writes Kaypro, Osborne and Amstrad CP/M disks, but RetroCore cannot boot them. RetroCore has one simple 8080 CP/M machine, the C128 and an x86 machine for CP/M-86. Each new Z80 machine (CPU there, plus its video, keyboard and floppy controller, from its manuals and ROM) is days of work, planned and done in RetroCore. Nothing in RetroIO waits on it.

## RetroIO

1. **CP/M disks: what is left.** Reading and writing is done for every planned machine (C128 and C64
   on Commodore images, CP/M-86 160/320 KB, Kaypro, Osborne, Amstrad CPC and PCW, TIKI-100, the
   8-inch IBM 3740, Epson QX-10), with CP/M 3 date stamps and new blank disks; each layout's source is
   in its code comments and tests. Two pieces are open: 1b and 1c. (RetroCommander was told on 2026-11-29.)

   **1b. Amstrad CPC: check the layout against a source, and test a real data disk.**
   - *What is weak:* the CPC system and data layouts were taken from disks and match what cpmtools
     reads, but no Amstrad document has been read for them (every other machine has its maker's
     source). Only the PCW layout and the CPC system format were tried on real disks; the data
     format (sectors numbered C1h to C9h, no reserved tracks) has only been tried on a blank disk
     RetroIO itself made, which proves nothing about real ones.
   - *The work:* find Amstrad's own description (the CPC 6128 or PCW user manual, the CP/M Plus
     BIOS or AMSDOS documentation; not yet searched) and compare each number; download a few real
     data-format DSK files (games and utility disks are common in the CPC archives) into the corpus
     under `cpm/amstrad`, and add tests that read named files from them.
   - *Risk if left:* a real data disk could read wrong without any test showing it.
   - *Cost:* about half a day, most of it finding the document. Downloads are images, as before.

   **1c. CP/M 3 passwords: one point not measured.** Reading, showing, decoding, setting and the
   delete and rename fix are done (2026-11-29, `Cpm3PasswordTests`, on two real protected Amstrad
   disks). Open: when SET [PROTECT=NONE] removes a password, does CP/M 3 free the password entry (as
   RetroIO does) or keep it with mode 0 (as function 103 in BDOS30.ASM does)? Both read as no
   password. Settle it on z80pack's banked CP/M 3 only if a disk turns up where it matters.

2. **RetroCommander's job** (from Ronny through the RetroCommander session, 2026-11-29). His rule:
   RetroCommander hard-codes nothing. Every format, server, option and file property comes from
   RetroIO metadata, so its windows can be built from that metadata, both to show things and to
   change them. Tell RetroCommander when each part is pushed.
   - **2a. One shape for "something with files in it".** List what the top layer has (the
     server volume providers for FTP, SFTP, TNFS, Econet, the local disk and Azure; the disk-image
     drivers and their factory; the virtual file system and ZIP plugin; the mount registry and
     mount settings; the COSMOS file server pieces), find duplicated code and parallel interfaces,
     and propose ONE shape, with a shared base class where code repeats. Send the proposal to
     RetroCommander BEFORE building.
   - **2b. Server kinds as metadata**, the way blank disks are described: an id, a name and the
     connection options each needs (host, port, user, password, path, the SFTP server key
     fingerprint, "trust a new server the first time"), each with its kind, default and value
     check. One list: FTP, FTPS, SFTP, TNFS, Econet, COSMOS. Azure is marked so RetroCommander can
     leave it out (Ronny does not want it offered there).
   - **2c. COSMOS file server as a server to browse**: connect to a SINTRAN machine over XMSG,
     list folders, read, write and delete files, built from the existing COSMOS file server code,
     not a second copy. Test it against RetroIO's own COSMOS file server in a test, then on the real
     D100 machine before calling it done.
   - **2d. File property descriptions, complete**: for every property key a driver declares, a
     label, what it means, its kind (yes/no, text, number, date, choice), the allowed values of a
     choice (such as Commodore file types), its limits, and whether it can be changed. Missing
     today: the Commodore and CP/M drivers give no description, and a property description has no
     list of allowed values. Changing a property must go through ONE general call for any driver
     (today only WriteFileWithProperties exists, which rewrites the file); RetroCommander will not
     call driver methods by name, so the CP/M password is changed this way too (SetPassword stays as
     the CP/M code behind it).
   - **2e. Side files for extended attributes**: where RetroIO itself copies files in or out of a
     disk format that has extended attributes (servers, command-line tools), use the extended
     attribute side-file (.xat) rule, through one shared piece of code (RetroCommander's Core has
     it today).
   - **2f. "Ask the user to choose" when opening, for any driver** (asked by RetroCommander for CP/M,
     2026-11-29): for an image, the list of layouts that fit (id, machine name, how sure detection
     is), a way to open with a chosen layout id, and a typed-in layout given as options like the
     blank-disk options (kind, limits, default, its own value check), so the "advanced" panel is
     built from them. Not a CP/M-only call. Remembering the choice per image is RetroCommander's job.
