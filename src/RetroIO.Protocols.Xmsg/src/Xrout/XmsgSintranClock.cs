//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Diagnostics;

namespace RetroIO.Protocols.Xmsg
{
    /// <summary>
    /// Reads SINTRAN's clock cell ATIM2: the low word of the basic time units (20 ms each) counted since the system
    /// started.
    /// </summary>
    /// <returns>
    /// The cell's 16-bit value now.
    /// </returns>
    public delegate ushort XmsgClockCell();

    /// <summary>
    /// SINTRAN's basic time count, ATIME, for a node that started when this object was made.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ATIME (004136B, low word ATIM2 at 004137B) counts 20 ms basic time units on the clock level since the system
    /// start: the clock driver ENT13 in NPL MP-P2-2 adds one to the low word each tick, and both time counts are zero
    /// at start-up (ND-820023-1). ND's L07 SYMBOL-1-LIST names the two cells (ndmonlib docs/BUGS.md M58).
    /// </para>
    /// <para>
    /// The XMSG kernel reads ATIM2 to seed the random part of its magic numbers whenever the seed is 0
    /// (<see cref="XmsgRandomGenerator"/>). Here the count is the time since this object was made, in whole 20 ms
    /// units; a node makes one when it starts.
    /// </para>
    /// </remarks>
    public sealed class XmsgSintranClock
    {
        private readonly Stopwatch _sinceStart = Stopwatch.StartNew();

        /// <summary>
        /// Gives ATIM2 now: the 20 ms units since this clock was made, low 16 bits.
        /// </summary>
        /// <returns>
        /// The cell's value.
        /// </returns>
        public ushort ReadAtim2()
        {
            return (ushort)(_sinceStart.ElapsedMilliseconds / 20);
        }
    }
}
