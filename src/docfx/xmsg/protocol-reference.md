# Protocol reference

The connection between an XMSG program and RetroServer, for anyone writing a library in another language. The
authority is the file `RetroIO.Protocols.Xmsg.Plugins.Contracts/src/xmsg_plugin.proto`; this page explains it and
collects every number a program needs. Package `retroio.xmsg.plugin.v1`, protocol revision **4**.

## The connection

- **gRPC over HTTP/2**, to `ProgramBindAddress:ProgramPort` (default `127.0.0.1:5011`). Without TLS by default: the port
  speaks HTTP/2 only ("prior knowledge"); most gRPC libraries do this by themselves for an `http://` address. With
  `ProgramTlsEnabled` on, every program uses TLS (`https://`), and the port may listen on other addresses.
- **A program from another computer logs in** with `Hello.user` and `Hello.password` (a RetroServer user with the
  console right). "Another computer" is decided by the TCP address the program comes from: anything but `127.0.0.1`
  and `::1`. A program on the node's own computer need not log in; a name it gives is still checked.
- **One call, `XmsgPluginHost.Connect`, with a stream each way, open for the program's whole life.**
  The program writes `PluginRequest`s; RetroServer writes `HostEvent`s.
- **Every request carries an `id` the program chooses.** RetroServer answers it with exactly one `Result` whose
  `answers_id` is that id. Exception: `Log` is never answered.
- **Answers can arrive between arrivals**, and arrivals (`Arrived`) answer nothing. Read the stream on its own thread
  and match `Result`s to waiting calls by id.
- **The first request must be `Hello`.** Anything else first is answered with XEILF (-18).
- **Closing the stream releases everything**: every port the program opened is closed and every name it claimed is
  cleared.

```mermaid
stateDiagram-v2
    [*] --> Connected: Connect stream opened
    Connected --> Refused: Hello with wrong token, or a missing or wrong login (XEPVR -24)
    Connected --> Ready: Hello accepted (Result + NodeInfo)
    Refused --> [*]: program closes the stream
    Ready --> Ready: OpenPort / RegisterName / Send / SendLetter / Log<br/>Arrived events
    Ready --> Released: stream closed by either side
    Released --> [*]: all ports closed, all names cleared
```

## HDLC line login

Not part of the program port: the bytes an HDLC line over TCP sends before its first HDLC byte (its first `7E`) when
it logs in to the node's listener. RetroIO's own design; no ND machine sends them. Sent only inside TLS
(`in MACHINE tls` lines).

| Bytes | Direction | Meaning |
|---|---|---|
| `58 4C 47 31` | line to node | `XLG1`: the login's mark and version |
| `NN` | line to node | user name length, 1 to 64 |
| NN bytes | line to node | user name, UTF-8 |
| `MM` | line to node | password length, 0 to 128 |
| MM bytes | line to node | password, UTF-8 |
| `00` | node to line | accepted: HDLC bytes follow in both directions |
| `01` to `05` | node to line | refused, with the reason (table below); the node closes the connection |
| `LL` | node to line | after a refusal only: the length of the reason's words, 0 to 255 |
| LL bytes | node to line | the reason's words, UTF-8, for example `wrong user name or password` |

The answer codes:

| Code | Meaning |
|---|---|
| `00` | accepted |
| `01` | wrong user name or password |
| `02` | no login is set up on this server |
| `03` | the server is full |
| `04` | the user is not allowed (name and password are right, the right is missing) |
| `05` | the login version (the fourth byte of `XLG1`) is not known |

A reader that does not know the codes can read one byte and treat every non-zero byte as refused; it need not read
the bytes after it, because the connection is closed. An answer is sent only after the line sent the `58` mark: a line that
sends no login gets no answer byte. Bytes after `58` that are not a login of a known shape get `01`.

The node reads the first byte of every TLS line. `58` starts a login, checked with RetroServer's users (the console
right). Any other byte - on an HDLC line always `7E` - means no login and is kept as the first HDLC byte; only a line
from `127.0.0.1` or `::1` may do that, a line from another address is closed. TLS and the login must be done within
`HdlcIdleSeconds`. Example, user `relay`, password `pw`:
`58 4C 47 31 05 72 65 6C 61 79 02 70 77`, answered `00`.

