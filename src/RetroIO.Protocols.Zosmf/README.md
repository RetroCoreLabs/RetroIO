# RetroIO.Protocols.Zosmf

A client for the z/OSMF REST routes for data sets and JES jobs, written against mvsMF, the
z/OSMF-style CGI that runs inside HTTPD on MVS 3.8J (`github.com/mvslovers/mvsmf`). The same
routes exist on IBM z/OSMF.

| Type | What it does |
|---|---|
| `ZosmfClient` | Login (Basic, then the `LtpaToken2` cookie), logout, server info, data set and member lists with paging, read and write as text or binary, create, delete, job list, submit, status, wait for output, spool files, cancel and purge. |
| `ZosmfClient.DiscoverAsync` | Asks an address, with no login and a time limit, whether mvsMF or z/OSMF is there. A 401 with a Basic challenge counts as "there". |
| `ZosmfClient.SplitRecords` | Cuts a binary read into records of the data set's record length. |
| `ZosmfException` | Every failed request. `Message` is a plain sentence for a user; `Kind`, `StatusCode`, `Rc`, `Category`, `Reason` and `ServerMessage` carry the server's own numbers. |

Plain `HttpClient` and `System.Text.Json`, no other packages.

## Where the rules come from

What the server answers was measured against the container `ghcr.io/mvslovers/tk5` (mvsMF
1.3.0). The measurements are in the RetroTerm repository, `docs/spec/IBM3270/MVSMF.md`. Where a
rule comes from mvsMF's own documentation and not from a measurement, the code comment says so.

## Not built

- Unix file routes (`/zosmf/restfiles/fs`), console routes, ETag conditional writes.
- Text other than ASCII: refused with an `ArgumentException`, because how the server translates
  it was not measured.
- Cancel works only on mvsMF 1.4.0 and later; mvsMF 1.3.0 answers 404 "Not Found" (measured).

## Tests

`tests/` holds unit tests against a fake HTTP handler built from the measured answers, and
live tests in the category `MvsMf` that start the container themselves. The live tests need
`%USERPROFILE%\.retroterm\mvsmf-tests.json` and Docker; see `MvsMfSettings.cs`.
