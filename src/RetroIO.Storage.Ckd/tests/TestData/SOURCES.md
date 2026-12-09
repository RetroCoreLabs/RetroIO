# Test data sources

`track-c0-h1.body.bz2` was made on 2026-12-02 with the bzip2 command line tool, version 1.0.8
(13-Jul-2019, the one in Git for Windows): `bzip2 -9 -c body.bin`.

`body.bin` (8084 bytes, not kept here) is the CKD track the tests' `BuildTrack(0, 1, 5, 8000)`
makes, without its 5-byte track header: record 0 (8 zero data bytes), records 1..5 each with a
4-byte key (r, r, r, r) and 1600 data bytes, byte i = (r + (i when i mod 13 = 0, else 0)) mod 256,
then the 8-byte end-of-track marker. The round trip test compares the decoded track with
`BuildTrack`'s output, so a difference between the two would show up there.
