# xmsg-sync

Copies files to and from a SINTRAN machine through RetroServer's XMSG node. It is a program on the node's
program port (gRPC), like chat; it never owns a link. It does the work of xmsgrunner's `--sync`, `--push`,
`--pull` and `--append-batch`. xmsgrunner was part of the RetroXmsg repository, which was archived on
2026-12-11; RetroServer's XMSG node and this program are what is used now.

## Commands

```
xmsg-sync sync  [--folder DIR | --root DIR] [--pull-folder DIR]
xmsg-sync push  FILE [--as NAME:TYPE] [--replace]
xmsg-sync pull  NAME:TYPE [--to FILE]
xmsg-sync batch INPUT:TYPE [--out OUTPUT:TYPE]
```

Options for every command:

| Option | What it sets |
|---|---|
| `--config FILE` | The settings file. Without it: `xmsg-sync.json` next to the program |
| `--server ADDRESS` | The node's program port (`Server`) |
| `--pin THUMBPRINT` | The SHA-256 thumbprint the node's certificate must have (`Pin`) |
| `--login USER` | The RetroServer user to log in as (`User`) |
| `--machine NAME` | The SINTRAN machine, such as D100 (`Machine`) |
| `--user NAME` | The SINTRAN user (`SintranUser`) |
| `--state DIR` | Where sync keeps its ledger (`StateFolder`) |
| `--timeout SECONDS` | How long one transfer may take, 1 or more (`TimeoutSeconds`) |

Exit code 0 worked, 1 failed, 2 bad command line or settings file.

- **sync** watches a folder and copies each new or changed file to the SINTRAN user's directory, one transfer
  at a time. A file must stop changing for 3 s first. What was carried is kept in `xmsg-sync-ledger.state` in
  the state folder, so a restart does not send everything again. A file carried before is REPLACED, anything
  else is CREATED (the machine's directory is not listed). A failed transfer is tried again on the next pass,
  except a create refused with SINTRAN error 63 (too many files): that create is tried 3 more times, 5 s,
  then 10 s, then 20 s after each refusal, and each retry writes a line such as `[sync] ... refused with
  SINTRAN error 63 (...); retry 1 of 3 in 5 s.` When the third retry is refused too, a line starting
  `[sync] WARNING:` names the file, the error number and its name, and says it waits for a change; the file
  is then not sent again until it changes on this side or the sync restarts. These lines go to the
  program's console with all its other lines (there are no log levels; the warning is marked by the word
  WARNING). A create refused with 62 (the file is already there)
  is noted and the file is replaced on the next pass. With `--root` every subfolder is a user name.
  With `--pull-folder`, a file `NAME.req` holding one SINTRAN file name fetches that file as `NAME`; the
  `.req` becomes `.taken`, or `.failed` with the reason in it. Ctrl-C ends it. It also ends, with exit code 1,
  when the connection to the node ends.
- **push** sends one file. The name on the machine is the file's own name with the dot before the type made a
  colon, or `--as`. Without `--replace` it CREATES the file (the name goes quoted) and an existing file is
  refused with SINTRAN error 62.
- **pull** fetches one file. The local name is the SINTRAN name with the colon made a dot, or `--to`. It
  refuses to overwrite a local file that is already there.
- **batch** sends one APPEND-REMOTE-BATCH letter to `*XFTRA` and shows every answer, undecoded. Needs a node
  with the `letter-parameters` feature (program protocol revision 4). Never run against a real machine.

Every command first checks that the node has the `remote-letters` feature (it can send a letter to another
machine), and stops with exit code 1 when it does not.

## Settings

`xmsg-sync.json` next to the program, or `--config`. A missing file gives the defaults below. The command line
goes on top.

```json
{
  "Server": "https://server:5011",
  "Pin": "<64 hex digits RetroServer logs at start>",
  "User": "ronny",
  "Machine": "D100",
  "SintranUser": "SYSTEM",
  "SintranPasswords": { "SYSTEM": "" },
  "Folder": "sync-out",
  "PullFolder": "sync-in",
  "StateFolder": ""
}
```

| Key | What it is | Default |
|---|---|---|
| `Server` | The node's program port | `http://127.0.0.1:5011` |
| `Pin` | Certificate thumbprint; empty accepts only a certificate this computer trusts | empty |
| `Token` | The program token RetroServer is set up with | empty |
| `User`, `Password` | The RetroServer login; needed from another computer | empty |
| `Machine` | The SINTRAN machine as the node knows it | `D100` |
| `SintranUser` | The SINTRAN user whose directory files go to and come from | `SYSTEM` |
| `SintranPasswords` | SINTRAN password per user; a user missing here has none | none |
| `Folder` | The folder `sync` watches | none: `sync` needs one |
| `Root` | `true` makes `Folder` a folder of user folders (same as `--root`) | `false` |
| `PullFolder` | Where `sync` takes `.req` files | none |
| `StateFolder` | Where the ledger is kept | the settings file's folder |
| `QuietSeconds` | How long a file must stop changing before `sync` sends it | 3 |
| `ScanSeconds` | How often `sync` reads the folder | 5 |
| `TimeoutSeconds` | How long one transfer may take | 240 |

From another computer the node must have TLS on its program port and the program must log in as a
RetroServer user. **Passwords are never taken on the command line** (it shows in the process list): the
RetroServer password comes from `Password` in the file or the environment variable `XMSG_SYNC_PASSWORD`. No
password, token or SINTRAN password is ever written to the console. A SINTRAN password is plain text, an
already folded `0xNNNN`, or empty.

## How it talks to the file server

The same `*FA-SERVER` conversation as RetroIO's frame-level clients (`FaWriteDriver`, `FaReadDriver`): connect
letter retried every 5 s, 4 in all; 240 s per transfer unless `--timeout` says otherwise. Once the file server
has answered, the goodbye is always sent, also after a refusal or a give-up, because it is what gives the
connection seat back. Built on RetroIO's sans-IO sessions and codecs (`FaClientWriteSession`,
`FaClientReadSession`, `FaWriteRequests`, `FaReadRequests`).

NOT VERIFIED on a real machine: a program's messages leave the node with frame flags 0x82 and role 0x84
(Secure). A real ND sends FA messages that way; the old frame-level client sent requests as 0x96/0x00.

## Tests

`src/tools/RetroIO.Tools.XmsgSync.Tests`: two RetroIO nodes on one hub, the program on node A, node B's own file
server as the machine, including a run over TLS with login from a non-loopback address. One live test class,
`XmsgSyncLiveD100Tests`, runs a test only when `RETROIO_RUN_ON_D100` names it (port in
`RETROIO_D100_HDLC_PORT`, 10362 when not set). Known problems are in `src/BUGS.md`.
