# Building XMSG programs

How to write a server and a client in C#, set them up to reach RetroServer, and test them. The echo program in
`tools/RetroIO.Tools.XmsgEcho` (`xmsg-echo`: the server XECHO and the client XPING) is a complete, tested version
of what this page builds. For a program in another language, see [programs in any language](other-languages.md).

## 1. Switch on RetroServer's node

RetroServer reads `xmsgnode-config.json` from its data folder (by default `Documents\RetroFS`, or the folder named by
the `RETROFS_DATA_PATH` variable). The file is written with the defaults the first time RetroServer starts; the node
is **off** until you switch it on.

```json
{
  "Enabled": true,
  "SystemNumber": 19998,
  "PeerSystemNumber": 102,
  "Ethernet": "tcp:127.0.0.1:5010",
  "ProgramBindAddress": "127.0.0.1",
  "ProgramPort": 5011,
  "ProgramToken": "a-long-random-secret",
  "ProgramLogMinimum": "Information",
  "Motd": null
}
```

| Key | What it does | Default |
|---|---|---|
| `Enabled` | Runs the node | `false` |
| `SystemNumber` | RetroServer's own XMSG system number. Must be unique on the network: no other XMSG node on it may use it (that includes an old `xmsgrunner` from the archived RetroXmsg repository, if one still runs) | none: required |
| `PeerSystemNumber` | The one machine the node talks to (one only, for now) | none: required |
| `EthernetEnabled` | Joins the Ethernet segment in `Ethernet`. The three link switches are independent: any number may be on at once, and all reach the same `PeerSystemNumber` as several paths to it. With none on, the node does not start. A file from before the switches (with `Link` and `HdlcMode`) keeps its one link | `true` |
| `Ethernet` | The segment to join when `EthernetEnabled` is on; normally RetroServer's own hub, which must be on as well (`xmsghub-config.json`) | `tcp:127.0.0.1:5010` |
| `HdlcTcpEnabled`, `HdlcTcpMode` | An HDLC line over TCP: `tcp_client` (connect to `HdlcHost`:`HdlcPort`, such as an emulated ND machine's line bridge) or `tcp_server` (wait on `HdlcPort` on this computer for the line to connect) | `false`, `tcp_client` |
| `HdlcLinks` | A list of HDLC lines over TCP, any number of both kinds at once, beside the single line above. Entries separated by commas: `in MACHINE` (the machine dials in to `HdlcPort` on this computer) or `out MACHINE HOST:PORT` (the node dials out to it, and dials again when the line closes). Once a dial-in line is listed, only the listed machines may dial in; a dialled machine whose link names another number is closed. An entry may end with its link security: `plain` (HDLC over plain TCP, the default), `tls` (the same inside TLS; a dial-out line checks the far end's certificate) or, on a dial-out line, `tls:PIN` (accept exactly the certificate whose SHA-256 thumbprint is PIN, 64 hex digits, for a self-signed one). The dial-in lines must all be `plain` or all `tls`. On an `out` line the node starts the link itself (it sends the first SABM as soon as the line is open); on an `in` line the caller starts it, so two nodes linked `out` to `in` come up on their own. `ssh` and `telnet` stop the node with the reason. Datagrams between two of the machines are passed on by the node. Example: `in 100, in 101, out 103 10.0.0.5:10362 tls` | empty |
| `HdlcBindAddress` | The address the HDLC listener listens on. Anything but `127.0.0.1` (such as `0.0.0.0`) only when every dial-in line says `tls`, `TlsCertificatePath` is set and RetroServer has users; a line from another computer must then log in before its first HDLC byte (see the protocol reference, "HDLC line login") | `127.0.0.1` |
| `HdlcLoginUser`, `HdlcLoginPassword` | The user this node logs in as on its `tls` dial-out lines: a user on the FAR server, with the console right there. Empty for no login | empty |
| `TlsCertificatePath`, `TlsCertificatePassword` | The node's certificate with its private key (a `.pfx` file), for `tls` dial-in lines and for `ProgramTlsEnabled`. The node logs its SHA-256 thumbprint at start: that is the PIN for a self-signed one | empty |
| `HdlcSerialEnabled` | An HDLC line on `SerialPort` at `SerialSpeed`, 8N1, no flow control | `false` |
| `HdlcHost`, `HdlcPort` | The TCP end of the HDLC line | `127.0.0.1`, `10362` |
| `SerialPort`, `SerialSpeed` | The serial HDLC line: a port such as `COM3`, and 9600 to 921600 bits per second | none, `115200` |
| `FrameLogEnabled` | Writes every raw frame the node sends and receives, on every link, to `FrameLogPath`: one line per frame with the time (UTC), the link (`ethernet`, `hdlc-tcp`, `hdlc-serial`), `sent` or `received`, the length and the bytes in hex | `false` |
| `FrameLogPath` | The frame log file; empty or a relative path is inside the node's state folder (`xmsg` in the data folder) | `xmsg-frames.log` |
| `FrameLogMaxBytes`, `FrameLogFiles` | Before a line would take the file over the limit it is renamed to `.1` (older ones move up) and a new one started; only this many old files are kept, so the log cannot fill the disc | `10485760`, `3` |
| `ProgramBindAddress`, `ProgramPort` | Where programs connect. Anything but `127.0.0.1` only with `ProgramTlsEnabled` and RetroServer users; a program from another computer must then log in | `127.0.0.1`, `5011` |
| `ProgramTlsEnabled` | The program port speaks TLS with `TlsCertificatePath`, for every program (also on this computer, which needs no login) | `false` |
| `ProgramToken` | The secret every program must send. Empty means no check (insecure mode). When set it is always checked, also on this computer | empty |
| `ProgramLogMinimum` | The lowest level of log line kept from programs: `Trace`, `Debug`, `Information`, `Warning`, `Error`, `Critical`, `None` | `Information` |
| `Motd` | Middle line of the login banner of RetroServer's own terminal server | built in |

Every key can also be given for one run on RetroServer's command line, for example `--XmsgNode:Enabled=true`.

**Several links to the one peer.** The node sends on one link at a time: the first that is up in the order Ethernet,
HDLC over TCP, HDLC serial, and it stays on that link until it goes down. Frames arriving on any link are taken. When
the sending link goes down, frames still waiting for it move to the next link that is up. ND's own XMSG keeps one
datagram sequence per remote system and moves waiting datagrams to an alternative HDLC link when the main one fails
(X-MESSAGE L release notes, ND-210373L); the order between Ethernet and HDLC, and taking frames on every link, are
RetroIO's own rule and not measured on a real machine (BUGS.md).

**RetroServer keeps no settings for programs.** A program tells RetroServer what it needs when it connects: the name
to claim, the seats, the ports. The token is the only thing the two must agree on.

## 2. A server

```csharp
using Grpc.Net.Client;
using RetroIO.Protocols.Xmsg;
using RetroIO.Protocols.Xmsg.Api;
using RetroIO.Protocols.Xmsg.Plugins.Client;

using GrpcChannel channel = GrpcChannel.ForAddress("http://127.0.0.1:5011");
await using PluginConnection node = await PluginConnection.ConnectAsync(channel, "my-server", "1.0", token: "a-long-random-secret");

IXmsgKernel kernel = node.Kernel;     // the XMSG calls: ports, buffers, send, receive
IXroutNames names = node.Names;       // the name calls: claim a name, send a letter

XmsgPortNumber port;
kernel.OpenPort(out port);
XmsgMagicNumber me;
kernel.ConvertPortToMagic(port, out me);
names.RegisterConnectionPort("*MYSERVICE", me, 20, true);   // 20 seats, unique name

while (!node.IsClosed)
{
    XmsgReceiveResult got = kernel.Receive(port, XmsgWaitOptions.None);
    if (!got.Received) { Thread.Sleep(10); continue; }
    // read it, answer the sender's magic number with kernel.Send(...)
}
```

What matters:

- **`Kernel` and `Names` are the same interfaces a server inside a node uses** (`IXmsgKernel`, `IXroutNames`). Code
  written against them runs in both places unchanged.
- **Calls block** until RetroServer answers, at most `CallTimeout` (10 seconds); a timeout comes back as an error
  status, never as success.
- **Buffers stay in your program.** Reserving, writing, reading and releasing a message buffer happen locally; only
  opening and closing ports, sending, and arrivals cross the connection.
- **A letter arrives with its header first** (message type routed, `XMROU`): your data starts at `4 + the header's
  length word`. `XroutLetter.UserDataOffset` works it out. See the [protocol reference](protocol-reference.md#letters).
- **Send to clients as "secure"** (`XmsgSendFlags.Secure`) when you need to know a client has gone. A message to a
  closed port then comes back to you as a returned message (`XMTRE`) whose sender field names the port that is gone.
- **When the connection ends, RetroServer releases everything** the program held: every port and every name.

Complete programs written this way: XECHO in `tools/RetroIO.Tools.XmsgEcho/XechoServer.cs` (about 300 lines with
its comments), and the chat server in the ndchat repository, a separate product that plugs into RetroServer
through this port.

## 3. A client

```csharp
await using PluginConnection node = await PluginConnection.ConnectAsync(channel, "my-client", "1.0", token: "...");
XmsgPortNumber port;
node.Kernel.OpenPort(out port);
XmsgMagicNumber me;
node.Kernel.ConvertPortToMagic(port, out me);
byte[] request = { 1, 2, 3 };                                       // your own message
XroutError sent = node.Names.SendLetter("*MYSERVICE", me, request);  // the first message goes to the name
// then wait on node.Kernel.Receive(port, ...) for the answer, and talk port to port with its sender
```

A client is the same connection: it opens a port, sends a **letter** to a name (`IXroutNames.SendLetter`), and from
then on talks port to port with whoever answered. For a name on another machine, name the machine and give a serial
of your own from 1 to 255 (a real SINTRAN never answers serial 0):
`node.Names.SendLetter("*MYSERVICE", "D100", 0x1B, me, request)`.
The complete version is XPING in `tools/RetroIO.Tools.XmsgEcho/XpingClient.cs`.


## 4. The program's own settings

Keep the node address and the token in a settings file next to the program, never only on a command line (a token
on a command line shows in the process list).

```json
{ "Node": "http://127.0.0.1:5011", "Token": "a-long-random-secret", "Name": "*MYSERVICE", "Seats": 20 }
```

### From another computer

With `ProgramTlsEnabled` on and `ProgramBindAddress` set to an address other computers reach (such as `0.0.0.0`),
a program connects over TLS and logs in with a RetroServer user that has the console right. Pin the node's
certificate when it is self-signed (RetroServer logs the thumbprint at start):

```csharp
using GrpcChannel channel = PluginConnection.CreateChannel("https://server.example:5011", pinnedThumbprint: "3F2A...64 hex digits");
await using PluginConnection node = await PluginConnection.ConnectAsync(channel, "my-sync", "1.0", token, "ronny", password);
```

Without a pin the certificate must be one the computer trusts, issued for that host name. Keep the password in the
program's settings file, as the token. A program on the node's own computer needs no login, but a name it does give
is checked.

## 5. Testing

```mermaid
flowchart TD
    A[Unit test] --> B{What is being tested?}
    B -->|Your server's logic| C["Run it on a local XmsgKernel<br/>and XroutDirectory, no network"]
    B -->|Your program over the real connection| D["Start a node in the test:<br/>PluginServerHost + in-memory gRPC server"]
    B -->|Everything on real sockets| E["Start a HubServer and XmsgNodeService<br/>on free ports"]
    C --> F[Live: RetroServer + an emulator]
    D --> F
    E --> F
    F --> G["A SINTRAN user runs your client,<br/>check RetroAdmin's Logs page"]
```

The three kinds of test (`XmsgEchoProgramTests` in `RetroIO.Protocols.Xmsg.Plugins/tests` has the last two for the
echo program, and the ndchat repository has all three for its chat server):

1. **Logic only.** Give your server a local `XmsgKernel` and an `XroutDirectory`. No sockets, runs in milliseconds.
2. **Over the real connection, in memory.** Start a `PluginServerHost` behind an in-memory gRPC
   server and a pump thread, connects real `PluginConnection`s to it, and can inject frames as if a SINTRAN machine
   sent them.
3. **On real sockets.** Start a hub and RetroServer's node on free ports and connect over
   TCP: the same path as a live run.

Then a **live run**: RetroServer with hub and node on, an emulator on the hub, your program started, and the
result checked from the SINTRAN side. Its log lines show in RetroAdmin (see [Logging](logging.md)).

## 6. When it does not connect

| What you see | Why |
|---|---|
| `could not connect` | RetroServer is not running, the node is off, or the address/port is wrong |
| `The node refused the Hello: -24 Wrong or missing token.` | The token differs from `ProgramToken` (-24 is XEPVR, "privilege request refused") |
| `The node refused the Hello: -24 A program on another computer must log in` | The program connected from another address and gave no user name |
| `The node refused the Hello: -24 Wrong user name or password.` | The login failed, or the user has no console right |
| `RpcException` about SSL or the certificate | The node's certificate is not the pinned one, or not trusted for that host name; or the address is `http://` to a TLS port, or `https://` to a plain one |
| `RegisterName` answers 3 (XRDDF) | Another port already holds that name |
| A letter answers 2 (XRUNN) | Nobody holds that name |
| Nothing arrives from SINTRAN | The node has not heard from its peer yet; RetroServer's log says `heard from <peer>; the link is up` once it has |
