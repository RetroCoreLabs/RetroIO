# RetroIO.Protocols.Zosmf

A client for the z/OSMF REST routes for data sets and JES jobs, written against mvsMF, the
z/OSMF-style CGI that runs inside HTTPD on MVS 3.8J ([mvslovers/mvsmf](https://github.com/mvslovers/mvsmf)). The same
routes exist on IBM z/OSMF.

| Type | What it does |
|---|---|
| `ZosmfClient` | Login (Basic, then the `LtpaToken2` cookie), logout, server info, data set and member lists with paging, read and write as text or binary, create, delete, job list, submit, status, wait for output, spool files, cancel and purge. |
| `ZosmfClient.DiscoverAsync` | Asks an address, with no login and a time limit, whether mvsMF or z/OSMF is there. A 401 with a Basic challenge counts as "there". |
| `ZosmfClient.SplitRecords` | Cuts a binary read into records of the data set's record length. |
| `ZosmfException` | Every failed request. `Message` is a plain sentence for a user; `Kind`, `StatusCode`, `Rc`, `Category`, `Reason` and `ServerMessage` carry the server's own numbers. |

Plain `HttpClient` and `System.Text.Json`, no other packages.

## Install

```powershell
dotnet add package RetroIO.Protocols.Zosmf --prerelease
```

The package is on nuget.org as a pre-release version.

## Where the rules come from

What the server answers was measured against the container `ghcr.io/mvslovers/tk5` (mvsMF
1.3.0). The measurements are in the RetroTerm repository,
[`docs/spec/IBM3270/MVSMF.md`](https://github.com/RetroCoreLabs/RetroTerm/blob/main/docs/spec/IBM3270/MVSMF.md). Where a
rule comes from mvsMF's own documentation and not from a measurement, the code comment says so.

## Not included

- Unix file routes (`/zosmf/restfiles/fs`), console routes, ETag conditional writes.
- Text other than ASCII: refused with an `ArgumentException`, because how the server translates
  it was not measured.
- Cancel works only on mvsMF 1.4.0 and later; mvsMF 1.3.0 answers 404 "Not Found" (measured).

## Tests

The [tests](https://github.com/RetroCoreLabs/RetroIO/tree/main/src/RetroIO.Protocols.Zosmf/tests) are unit tests against a fake HTTP
handler built from the measured answers, and live tests in the category `MvsMf` that start the
container themselves and need Docker.
