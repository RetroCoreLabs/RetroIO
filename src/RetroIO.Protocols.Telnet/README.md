# RetroIO.Protocols.Telnet

The one telnet byte layer for RetroCore Labs code. It turns a received byte stream into data,
commands, option negotiation, subnegotiation and end-of-record marks, escapes data for sending,
and negotiates options by the RFC 1143 "Q method", which cannot loop.

The byte layer owns no socket and no thread. Feed it bytes, give it a place to write bytes. That makes it
usable over TCP, over a TLS stream the caller supplies, inside a test, or inside an emulated machine.

On top of it sits a small server side: `TelnetListener` accepts connections on one address and port
(loopback unless the caller names another) and `TelnetServerConnection` reads typed lines from any
`Stream` and writes text back. RetroServer's console is built on these.

## Install

```powershell
dotnet add package RetroIO.Protocols.Telnet --prerelease
```

The package is on nuget.org as a pre-release version.

## Parts

| Type | What it does |
|---|---|
| `TelnetReader` | Byte-by-byte parser. Survives any split of the stream across reads. Undoubles IAC IAC. Reports to an `ITelnetReaderHandler`. |
| `TelnetEncoder` | Writes escaped data, IAC commands, IAC WILL/WONT/DO/DONT and IAC SB ... IAC SE into an `IBufferWriter<byte>`. |
| `TelnetOptionNegotiator` | RFC 1143 Q method for every option, both sides, with queued requests. An `ITelnetOptionPolicy` says what to accept. |
| `TelnetCommand`, `TelnetOption` | The byte values, each cited to its RFC. |
| `TelnetServerConnection` | The server end of one connection over any `Stream`: asks WILL ECHO, WILL SUPPRESS-GO-AHEAD and DO TERMINAL-TYPE, echoes typed characters, takes one back on backspace or delete, hands out whole lines, writes text with LF sent as CR LF. |
| `TelnetListener` | Accepts TCP connections and runs one handler per connection, up to a limit; one over the limit is told the server is full. A taken port is an error, never a different port. |

## Specifications

RFC 854, 855, 856, 885, 1091 and 1143. Copies are kept in the
[RetroTerm repository under docs/spec/IBM3270/RFC](https://github.com/RetroCoreLabs/RetroTerm/tree/main/docs/spec/IBM3270/RFC).

## Not included

- The NVT carriage-return rules (CR NUL, CR LF) in the byte layer. They apply to text in non-binary
  mode and belong to the caller; `TelnetServerConnection` is such a caller and applies them.
- TLS. The package opens no TLS connection itself; `TelnetServerConnection` and the byte layer work
  over a TLS stream the caller makes.

## A point the RFCs do not settle

- Inside a subnegotiation, IAC followed by a byte other than SE or IAC is not settled by RFC 854 or
  RFC 855 as read. `TelnetReader` ends the subnegotiation there and treats the byte as a new
  command.

## Who uses it

RetroIO.Protocols.Tn3270, and RetroServer's console (through `TelnetListener`).
