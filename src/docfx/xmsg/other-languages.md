# Programs in any language

An XMSG program talks to RetroServer over **gRPC (HTTP/2) with protobuf messages**, on one TCP port. Nothing
on that connection is specific to C#: any language with a gRPC library can be an XMSG server or client, with no
RetroIO code at all. This page says where the contract is, how to make code from it, and how to check the result.

## What crosses the connection

```mermaid
flowchart LR
    subgraph RS["RetroServer (an XMSG machine)"]
        NODE["XMSG node<br/>ports, names, frames"]
        HOST["program port<br/>127.0.0.1:5011<br/>gRPC + protobuf"]
        NODE --- HOST
    end
    ND["SINTRAN machines<br/>(hub, HDLC lines)"] <--> NODE
    CS["C# program<br/>(RetroIO's client library)"] <--> HOST
    PY["Python program"] <--> HOST
    GO["Go, Java, C++, Rust ...<br/>(code made from the .proto)"] <--> HOST
```

- **One call**, `XmsgPluginHost.Connect`, with a stream each way, open for the program's whole life.
- The program sends requests (`Hello` first, then `OpenPort`, `RegisterName`, `Send`, `SendLetter` ...), each with
  an id it picks; RetroServer answers each with a `Result` carrying the same id.
- Every message that lands on one of the program's ports comes as an `Arrived` event on the same stream.
- Closing the stream releases everything the program held: ports and names.

Field by field, with every number: the [protocol reference](protocol-reference.md).

## Where the contract is

| Where | What |
|---|---|
| `src/RetroIO.Protocols.Xmsg.Plugins.Contracts/src/xmsg_plugin.proto` in the RetroIO repository | **The one definition.** Every language's code is made from this file |
| The `RetroIO.Protocols.Xmsg.Plugins.Contracts` NuGet package, folder `proto/` | The same file, shipped with each package version, so a program can take the file that matches the RetroServer it runs against |

Package `retroio.xmsg.plugin.v1`, protocol revision 1. How the file may change without breaking programs:
[versioning](versioning.md).

## Making the code ("the SDK") for a language

Each language's protobuf compiler reads the `.proto` file and writes the message classes and the client stub for
`Connect`. That generated code is the whole SDK; nothing else is needed to talk to RetroServer. Run the commands
from a folder of your own, with `PROTO` set to the folder holding `xmsg_plugin.proto`.

**Python** (run and checked on 2026-12-09: grpcio 1.86.0 on Windows; see "Checked" below):

```
python -m pip install grpcio grpcio-tools
python -m grpc_tools.protoc -I PROTO --python_out=. --grpc_python_out=. xmsg_plugin.proto
```

This writes `xmsg_plugin_pb2.py` (the messages) and `xmsg_plugin_pb2_grpc.py` (`XmsgPluginHostStub`).

The commands for the other languages below are each language's standard gRPC tooling. **They have not been run
against this file here** (the tools are not installed on the machine this page was written on); if one fails,
the protocol reference still holds, and the fix belongs in this page.

**Go** (needs `protoc`, `protoc-gen-go` and `protoc-gen-go-grpc`; a Go package path has to be given, because the
file sets only the C# namespace):

```
go install google.golang.org/protobuf/cmd/protoc-gen-go@latest
go install google.golang.org/grpc/cmd/protoc-gen-go-grpc@latest
protoc -I PROTO --go_out=. --go-grpc_out=. \
  --go_opt=Mxmsg_plugin.proto=example.com/xmsgplugin \
  --go-grpc_opt=Mxmsg_plugin.proto=example.com/xmsgplugin \
  xmsg_plugin.proto
```

**Java** (the gRPC Java code generator plugin, `protoc-gen-grpc-java`, downloaded from Maven Central; or the
protobuf plugin for Gradle or Maven, which runs the same steps in a build):

```
protoc -I PROTO --java_out=src/main/java \
  --plugin=protoc-gen-grpc-java=PATH/TO/protoc-gen-grpc-java \
  --grpc-java_out=src/main/java xmsg_plugin.proto
```

**C++** (gRPC's own C++ library and its `grpc_cpp_plugin`):

```
protoc -I PROTO --cpp_out=. --grpc_out=. \
  --plugin=protoc-gen-grpc=$(which grpc_cpp_plugin) xmsg_plugin.proto
```

**C.** gRPC has **no official C library**. Use the C++ code behind a small C interface of your own, or a
third-party C gRPC library at your own risk.

**Node.js** (no generated files needed: `@grpc/proto-loader` reads the `.proto` file when the program starts):

```
npm install @grpc/grpc-js @grpc/proto-loader
```

**Rust** (`tonic-build` in a `build.rs`, which runs the compiler at build time), **C#** (RetroIO's own
`RetroIO.Protocols.Xmsg.Plugins.Client` package, already generated and wrapped), and the other languages gRPC
supports work the same way: point the tool at the file.

## Writing the program

Every language does the same few things (the C# client library, `RetroIO.Protocols.Xmsg.Plugins.Client`, is a
complete example):

1. Open a gRPC channel to `ProgramBindAddress:ProgramPort` (default `127.0.0.1:5011`), plain HTTP/2 without TLS.
2. Call `Connect`. Start a reader for the `HostEvent` stream on its own thread: answers and arrivals come mixed.
3. Send `Hello` first, with `protocol_revision = PROTOCOL_REVISION_CURRENT` and the token if RetroServer has one.
   Status 1 is accepted; -24 (XEPVR) is a wrong token.
4. Keep a table of waiting requests by id; complete each when its `Result` arrives.
5. A server: `OpenPort` (the answer's value is the port's magic number), then `RegisterName` with that magic, then
   answer each `Arrived` with a `Send` to its `from_magic`. A client: `OpenPort`, then `SendLetter` to the
   server's name, then talk port to port with the `from_magic` of the answer.
6. A letter arrives with its XROUT header in front: the data starts at 4 + the 16-bit length in bytes 2 and 3
   ([letters](protocol-reference.md#letters)). A message sent port to port is the data alone.

## A complete example: XPING in Python

[`examples/python/xping.py`](examples/python/xping.py) is a whole XMSG client in about 140 lines, using only the
code generated above. It pings the echo server, the C# program `xmsg-echo` in RetroIO's `tools` folder, which
claims the name `XECHO` and answers `PING n` with `PONG n`:

```
xmsg-echo echo                      (in one window: the server, on RetroServer's node)
python xping.py 127.0.0.1:5011      (in another, from the folder with the generated modules)
```

What it prints, the same lines as the C# and PLANC XPING:

```
XPING 1 SENT
XPING 1 GOT PONG 1
XPING 2 SENT
XPING 2 GOT PONG 2
XPING 3 SENT
XPING 3 GOT PONG 3
XPING DONE
```

### Checked

On 2026-12-09 the generated Python code and `xping.py` ran against RetroServer's real node service (the
`XmsgNodeService` the server runs, its program port on a TCP port of this computer), with the C# XECHO connected
to the same node as a second program: the three pings were answered `PONG 1` to `PONG 3`, exit code 0. That check
was a one-off and is not in the test suite, because the build machines have no Python gRPC. What the test suite
does run every build is the same exchange between the C# XECHO and XPING over the TCP program port
(`XmsgEchoProgramTests` in `RetroIO.Protocols.Xmsg.Plugins/tests`).
