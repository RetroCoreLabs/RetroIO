# DOC: test data copied from NDInsight

The tests of the XMSG packages measure the code against a written description of the SINTRAN XMSG
wire and against real captured traffic. Their finders walk up from the test binary until they find a
folder called `DOC`, so this folder holds the part of that data that is public.

The protocol registry (every field and bit of the wire, how well it is known, and the evidence) is
not here: it lives in `RetroIO.Protocols.Xmsg.Node/DOC/protocols`, and every test reads it from
there. An older second copy sat in this folder until 2026-12-12 and had drifted from it.

| Folder | What it is | Used by |
|---|---|---|
| `captures/FA-READ-WRITE-2026-08-04/` | Text dumps of file-server read, write and list traffic | `NdLinkCaptureConformanceTests` |

**These are copies.** The capture dumps came from the public NDInsight repository, folder
`SINTRAN/XMSG/DOC`. Do not edit them here.

The binary recordings that other XMSG tests read (`X25Emulator/pcap`) are **not** in this
repository, because they hold real terminal sessions. Those tests skip when the folder is missing and
`XMSG_PCAP_OPTIONAL=1` is set, and fail otherwise.
