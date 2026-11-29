# Plan: outstanding work only

Next: CP/M (item 2): send the RetroCommander session the CP/M message (its session is not running now).

Proof level for all items: lean. One full suite run after a merge, a mutation check for the key new rule only.

## RetroCore (the sibling RetroCore repository)

RetroCore master (local, not pushed; the user pushes RetroCore) has the Dragon 64 and CoCo 3 boot work, the MOOH cartridge, the Becker port and `Nuget/BUGS.md`. The Dragon items (quick load for `.cas`, Dragon 32 graphics bands with Juxtaposition) are in `Machines.Dragon/TODO.md`; the Becker port is on all five 6809 machines (CoCo 1/2/3, Dragon 32/64); the CoCo 1/2 has a cartridge slot and boots HDB-DOS from the port (`Coco2BeckerDiskBasicTests`). DriveWire is done; the bit-banger serial line is not being built (owner's decision, 2026-10-31).

## RetroIO

1. **NuGet publish**: needs the `NUGET_API_KEY` secret and tag `v0.1.0`; the user said "not yet".
2. **CP/M disks: what is left.** Reading and writing is done for every planned machine (C128 and C64
   on Commodore images, CP/M-86 160/320 KB, Kaypro, Osborne, Amstrad CPC and PCW, TIKI-100, the
   8-inch IBM 3740, Epson QX-10), with CP/M 3 date stamps and new blank disks; each layout's source is
   in its code comments and tests. Open:
   - **Tell RetroCommander** (the sibling RetroCommander repository; its session is not running now).
     Send that session a message (SendMessage) asking it to add CP/M disk support: a CP/M disk opens
     like any other image. When detection finds one layout, it is used. When several fit, or none,
     the user picks the machine from a list ("Kaypro II", "Osborne 1 double density", "C128 1571",
     ...) and the choice is remembered for that image. An "advanced" panel lets a user enter an
     unknown layout by hand (sector size, sectors per track, reserved tracks, block size, directory
     entries, skew) and save it as a new named layout. Also tell it about the stream form of
     `CreateBlank` (B4), the new CP/M blank layouts, and that detection from a stream now finds what
     detection from a file finds.
   - **Amstrad**: the CPC layout is not yet checked against the Amstrad manual, and no real
     data-format disk has been tested (only the new blank one).
   - **CP/M 3 passwords** are not read or written (a password-protected file reads as if it had
     none).
   - **CP/M machines in RetroCore** (the sibling RetroCore repository) so these disks can be booted:
     new Z80 machines (Kaypro, Osborne, Amstrad) are separate work there.
