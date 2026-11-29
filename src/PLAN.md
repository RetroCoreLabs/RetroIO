# Plan: outstanding work only

Next: item 2 (RetroCommander's job from Ronny, 2026-11-29), part 2f: choosing a layout when opening a disk image. Then 2c, 2e, the servers on file sources, 2g, and the Amstrad check (1b).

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
   - The shape is agreed and written down in `RetroIO.Storage.Core/FILE-SOURCES.md`, which also
     says what is built. Its "Order of work" is the order of the parts below.
   - **2h. FTP and SFTP not yet tried against a server.** Their sources are built and their
     settings tested, but this computer has no FTP or SFTP server. FTP needs a server test (none
     is written); the SFTP ones skip unless `RETROIO_TEST_SFTP_*` name a server.
   - **2i. Econet is read-only.** The AUN client logs in, examines folders and loads files; it
     cannot save, delete or rename, so `EconetFileSource` refuses those. Needs the Acorn file
     server SAVE, DELETE and RENAME calls added to the client, from the Acorn file server
     documentation, tested against RetroIO's own Econet server.
   - **2c. COSMOS file server as a server to browse**: connect to a SINTRAN machine over XMSG,
     list folders, read, write and delete files, built from the existing COSMOS file server code,
     not a second copy. Test it against RetroIO's own COSMOS file server in a test, then on the real
     D100 machine before calling it done.
   - **2e. Side files for extended attributes**: where RetroIO itself copies files in or out of a
     disk format that has extended attributes (servers, command-line tools), use the extended
     attribute side-file (.xat) rule, through one shared piece of code (RetroCommander's Core has
     it today).
   - **2g. Coded numbers still shown as bare numbers** (RetroCommander's rule, 2026-11-29: a
     value people read in another form is not a bare number). Left: the Unix mode (people read
     0755 or rwxr-xr-x), the OS-9 attribute byte (a set of flags, changeable today as a number),
     the NDFS entry header and file kind flags (the kind flags have a text key beside them). Each
     needs its form taken from its manual, not guessed, then a text form through the driver as
     NDFS dates and access have.
   - **2f. "Ask the user to choose" when opening, for any driver** (asked by RetroCommander for CP/M,
     2026-11-29): for an image, the list of layouts that fit (id, machine name, how sure detection
     is), a way to open with a chosen layout id, and a typed-in layout given as options like the
     blank-disk options (kind, limits, default, its own value check), so the "advanced" panel is
     built from them. Not a CP/M-only call. Remembering the choice per image is RetroCommander's job.