### The same login on the Ethernet hub's TLS port

The COSMOS Ethernet hub (`RetroIO.Protocols.Xmsg.Hub`) takes the same bytes on its TLS port (`TlsEnabled`, port
`TlsPort`, 5012 by default), sent right after TLS is up and before the hub's 5-byte hello (`52 45 54 48` and a role
byte). `00` means the hello follows in both directions; `01` means the hub closes the connection. The hub reads the
first byte: `58` starts a login, checked with RetroServer's users (the right "may join the Ethernet hub", a right of its own, because the hub carries any Ethernet traffic: XMSG and NDIX TCP/IP); any other byte - a hello
always starts with `52` - means no login and is kept as the first byte of the hello. Only a member from `127.0.0.1` or
`::1` may join without a login. TLS and the login must be done within 10 seconds. The plain port (`Port`, 5010) takes
no login. A hub's own uplink to another hub's TLS port is written `host:port tls` or
`host:port tls:PIN` and logs in with `UplinkLoginUser` and `UplinkLoginPassword`.

## Requests (program to RetroServer)

`PluginRequest { uint32 id = 1; oneof body { ... } }`

| Field | Message | XMSG call it stands for | Answer: `status` | Answer: `value` |
|---|---|---|---|---|
| 2 | `Hello` | (none; first request) | 1, or XEPVR (-24) for a wrong token or login | RetroServer's system number, plus `node` |
| 3 | `OpenPort` | XFOPN | XMSG status | the new port's magic number |
| 4 | `ClosePort` | XFCLS | XMSG status | |
| 5 | `RegisterName` | XSNAM, or XSCRS when `connection_port` | XROUT status | |
| 6 | `AdjustSeats` | XSNSP | XROUT status | |
| 7 | `ClearName` | clear a name | XROUT status | |
| 8 | `Send` | XFSND | XMSG status | |
| 9 | `SendLetter` | XSLET | XROUT status | |
| 10 | `Log` | (none) | **not answered** | |

### Hello

| # | Field | Meaning |
|---|---|---|
| 1 | `string plugin_name` | What the program calls itself. Used in RetroServer's log categories (`XmsgProgram.<plugin_name>`) |
| 2 | `string version` | The program's own version, for people. Not checked |
| 3 | `string token` | Must equal RetroServer's `ProgramToken` when one is set; empty otherwise |
| 4 | `uint32 protocol_revision` | The revision of the `.proto` file the program was built with (`PROTOCOL_REVISION_CURRENT`) |
| 5 | `repeated string features` | What the program can do. None are defined yet |
| 6 | `string user` | Revision 3, feature `"login"`. The RetroServer user. Required from another computer; checked whenever given |
| 7 | `string password` | The user's password. Send it to another computer only over TLS |

The accepted answer carries `Result.node`, a `NodeInfo`:

| # | Field | Meaning |
|---|---|---|
| 1 | `uint32 protocol_revision` | RetroServer's revision |
| 2 | `repeated string features` | `"token"`, `"returned-messages"`, `"log"`, `"remote-letters"`, `"login"`, `"letter-parameters"` |
| 3 | `LogLevel log_minimum` | The lowest log level RetroServer keeps from this program |

### OpenPort, ClosePort

`OpenPort` has no fields. `ClosePort { uint32 magic = 1; }` names a port the program opened; a port that is not
the program's is refused with XEIPN (-22).

### RegisterName, AdjustSeats, ClearName

