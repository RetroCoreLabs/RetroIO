# RetroIO.Protocols.Tn3270

The IBM 3270 display station as a library, with no window and no network of its own.

## Install

```powershell
dotnet add package RetroIO.Protocols.Tn3270 --prerelease
```

The package is on nuget.org as a pre-release version.

## Parts

| Type | What it does |
|---|---|
| `Display3270` | The screen: buffer, fields, extended attributes, cursor, keyboard lock. Takes host records (`ProcessOutbound`) and operator keys (`Type`, `Tab`, `BackTab`, `Home`, `NewLine`, arrows, `ToggleInsert`, `Delete`, `EraseEndOfField`, `EraseInput`, `Dup`, `FieldMark`, `Reset`, `Attention`), and raises `InboundRecord` with the exact bytes the terminal sends back. |
| `BufferAddress` | 12-bit and 14-bit buffer addresses, and the 6-bit code table (GA23-0059-4 Appendix D). |
| `CodePage` | EBCDIC code pages 037, 273, 277, 278, 280, 284, 285, 297, 500, 871, 1047 and 1140-1149, plus the Graphic Escape set 310. Made from IBM's ICU tables and checked against .NET's own tables. |
| `IndFileTransfer` | IND$FILE file transfer in DFT mode (the X'D0' structured fields), download and upload. |
| `Tn3270EHeader` | The five-byte TN3270E record header and the RESPONSE message (RFC 2355). |
| `Command3270`, `Wcc`, `Order3270`, `FormatControl`, `FieldAttribute`, `Aid`, `StructuredFieldId`, `QueryCode`, `FieldValidation`, `FieldOutlining` | The byte values, each cited to its page. |

Write Structured Field handles Read Partition (Query, Query List, and the reads of any partition),
Erase/Reset, Set Reply Mode (field, extended field and character mode), Outbound 3270DS, Load
Programmed Symbols, Create, Destroy, Activate, Reset and Modify Partition, Set Window Origin, and
the file transfer field X'D0'. The query reply reports Usable Area, Alphanumeric Partitions,
Character Sets, Color, Highlight, Reply Modes, Implicit Partition, Field Validation (mandatory
fill, mandatory entry and trigger), Field Outlining, and DDM while file transfer is on. The key
rules follow the 3274 guide GA23-0061-2, Appendix C.

The host can make up to 16 partitions, each with its own buffer, cursor, reply mode and 12/14-bit
or 16-bit addresses, and a partition can scroll up and down. Trigger fields, the selector pen and
Cursor Select are handled.

A renderer reads the screen, a test drives it, and an emulator of a System/360 or 370 can
attach it directly as a console.

## Specifications

IBM GA23-0059-4 (3270 Data Stream Programmer's Reference), GA27-2837-9 (Character Set Reference),
GA27-2890-4 (3278 Operator's Guide), RFC 1576 and RFC 2355. Copies and notes are in the
[RetroTerm repository under docs/spec/IBM3270](https://github.com/RetroCoreLabs/RetroTerm/tree/main/docs/spec/IBM3270).
The behaviour is also compared with that of x3270 and IBM's tnz, which are named in the comments where
the manuals leave something open.

## Not included

Each of these raises `ProtocolError` when the host uses it. None is skipped silently.

- horizontal scrolling, text partitions, all-points units and protected partitions
- every structured field not named above, and BSC Copy

Also not in this package:

- the TN3270 and TN3270E client session over RetroIO.Protocols.Telnet (it is in
  [RetroTerm](https://github.com/RetroCoreLabs/RetroTerm))
- IND$FILE in CUT mode (screen frames), for a host that does not take DFT
