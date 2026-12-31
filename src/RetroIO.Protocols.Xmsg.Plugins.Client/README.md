# RetroIO.Protocols.Xmsg.Plugins.Client

## What it is

What a C# plug-in server program uses to connect to an XMSG node. `PluginConnection` opens the gRPC stream and
gives two objects:

- `Kernel` (`IXmsgKernel`): the XMSG calls, with ports living on the node;
- `Names` (`IXroutNames`): the XROUT name calls, with names claimed on the node.

A server written against those two interfaces runs the same inside a node or as a plug-in.

## Install

```powershell
dotnet add package RetroIO.Protocols.Xmsg.Plugins.Client --prerelease
```

The package is on nuget.org as a pre-release version.

## Why you need it

A server written as a SINTRAN task opens a port, claims a name, receives and sends. With this package it runs as
its own program, and RetroServer does not have to contain it. A chat server can be built this way.

## What you can use it for

```csharp
using GrpcChannel channel = GrpcChannel.ForAddress("http://127.0.0.1:5011");
await using PluginConnection node = await PluginConnection.ConnectAsync(channel, "my-server", "1.0");
XmsgPortNumber port;
node.Kernel.OpenPort(out port);
XmsgMagicNumber me;
node.Kernel.ConvertPortToMagic(port, out me);
node.Names.RegisterConnectionPort("*MYSERVICE", me, 20, true);
while (!node.IsClosed)
{
    XmsgReceiveResult got = node.Kernel.Receive(port, XmsgWaitOptions.None);
    if (!got.Received) { Thread.Sleep(10); continue; }
    // read it, answer with node.Kernel.Send(...)
}
```

## Behaviour worth knowing

- **Calls block until the node answers.** XMSG calls are synchronous on a SINTRAN machine, and so are these. A call
  that needs the node waits at most `CallTimeout` (10 seconds). A timeout comes back as an error status, never as
  success.
- **Message buffers stay in the plug-in.** Reserving, writing, reading and releasing are done by a real
  `XmsgKernel` inside the plug-in. Only opening and closing ports, sending, and what arrives cross the stream.
- **Calls the contract does not carry throw `NotSupportedException`.** Examples: general status, friend systems,
  privileges, returning a message, listing names. Nothing is answered with a made-up value.
- **When the stream ends the node releases everything.** Reconnecting means a new connection and a new server
  object.

- **A token, when RetroServer has one.** Pass it to `ConnectAsync`; a wrong token is refused with XEPVR (-24).
- **Log lines go to RetroServer.** `PluginConnection.Log(...)`, or `PluginLoggerProvider` for `ILogger`. Lines below
  the level RetroServer asked for are dropped in the program. See [logging](https://retrocorelabs.github.io/RetroIO/xmsg/logging.html).
- **Check `NodeFeatures` before using a newer request.** See [versioning](https://retrocorelabs.github.io/RetroIO/xmsg/versioning.html).

## Prerequisites

| Requirement | Needed for | Notes |
|---|---|---|
| A node running `RetroIO.Protocols.Xmsg.Plugins` | Everything | RetroServer with its XMSG node switched on (`xmsgnode-config.json`) |

## Related

- `RetroIO.Protocols.Xmsg.Plugins`: the node's side.
- `RetroIO.Protocols.Xmsg.Plugins.Contracts`: the `.proto` file, for plug-ins in other languages.
