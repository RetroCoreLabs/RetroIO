# Plan: outstanding work only

Next: item 2 (RetroCommander's job from Ronny, 2026-11-29): the Econet server and the management API on file sources (TNFS and COSMOS are done), then delete `IFileSystemBackend`; a real Amstrad data disk (1b).

Proof level for all items: lean. One full suite run after a merge, a mutation check for the key new rule only.

## RetroCore (the sibling RetroCore repository)

RetroCore master (local, not pushed; the user pushes RetroCore) has the Dragon 64 and CoCo 3 boot work, the MOOH cartridge, the Becker port and `Nuget/BUGS.md`. The Dragon items (quick load for `.cas`, Dragon 32 graphics bands with Juxtaposition) are in `Machines.Dragon/TODO.md`; the Becker port is on all five 6809 machines (CoCo 1/2/3, Dragon 32/64); the CoCo 1/2 has a cartridge slot and boots HDB-DOS from the port (`Coco2BeckerDiskBasicTests`). DriveWire is done; the bit-banger serial line is not being built (owner's decision, 2026-10-31).

CP/M machines (moved here from the RetroIO CP/M item, decided by Ronny 2026-11-29): RetroIO reads and writes Kaypro, Osborne and Amstrad CP/M disks, but RetroCore cannot boot them. RetroCore has one simple 8080 CP/M machine, the C128 and an x86 machine for CP/M-86. Each new Z80 machine (CPU there, plus its video, keyboard and floppy controller, from its manuals and ROM) is days of work, planned and done in RetroCore. Nothing in RetroIO waits on it.

## RetroIO

1. **CP/M disks: what is left.** Reading and writing is done for every planned machine (C128 and C64
   on Commodore images, CP/M-86 160/320 KB, Kaypro, Osborne, Amstrad CPC and PCW, TIKI-100, the
   8-inch IBM 3740, Epson QX-10), with CP/M 3 date stamps and new blank disks; each layout's source is
   in its code comments and tests. Two pieces are open: 1b and 1c. (RetroCommander was told on 2026-11-29.)

   **1b. Amstrad CPC: test a real data-format disk.** The layout is checked (2026-11-30): every
   number agrees with Amstrad's SOFT 968 Firmware Manual, sections 9.4 and 9.9
   (`AmstradCpcParameterTests`). Open: the data format (sectors C1h to C9h, no reserved tracks) has
   only been read on a blank disk RetroIO made. A real CP/M data-format DSK file is needed in
   `cpm/amstrad`, with a test that reads named files from it; none found yet that is known to be
   data format (the cpcwiki and seasip software pages are the places still to look).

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
