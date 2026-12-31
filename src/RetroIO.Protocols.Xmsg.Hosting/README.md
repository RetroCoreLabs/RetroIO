# RetroIO.Protocols.Xmsg.Hosting

## What it is

Everything a program needs to **run** an XMSG node, as opposed to the protocol itself: the topology file,
a node builder, the state files, the clean-shutdown steps, the restart announcer, the folder sync daemon and
the one-shot file push and pull drivers.

## Install

```powershell
dotnet add package RetroIO.Protocols.Xmsg.Hosting --prerelease
```

The package is on nuget.org as a pre-release version.

## Why you need it

The protocol packages give you a node host, a TAD server and a file server. Putting them together so they
work against a real ND machine takes more than that:

- **The state files must survive a restart.** The ND keeps the next datagram sequence it expects from us for
  each remote system. Start again at zero and it drops our frames without an error, which looks exactly like a
  dead link. `XmsgStateFiles` names the files; the caller says which folder they live in.
- **Shutdown has to say goodbye.** Stopping with TAD sessions open can stop the XMSG of the ND machine at the
  other end. Closing the socket without a LAPB DISC leaves the next connection repeating SABM until someone
  resets the link by hand. `XmsgNodeShutdown` does both: it logs the TAD sessions out and sends the DISC.
- **One system number, one process.** The ND keeps that sequence per system NUMBER, not per connection. Two
  processes that both call themselves, say, 19999 leave one of them behind for good: the machine still
  acknowledges its frames at the link layer but answers nothing above it, which looks exactly like a dead file
  server. Check for another node with the same number before suspecting a bug. The machines must also know the
  number (`DEF-REMOTE` and `DEF-NETWORK-CONN`, and the boot files), so a new number is set up on every machine
  first.
- **The two transports must be built the same way.** A node on HDLC and a node on Ethernet need the same logs,
  the same seed store and the same restart announcement. `XmsgNodeBuilder` builds both, so neither path can
  miss one of them.

The node that uses this code is `XmsgNodeService` (in `RetroIO.Protocols.Xmsg.Plugins`), which RetroServer
runs.

## What you can use it for

- Building a node on any link: `XmsgNodeBuilder.Build` with an `XmsgNodeOptions`.
- Serving a folder over COSMOS file access: `XmsgNodeBuilder.CreateFileServer`.
- Running several links on one set of servers: `XmsgNodeBuilder.BuildRelayHosts`.
- Reading and checking a topology file, or the same JSON from a setting: `TopologyConfig.Load` and `Parse`.
- Stopping cleanly: `XmsgNodeShutdown.LogOutTadSessions`, then `DisconnectLapb` on HDLC.
- Mirroring a folder onto a machine: `SyncDaemon`, gated by `XmsgSyncReadiness.Build`.
- Pushing or pulling one file: `FaPushRun`, `FaPullRun`.

## Prerequisites

| Requirement | Needed for | Notes |
|---|---|---|
| .NET 10 or .NET 11 | Everything | |
| A writable state folder | Anything that runs | One per node. Two processes must never share one |
| A link | Anything live | `LapbLayerAdapter` over an HDLC bridge, or `EthernetLink` |
| A pump every 20 ms | Anything live | Call `XmsgHostedNode.Host.Pump()` |
| A system number of our own | Anything live | Only one process may use it on a network at a time |

## Threading

The node keeps its state with no lock, so only one thread may touch it. The HDLC adapter delivers payloads
on the same thread that runs its loop, so that is already true there. An Ethernet backend delivers on its own
receive thread: set `XmsgNodeOptions.DeliverInboundOnPump` and the node queues those payloads and handles them
inside `Pump()` instead.

## Contents

| Type | Purpose |
|---|---|
| `XmsgNodeBuilder`, `XmsgNodeOptions`, `XmsgHostedNode` | Build a node and keep its parts |
| `XmsgStateFiles` | The names of the state files, and where they go |
| `FaConnectionNumbers` | The file server's connection numbers, in persisted blocks |
| `XmsgNodeShutdown` | TAD logouts and the LAPB DISC on the way down |
| `TopologyConfig`, `TopologyNode`, `TopologyEndpoint`, `EthernetConfig`, `FileServerConfig`, `TadUserConfig`, `LogConfig`, `NodeReach` | The topology file |
| `LinkAnnouncer` | Tell a peer our XMSG restarted, on the loop tick and not inside a status callback |
| `SyncDaemon`, `LiveSyncTransferAgent`, `SyncCredentials`, `XmsgSyncReadiness` | Folder sync over the node's link |
| `FaPushRun`, `FaPullRun` | One file to or from a machine |

## Tests

The tests are in the repository: [`RetroIO.Protocols.Xmsg.Hosting/tests`](https://github.com/RetroCoreLabs/RetroIO/tree/main/src/RetroIO.Protocols.Xmsg.Hosting/tests).

## Related

- `RetroIO.Protocols.Xmsg.Node` - the node host, the routing table and the sequence stores.
- `RetroIO.Protocols.Xmsg.Servers` - the TAD server and the COSMOS file server.
- `RetroIO.Protocols.Xmsg.Sync` - the folder sync engine the daemon drives.
- `RetroIO.Protocols.Xmsg.Live` - the HDLC adapter and the Ethernet link.
