//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

using RetroIO.Protocols.Xmsg.Node.Tad;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Node.Tests
{
    /// <summary>
    /// The 7CORQ connect request: opcode values and the short form we send.
    /// </summary>
    /// <remarks>
    /// Values from SINTRAN's symbol table SINTRAN/NPL-SOURCE/SYMBOLS/K03 (NDInsight), written there in
    /// octal. Layout READ from TADADM 2026-12-07 (NDInsight SINTRAN/TAD/TADADM-CARVE.md section 5a2).
    /// </remarks>
    public sealed class TadCorqTests
    {
        [Fact]
        public void CorqOpcodes_MatchTheSintranSymbolTable()
        {
            Assert.True(Convert.ToInt32("6", 8) == (int)TadOp.Corq, "TadOp.Corq must be octal 6");
            Assert.True(Convert.ToInt32("21", 8) == (int)TadOp.Pass, "TadOp.Pass must be octal 21");
            Assert.True(Convert.ToInt32("33", 8) == (int)TadOp.Keyi, "TadOp.Keyi must be octal 33");
            Assert.True(Convert.ToInt32("34", 8) == (int)TadOp.Badt, "TadOp.Badt must be octal 34");
            Assert.True(Convert.ToInt32("7", 8) == (int)TadOp.Cors, "TadOp.Cors must be octal 7");
            Assert.True(Convert.ToInt32("13", 8) == (int)TadOp.Lun, "TadOp.Lun must be octal 13");
        }

        [Fact]
        public void ShortForm_IsNotTheFullForm_SoTadadmPicksAnyFreeTad()
        {
            byte[] chain = new TadMessageBuilder()
                .Raw(TadOp.Corq, ReadOnlySpan<byte>.Empty)
                .Raw(TadOp.Keyi, ReadOnlySpan<byte>.Empty)
                .Raw(TadOp.Badt, new byte[] { 0x00 })
                .End()
                .Build();

            // 06 00 | 1B 00 | 1C 01 00 | FF 00 = 9 bytes, MEASURED 2026-12-07 as the real CONNECT-TO's
            // request on SINTRAN L (nd-lang docs/measurements/tad-login-lane2-2026-12-07.md, step 5): no
            // fill byte before FF. Not the 18-byte full form, so TADADM takes the "any free TAD of this
            // type" path.
            Assert.Equal(new byte[] { 0x06, 0x00, 0x1B, 0x00, 0x1C, 0x01, 0x00, 0xFF, 0x00 }, chain);
            Assert.NotEqual(18, chain.Length);
        }
    }
}
