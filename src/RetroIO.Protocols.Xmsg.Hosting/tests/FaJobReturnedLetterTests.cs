//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using RetroIO.Protocols.Xmsg.Fa;
using RetroIO.Protocols.Xmsg.Hosting.FileSources;
using Xunit;

namespace RetroIO.Protocols.Xmsg.Hosting.Tests
{
    /// <summary>
    /// A connect letter that XROUT hands back with an error ends the file-access job at once.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Replays the frame D100 sent on 2026-12-01 when a write to it waited out its whole 120 s
    /// ceiling. Decoded, all layers:
    /// </para>
    /// <code>
    /// 2113 000E          SINTRAN header markers, Data
    /// 4E1F 0064          to 19999 (us) from 100
    /// 000D 0022 902C     D100's own Flags 1, body length 34, header checksum
    /// 2100 86 60         XMSG sub-header marker, frame flags, role
    /// 4E1F 0212          destination: us, our session port
    /// 4E1F 0212          source: the same - XROUT answers as the asker, as it does for XSGSY
    /// 0022               body length 34
    /// 1B 02 0012         our serial, service byte OVERWRITTEN with 2 = XRUNN, declared length
    /// FF0A "*FA-SERVER" FE04 "D100" 07E2 0000 0002 6400 A200 FF00   the rest of OUR letter, intact
    /// </code>
    /// <para>
    /// D100's XMSG had just restarted and <c>*FA-SERVER</c> was not registered yet. The job took
    /// the frame as "the peer answered" (so it stopped resending) but no driver reads anything
    /// other than the 07D2 confirmation, so nothing ended the job until the ceiling.
    /// </para>
    /// </remarks>
    public sealed class FaJobReturnedLetterTests
    {
        private const string ReturnedFromD100 =
            "2113000E4E1F0064000D0022902C210086604E1F02124E1F021200221B020012FF0A2A46412D534552564552FE044431303007E2000000026400A200FF00";

        /// <summary>
        /// Offset of the service byte in the whole datagram: 14 SINTRAN header + 14 sub-header + 1.
        /// </summary>
        private const int ServiceByteOffset = 29;

        [Fact]
        public void AReturnedLetter_EndsTheJob_WithTheXroutStatus()
        {
            byte[] returned = Convert.FromHexString(ReturnedFromD100);

            // Our letter as it went out: the same bytes with the XSLET service byte. The body is
            // checked against the builder so this is the letter our code really sends.
            byte[] sent = (byte[])returned.Clone();
            sent[ServiceByteOffset] = FaConnectLetter.XsletService;
            byte[] built = FaConnectLetter.BuildBody(0x1B, "*FA-SERVER", "D100", 0x0002);
            Assert.Equal(Convert.ToHexString(built), Convert.ToHexString(XmsgFrame.Parse(sent).GetBodyBytes()));

            List<string> abandoned = new List<string>();
            FaJob job = new FaJob(Calls(abandoned), "write D100 \"RIOTEST:TXT\"");
            job.NoteConnectLetterSent(new byte[][] { sent });

            job.OnFrame(XmsgFrame.Parse(returned));

            Assert.Single(abandoned);
            Assert.Contains("XRUNN", abandoned[0]);
        }

        [Fact]
        public void TheConfirmation_DoesNotEndTheJob()
        {
            // The control: an ordinary 07D2 confirmation to the same port is not a refusal.
            byte[] returned = Convert.FromHexString(ReturnedFromD100);
            byte[] sent = (byte[])returned.Clone();
            sent[ServiceByteOffset] = FaConnectLetter.XsletService;

            byte[] confirm = Convert.FromHexString("2113000E4E1F0064000D0008902C210086004E1F021200641234000807D2000200426400");
            List<string> abandoned = new List<string>();
            FaJob job = new FaJob(Calls(abandoned), "write");
            job.NoteConnectLetterSent(new byte[][] { sent });

            job.OnFrame(XmsgFrame.Parse(confirm));

            Assert.Empty(abandoned);
        }

        private static FaDriverCalls Calls(List<string> abandoned)
        {
            return new FaDriverCalls
            {
                NextAction = () => FaClientAction.Wait,
                BuildNext = _ => Array.Empty<XmsgFrame>(),
                OnFrame = _ => { },
                Failure = () => string.Empty,
                Done = () => false,
                ReleasePending = () => false,
                OurPort = () => 0x0212,
                Abandon = abandoned.Add,
            };
        }
    }
}
