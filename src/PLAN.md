# Plan: outstanding work only

Next: CP/M 3 passwords (item 2c), then the Amstrad check (2b), decided by Ronny 2026-11-29. 2a waits only on the RetroCommander session running.

Proof level for all items: lean. One full suite run after a merge, a mutation check for the key new rule only.

## RetroCore (the sibling RetroCore repository)

RetroCore master (local, not pushed; the user pushes RetroCore) has the Dragon 64 and CoCo 3 boot work, the MOOH cartridge, the Becker port and `Nuget/BUGS.md`. The Dragon items (quick load for `.cas`, Dragon 32 graphics bands with Juxtaposition) are in `Machines.Dragon/TODO.md`; the Becker port is on all five 6809 machines (CoCo 1/2/3, Dragon 32/64); the CoCo 1/2 has a cartridge slot and boots HDB-DOS from the port (`Coco2BeckerDiskBasicTests`). DriveWire is done; the bit-banger serial line is not being built (owner's decision, 2026-10-31).

CP/M machines (moved here from the RetroIO CP/M item, decided by Ronny 2026-11-29): RetroIO reads and writes Kaypro, Osborne and Amstrad CP/M disks, but RetroCore cannot boot them. RetroCore has one simple 8080 CP/M machine, the C128 and an x86 machine for CP/M-86. Each new Z80 machine (CPU there, plus its video, keyboard and floppy controller, from its manuals and ROM) is days of work, planned and done in RetroCore. Nothing in RetroIO waits on it.

## RetroIO

1. **NuGet publish**: needs the `NUGET_API_KEY` secret and tag `v0.1.0`; the user said "not yet".
2. **CP/M disks: what is left.** Reading and writing is done for every planned machine (C128 and C64
   on Commodore images, CP/M-86 160/320 KB, Kaypro, Osborne, Amstrad CPC and PCW, TIKI-100, the
   8-inch IBM 3740, Epson QX-10), with CP/M 3 date stamps and new blank disks; each layout's source is
   in its code comments and tests. Three pieces are open; order decided 2026-11-29: 2c, then 2b. 2a when the RetroCommander session runs.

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

   **2c. CP/M 3 passwords.** Researched 2026-11-29 in Digital Research's released CP/M 3 source
   (`cpm3src.zip` from cpm.z80.de: `BDOS30.ASM`, `SET.PLM`) and manuals (CP/M 3 Programmer's Guide,
   CP/M Plus User's Guide Mar83). Not yet checked on real disks.
   - *What RetroIO does today:* skips password entries when reading, so a protected file reads as
     if it had none and the protection is not shown. **Delete and rename are wrong:** CP/M 3 deletes
     and renames the password entry with the file (source: delete second pass, `rename1`; manual:
     function 19 "XFCBs owned by the deleted files are also removed"); RetroIO leaves it behind,
     so a new file of the same name would wrongly inherit the old password on a real CP/M 3.
   - *The password entry* (source `get$xfcb`, `init$xfcb`, `set$pw`; manual figure 2-1): byte 0 =
     user + 10h; 1-11 name and type; 12 mode; 13 key; 14-15 zero; 16-23 password; 24-31 zero.
   - *Scrambling* (source `set$pw`; the manual only says "encrypted", seasip.info agrees with the
     source): the 8 characters, padded with spaces, are stored backwards (first character at byte
     23); the key is the sum of the 8 bytes, low byte only; each stored byte is XORed with the key;
     the key goes in byte 13. A blank password means no password (mode set to 0).
   - *Modes* (byte 12, top three bits; source `SET.PLM`, manual table 2-4): 80h read (password needed
     to read, write or delete), 40h write (read is free), 20h delete only. A copy of the mode sits in
     byte 8 of the file's 10-byte date-stamp slot, and CP/M 3 keeps the two in step.
   - *Switched on per disk:* bit 80h of the disk label's byte 12. When it is clear, CP/M 3 ignores
     passwords. File passwords work only in banked CP/M 3 (non-banked SET says "Password protection
     is not supported in NON-BANKED SYS"); the label's own password works in both. The label
     password is stored the same way (bytes 13 and 16-23 of the 20h entry).
   - *Checks* (manual table 2-5, source `chk$password`): open (read mode, and write mode gives a
     read-only open), delete, rename, set attributes, truncate, label change. Wrong password = error
     7. A wildcard delete deletes nothing if any match fails.
   - *Gaps:* how the default password (function 106) is scrambled was not traced; the manual's
     function 102 page says delete is bit 4, everywhere else bit 5 (likely a typo, not verified).
   - *The work:*
     1. make real protected disks with banked CP/M 3 in z80pack (SET [PROTECT=ON], SET file
        [PASSWORD=x,PROTECT=READ/WRITE/DELETE], ERA, REN) and check every point above against them;
     2. fix delete and rename to remove or rename the password entry (this is a real fault today,
        so it goes in BUGS.md first with a failing test);
     3. show the protection and mode on a file;
     4. optionally write passwords (set, change, remove).
   - *Decided by Ronny 2026-11-29:*
     - the listing shows that a file (and the disk label) is protected, and its mode;
     - RetroIO can decode and show the password. It is not a one-way hash: the key is stored on the
       disk beside the scrambled bytes, so XOR with the key and reverse gives the password back;
     - full set, change and remove of file passwords, the label password and the disk's protection
       switch, each case checked against a disk real CP/M 3 made;
     - copying a protected file out is not blocked (follows from the above; not asked separately).
   - *Cost:* about a day; z80pack is set up again in WSL in minutes.
