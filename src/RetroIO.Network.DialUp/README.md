# RetroIO.Network.DialUp

The answering side of a dial-up internet call. A caller's bytes come in from a modem line (an
emulated Hayes modem, or a TCP connection to a server); the session gives an optional text login,
then carries the caller's IP packets over SLIP (RFC 1055). It is pluggable in two places:

- **The login check** (`DialUpSettings.LoginCheck`): `null` takes any name, as an emulator's
  built-in ISP does; a server checks its own users. Three wrong logins hang up. A slow check
  (a password hash) goes in `DialUpSettings.LoginStart` instead: it answers through a
  `DialUpLoginAnswer` later, from any thread, and the session acts on it in its next `Poll`.
- **The packet side** (`IDialUpPacketSide`), started only after a good login:
  - `NatDialUpSide`: a NAT of its own (`RetroIO.Network.Nat`), for one modem in an emulator.
  - `RouterDialUpSide`: a link on a shared `IpRouter` (`RetroIO.Network.Router`), so many callers
    share one subnet and one NAT behind it. A user can have a fixed address through
    `DialUpAddressLookup`; otherwise the router's pool gives one, and a full pool hangs up with
    "No line free".

## Install

```powershell
dotnet add package RetroIO.Network.DialUp --prerelease
```

The package is on nuget.org as a pre-release version.

## Use

```csharp
SlipDialUpSession session = new SlipDialUpSession(
    new DialUpSettings { LoginCheck = (name, password) => users.Check(name, password) },
    new RouterDialUpSide(router, nameServer: Ipv4.Parse("10.42.0.3")));
session.OnEnded += reason => line.HangUp();
session.Answer();
// then, on one thread: session.TryTakeFromCaller(b) for each byte from the line,
// session.TryGiveToCaller(out b) for each byte to it, and session.Poll() regularly.
```

See the [RetroIO.Network.Nat README](https://retrocorelabs.github.io/RetroIO/RetroIO.Network.Nat/README.html)
for joining the router to a NAT.

## Not included

- PPP, with its PAP and CHAP logins. The package carries SLIP only.
