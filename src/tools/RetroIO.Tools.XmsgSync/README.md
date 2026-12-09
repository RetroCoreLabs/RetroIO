# xmsg-sync

Copies files to and from a SINTRAN machine through RetroServer's XMSG node. It is a program on the node's
program port (gRPC), like chat; it never owns a link. It replaces xmsgrunner's `--sync`, `--push`, `--pull` and
`--append-batch` (RetroXmsg).

## Commands

```
xmsg-sync sync  [--folder DIR | --root DIR] [--pull-folder DIR]
xmsg-sync push  FILE [--as NAME:TYPE] [--replace]
xmsg-sync pull  NAME:TYPE [--to FILE]
xmsg-sync batch INPUT:TYPE [--out OUTPUT:TYPE]
```

Options for every command: `--config FILE`, `--server ADDRESS`, `--pin THUMBPRINT`, `--login USER`,
`--machine NAME`, `--user NAME`, `--state DIR`, `--timeout SECONDS`. Exit code 0 worked, 1 failed, 2 bad
command line or settings file.

- **sync** watches a folder and copies each new or changed file to the SINTRAN user's directory, one transfer
  at a time. A file must stop changing for 3 s first. What was carried is kept in `xmsg-sync-ledger.state` in
  the state folder, so a restart does not send everything again. A file carried before is REPLACED, anything
  else is CREATED (the machine's directory is not listed). With `--root` every subfolder is a user name.
  With `--pull-folder`, a file `NAME.req` holding one SINTRAN file name fetches that file as `NAME`; the
  `.req` becomes `.taken`, or `.failed` with the reason in it. Ctrl-C ends it.
- **push** sends one file. The name on the machine is the file's own name with the dot before the type made a
  colon, or `--as`. Without `--replace` it CREATES the file (the name goes quoted) and an existing file is
  refused with SINTRAN error 62.
- **pull** fetches one file. It refuses to overwrite a local file that is already there.
- **batch** sends one APPEND-REMOTE-BATCH letter to `*XFTRA` and shows every answer, undecoded. Needs a node
  with the `letter-parameters` feature (program protocol revision 4). Never run against a real machine.

## Settings

`xmsg-sync.json` next to the program, or `--config`. The command line goes on top.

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

From another computer the node must have TLS on its program port and the program must log in as a
RetroServer user. **Passwords are never taken on the command line** (it shows in the process list): the
RetroServer password comes from `Password` in the file or the environment variable `XMSG_SYNC_PASSWORD`. No
password, token or SINTRAN password is ever written to the console. A SINTRAN password is plain text, an
already folded `0xNNNN`, or empty.

## How it talks to the file server

The same `*FA-SERVER` conversation as RetroIO's frame-level clients (`FaWriteDriver`, `FaReadDriver`): connect
letter retried every 5 s, 4 in all; 240 s per transfer; the goodbye is always sent once connected, also after
a refusal or a give-up, because it is what gives the connection seat back. Built on RetroIO's sans-IO
sessions and codecs (`FaClientWriteSession`, `FaClientReadSession`, `FaWriteRequests`, `FaReadRequests`).

NOT VERIFIED on a real machine: a program's messages leave the node with frame flags 0x82 and role 0x84
(Secure). A real ND sends FA messages that way; the old frame-level client sent requests as 0x96/0x00.

## Tests

`src/tools/RetroIO.Tools.XmsgSync.Tests`: two RetroIO nodes on one hub, the program on node A, node B's own file
server as the machine, including a run over TLS with login from a non-loopback address. One live test,
`XmsgSyncLiveD100Tests`, runs only when `RETROIO_RUN_ON_D100` names it (port in `RETROIO_D100_HDLC_PORT`).
Known red tests are in `src/BUGS.md`.
