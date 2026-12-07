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
    /// The MTAD mailbox offsets must match SINTRAN's octal symbol values.
    /// </summary>
    /// <remarks>
    /// Values from NDInsight SINTRAN/NPL-SOURCE/s3vs-4.symb and MP-P2-TERM-DRIV.NPL, read 2026-12-07.
    /// The test spells each value in octal, as the source does, so a slip in the decimal constant fails.
    /// </remarks>
    public sealed class MtadMailboxTests
    {
        [Theory]
        [InlineData(nameof(MtadMailbox.InputDatafield), MtadMailbox.InputDatafield, "0")]
        [InlineData(nameof(MtadMailbox.OutputDatafield), MtadMailbox.OutputDatafield, "1")]
        [InlineData(nameof(MtadMailbox.Request), MtadMailbox.Request, "2")]
        [InlineData(nameof(MtadMailbox.Response), MtadMailbox.Response, "3")]
        [InlineData(nameof(MtadMailbox.Flags), MtadMailbox.Flags, "4")]
        [InlineData(nameof(MtadMailbox.FlagWantsKick), MtadMailbox.FlagWantsKick, "1")]
        [InlineData(nameof(MtadMailbox.FlagEightBit), MtadMailbox.FlagEightBit, "0")]
        [InlineData(nameof(MtadMailbox.FlagRemote), MtadMailbox.FlagRemote, "2")]
        [InlineData(nameof(MtadMailbox.FlagChecksParity), MtadMailbox.FlagChecksParity, "3")]
        [InlineData(nameof(MtadMailbox.InputBuffer), MtadMailbox.InputBuffer, "5")]
        [InlineData(nameof(MtadMailbox.InputRead), MtadMailbox.InputRead, "6")]
        [InlineData(nameof(MtadMailbox.InputWrite), MtadMailbox.InputWrite, "7")]
        [InlineData(nameof(MtadMailbox.InputMax), MtadMailbox.InputMax, "10")]
        [InlineData(nameof(MtadMailbox.OutputBuffer), MtadMailbox.OutputBuffer, "11")]
        [InlineData(nameof(MtadMailbox.OutputRead), MtadMailbox.OutputRead, "12")]
        [InlineData(nameof(MtadMailbox.OutputWrite), MtadMailbox.OutputWrite, "13")]
        [InlineData(nameof(MtadMailbox.OutputMax), MtadMailbox.OutputMax, "14")]
        [InlineData(nameof(MtadMailbox.SessionIdBlock), MtadMailbox.SessionIdBlock, "15")]
        [InlineData(nameof(MtadMailbox.ParityFlag), MtadMailbox.ParityFlag, "26")]
        [InlineData(nameof(MtadMailbox.TerminalNumber), MtadMailbox.TerminalNumber, "21")]
        [InlineData(nameof(MtadMailbox.CardConnectWord), MtadMailbox.CardConnectWord, "27")]
        [InlineData(nameof(MtadMailbox.PiocProcessId), MtadMailbox.PiocProcessId, "23")]
        [InlineData(nameof(MtadMailbox.PiocEvent), MtadMailbox.PiocEvent, "24")]
        [InlineData(nameof(MtadMailbox.ClientAddressHigh), MtadMailbox.ClientAddressHigh, "30")]
        [InlineData(nameof(MtadMailbox.ClientAddressLow), MtadMailbox.ClientAddressLow, "31")]
        [InlineData(nameof(MtadMailbox.ClientPort), MtadMailbox.ClientPort, "33")]
        [InlineData(nameof(MtadMailbox.RequestConnect), MtadMailbox.RequestConnect, "1")]
        [InlineData(nameof(MtadMailbox.RequestDisconnect), MtadMailbox.RequestDisconnect, "2")]
        [InlineData(nameof(MtadMailbox.AnswerNoFreeDatafield), MtadMailbox.AnswerNoFreeDatafield, "1")]
        [InlineData(nameof(MtadMailbox.AnswerLineNotConnected), MtadMailbox.AnswerLineNotConnected, "316")]
        [InlineData(nameof(MtadMailbox.PiocMtadType), MtadMailbox.PiocMtadType, "11")]
        public void Value_MatchesTheOctalSymbol(string name, int value, string octal)
        {
            Assert.True(Convert.ToInt32(octal, 8) == value, name + " must be octal " + octal);
        }
    
        /// <summary>
        /// The measured client words decode to the Windows host's address and the session's port.
        /// </summary>
        [Fact]
        public void MeasuredClientWords_DecodeToHostAddressAndPort()
        {
            // Words 30, 31, 33 as read on 2026-12-07 with @LOOK-AT PHYSICAL; Windows reported port 4039.
            int high = Convert.ToInt32("140250", 8);
            int low = Convert.ToInt32("143401", 8);
            int port = Convert.ToInt32("7707", 8);
            string address = (high >> 8) + "." + (high & 0xFF) + "." + (low >> 8) + "." + (low & 0xFF);
            Assert.Equal("192.168.199.1", address);
            Assert.Equal(4039, port);
        }
    }
}
