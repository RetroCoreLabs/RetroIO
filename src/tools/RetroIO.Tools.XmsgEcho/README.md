# xmsg-echo

The smallest XMSG server and client, run as programs plugged into RetroServer's XMSG node over its program port
(gRPC with protobuf, `xmsg_plugin.proto`). Use it to check that a node is up and that programs can reach it,
and as a complete example of an XMSG program.

- **`xmsg-echo echo`** is XECHO: it claims the name `XECHO` and answers every message. `PING ...` is answered
  with the 4 bytes replaced by `PONG`, the rest kept; `STOP` is answered `STOPPED` and the server ends; anything
  else comes back with `ERR ` in front.
- **`xmsg-echo ping`** is XPING: it sends `PING 1`, `PING 2`, `PING 3` to XECHO, the first as a letter to the
  name and the rest straight to the server's magic number, and checks each answer.

The spec is the one the PLANC XECHO and XPING in the ndchat repository follow (`src/tests/README.md` there), so a
run on RetroServer can be compared line for line with one on a SINTRAN machine.

## Run

RetroServer must have its XMSG node on (`xmsgnode-config.json`, `Enabled: true`). Then, in two windows:

```
xmsg-echo echo
xmsg-echo ping
```

```
XECHO READY                      XPING 1 SENT
XECHO GOT PING 1                 XPING 1 GOT PONG 1
XECHO GOT PING 2                 XPING 2 SENT
XECHO GOT PING 3                 XPING 2 GOT PONG 2
                                 XPING 3 SENT
                                 XPING 3 GOT PONG 3
                                 XPING DONE
```

| Option | What it does | Default |
|---|---|---|
| `--name NAME` | The server's name | `XECHO` |
| `--count N` | How many pings (`ping` only) | 3 |
| `--config FILE` | The settings file | `xmsg-echo.json` next to the program |

The settings file holds where the node is and the token, never the command line (a token there shows in the
process list):

```json
{ "Node": "http://127.0.0.1:5011", "Token": "" }
```

Exit code 0 when everything was answered, 1 on an XMSG error or a wrong or missing answer, 2 for a wrong command
line. An error prints `XECHO ERROR function status` or `XPING ERROR ...`, the status in octal as SINTRAN writes it.

## Tests

`XmsgEchoProgramTests` in `RetroIO.Protocols.Xmsg.Plugins/tests`:
- the answer rules;
- XECHO and XPING as two programs on a running node, over its program port on TCP, then STOP;
- a letter from a task on another machine reaching XECHO off the wire, with the PONG leaving the node as a frame.

## The same client in other languages

`docfx/xmsg/examples/python/xping.py` is XPING in Python, using only the code Python's gRPC tools make from the
`.proto` file. How to make that code for Go, Java, C++ and others: `docfx/xmsg/other-languages.md`.
