# RetroIO.Storage.Compression

## What it is

Our own decoders for the compression formats that old disk and tape image files use, written from
the published format descriptions, with no outside package. Today it holds one: **bzip2**
(`Bzip2Decoder`).

## Install

```powershell
dotnet add package RetroIO.Storage.Compression --prerelease
```

The package is on nuget.org as a pre-release version.

## Why you need it

Image formats such as the compressed IBM CKD disk images (`CKD_C370`) and the HET tape images may
store each track or block bzip2-compressed. .NET has zlib built in but not bzip2. This package
reads bzip2 without pulling in a third-party library, and it has no dependencies of its own, so any
image package (`RetroIO.Storage.Ckd` today) can use it.

## What you can use it for

```csharp
byte[] output = new byte[expectedMaximum];
int length = Bzip2Decoder.Decompress(compressed, output);   // one stream, or several back to back
```

Keep one `Bzip2Decoder` and call `Decode` on it to reuse its tables when you decode many small
pieces (for example every track of a disk). One instance must not be used by two threads at once.

## How strict it is

Every damage it can see is an `InvalidDataException`, never a silent repair:

- a block CRC or the stream CRC that does not match the decoded data;
- a stream that ends early (cut short at any point);
- impossible tables, a run longer than the block, bytes after the last stream that are not
  another stream;
- more output than the buffer you gave it.

Blocks with the "randomised" bit set (only written by bzip2 before version 0.9.5, 1999) are refused
with `NotSupportedException`. There is no encoder.

## Speed

About 28 MB/s of output on a three-block test file, Release build, on the development machine
(the `Speed_MultiBlock` test, which only runs when named).

## Sources

- "bzip2 format" by Joe Tsai, 2016 (doc/bzip2-format.pdf in the dsnet/compress repository on
  GitHub), read as the specification. It was worked out from the bzip2 1.0.6 program.
- Two limits the document leaves open (at most 18002 selectors kept, runs shorter than 2 MiB) are
  the ones the bzip2 program enforces; each is named in the code where it is used.
- The test files were made with the bzip2 1.0.8 command line tool; see
  [`SOURCES.md`](https://github.com/RetroCoreLabs/RetroIO/blob/main/src/RetroIO.Storage.Compression/tests/TestData/SOURCES.md).
