# Acorn Level 3 file server in BeebEm

This page sets up Acorn's own Level 3 Econet file server (version 1.25) inside the BeebEm emulator,
so RetroIO's Econet client can talk to a real Acorn server over AUN (Econet carried in UDP packets).
RetroIO uses it to capture real server replies as test data: the test
`Level3ExamineCaptureTests` and the file `tests/RetroIO.Tests/Econet/Fixtures/level3-1.25-examine.bin`.

It was set up and tested on Windows on 2026-11-30.

## What you need

| Item | Version | Where from | What it is |
|---|---|---|---|
| BeebEm | 4.19 | <https://github.com/stardot/beebem-windows/releases/> (also <http://www.mkw.me.uk/beebem>) | The BBC Micro emulator. Use the zip, not the installer, so nothing is installed. |
| `L3FS.adf` | - | BeebMaster's Level 3 file server and utilities disc, version 3.0 (January 2020): [L3Utils3.zip](https://www.beebmaster.co.uk/Downloads/L3Utils3.zip), which holds `L3Utils3.adf`; `L3FS.adf` is a renamed copy of it. Background: [BeebMaster Level 3 page](https://www.beebmaster.co.uk/Econet/Level3.html). | A 640 KB ADFS floppy image holding the server program `FS3-125` (Level 3 1.25) and `FS3-124`. It is also the disc the server serves. |
| `FileServer-133bin.adl` | 1.33 | [stardot/Acorn-Fileservers](https://github.com/stardot/Acorn-Fileservers), file `FileServer/adfs/FileServer-133bin.adl` (the source is beside it) | Level 3 version 1.33 as a ready program. Not used for the capture; an alternative. |
| `L3Utils.dsd` | - | The stardot forum thread [Level 3 FS Utilities Disc](https://stardot.org.uk/forums/viewtopic.php?t=24921) | Level 3 utilities (for example to manage users). Not needed for the capture. |

The ROMs the setup needs (OS 1.2, BASIC 2, DNFS, ADFS 1.30 and the 6502 second processor's Tube
ROM) all come with BeebEm, in its `BeebFile` folder.

## The folder

Unpack BeebEm into a folder of your choice, for example `%TEMP%\beebem\app`. Make a second, empty
folder for BeebEm's data, for example `%TEMP%\beebem\data`.

Start BeebEm once with `-CustomData` pointing at the data folder. BeebEm offers to fill it with its
default data; say yes. Close it again. Put `L3FS.adf` into `data\DiscIms`.

**Why `-CustomData` and not `-Data`:** `-Data` also makes that folder BeebEm's default for every
later start, by writing it into the Windows registry
(`HKEY_CURRENT_USER\Software\BeebEm\UserDataFolder`). `-CustomData` uses the folder for this run
only and leaves the registry alone, so removing the folder later leaves nothing behind.

## The disc image must be interleaved (.adl)

This is the cause of the first hang (see the FAQ). BeebEm read the 640 KB `L3FS.adf` as if its
tracks were interleaved (side 0 track 0, side 1 track 0, side 0 track 1, ...), but the file stores
them in order (all of side 0, then all of side 1). The catalogue happens to sit where both layouts
agree, so `*CAT` and `*INFO` look right, but a file further in is read from the wrong place.

Make an interleaved copy and use that. In Python:

```python
s = open("L3FS.adf", "rb").read()          # 655360 bytes: 160 logical tracks of 4096
o = bytearray(len(s))
for t in range(160):
    side, track = divmod(t, 80)
    o[(track * 2 + side) * 4096:(track * 2 + side + 1) * 4096] = s[t * 4096:(t + 1) * 4096]
open("L3FS.adl", "wb").write(o)
```

## Preferences and ROMs

Do not use the BBC Master 128 (see the FAQ: its Econet ROM stays switched off). Use a Model B. Make
two files in the data folder, so BeebEm's own `Preferences.cfg` and `Roms.cfg` stay as they are.

`PrefsB.cfg`: a copy of `Preferences.cfg` with these lines changed or checked:

| Line | Meaning |
|---|---|
| `MachineType=00` | BBC Model B. |
| `TubeEnabled=01` | The 6502 second processor is on. The server runs in it. |
| `EconetEnabled=01` | Econet is on. |
| `FDCDLL0=Hardware\Acorn1770.dll` | The Model B gets an Acorn 1770 floppy board, which ADFS needs. |
| `FreezeWhenInactive` | Leave it off (the menu Options > Freeze when inactive, unticked). When on, the emulation stops whenever the BeebEm window loses focus, and the server stops answering. |

The Model B has no CMOS memory, so there are no CMOS settings. (On a Master, CMOS byte 0 holds the
Econet station number; BeebEm sets it from `-EcoStn`.)

`RomsB.cfg`: a copy of `Roms.cfg` where the Model B block (the first 17 lines) reads:

```
BBC\OS12.rom
BBC\BASIC2.rom
BBC\DNFS.rom
EMPTY
BBC\ADFS-1.30.rom
EMPTY
...
```

Line 1 is the operating system ROM, then the 16 ROM sockets from 15 down to 0: BASIC in 15, DNFS
(the Econet and floppy filing systems) in 14, ADFS in 12.

## Econet.cfg and AUNMap

Both are in the data folder.

`Econet.cfg`, the lines that matter:

| Line | Meaning |
|---|---|
| `AUNMODE 1` | Econet travels as AUN: one UDP packet per Econet packet, with acknowledgements. |
| `LEARN 1` | BeebEm learns the address of a station that sends to it. |
| `AUNSTRICT 0` | Packets from addresses not in the map are accepted. |
| `SINGLESOCKET 1` | BeebEm sends and receives on one UDP socket. |
| `0 254 127.0.0.1 32768` | Network 0, station 254 (the file server) is UDP 127.0.0.1 port 32768. |
| `0 101 127.0.0.1 10101` | Network 0, station 101 (RetroIO's client) is UDP 127.0.0.1 port 10101. |

`AUNMap`:

| Line | Meaning |
|---|---|
| `AddMap 127.0.0.0 128` | The addresses 127.0.0.x form AUN network 128, which BeebEm shows to the BBC as Econet network 0. |

## Starting BeebEm

From the folder that holds `app` and `data` (one line):

```
app\BeebEm\BeebEm.exe -CustomData "<data folder>" -Prefs PrefsB.cfg -Roms RomsB.cfg -EcoStn 254 -NoAutoBoot "<data folder>\DiscIms\L3FS.adl"
```

| Option | Meaning |
|---|---|
| `-CustomData` | Use this data folder for this run only (see above). |
| `-Prefs PrefsB.cfg`, `-Roms RomsB.cfg` | The Model B settings above (names relative to the data folder). |
| `-EcoStn 254` | This BBC is Econet station 254. |
| `-NoAutoBoot` | Load the disc into drive 0 but do not boot it. |

The screen shows `Acorn TUBE 6502 64K`, `Econet Station 254`, `BASIC` and `>`. If `Econet Station`
is missing, Econet is not working (see the FAQ).

## Mounting the disc and starting the server

Type each line and press Return:

| You type | You see |
|---|---|
| `*ADFS` | `>` (ADFS is now the filing system) |
| `*MOUNT 0` | `>` |
| `*RUN FS3-125` | The screen clears. `Acorn File Server Level 3 Version 1.25`, `File server station 254`, `Testing Memory`, `Last free location = F7FF`, then `Number of drives:` |
| `1` | `Command :` |
| `S` | `Stations:` (shown twice) |
| `10` | `Cache size - 40C1 objects - 40`, then `Starting - Ready`. The bottom line shows a date and the time. |

The server did not ask for the date in this setup; it showed `04th April 2075` on its own.

### Typing it all from the start command

BeebEm can type these lines itself with `-KbdCmd`. Add this to the start command above (worked on
2026-11-30):

```
-KbdCmd "OSCLI\s2\SADFS\s2\S\nOSCLI\s2\SMOUNT 0\s2\S\nOSCLI\s2\SRUN FS3-125\s2\S\n1\nS\n10\n"
```

The lines are BASIC: `OSCLI"ADFS"`, `OSCLI"MOUNT 0"`, `OSCLI"RUN FS3-125"`, then the answers
`1`, `S` and `10`. `\s2\S` is read here as Shift down, `2`, Shift up, which is `"` on the BBC
keyboard, and `\n` as Return; that reading comes from the result, BeebEm's help was not checked.

**Do not add a pause such as `\d4000`:** with it, keys repeat and the server gets the wrong
answers. The server is up when its `Ready` line shows a clock that counts.

## Logging in

The user is `SYST` with no password: `*I AM SYST` from a BBC, or `AunFileServerClient.Login("SYST")`
from RetroIO.

## How RetroIO's client and the capture test connect

`AunFileServerClient` is made with server `127.0.0.1`, port `32768`, client network 0, station 101,
local UDP port `10101`. It binds UDP port 10101, so BeebEm sees it as station 0.101 from the map
above, and it sends to the server's port 32768.

The test `Level3ExamineCaptureTests.CaptureExamineOfAFolderOfKnownObjects` (category
`NeedsRealAcornServer`, so it does not run on GitHub) logs in, removes leftovers, makes the folder
`D` with `*CDIR`, saves the test files, sets their access with `*ACCESS`, sends Examine (function 3,
argument 0, 20 entries) on `D` and writes the reply to its work folder. Run it with:

```
dotnet test tests/RetroIO.Tests/RetroIO.Tests.csproj --filter "FullyQualifiedName~Level3ExamineCaptureTests"
```

It is red today: see `BUGS.md`.

## Problems and fixes

**The server hangs after `*RUN FS3-125` (or `*FS3-125`): no screen clear, no header, only a cursor.**
Cause: the disc image layout (see "The disc image must be interleaved"). Found with BeebEm's
debugger (Options > Debugger): the host was waiting in its Tube loop, the second processor was
running BASIC code, and its memory at &400 held bytes that are at offset &2CB00 of the image, which
is where logical sector &16B (the file's start, from `*INFO`) lands when the image is read as
interleaved; the file's real first bytes, at offset &16B00, were nowhere in memory. Fix: use the
`.adl` copy.

**`*GO 400` shows an `a` and then `*`; `BASIC` then `CALL &400` ends with `ENDPROC` or similar.**
Not tested separately. The debugger showed that &400 did not hold the server, so running it there
runs whatever bytes were loaded; these symptoms fit that. Fix: the `.adl` copy.

**On the Master 128 the server stops after `File server station` with no number.** The Econet ROM
(ANFS 4.25, socket 8) is listed by `*ROMS` but is switched off: it is missing from `*HELP`, the
start-up screen has no `Econet Station` line, and the debugger showed its entry in the ROM table
(&2A9) as 0 and the server's Econet calls (OSBYTE &32) passed through every ROM unanswered.
`*INSERT 8` and a reset did not change it. Fix: use the Model B setup above, where DNFS starts and
shows `Econet Station 254`. Why the Master's ANFS switches itself off in BeebEm 4.19 was not found.

**The emulation stops when the BeebEm window loses focus.** Options > Freeze when inactive is on.
Untick it.

**Typed keys do not arrive, or the screen jumps to an old state.** The keypad `*` key is BeebEm's
Quickload (load the quick-save state), and keypad `/` is Quicksave. Type `*` from the main keyboard.

**RetroIO's client gets every reply one step late after saving an empty file.** Level 3 answers a
Save of 0 bytes with two replies (the first, then a final one); the client reads only the first.
In `BUGS.md`.

**The first data block of a Save gets no answer.** Sent at once after the Save's first reply, it is
not taken; sent again, or sent after a 500 ms wait, it is. In `BUGS.md`.

**BeebEm closes itself (Windows error 0xC0000409) during a capture.** It happened every time a
300-byte file's data was sent (also in 256 and 128-byte blocks), and also after it answered an
Examine. Cause inside BeebEm not found. Restart BeebEm and the server. Not checked: whether everything saved
before the crash is still on the disc (once, a file saved before a crash was missing afterwards).

**`F.S. Error 41` on making a folder.** Level 3 1.25 does not have function 27 (create directory).
Use the command line `*CDIR`.

**`F.S. Error 4E` on Examine.** Asking for 255 entries gives this; 20 works.

## Removing it all

1. Close BeebEm (File > Exit).
2. Delete the folder of your choice that holds `app` and `data`.

The BeebEm zip has no installer. BeebEm's help says only `-Data` (not `-CustomData`) writes the
registry value named above; this was not checked in the registry.
