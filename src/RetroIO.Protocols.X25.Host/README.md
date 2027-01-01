# RetroIO.Protocols.X25.Host

Fake X.25 machines, of two kinds. Both implement `IHostMachine`, so one program can run either kind:

- **`DescribedHost`** runs a host folder: a `host.ini` and text files that say what to print and which typed
  words lead where (a banner, a login, a command line or menus, a fake file tree, `who`, `send`, `wall`, chat
  rooms). Nothing in the folder runs. `HostDescription.Load(folder, hostname, address)` reads and checks the
  folder; every mistake stops it with the file, the line and the name. The format is described in
  [x25host-format.md](https://github.com/RetroCoreLabs/RetroX25/blob/main/src/docs/x25host-format.md) in the RetroX25 repository. To hide a password the host has to tell the caller's
  PAD to stop echoing (an X.29 Set), so its output must also implement `IHostPadControl`.
- **`ScriptedHost`** runs a JavaScript program, described below.

`Admit(callUserData)` is asked before a call is accepted. A `DescribedHost` refuses a call when it already has
`sessions` calls, or (with `pad_calls_only`) when the call user data does not start with the X.29 protocol
identifier 01 00 00 00. A `ScriptedHost` takes every call.

## Install

```powershell
dotnet add package RetroIO.Protocols.X25.Host --prerelease
```

The package is on nuget.org as a pre-release version.

## Scripted hosts

A `ScriptedHost` runs one JavaScript program per fake machine: the program gets an event
for each call (`onConnect`, `onInput`, `onDisconnect`) and keeps whatever it needs in its own variables, so every
caller on the same machine shares it. That is enough for a chat, `WHO`, `WALL` and messages between users.

The host has no I/O, clock or threads. Its caller feeds it calls, input and the time, and gets sends, clears
and log lines back through `IHostOutput`. The X.25 side is the caller's job, which is how `AltosChatEngine` is
fed as well.

## The script's view

| Name | What it is |
|---|---|
| `onStart()` | Runs once when the machine starts |
| `onConnect(s)` | A call arrived; `s` is its session |
| `onInput(s, text)` | Bytes from the caller, one character per byte, exactly as they came |
| `onDisconnect(s)` | The caller's call is gone (sends to `s` are dropped) |
| `s.id`, `s.login`, `s.calling`, `s.connectedAt` | The call |
| `s.send(text)` | Sends text; `\n` becomes the line end |
| `s.clear()` | Clears the call |
| `s.pending()` | Bytes sent and not yet delivered |
| `s.isOpen()` | Whether the call is still there |
| `machine.settings` | The machine's settings, every value a string |
| `machine.log(text)` | A log line |
| `machine.now()` | `{year, month, day, hour, minute, second, millisecond, weekday, ticks}`, the clock the host was given |
| `machine.after(ms, fn)` | Run `fn` at the first tick `ms` from now; returns an id for `machine.cancel(id)` |
| `machine.wireLength(text)` | The bytes `text` takes on the wire |
| `machine.session(id)`, `machine.sessions()` | One open session, or all of them in the order they came |
| `machine.broadcast(text, exceptId)` | A message to every open session but one |
| `s.user` | The name `machine.send` looks for; starts as `s.login`, the script sets it after its own login |
| `s.onMessage = fn` | `fn(text, from)` gets the messages for `s` (from `machine.send`, `broadcast` and rooms); without it the text is sent to the caller as it is |
| `machine.send(user, text, from)` | A message to every session of that user (any case); `false` when there is none |
| `machine.room(name)` | A room (made on first use, at most 64): `join(s)`, `leave(s)`, `say(text, from)` to every member but `from`, `members()`, `name`; `room.onMessage = fn(member, text, from)` takes each member's message instead |
| `machine.store` | Strings shared by this machine's sessions, at most 64 K characters of keys and values: `get(key)`, `set(key, value)` (`false` when full), `remove(key)`, `keys()`; gone when the machine stops |

A session leaves every room when its call ends. A failing `onMessage` clears that session's call alone, as any
other failing event does.

## Safety

The script runs in Jint with CLR access off, so it cannot reach a .NET type, a file, a socket or a process. It
can only use the functions in the table. Every call into the script runs under limits on memory, time,
statements and recursion (`ScriptedHostSettings`).

What happens when a script fails:

- **It does not load:** the constructor throws, so the machine does not start.
- **It fails while serving a call:** that call is cleared and the failure is logged.
- **It fails in `onStart` or in a timer:** the failure is logged.

## Example

[`scripts/altos-chat.js`](https://github.com/RetroCoreLabs/RetroIO/blob/main/src/RetroIO.Protocols.X25.Host/scripts/altos-chat.js) is the Altos CHAT 3.1 conference written against this API only. A test runs it and the
C# `AltosChatEngine` side by side and checks they produce the same bytes, clears and log lines. Its settings are
`MaxUsers`, `OutputLimitBytes`, `StartingNickname`, `WaitPauseMs` and `SiteLine`; the last is not in the original:
one line sent before the 1987 welcome text to say which chat answered (for example `Altos Chat System, Hamburg`
for a second chat beside the Munich one). The welcome text itself is never changed.

## Licence

MIT. The Altos chat follows Altos CHAT 3.1 by Hans Korneder, to whom all credit for it goes. See `THIRD-PARTY-NOTICES.txt` in the package.
