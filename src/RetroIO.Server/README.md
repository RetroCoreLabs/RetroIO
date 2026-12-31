# RetroIO.Server

## What it is

The **composition root** for RetroServer. Two types: `RetroServerComposition`, the single place a server is
assembled, and `RetroServerOptions`, what the host asks for.

## Install

```powershell
dotnet add package RetroIO.Server --prerelease
```

The package is on nuget.org as a pre-release version.

## Why you need it

A RetroIO server is a dozen parts — storage, a VFS, identity, security, a firewall, one or more protocol
servers, the management API — and the order and lifetime of their registrations matter. Left to each host to do,
that wiring diverges, and then two hosts of the same server behave differently for reasons nobody can find.

"**The single composition point**" is how the code describes it, and that is the value: one file to read to know
what a server *is*, and one place a mistake can be.

It is deliberately tiny. Composition is not behaviour — the work is in the packages being composed. A large
composition root is a sign that logic has leaked into the wiring.

## What you can use it for

- Standing up a complete RetroServer with one call.
- Asking for only the parts you want, through `RetroServerOptions`.
- Reading one short file to find out what a server consists of.

## Prerequisites

| Requirement | Needed for | Notes |
|---|---|---|
| .NET 10 or .NET 11 | Everything | |
| The packages being composed | Whatever you enable | Storage, identity, security, the protocol servers |
| A host | Running it | `RetroIO.Server.Hosting`, or your own |

## What it composes

```mermaid
flowchart TB
    HOST["A host: RetroServer.Service,<br/>or your own"]
    OPT["RetroServerOptions<br/>what the host wants"]
    COMP["RetroServerComposition<br/>the single composition point"]

    STORE["Storage: Core, Local, Ndfs,<br/>Providers, the VFS"]
    IDENT["Identity: RetroIDP"]
    SEC["Security + Firewall"]
    PROTO["Protocol servers:<br/>TNFS, Econet, DriveWire"]
    MGMT["Management API + hub"]

    HOST --> OPT --> COMP
    COMP --> STORE
    COMP --> IDENT
    COMP --> SEC
    COMP --> PROTO
    COMP --> MGMT

    classDef app  fill:#2196F3,stroke:#1565C0,stroke-width:2px,color:#fff
    classDef q    fill:#FFA726,stroke:#F57C00,stroke-width:2px,color:#000
    classDef core fill:#009688,stroke:#00695C,stroke-width:2px,color:#fff
    classDef ok   fill:#4CAF50,stroke:#2E7D32,stroke-width:2px,color:#fff

    class HOST app
    class OPT q
    class COMP core
    class STORE,IDENT,SEC,PROTO,MGMT ok
```

## Contents

| Type | Role |
|---|---|
| `RetroServerComposition` | The single composition point for RetroServer |
| `RetroServerOptions` | What a host wants from `AddRetroServer` |

## Related

- [`RetroIO.Server.Core`](https://retrocorelabs.github.io/RetroIO/RetroIO.Server.Core/README.html) — the filesystem backend abstraction and the
  protocol helpers.
- [`RetroIO.Server.Hosting`](https://retrocorelabs.github.io/RetroIO/RetroIO.Server.Hosting/README.html) — configuration loading, bootstrap and
  hosting extensions.
- `RetroServer.Service` in the RetroServer repo — the app that hosts all of this.
