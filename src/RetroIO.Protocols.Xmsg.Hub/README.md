# RetroIO.Protocols.Xmsg.Hub

## What it is

The COSMOS Ethernet hub: a virtual Ethernet segment that ND machines join over TCP. Every frame one member sends
reaches every other member and never goes back to the sender, as on a real hub. Hubs can join each other to make one
segment out of several.

The package has the hub itself (`HubServer`), a pcap writer, a buffer of recent frames, a buffer of log lines, and a
hosted service (`XmsgHubService`) for a program built on the .NET generic host.

## Install

```powershell
dotnet add package RetroIO.Protocols.Xmsg.Hub --prerelease
```

The package is on nuget.org as a pre-release version.

## Why you need it

A TCP link joins exactly two machines. COSMOS over Ethernet needs a shared wire with several machines on it, plus a
place to watch the traffic from. On Windows, host-local traffic cannot be captured with Wireshark unless a loopback
adapter is installed. The hub sees every frame exactly once, so it can keep them.

The hub is a library with a hosted service, so a server program such as RetroServer can host it, switch it on
and off from its settings, and show its log and frames in an admin UI.

## What you can use it for

- Running a segment for RetroCore machines: `device add ETH 0 --net=tcp:HOST:5010`.
- Hosting it in a service: `services.AddXmsgHub(o => o.Port = 5010)`.
- Seeing what crossed the wire: `HubServer.FrameLog` keeps each frame once, as it went from its sender to the hub.
  `HubFrameRing.WritePcap` turns any slice of them into a pcap file.
- Keeping a complete record of a run: `HubServer.StartCapture(path)` writes every frame to a pcap file.
- Joining segments: give a hub an uplink to another hub.

## Wire format

This is what every member speaks, and what `TcpEthernetBackend` already sends:

- A 5-byte hello: `R E T H` and a role byte, `1` for a machine and `2` for a hub. The hub always answers as a hub.
- Each frame: a 2-byte big-endian length, then the raw Ethernet frame. An ND frame is 802.3 with LLC `A8 A8 03`, the
  11-byte ND link header, then the SINTRAN datagram.
- On hub-to-hub links only, each frame is preceded by a hop count and a 4-byte origin id. These stop a frame that has
  gone round a loop of hubs.

## The TLS port and the login

Off by default. When switched on (`XmsgHubOptions.TlsEnabled`, or `HubServer.EnableTls`), the hub also listens on a
port of its own (`TlsPort`, 5012 by default, on `TlsBindAddress`, 127.0.0.1 by default). The plain port does not
change. A member on the TLS port speaks the same hello and frames inside TLS, with the hub's certificate from a .pfx
file (`TlsCertificatePath`); the hub logs the certificate's SHA-256 thumbprint at start.

Right after TLS is up a member may send a login (`HubLogin`): `58 4C 47 31` ("XLG1"), the user name's length and the
name, the password's length and the password, all UTF-8. The hub answers `00` (accepted, the hello follows) or a
refusal code with its words (`01` wrong name or password, `02` no login set up, `03` full, `04` not allowed, `05` login
version not known; then a length byte and the words in UTF-8), and closes. See the [protocol reference](https://retrocorelabs.github.io/RetroIO/xmsg/protocol-reference.html). These are the same bytes the XMSG node takes on a TLS HDLC line. A member from 127.0.0.1 may join
without a login; one from any other address must log in, and a login that is sent is always checked. RetroServer checks
it against its own users (the right "may join the Ethernet hub"; a good password without it is answered 04, not allowed). A TLS port on an address other than loopback is refused at start
when there are no users to check against.

A hub's uplink can run TLS too: `far.example:5012 tls` (the far certificate checked by the operating system) or
`far.example:5012 tls:PIN` (exactly the certificate with that SHA-256 thumbprint, for a self-signed one), with
`UplinkLoginUser` and `UplinkLoginPassword` for the login.

## Prerequisites

| Requirement | Needed for | Notes |
|---|---|---|
| .NET 10 or .NET 11 | Everything | |
| A free TCP port | Running | 5010 by default. On some Windows machines ASUS Armoury Crate takes 5010 after a reboot |
| A .pfx certificate with its key | The TLS port only | 5012 by default |

## Behaviour worth knowing

- A slow member cannot stall the segment. Each member has its own bounded queue and sending thread. A member that stops
  reading loses frames, and only that member loses them.
- The service does not stop its host when the port is taken. It reports `Failed` with the reason, and the other
  protocols keep running.
- The frame buffer is a view for people, not a capture. When it is full the oldest frame goes. The numbers never repeat,
  so a reader can see that frames were lost. Use the capture file for a complete record.

## Tests

The tests are in the repository: [`RetroIO.Protocols.Xmsg.Hub/tests`](https://github.com/RetroCoreLabs/RetroIO/tree/main/src/RetroIO.Protocols.Xmsg.Hub/tests).
They include the 152 frames of a real capture between two Norsk Data machines (one asks the other for its
name table with LIST-NAMES). Every test hub listens on port 0.

## Related

- `RetroIO.Protocols.Xmsg.Ethernet` - the ND link layer and the TCP backend a machine uses to join a hub.
- RetroServer hosts this hub. Its settings are in `xmsghub-config.json`, and its admin page is "XMSG Hub".
