//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//


using System;

namespace RetroIO.Protocols.Xmsg.Hosting
{
    /// <summary>
    /// Hands out the session port words of our node in blocks, persisted in a state file, so a new
    /// link or a new process does not use again the port words of the one before.
    /// </summary>
    /// <remarks>
    /// <para><b>Why this exists</b></para>
    /// Every <c>XmsgServerHost</c> starts its session ports at <c>0x0211</c>. Measured 2026-12-13 on a
    /// private D100 copy, with the frame logs of a load run: each live test (one link each) used
    /// 0x0211 for its name-table walk and 0x0212 onwards for its file server conversations, so every
    /// test used the same port words as the one before. The listing that D100's file server ended
    /// early (0788 ... 002C) ran on 0x0212, which the cancelled listing just before it had used too.
    /// D100's per-connection clean-up (routine 21352 of COS-FA-SERV-E04) releases every entry whose
    /// key matches our node and a second word (BUGS.md, the 002C row). That the second word is our
    /// port word, and that this is the cause of the early end, is NOT proven; ports that repeat are
    /// wrong on their own, because the kernel keeps them from repeating (below).
    /// <para><b>The shape is kept</b></para>
    /// A port word is the port number in the high nine bits and a random part in the low seven
    /// (<see cref="XmsgPortWordAllocator"/>); the random part is what keeps a reopened kernel port
    /// from repeating its old identifier. Every port word D100 has answered so far had port number
    /// 4, so the blocks stay inside port number 4 and move through the low seven bits, from 0x0211 to
    /// 0x027F, and wrap. A block repeats after <see cref="BlockCount"/> link starts.
    /// <para><b>Block reservation, not save-on-use</b></para>
    /// As <see cref="FaConnectionNumbers"/>: the file records where the NEXT link starts, so a process
    /// that is killed never hands out a block twice.
    /// </remarks>
    public static class SessionPortNumbers
    {
        /// <summary>
        /// How many session port words each link start reserves.
        /// </summary>
        /// <remarks>
        /// A live test or one sync job uses up to five (one walk, then one per file server
        /// conversation). A link that uses more goes on counting past its block, as before.
        /// </remarks>
        public const ushort PortBlock = 16;

        /// <summary>
        /// The first port word handed out, and where the blocks wrap back to: port number 4, random
        /// part 0x11, the value verified live since the start.
        /// </summary>
        private const ushort FirstPort = 0x0211;

        /// <summary>
        /// The last port word of port number 4.
        /// </summary>
        private const ushort LastPort = 0x027F;

        /// <summary>
        /// How many whole blocks fit between <see cref="FirstPort"/> and <see cref="LastPort"/>.
        /// </summary>
        public const int BlockCount = (LastPort - FirstPort + 1) / PortBlock;

        /// <summary>
        /// Takes the next block of session port words.
        /// </summary>
        /// <param name="path">
        /// The state file that records where the next link starts (<see cref="XmsgStateFiles.SessionPort"/>
        /// in the state folder).
        /// </param>
        /// <param name="log">
        /// Where the reserved range, and any trouble with the file, is reported. Null discards it.
        /// </param>
        /// <returns>
        /// The first port word of the block, for <c>XmsgServerHost.StartSessionPortsAt</c>.
        /// </returns>
        public static ushort Reserve(string path, XmsgLogHandler? log)
        {
            if (path == null)
            {
                throw new ArgumentNullException(nameof(path));
            }

            ushort start = FirstPort;
            try
            {
                if (System.IO.File.Exists(path))
                {
                    string text = System.IO.File.ReadAllText(path).Trim();
                    ushort saved;
                    if (ushort.TryParse(text, out saved))
                    {
                        start = saved;
                    }
                }

                // A start outside the blocks (a stale or edited file) goes back to the first block,
                // and so does a block that would run past port number 4.
                if (start < FirstPort || (start - FirstPort) % PortBlock != 0 || start + PortBlock - 1 > LastPort)
                {
                    start = FirstPort;
                }

                ushort next = (ushort)(start + PortBlock);
                if (next + PortBlock - 1 > LastPort)
                {
                    next = FirstPort;
                }

                System.IO.File.WriteAllText(path, next.ToString());
            }
            catch (System.IO.IOException error)
            {
                // A state file we cannot read or write leaves this link on the first block, which is
                // what every link did before this existed.
                log?.Invoke($"[xmsg] session-port state file unusable ({error.Message}); starting at 0x{start:X4}");
            }

            log?.Invoke($"[xmsg] session ports from 0x{start:X4} (block of {PortBlock}, state: {path})");
            return start;
        }
    }
}
