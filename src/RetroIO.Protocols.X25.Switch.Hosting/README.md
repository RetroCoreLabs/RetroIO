# RetroIO.Protocols.X25.Switch.Hosting

## What it is

A whole running X.25 switch, started from one configuration. `X25SwitchRunner.Start` makes every
port the configuration lists, joins them to the call routing, opens the call record file, and starts
the two management surfaces:

- the **telnet management console** (`mgmt_port`), and the management calls over X.25 (`mgmt_addr`),
  run by `ManagementHost`;
- the **monitoring stream** (`monitor_port`), which sends every packet, the port counters and the
  switch's neighbours to viewers, run by `MonitorHost`. `MonitorLoggerProvider` sends the switch's log
  lines down the same stream.

`Stop` closes them all again.

## Install

```powershell
dotnet add package RetroIO.Protocols.X25.Switch.Hosting --prerelease
```

The package is on nuget.org as a pre-release version.

## Why you need it

RetroServer runs an X.25 switch through this package. The start-up, `ManagementHost`, `MonitorHost`
and `MonitorLoggerProvider` do what the
[`x25switch`](https://github.com/RetroCoreLabs/RetroX25/blob/main/src/RetroX25.Switch/README.md)
packet switch program in the RetroX25 repository does when it starts.

A port that cannot start stops the whole switch with a message naming the port. A switch with a dead
port still answers its console and looks alive while every call routed to that port goes nowhere.

## What you can use it for

- Running a switch inside another program (RetroServer does this; see its `X25Switch:` settings).
- Starting a switch in a test from a configuration written in the test.

## How to use it

```csharp
SwitchConfig config = SwitchConfigLoader.LoadFile("switch.conf");
using X25SwitchRunner runner = X25SwitchRunner.Start(config, logger, logForwarder: null, listenAddress: "127.0.0.1");
// ... the switch runs until Stop or Dispose.
```

`listenAddress` is where the telnet console and the monitoring stream listen. The X.25 ports listen
where the configuration says. A runner starts once; to run the switch again, start a new runner.
