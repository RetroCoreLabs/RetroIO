# Plan: outstanding work only

Next: Ronny picks which CP/M items (2a to 2d) to do and in what order; 2a waits only on the RetroCommander session running.

Proof level for all items: lean. One full suite run after a merge, a mutation check for the key new rule only.

## RetroCore (the sibling RetroCore repository)

RetroCore master (local, not pushed; the user pushes RetroCore) has the Dragon 64 and CoCo 3 boot work, the MOOH cartridge, the Becker port and `Nuget/BUGS.md`. The Dragon items (quick load for `.cas`, Dragon 32 graphics bands with Juxtaposition) are in `Machines.Dragon/TODO.md`; the Becker port is on all five 6809 machines (CoCo 1/2/3, Dragon 32/64); the CoCo 1/2 has a cartridge slot and boots HDB-DOS from the port (`Coco2BeckerDiskBasicTests`). DriveWire is done; the bit-banger serial line is not being built (owner's decision, 2026-10-31).

## RetroIO

1. **NuGet publish**: needs the `NUGET_API_KEY` secret and tag `v0.1.0`; the user said "not yet".
2. **CP/M disks: what is left.** Reading and writing is done for every planned machine (C128 and C64
   on Commodore images, CP/M-86 160/320 KB, Kaypro, Osborne, Amstrad CPC and PCW, TIKI-100, the
   8-inch IBM 3740, Epson QX-10), with CP/M 3 date stamps and new blank disks; each layout's source is
   in its code comments and tests. Four pieces are open. **Ronny decides which, and in what order.**

   **2a. Tell RetroCommander (the sibling file manager) that CP/M disks are ready.**
   - *What it is:* RetroIO reads the disks; RetroCommander is the program a person uses to open
     them. Nothing there knows about CP/M yet. The work is done by the RetroCommander session, not
     here; this item is only the message.
   - *What the message asks for:* a CP/M disk opens like any other image. When detection finds one
     layout, it is used. When several fit, or none, the user picks the machine from a list ("Kaypro
     II", "Osborne 1 double density", "C128 1571", ...) and the choice is remembered for that image.
     An "advanced" panel lets a user type in an unknown layout (sector size, sectors per track,
     reserved tracks, block size, directory entries, sector order) and save it under a name. Also:
     the stream form of blank-disk creation (BUGS.md B4), the new CP/M blank disks, the copy rule that
     stops text at Ctrl-Z, CP/M 3 file dates, and that opening from a stream now finds what opening
     from a file finds.
   - *Cost here:* minutes. *Blocker:* that session must be running; it was not on 2026-11-29.
   - *Before sending:* publish-local again so its feed has the newest package (today
     0.1.0-local.20261129000411).

   **2b. Amstrad CPC: check the layout against a source, and test a real data disk.**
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

   **2c. CP/M 3 passwords.**
   - *What happens today:* a password entry in the directory is skipped when reading, so a
     protected file reads as if it had no password, and the password is not shown. Deleting or
     renaming a protected file leaves its password entry behind (not yet checked what CP/M 3 then
     does with it, so this may leave a disk that CP/M 3 sees differently from RetroIO).
   - *The work:* read the CP/M 3 Programmer's Guide part on passwords (the entry layout and how the
     password is scrambled are written there; not yet read, so nothing here is verified), then make
     real disks with CP/M 3 in z80pack as for the date stamps (SET [PROTECT=ON], SET name
     [PASSWORD=...], each protection mode, then ERA and REN) and decode them. Then: show the
     protection on a file, keep or remove the entry correctly on delete and rename, and decide
     whether RetroIO writes passwords or only keeps them.
   - *Open question for Ronny then:* should a copy out of a protected file need the password, or
     not (RetroIO is not CP/M, and the password is weak scrambling, not encryption)?
   - *Cost:* about a day, the same way the date stamps went (z80pack is set up again in WSL in
     minutes).

   **2d. Boot these disks in RetroCore (the sibling emulator).**
   - *What it is:* RetroCore today has one simple 8080 CP/M machine, the C128 and an x86 machine for
     CP/M-86. A Kaypro, Osborne or Amstrad disk can be read and written by RetroIO but not booted.
   - *The work:* each machine is its own job in RetroCore (Z80 CPU there, plus the machine's video,
     keyboard and floppy controller, from its manuals and ROM), planned in RetroCore, not here.
   - *Cost:* days per machine. Nothing in RetroIO waits on it.
