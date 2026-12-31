# RetroIO.Storage.Ckd

## What it is

Reads and writes **IBM count-key-data (CKD) disk images**: the 2311, 2314, 3330, 3340, 3350, 3375,
3380 and 3390 disks of System/360, System/370 and later machines. Both forms of the image file are
handled:

- **plain** (`CKD_P370`): every track in a fixed slot, one after the other;
- **compressed** (`CKD_C370`, "CCKD"): tracks found through two lookup tables, each track stored
  zlib-compressed, bzip2-compressed or as it is (bzip2 tracks are read with RetroIO's own decoder, `RetroIO.Storage.Compression`; tracks this package writes are zlib or as they are).

The image format is the one the public MVS 3.8J distributions (TK4-, TK5) ship their volumes in.

## Install

```powershell
dotnet add package RetroIO.Storage.Ckd --prerelease
```

The package is on nuget.org as a pre-release version.

## Why you need it

An IBM disk is not a list of fixed-size sectors. Each track holds records of any length, each with
a count field (cylinder, head, record number, key length, data length), an optional key, and the
data. Operating systems such as MVS find things by searching those keys and counts. A tool that
only reads blocks cannot read these disks; this package gives you tracks and records.

It does not depend on any emulator. An emulator (the System/370 machine in RetroCore) uses it for
its disk drives; a file tool (RetroCommander) can use it to look inside a volume.

## What you can use it for

- Open an image (`CkdImage.Open`) and read any track (`ReadTrack`), or write one back (`WriteTrack`).
- Find a record by its CCHHR and get its count, key and data (`TryReadRecord`, `CkdTrack.TryFindRecord`).
- Build a track record by record (`CkdTrackBuilder`).
- Create a new, empty image of any device in the table (`CkdImage.Create`), plain or compressed.
- Look up a device's cylinders, heads and track capacity (`CkdDeviceTable`).

```csharp
using CkdImage image = CkdImage.Open("tk5res.390");
if (image.TryReadRecord(0, 0, 3, out CkdRecordCount count, out byte[] key, out byte[] data))
{
    // key is "VOL1" in EBCDIC; data[4..9] is the volume serial.
}
```

## What it does not do

Each of these throws `NotSupportedException` with a message saying what was found:

- 64-bit images (`CKD_P064`, `CKD_C064`), shadow files (`CKD_S370`), images split over several files,
  FBA images, compressed images written in big-endian order;
- writing bzip2-compressed tracks (they are read; writes use zlib or no compression).

It does not format a volume (no volume label or VTOC is written by `Create`), and it does not check
that the records on a track fit the physical track by IBM's gap formulas; it only checks that the
track fits the image file's track slot.

## Sources

- The image format: the published description "Compressed CKD/FBA DASD image files"
  (`cckddasd.html`), read as a specification.
- Device numbers: IBM GX20-1983-0 (3350 Reference Summary); the other devices come from the image
  format's device table and have not been checked against each IBM reference summary.
- The tests check every track of the real TK5 volumes (3390, 3380 and 3350) when the TK5 download
  is present; those tests are `[Explicit]`.
