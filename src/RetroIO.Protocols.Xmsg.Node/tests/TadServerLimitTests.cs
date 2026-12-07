//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

using RetroIO.Protocols.Xmsg.Servers.Tad;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Node.Tests
{
    /// <summary>
    /// Keeps the TAD server inside the range a real TADADM hands out.
    /// </summary>
    /// <remarks>
    /// READ 2026-12-07 from TADADM's own code (COS-TADADM:BPUN, NDInsight SINTRAN/TAD/TADADM-CARVE.md):
    /// it takes terminal number minus 768 and refuses unless the result is 0..95, so a real machine
    /// has at most 96 TADs (logical units 768..863). Our server tells the far end "LU = 768 + index"
    /// with index = 1 (LunIndexBase in TadServer) + the session's TAD number, and the TAD number is
    /// at most the session capacity. So 1 + capacity must not pass 95.
    /// </remarks>
    public sealed class TadServerLimitTests
    {
        private static readonly Func<DateTime> FixedClock = () => new DateTime(2026, 12, 7);

        // TADADM's highest TAD index (0..137 octal), read from its code.
        private const int RealTadadmHighestIndex = 95;

        // LunIndexBase in TadServer (private there).
        private const int ServerLunIndexBase = 1;

        [Fact]
        public void SessionCapacity_StaysInsideTheRealTadadmRange()
        {
            TadServer tad = new TadServer(FixedClock);

            int highestIndex = ServerLunIndexBase + tad.SessionCapacity;

            Assert.True(highestIndex <= RealTadadmHighestIndex,
                "highest LU index " + highestIndex + " passes the real TADADM limit " + RealTadadmHighestIndex);
        }
    }
}
