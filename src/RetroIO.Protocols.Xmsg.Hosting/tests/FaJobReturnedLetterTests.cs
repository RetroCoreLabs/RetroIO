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
            Assert.Contains("Unknown name (of server or system)", abandoned[0]);
        }

        /// <summary>
        /// C7 (Ronny, 2026-12-12): a letter returned with XRBUS (30) says in words that every seat is in use, not only the
        /// code name. The same returned letter with the status byte set to 30, as XROUT writes it (A2, 2026-12-12: the 31st
        /// letter came back XRBUS).
        /// </summary>
        [Fact]
        public void ALetterReturnedBusy_SaysEverySeatIsInUse()
        {
            byte[] returned = Convert.FromHexString(ReturnedFromD100);
            returned[ServiceByteOffset] = (byte)XroutError.XRBUS;
            byte[] sent = Convert.FromHexString(ReturnedFromD100);
            sent[ServiceByteOffset] = FaConnectLetter.XsletService;

            List<string> abandoned = new List<string>();
            FaJob job = new FaJob(Calls(abandoned), "write D100 \"RIOTEST:TXT\"");
            job.NoteConnectLetterSent(new byte[][] { sent });

            job.OnFrame(XmsgFrame.Parse(returned));

            Assert.Single(abandoned);
            Assert.Contains("XRBUS (30): Service points busy", abandoned[0]);
            Assert.Contains("every seat of the file server is in use", abandoned[0]);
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

        /// <summary>
        /// The server ending a listing on its own ends the job at once.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The last three datagrams D100 sent in a listing on 2026-12-01 that then waited out the
        /// 120 s ceiling, decoded. The link layer was clean to the end (every I-frame acknowledged).
        /// </para>
        /// <code>
        /// 2113 0003 ... 01EF 0002          XMSG ack of our walk request 01EF
        /// 2113 000E ... 01EF 0008  body 07A2 0002 7100 922A             short acknowledgement
        /// 2113 000E ... 01F0 000A  body 0788 0002 0068 8000 002C        "finished", from the SERVER
        /// </code>
        /// <para>
        /// A normal walk ends with OUR 0782 and last word 0000. What 0x002C means is not known.
        /// </para>
        /// </remarks>
        [Fact]
        public void TheServerEndingTheConversation_EndsTheJob()
        {
            string[] lastFromD100 =
            {
                "211300034E1F006401EF00028E75",
                "2113000E4E1F006401EF00088E64210082844E1F0212006406CA000807A200027100922A",
                "2113000E4E1F006401F0000A8E61210082844E1F0212006406CA000A0788000200688000002C",
            };

            List<string> abandoned = new List<string>();
            FaJob job = new FaJob(Calls(abandoned), "list D100 (SYSTEM)");
            for (int i = 0; i < 2; i++)
            {
                job.OnFrame(XmsgFrame.Parse(Convert.FromHexString(lastFromD100[i])));
            }

            // The control: the ack and the short acknowledgement end nothing.
            Assert.Empty(abandoned);

            job.OnFrame(XmsgFrame.Parse(Convert.FromHexString(lastFromD100[2])));

            Assert.Single(abandoned);
            Assert.Contains("0x0788", abandoned[0]);
            Assert.Contains("0x002C", abandoned[0]);
        }

        /// <summary>
        /// A conversation that keeps moving is never cut off, however long it takes.
        /// </summary>
        /// <remarks>
        /// A listing on 2026-12-02 was cut off 120 s after it began while D100 was still answering.
        /// </remarks>
        [Fact]
        public void AConversationThatMoves_IsNotCutOff_AndASilentOneIs()
        {
            DateTime now = new DateTime(2026, 12, 2, 14, 34, 0, DateTimeKind.Utc);
            List<string> abandoned = new List<string>();
            FaJob job = new FaJob(Calls(abandoned), "list D100 (SYSTEM)", () => now);
            job.NoteProgress();

            // Ten minutes, with a step forward every 100 s.
            for (int i = 0; i < 6; i++)
            {
                now = now.AddSeconds(100);
                job.AbandonWhenSilent();
                job.NoteProgress();
            }

            Assert.Empty(abandoned);

            now = now.AddSeconds(120);
            job.AbandonWhenSilent();
            Assert.Empty(abandoned);

            now = now.AddSeconds(1);
            job.AbandonWhenSilent();
            Assert.Single(abandoned);
            Assert.Contains("120 s", abandoned[0]);
        }

        private static FaDriverCalls Calls(List<string> abandoned, bool closesFile = false, Func<FaClientAction>? next = null, List<string>? closed = null)
        {
            return new FaDriverCalls
            {
                NextAction = next ?? (() => FaClientAction.Wait),
                BuildNext = _ => Array.Empty<XmsgFrame>(),
                OnFrame = _ => { },
                Failure = () => string.Empty,
                Done = () => false,
                ReleasePending = () => false,
                OurPort = () => 0x0212,
                Abandon = abandoned.Add,
                GiveUp = abandoned.Add,
                FileOpen = () => closesFile,
                CloseOpenFile = () =>
                {
                    closed?.Add("closed");
                    return closesFile;
                },
            };
        }

        /// <summary>
        /// A cancelled write closes its file before it ends; anything else gives up at once.
        /// </summary>
        [Fact]
        public void ACancel_ClosesAnOpenFile_OrGivesUp()
        {
            List<string> abandoned = new List<string>();
            List<string> closed = new List<string>();
            FaClientAction next = FaClientAction.Wait;
            FaJob write = new FaJob(Calls(abandoned, closesFile: true, next: () => next, closed: closed), "write");

            // An answer is still on its way: not yet.
            write.TakeCancel();
            Assert.Empty(closed);

            next = FaClientAction.SendRequest;
            write.TakeCancel();
            Assert.Single(closed);
            Assert.Empty(abandoned);

            new FaJob(Calls(abandoned), "list").TakeCancel();
            Assert.Single(abandoned);
        }
    }
}
