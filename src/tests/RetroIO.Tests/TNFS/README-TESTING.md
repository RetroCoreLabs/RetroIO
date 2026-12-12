# TNFS tests: what runs where

Server addresses, ports and folders for the TNFS tests are in `TnfsTestConfig.cs`. Checked against the test
files on 2026-12-12.

## 1. Tests that need a TNFS server you start yourself

These are `[Explicit]`: a normal `dotnet test` skips them, and they run only when named. They carry the
categories `Manual` (and, except `TnfsFileReadManualTest`, `ExternalTNFSD`).

| File | Needs |
|---|---|
| `TnfsClientIntegrationTests.cs` | the C `tnfsd` with TCP, at `TnfsTestConfig` address and port 16384 |
| `TnfsDirectoryTests.cs` | a TNFS server with a `/test` folder (layout below) |
| `TnfsTcpProtocolTests.cs` | the C `tnfsd` with TCP on 16384 |
| `TnfsServerTests.cs` | a TNFS server on `localhost:16385` (its own port, in the file) |
| `TnfsFileReadManualTest.cs` | a server to read from; see the file |

The server address comes from the environment variable `RETROFS_TNFS_SERVER`, and is `127.0.0.1` when it is not
set. It is never written into the code, because it differs from machine to machine.

```bash
# On the server machine:
tnfsd /tmp/tnfs --port 16384 --tcp

# The files the tests expect there (TnfsTestConfig.REMOTE_SERVER_ROOT = /tmp/tnfs):
/tmp/tnfs/test/file1.txt
/tmp/tnfs/test/file2.txt
/tmp/tnfs/test/subdir/nested.txt
/tmp/tnfs/writable/          (a folder the tests may write to)
```

```powershell
$env:RETROFS_TNFS_SERVER = "<address of the tnfsd machine>"
dotnet test RetroIO.Tests -nodeReuse:false --filter "FullyQualifiedName~TnfsClientIntegrationTests"
```

## 2. Tests that start their own .NET TNFS server

No setup. They run in the normal suite (categories `Integration` and `RealNetwork`: they open real UDP and
TCP ports on the loopback address).

| File | Port | Folder |
|---|---|---|
| `TnfsIntegrationTests.cs` | UDP 16666 | `TnfsTestConfig.AUTOMATED_TEST_ROOT`, `/tmp/tnfs-integration-test` |
| `TnfsTcpIntegrationTests.cs` | TCP 16667 | `tnfs_tcp_test` in the system temp folder |
| `TnfsConcurrentTransportTests.cs` | UDP and TCP together, from 16666 | `tnfs_concurrent_test` in the system temp folder |
| `TnfsClientTcpIntegrationTests.cs` | TCP 16668 | see the file |

The folders are made and removed by the tests. `/tmp/tnfs-integration-test` is a fixed path; on Windows it
lands in `\tmp` on the current drive.

## 3. Tests with no network

`TnfsInMemoryTransportTests.cs` (categories `Unit`, `Mock`), `TnfsDirectoryMockTests.cs`, and the rest of
the folder (headers, constants, sessions, login rules, statistics). `MOCK_FILESYSTEM_GUIDE.md` explains the
in-memory file system they use.

## 4. Others

- `TnfsLoadTests.cs` - `[Explicit]`, a load test of up to about a minute, and a memory measurement.
- `TnfsServerIntegrationTests.cs` - `[Explicit]`, starts `RetroServer.Service`, which has been in the
  RetroServer repository since 2026-09; run it by hand with that server built.

## Ports

| Port | Used by |
|---|---|
| 16384 | the C `tnfsd` you start (section 1) |
| 16385 | `TnfsServerTests` |
| 16666 | UDP tests with their own server |
| 16667, 16668 | TCP tests with their own server |
