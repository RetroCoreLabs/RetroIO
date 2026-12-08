//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Xmsg.Node.Tad
{
    /// <summary>
    /// Word offsets and codes of the SINTRAN MTAD mailbox, the shared-memory block a telnet session uses.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A COSMOS TCP/IP telnet login does NOT reach SINTRAN through XMSG or a TADADM TAD. The TCP/IP card
    /// (the 68000 PIOC) and SINTRAN share memory: the card puts an entry in its "PIOC to ND-100" ring,
    /// SINTRAN sees a "PIOC-MTAD kick", walks the card's kick list and handles one MTAD mailbox per
    /// session (routines MTDMFUNC and PIOMMTAD). On connect SINTRAN takes a free MTAD datafield and marks
    /// it MTAD type 11 - the type MEASURED 2026-12-07 on telnet terminal 1029 (datafield field MTDFTYP =
    /// 000011, SINTRAN M, TCP/IP machine).
    /// </para>
    /// <para>
    /// READ 2026-12-07 from the SINTRAN source in NDInsight: SINTRAN/NPL-SOURCE/NPL/MP-P2-PIOC-DRIV.NPL
    /// (the kick ring) and MP-P2-TERM-DRIV.NPL (MTMBINI builds the mailbox, PIOMMTAD serves it); offset
    /// values from SINTRAN/NPL-SOURCE/s3vs-4.symb. Written up in NDInsight
    /// SINTRAN/Network/COSMOS-XMSG-VS-TCPIP-ON-ETHERNET.md, open item 10. Offsets are WORDS, values given
    /// in octal in the source.
    /// </para>
    /// <para>
    /// The two buffers are BYTE ring buffers (READ in MTG00 / MTP00): the read and write pointers are byte
    /// indices from the buffer start, wrap to 0 at the size word, and read = write means empty. Output
    /// characters are ANDed with 177 or 377 octal depending on the terminal's 8-bit setting.
    /// </para>
    /// <para>
    /// MEASURED 2026-12-07 on the TCP/IP machine (SINTRAN VSX/500 M), a live telnet session on terminal 1029:
    /// the output datafield's MTMBPH = 2141 octal (physical page), so @LOOK-AT PHYSICAL at 4302000 octal read
    /// the mailbox. Word 0 = 062267 (the input datafield), word 1 = 062302, request and answer 0, input buffer
    /// at word 40 octal, size 100 octal bytes, pointers 12/12; output buffer at word 100 octal, size 600 octal
    /// bytes, pointers 361/361; word 21 = 2005 octal = terminal 1029. The input buffer held
    /// 1B 1B 53 59 53 54 45 4D 0D 0D (ESC ESC SYSTEM CR CR), exactly what was typed: pointers are byte
    /// indices and bytes are packed high byte first. Word 4 (MBFLG) held 5 = bits 0 and 2 (8-bit line and remote connection, see Flags).
    /// </para>
    /// <para>
    /// READ 2026-12-07 in the TCP/IP card's own program (68000, TCP-SER-B0-D02, Ghidra): when a telnet
    /// client connects, TELNET_sock_1B7F0 builds a record and TELNET_sub_1C87C writes it into the
    /// mailbox (byte offsets on the card = 2 x word): request (word 2) = 1 (connect), flags (word 4) =
    /// 5 (a constant set by its only caller, 0x1b908), word 27 octal = 1, client address = words 30-31, client port = words 32-33 as one
    /// 32-bit value (so word 32 is 0); then it puts an entry in its kick ring to SINTRAN (ring at 0x7bc08,
    /// 512 entries). The card sets up the shared memory itself (TELNET_sub_1C6E2): a 0x800-byte kick-ring
    /// area, then 48 mailboxes of 0x200 bytes (400 octal words) each - the spacing measured between two
    /// live sessions. Words 23 and 24 (5 and 2 when measured) are written neither there nor by SINTRAN's
    /// MTMBINI. They are MBPID and MBEVE (SINTRAN's MTKPIOC reads them to kick the card back, see
    /// <see cref="PiocProcessId"/>); the card's kick routine 0x1c4ce writes them on every kick.
    /// </para>
    /// <para>
    /// MEASURED again 2026-12-07 with two sessions at once (terminals 1028 and 1029): both mailboxes sit in
    /// the same physical page, 400 octal words apart, with the same buffer layout and sizes. Words 30 and 31
    /// are the client's IP address and word 33 its TCP port (see <see cref="ClientPort"/>). Words 23, 24
    /// and 27 held 5, 2 and 1 in every session; their meanings are NOT known.
    /// </para>
    /// <para>
    /// NOT known yet: whether other machines use the same buffer sizes, the run-time values of the buffer start and size (SINTRAN variables), which of
    /// <see cref="Request"/> and <see cref="Response"/> carries the answer code, what the words cleared
    /// with <see cref="SessionIdBlock"/> hold, and which SINTRAN version the source is (the K03 symbol
    /// table does not list these names). No code in RetroIO uses this layout yet.
    /// </para>
    /// </remarks>
    public static class MtadMailbox
    {
        /// <summary>
        /// MBIDF (0): the input datafield address; 0 means no MTAD is connected.
        /// </summary>
        public const int InputDatafield = 0;

        /// <summary>
        /// MBODF (1): the output datafield address.
        /// </summary>
        public const int OutputDatafield = 1;

        /// <summary>
        /// MBREQ (2): the request word the card writes; see <see cref="RequestConnect"/> and
        /// <see cref="RequestDisconnect"/>, 0 = no request.
        /// </summary>
        public const int Request = 2;

        /// <summary>
        /// MBRES (3): the answer word, written together with <see cref="Request"/> when SINTRAN answers.
        /// </summary>
        public const int Response = 3;

        /// <summary>
        /// MBFLG (4): flags the card (the client) sets for SINTRAN to test.
        /// </summary>
        /// <remarks>
        /// Bit numbers from the symbol tables (the same in K03, L07 and M06): 58BIO = 0, 5CLRS = 1, 5REMC = 2,
        /// 5PCHK = 3. CORRECTED 2026-12-07: earlier notes put 5CLRS at bit 0, which was a guess from the name order.
        /// MTDFINI (line 2049) reads this word at connect: bit <see cref="FlagEightBit"/> sets 58BIT in the
        /// datafield's TINFO (8-bit terminal), bit <see cref="FlagRemote"/> sets 5MTRC in MTFLAG.
        /// READ 2026-12-07 in MP-P2-TERM-DRIV.NPL: bit <see cref="FlagWantsKick"/> (5CLRS) is tested at
        /// RSTTEST ("client wants kick?"); bit <see cref="FlagChecksParity"/> (5PCHK) at line 2528 ("client is
        /// able to check parity" - SINTRAN then moves ND-500 output with MTMMO and sets
        /// <see cref="ParityFlag"/>). MEASURED on the TCP/IP machine, telnet terminal 1029: 5 = bits 0 and 2:
        /// an 8-bit line and a remote connection, no kick wanted, parity not checked by the client. The card
        /// writes the 5 as a constant (TELNET_sock_1B7F0 at 0x1b908, copied to the mailbox by 0x1c87c).
        /// </remarks>
        public const int Flags = 4;

        /// <summary>
        /// 58BIO (bit 0 of <see cref="Flags"/>): the line is 8-bit; SINTRAN sets 58BIT in TINFO at connect.
        /// </summary>
        public const int FlagEightBit = 0;

        /// <summary>
        /// 5CLRS (bit 1 of <see cref="Flags"/>): the client wants a kick.
        /// </summary>
        public const int FlagWantsKick = 1;

        /// <summary>
        /// 5REMC (bit 2 of <see cref="Flags"/>): a remote connection; SINTRAN sets 5MTRC in the datafield's
        /// MTFLAG at connect (MTDFINI line 2052). What 5MTRC changes later is not yet read.
        /// </summary>
        public const int FlagRemote = 2;

        /// <summary>
        /// 5PCHK (bit 3 of <see cref="Flags"/>): the client can clear parity itself.
        /// </summary>
        public const int FlagChecksParity = 3;

        /// <summary>
        /// MBIBU (5): start of the input buffer (SINTRAN's MTIBSTA).
        /// </summary>
        public const int InputBuffer = 5;

        /// <summary>
        /// MBINR (6): input read pointer, 0 at connect. MBINP = 6 is the read/write pair SINTRAN compares
        /// to see whether characters are waiting.
        /// </summary>
        public const int InputRead = 6;

        /// <summary>
        /// MBINW (7): input write pointer, 0 at connect.
        /// </summary>
        public const int InputWrite = 7;

        /// <summary>
        /// MBINM (octal 10): input buffer size (SINTRAN's MTIMAX).
        /// </summary>
        public const int InputMax = 8;

        /// <summary>
        /// MBOBU (octal 11): start of the output buffer (SINTRAN's MTOBSTA).
        /// </summary>
        public const int OutputBuffer = 9;

        /// <summary>
        /// MBOUR (octal 12): output read pointer, 0 at connect.
        /// </summary>
        public const int OutputRead = 10;

        /// <summary>
        /// MBOUW (octal 13): output write pointer, 0 at connect.
        /// </summary>
        public const int OutputWrite = 11;

        /// <summary>
        /// MBOUM (octal 14): output buffer size (SINTRAN's MTOMAX).
        /// </summary>
        public const int OutputMax = 12;

        /// <summary>
        /// MBSID (octal 15): first of the words SINTRAN clears at connect, together with octal 25, 35,
        /// 45 and 55. Meaning NOT known.
        /// </summary>
        public const int SessionIdBlock = 13;

        /// <summary>
        /// MBTNO (octal 21): the logical device number of the terminal SINTRAN gave the session.
        /// </summary>
        public const int TerminalNumber = 17;

        /// <summary>
        /// MBPFL (octal 26): parity flag - 1 tells the card to clear bit 7 of output characters, 0 not.
        /// </summary>
        /// <remarks>
        /// READ 2026-12-07 in MTMMO (MP-P2-TERM-DRIV.NPL line 2784): set to 1 when MTMASK is 177 (7-bit
        /// terminal), else 0, each time SINTRAN moves an ND-500 message into the output buffer. Its value
        /// was not read on the live mailbox.
        /// </remarks>
        public const int ParityFlag = 22;

        /// <summary>
        /// MBPID (octal 23): the card's process id that SINTRAN names when it kicks the card back.
        /// </summary>
        /// <remarks>
        /// READ 2026-12-07 in MTKPIOC (MP-P2-TERM-DRIV.NPL line 3257, "Get Pioc Proc ID"): SINTRAN reads this
        /// word and <see cref="PiocEvent"/>, then puts both into a free entry of the card's kick-to-card ring
        /// and kicks the card with IOX HDEV+3. MEASURED value 5 in every session. READ 2026-12-07 in the card's program
        /// (TCP-SER-B0-D02, routine 0x1c4ce, the one that puts a mailbox on the card-to-SINTRAN kick ring): it
        /// copies the word at card address 0x7bbf4 here (move.w at 0x1c530) on every kick.
        /// </remarks>
        public const int PiocProcessId = 19;

        /// <summary>
        /// MBEVE (octal 24-25): the 32-bit card event SINTRAN sends back with <see cref="PiocProcessId"/>.
        /// </summary>
        /// <remarks>
        /// READ 2026-12-07 in MTKPIOC (line 3258, "Get Pioc Event", a double-word load). MEASURED word 24 = 2,
        /// word 25 = 0 in every session, so the event is 00020000 hex as one 32-bit value. READ 2026-12-07 in the
        /// card (routine 0x1c4ce, move.l at 0x1c54a): the value is what card routine 0x2ba7e returns when
        /// called with 2 and the long at card address 0x7bc0c. READ 2026-12-07: 0x2ba7e is integer power
        /// (square-and-multiply, calling the 32-bit multiply at 0x2b98c), so the event is 2 to the power of
        /// that long: a one-bit event mask. The measured 00020000 hex means the long held 17 (worked out
        /// from the measurement, not read from the card's memory).
        /// </remarks>
        public const int PiocEvent = 20;

        /// <summary>
        /// Word octal 30: high half of the telnet client's IPv4 address (the card writes words 30 and 31).
        /// </summary>
        /// <remarks>
        /// MEASURED 2026-12-07 on the TCP/IP machine: three sessions from the Windows host all held 140250 and
        /// 143401 octal = C0A8 C701 = 192.168.199.1, the host's address on the loopback adapter. No source
        /// names these words; the meaning is read from the values.
        /// </remarks>
        public const int ClientAddressHigh = 24;

        /// <summary>
        /// Word octal 31: low half of the telnet client's IPv4 address.
        /// </summary>
        public const int ClientAddressLow = 25;

        /// <summary>
        /// Word octal 33: the telnet client's TCP port (low half of the 32-bit value at words 32-33).
        /// </summary>
        /// <remarks>
        /// MEASURED 2026-12-07: Windows showed the session going out from local port 4039; the mailbox held
        /// 007707 octal = 4039. Two earlier sessions held different values (150354, 122711 octal), as their
        /// ports would. Word 32 was 0 every time, and READ 2026-12-08 in the card (TCP-SER-B0-D02, caller 0x1b938): the
        /// port is taken as a 16-bit word and zero-extended (andi 0xffff) into the 32-bit value at words 32-33,
        /// so word 32 is always 0.
        /// </remarks>
        public const int ClientPort = 27;

        /// <summary>
        /// Word octal 27: set to 1 by the card when it asks SINTRAN for a connection; meaning NOT known.
        /// </summary>
        /// <remarks>
        /// READ 2026-12-08 in the card: the 1 is a constant put into the connect record by the only caller of
        /// the connect routine (0x1b8ca, after routine 0x1de08 returned 0), then copied to byte 0x2e of the
        /// mailbox by 0x1c8a4. SINTRAN never reads this word, so its meaning is OPEN.
        /// </remarks>
        public const int CardConnectWord = 23;

        /// <summary>
        /// 5MTCN (1): request = connect.
        /// </summary>
        public const int RequestConnect = 1;

        /// <summary>
        /// 5MTDC (2): request = disconnect.
        /// </summary>
        public const int RequestDisconnect = 2;

        /// <summary>
        /// Answer 0: the request was done.
        /// </summary>
        public const int AnswerDone = 0;

        /// <summary>
        /// 9MTNF (1): answer = no free MTAD datafield.
        /// </summary>
        public const int AnswerNoFreeDatafield = 1;

        /// <summary>
        /// Octal 316: answer = the terminal line is not connected.
        /// </summary>
        public const int AnswerLineNotConnected = 206;

        /// <summary>
        /// The MTAD type SINTRAN stamps on a datafield taken for a PIOC (telnet) session.
        /// </summary>
        public const int PiocMtadType = 9;
    }
}
