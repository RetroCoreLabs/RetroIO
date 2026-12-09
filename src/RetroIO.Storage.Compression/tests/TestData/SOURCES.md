# Test data sources

Every `.bz2` file here was made on 2026-12-02 with the bzip2 command line tool, version 1.0.8
(13-Jul-2019), the one that comes with Git for Windows. The decoder was written from the format
description, not from this tool's code; these files only check that it reads what the tool writes.

| File | Made from | Command |
|---|---|---|
| `hello.txt.bz2` | `hello.txt` ("hello, world" and a newline, 13 bytes) | `bzip2 -9 -c hello.txt` |
| `empty.txt.bz2` | `empty.txt` (0 bytes) | `bzip2 -9 -c empty.txt` |
| `runs.bin.bz2` | `runs.bin`: 1000 x 'A', 3 x 'B', 4 x 'C', 5 x 'D', 259 x 'E', 260 x 'F', then the bytes 0..255 four times (2555 bytes) | `bzip2 -9 -c runs.bin` |
| `multi.bin.bz2` | 250 000 bytes, not kept here (see below) | `bzip2 -1 -c multi.bin` (100 000-byte blocks, so three blocks) |
| `concat.bz2` | `hello.txt.bz2` followed by `runs.bin.bz2` | `cat hello.txt.bz2 runs.bin.bz2` |

`multi.bin` is byte i = "ab\n "[(x >> 16) & 3], where x starts at 1 and each byte first does
x = (x * 1103515245 + 12345) mod 2^32. Its SHA-256 is
`7ab6f0b81d306fbb95edd20120e48b5f8399b239bb37bf7db85164ed4fc0701d`; the test checks the decoded
output against that hash.
