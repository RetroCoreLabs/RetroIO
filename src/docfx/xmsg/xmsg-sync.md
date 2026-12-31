# xmsg-sync: copying files to and from a SINTRAN machine

`xmsg-sync` (source in `src/tools/RetroIO.Tools.XmsgSync`) is a program on the node's program port. It talks to
the machine's own file server, `*FA-SERVER`, with letters and messages sent through the node, and never owns a
link. It watches a folder and copies each new or changed file to a SINTRAN user (sync), sends one file (push),
fetches one file (pull) and sends an append-batch request (batch).

| Command | What it does |
|---|---|
| `sync [--folder DIR \| --root DIR] [--pull-folder DIR]` | Watches a folder; copies each new or changed file to the SINTRAN user; remembers what was sent in `xmsg-sync-ledger.state`; fetches files asked for with `NAME.req` |
| `push FILE [--as NAME:TYPE] [--replace]` | Sends one file; creates it unless `--replace` (an existing file is then refused with SINTRAN error 62) |
| `pull NAME:TYPE [--to FILE]` | Fetches one file; never overwrites a local file |
| `batch INPUT:TYPE [--out OUTPUT:TYPE]` | Sends one APPEND-REMOTE-BATCH letter to `*XFTRA` and shows the answers. Needs the node feature `letter-parameters` |

Settings come from `xmsg-sync.json` and the command line: `Server`, `Pin`, `User`, `Password`, `Token`,
`Machine`, `SintranUser`, `SintranPasswords`, `Folder`, `Root`, `PullFolder`, `StateFolder`, `QuietSeconds`,
`ScanSeconds`, `TimeoutSeconds`.

## From another computer

Turn on TLS for RetroServer's program port, copy the certificate thumbprint RetroServer logs at start into
`Pin`, and give a RetroServer user in `User`. The password goes in the settings file or in the environment
variable `XMSG_SYNC_PASSWORD`, never on the command line. The program prints no password.

## What is and is not proved

- Proved by tests: push, pull, a missing file, an unknown machine, the folder sync and its ledger, and a push over
  TLS with login from a non-loopback address, all against RetroIO's own file server on a second node.
- NOT VERIFIED against a real SINTRAN. A run against a private D100 copy got the connect letter
  returned by D100's XROUT with XRUNN: `*FA-SERVER` was not registered on the freshly booted copy, so no
  transfer was tried.
- The batch letter is byte for byte RetroIO's captured-shape letter, but has never been sent to a machine.
