# Plan: outstanding work only

Next: item 6a, a private copy of the X.25 test machine; its run also covers the on-screen check of item 5. D100 work (Phase 3) and the flaky tests (Phase 1) wait.

## Done since the last update (2026-12-12 to 2026-12-14)

- [x] Write-protected pack: a create through D100's `*FA-SERVER` is refused with 97, measured on a D100 copy (543dab0d).
- [x] SYSTEM's rights on SINTRAN measured (73 on a read, 75 on a replace) and built for the COSMOS file server only (2bcddf5b, 76c547d9).
- [x] Remote batch through xmsg-sync passes on a D100 copy (79b688de).
- [x] Sync: a create refused with 63 (too many files) is retried 3 times at 5, 10 and 20 s, then a `[sync] WARNING:` line on xmsg-sync's console, then it waits for the file to change (e210ae4d, 09541c8a). Run on a D100 copy 2026-12-14 with a user holding its 256 files: 4 tries refused with 63, the warning after 45.9 s (`SyncToAFullUser_RetriesThenWarns_OnD100`, 19b1af68).

The servers stay on IFileSystemBackend on purpose (Ronny, 2026-11-30; see FILE-SOURCES.md).

Proof level for all items: lean. One full suite run after a merge, a mutation check for the key new rule only.

## Who does what (two sessions work in this repository, 2026-12-07)

- **Storage and file servers session:** the storage layer, user folders and rights, Econet, TNFS,
  COSMOS file reading and writing (client and file server), disc image formats, and the management
  endpoints for those. Its plan is this file.
- **XMSG session:** the XMSG kernel and node, TAD, X.25, HDLC and LAPB lines, and the connect-to
  gateway. Its plan is `src/docs/PLAN-XMSG-X25.md` in the RetroServer repository.
- Both edit `BUGS.md` and this file: change only your own rows. Never commit, stash or revert the
  other session's uncommitted files.

## Order of work

1. **Phase 1: keep main green.** The NAT resend test fails now and then (BUGS.md row): 40 runs
   here on 2026-12-18 all passed; it waits for its next failure on GitHub, then read the poll count first.
   The DriveWire test `ClientStopsBeforeTheChecksum_TheTransactionIsGivenUp` failed once on GitHub
   (2026-12-18, BUGS.md row); 60 runs here passed.
   The XMSG test `TwoDialInLinesAndOneDialOutLine_AllCarryAtOnce` hit its 30 s limit once in a
   full local run (2026-12-21, BUGS.md row); 5 runs alone passed. Read its exception text when it fails again.
2. **Phase 2: server security, what is left (item 3 below).** Needs a machine: the answer a real
   file server sends when all its conversation slots are in use (BUGS.md).
3. **Phase 3: D100 measurements.** XMSG error 27 (BUGS.md row): on the next stop at 141203, read
   the HDLC card's receive list and the last ZLKIL entry in the CPU trace ring. The early end of a
   COSMOS listing (status 002C) is on watch: not seen in 56 rounds since the port-block fix; if it
   comes back, find which of the routines 4741, 5744, 21352 made the stray release (BUGS.md row).
   A copy needs a few minutes after "START COSMOS" before *FA-SERVER is registered.
   New, 2026-12-14:
   - [ ] Error 27: what starts the link kill is still not known. A background search of the code
     on 2026-12-14 came back with no report; it needs doing again, from the BUGS.md row.
   - Note for live runs: SYSTEM on a fresh copy is NOT full (the 2026-12-14 copy took the create),
     so the too-many-files test needs a user filled to 256 files; the steps are in the test's comment.
   Runs go on a PRIVATE copy of D100, never the real one: how to make a copy and the port block
   are in `D100-QUEUE.md` beside the repositories; point the tests at it with
   `RETROIO_D100_HDLC_PORT`.