| Message | Fields |
|---|---|
| `RegisterName` | `string name = 1`, `uint32 magic = 2` (one of the program's ports), `bool connection_port = 3`, `int32 seats = 4`, `bool unique = 5` |
| `AdjustSeats` | `string name = 1`, `int32 delta = 2` |
| `ClearName` | `string name = 1` |

A **plain name** (`connection_port` false, XSNAM) just points at the port. A **connection port** (true, XSCRS) has
free connections ("seats"): XROUT spends one for every letter it forwards to the name, and refuses letters when none
are left (XRNSP, 4). The server gives seats back with `AdjustSeats` (+1 when a letter did not seat anybody, or when a
member leaves).

### Send

| # | Field | Meaning |
|---|---|---|
| 1 | `uint32 from_magic` | One of the program's ports |
| 2 | `uint32 to_magic` | Where it goes: a port on any machine |
| 3 | `bytes data` | The message |
| 4 | `uint32 flags` | XMSG send options, see [Send options](#send-options) |

### SendLetter

| # | Field | Meaning |
|---|---|---|
| 1 | `string name` | The name the letter is for |
| 2 | `uint32 from_magic` | One of the program's ports; the answer comes back to it |
| 3 | `bytes data` | The program's own data |
| 4 | `string system` | The machine the name is on, as XROUT knows it (`D100`). Empty: this node. Revision 2, feature `"remote-letters"` |
| 5 | `uint32 serial` | With `system` only: the program's own reference number, 1 to 255, put in byte 0 of the letter so it can tell its answers apart (XMPLET's serial number). 0 is refused with XRIIV: a real SINTRAN never answers a letter with serial 0 (measured on a copy of the SINTRAN machine D100) |
| 6 | `bytes parameters` | With `system` only. Revision 4, feature `"letter-parameters"`. XROUT parameter blocks, already encoded, put after the name and system INSIDE the letter header and counted in its length; `data` still follows the header. For a server that reads its request from tagged parameters, such as `*XFTRA`'s APPEND-REMOTE-BATCH (`XftraRequests`). Empty for an ordinary letter |

RetroServer puts the letter header in front of `data`, as XROUT does.

- **Name on this node** (`system` empty, or the node's own name): the letter goes to whoever holds the name here.
  The result is `XRSOK`, or `XRUNN` when nobody holds it.
- **Name on another machine**: RetroServer sends the letter to that machine's XROUT, in the same form a SINTRAN
  machine uses (from your own port, to port 0 of that machine, with the machine's name in the letter). The result
  only says it was sent: `XRSOK`, or `XRUNN` when RetroServer knows no machine by that name. The server's answer,
  or the remote XROUT's refusal, arrives later as an `Arrived` on `from_magic`.

### Log

See [Logging](logging.md). `LogLevel level = 1`, `string category = 2`, `string text = 3`, `int64 unix_time_ms = 4`,
`string exception = 5`.

## Events (RetroServer to program)

`HostEvent { oneof body { Result result = 1; Arrived arrived = 2; } }`. A program must **ignore an event it does not
know**; newer RetroServers may add some.

### Result

| # | Field | Meaning |
|---|---|---|
| 1 | `uint32 answers_id` | The request's `id` |
| 2 | `int32 status` | XMSG status or XROUT status, by request (see the table above) |
| 3 | `uint32 value` | Magic number for `OpenPort`, system number for `Hello`, else 0 |
| 4 | `string text` | Words for a person when something was refused |
| 5 | `NodeInfo node` | Only in the accepted answer to `Hello` |

### Arrived

| # | Field | Meaning |
|---|---|---|
| 1 | `uint32 to_magic` | The program's port it arrived on |
| 2 | `uint32 from_magic` | The sender. On a returned message: the port it **could not reach** |
| 3 | `int32 message_type` | See [Message types](#message-types) |
| 4 | (reserved) | |
| 5 | `bytes data` | The message. A letter (type 2) starts with its header |
| 6 | `int32 return_reason` | On a returned message (type 4) only: why it came back, an XMSG error number |

```mermaid
sequenceDiagram
    participant S as Chat server program
    participant N as RetroServer node
    participant C as Client program (gone)
    Note over C: program ended, port closed
    S->>N: Send (to C's magic, flags = secure)
    N-->>S: Result status 1 (accepted)
    N-->>S: Arrived type 4 (XMTRE), from_magic = C's magic, return_reason = -19 (XEIMA)
    Note over S: C is gone: free the seat, tell the room
```

## Numbers

### Status

An **XMSG status** is `1` for completed, `0` for "nothing yet", and a negative **XMSG error** for a failure. An
**XROUT status** is `0` (XRSOK) for success and a positive **XROUT error** otherwise. These are the COSMOS
Programmer Guide's own numbers (ND-60.164.3).

XMSG errors a program is likely to meet (full list: `RetroIO.Protocols.Xmsg/src/Enums/XmsgError.cs`):

| Number | Name | Meaning |
|---|---|---|
| -18 | XEILF | Illegal function: request before Hello, or a request RetroServer does not know |
| -19 | XEIMA | Invalid magic number: no such port is open |
| -20 | XEMFL | Message space full, or buffer not available |
| -22 | XEIPN | Illegal port number: not one of the program's ports |
| -24 | XEPVR | Privilege request refused: wrong or missing token |
| -33 | XENOS | Remote system not defined |
| -36 | XEPCL | Remote port closed while the message was queued |

XROUT errors (full list: `XroutError`):

| Number | Name | Meaning |
|---|---|---|
| 0 | XRSOK | OK |
| 2 | XRUNN | Unknown name |
| 3 | XRDDF | Another port already has this name |
| 4 | XRNSP | No free connection (seat) left |
| 7 | XRUNM | Unknown magic number |
| 10 | XRPRV | Caller was not privileged |
| 30 | XRBUS | Service points busy |

### Message types

| Number | Name | Meaning |
|---|---|---|
| 1 | XMTNO | Normal message, port to port |
| 2 | XMROU | Routed by XROUT: a letter, header first |
| 3 | XMTHI | High priority |
| 4 | XMTRE | Returned: a secure message that could not be delivered |

### Send options

Bits of `Send.flags` (`XmsgSendFlags`):

| Bit | Value | Name | Meaning |
|---|---|---|---|
| 9 | 0x0200 | Secure (XFSEC) | Return the message to the sender (type 4) if it cannot be delivered or the port closes. Kept by the sending machine; not written into the frame (measured on D100) |
| 11 | 0x0800 | Forward (XFFWD) | Keep the original sender; the receiver sees a routed message |
| 13 | 0x2000 | HighPriority (XFHIP) | Queue ahead of normal messages |

### Magic numbers

A port's address, 32 bits: `system number << 16 | port number << 7 | random`. The port number is 9 bits (1-511),
the random part 7 bits. The high 16 bits tell which machine the port is on.

Example: system 100, port 5, random 43 is `0x0064_02AB`.

### Letters

What a server receives for a letter (type 2), as XROUT gives it on a SINTRAN machine (COSMOS Programmer Guide,
appendix B):

| Offset | Size | Contents |
|---|---|---|
| 0 | 1 | serial number, chosen by the sender |
| 1 | 1 | service, 65 (XSLET) |
| 2 | 2 | length of the parameter blocks that follow, big-endian |
| 4 | that length | parameter blocks; the name is a string block: byte 255, byte length, the name |
| 4 + length | rest | the sender's data |

Measured on the SINTRAN machine D100, a SINTRAN chat client joining (the user's five-letter name is shown as `GUEST`):
`123 65 0 12 | 255 10 'CHAT-LOBBY' | 1 5 'GUEST' 0 0` - the data starts at offset 16.

### Log levels

| Number | Name |
|---|---|
| 0 | Trace |
| 1 | Debug |
| 2 | Information |
| 3 | Warning |
| 4 | Error |
| 5 | Critical |
| 6 | None (only as a minimum: nothing kept) |

The same names and numbers as RetroServer's own log levels (.NET `Microsoft.Extensions.Logging.LogLevel`).

## Writing a library in another language

1. Generate code from `xmsg_plugin.proto` with your language's protobuf and gRPC tools.
2. Open `Connect`, start a reader for `HostEvent`s, send `Hello` first with your `protocol_revision`.
3. Keep a table of waiting requests by `id`; complete each when its `Result` arrives. Ignore unknown events.
4. Use a feature only when `NodeInfo.features` lists it.
5. Keep message buffers locally, as the C# library does: the connection carries only whole messages.
6. Copy the numbers on this page; the C# files named above are the source for the full lists.