4. **Phase 4: RetroCommander's open parts (item 2 below).** COSMOS over Ethernet into a real ND
   machine; the NDFS header bits and type codes (need a source); the Econet folder-or-file defect
   (needs a real Acorn server's reply).
5. **Parked:** CP/M 3 passwords (item 1c), the open Dragon and DECB rows in BUGS.md.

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
   - **2i. Econet: one red test.** Left: the folder-or-file defect in BUGS.md, which needs a real
     Acorn file server's Examine reply before it is fixed.
   - **2c. COSMOS source, what is left**: the Ethernet link types and HDLC on a serial port
     (2026-11-30, tested over a crossed in-memory cable against RetroIO's own file server), and
     Ethernet straight on a network adapter through Npcap (2026-11-30: two handles on the
     ND-Loopback adapter saw each other's broadcast) are built, but none has been run against a
     machine. Ethernet on a network adapter into a real ND machine is untried. See BUGS.md for reading an older file version.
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
     on with `FileSystem:Folders:CheckRights`), also in front of the XMSG file server's single store from a mounts.json
     volume. Not confirmed: what a system user may override, on either machine. MEASURED 2026-12-12 on a D100 copy, terminal only: logged in as SYSTEM, `COPY-FILE "RIOTMP:TXT",(RIOSYNC)SA131331:TXT` on a file of a user whose default public access is NONE answered `NOT READ ACCESS`, so SINTRAN's SYSTEM does NOT override a read right at the terminal, whereas RetroIO's rights check lets an administrator pass every check. MEASURED the same day through `*FA-SERVER` (xmsg-sync's live tests, logged in as SYSTEM, file `(A4USR)F1:SYMB` with access N,N,RWACD): a read is refused on the open with 73 (NOT READ ACCESS), a replace with 75 (NOT READ AND WRITE ACCESS); and at the terminal SYSTEM's `CREATE-FILE (A4USR)F1:SYMB,0` answered NOT DIRECTORY ACCESS. So SINTRAN's SYSTEM overrides none of these. Decided by Ronny 2026-12-13 and built: through the COSMOS file server only, the administrator gets only the rights the file gives, with 73 on a read and 75 on a replace (`FaPackSet.CallerFor`, `FaRightsTests`); TNFS, FTP, Econet and the management API keep the administrator's full rights.
   - Users come from the shared user list for every server; COSMOS checks passwords from now on.
   - Econet: like a real Acorn, `$` and other discs reachable, rights decide.
   - COSMOS packs (step 4), what is left. Built: `(PACK:USER)` parsing, the pack list
     (`FaPackSet`), `Packs[]` settings (folder, image, archive MD5, read-only, name override,
     security), the NDFS driver in the servers, `.img.gz` cache, the archive client, passwords on a
     secure pack.
   - Management endpoints for all of it live in RetroIO (Management.Api controllers,
     Management.Contracts, Management.Client), never in RetroServer, which builds the admin UI and
     docs on top: packs (list, add, remove, rename, read-only or
     read/write, security); archive search (md5, id, pack name, image name, product, size, kind)
     and mount by md5; rights view AND change per file or folder (Ronny chose this). Every setting
     carries a plain-words description. Tell RetroServer the commit and package version for each.

4. **Left over from the move into RetroIO (September 2026).** Listed in the migration record as "not
   this migration"; each checked still open on 2026-12-12. None is urgent.
   - Two classes named `PartitionDetector`: `RetroIO.Storage.Core/src/PartitionDetector.cs` and
     `RetroIO.Storage.Core/src/Partitions/PartitionDetector.cs`.
   - `RetroIO.Security` is referenced by no project in RetroIO, RetroServer, RetroCommander or
     RetroX25. Ronny, 2026-12-19: keep it.
   - Names: the namespace `RetroIO.Protocols.X25.Protocols` says "Protocols" twice; the package name
     `RetroIO.Security.Implementation` says nothing about what it holds.
   - RetroX25: one themed X.25 desktop app in place of `RetroX25.Desktop`, `RetroX25.Monitor.Desktop`
     and `RetroX25.Xot`, with RetroTerm's themes (decided 2026-09-02, D10 of the migration plan). Not
     started; it belongs in RetroX25's own plan.
   - The old repositories RetroFS and X25Emulator (Azure DevOps) carry a moved notice (pushed
     2026-12-21); Ronny makes them read-only himself.
   - `tests/RetroIO.Protocols.X25.Tests/PacketAnalysis100to102.txt` is read by no test, and its frame
     labels are guesses ("FRMR or similar"). Ronny, 2026-12-19: keep it.
   - A failed X.25 call: checked 2026-12-18. After a call whose far line could not be dialled, the
     next call from the same caller is placed and connects (`X25CallJoinTests.AfterACallThatCouldNotBeDialled_TheNextCallIsPlacedAndConnects`).
     Not shown: that the failed call gives its channel back; with `EndJoin` taken out the test still
     passed, so a channel leak would only show once all channels are used.

5. **X.25 switch in RetroAdmin: one check left.** Built 2026-12-22 (Ronny: full setup plus live view, admins
   only, a save asks whether to restart the switch): `api/v1/x25switch/` here, the Settings and Monitor pages in
   RetroServer. Open: nobody has looked at the two pages on screen with a running switch yet (the tests check the
   logic and the bindings, not how it looks). A `[port.N]` with no `type` is skipped by the switch without a word,
   so the editor always writes `type`.
6. **Test RetroServer's X.25 switch with an emulated ND-100 (Ronny, 2026-12-22: ND first, Acorn later).**
   Starting point: the RetroCore setup `HDLC1-X25` in Ronny's test folder (described here, not
   located). Read 2026-12-22, read only: SINTRAN K on `BIGDISK0-K-100.IMG` (last written
   2026-11-21) with the COSMOS X.25 Option C00 and the KBS PAD installed; HDLC 2 listens on TCP 2362
   for the switch; it uses the REAL D100's ports (terminal 9010, HDLC 1 10364, debugger 4100, hub
   5010), so it never runs as it is. Measured on it 2026-11-17 against the old RetroX25 switch
   (NDInsight `Installation/Communication/X.25/KBS-X29-PAD-GATE-A00/README.md`): the start-up job
   brings X.25 up; `@KBS-PAD-GATE`, `CONNECT-TO 23420000` reached the switch console; calls to echo
   and TAD services worked, 1000 numbered lines arrived once and in order.
   Steps:
   - [ ] a. Private copy in a new %TEMP% folder (exe, ini, MediaConfig, both SDL DLLs, the disc),
     ports from block rcl-82 in `D100-QUEUE.md`: terminal 20410, console 20411, HDLC 1 20464,
     HDLC 2 (X.25) 20462, debugger 20400; the hub line commented out. Boot, check X.25 comes up
     (`MODULE-STATUS` in `X25-COMMAND`).
   - [ ] b. RetroServer on its own data folder and ports, X.25 switch on, set up from RetroAdmin's
     new Settings page: DNIC 2342, one access port `hdlc-tcp`, dialling 127.0.0.1:20462. NOT KNOWN:
     whether that port must be `dce` or `dte`. The NDInsight README says DCE, a comment in the
     ini says DTE, and the 2026-11-17 switch file was not found. Try `dce` first and read the
     LAPB frames.
   - [ ] c. From SINTRAN: `CONNECT-TO 23420000` (the switch console), then a call to a TAD or echo
     service on the switch, `LOREM 1000` counted on the far side. Watch it on the Monitor tab
     (this is also the on-screen check of item 5).
   - [ ] d. Repeat the two open faults from 2026-11-17 against this switch: the first call after a
     switch start is cleared; a burst of link resets right after the line connects.
   - [ ] e. Failing test first for every fault found, fix in RetroIO, BUGS.md row if it is not fixed.
     Stop the copy by its PID and delete the folder.
