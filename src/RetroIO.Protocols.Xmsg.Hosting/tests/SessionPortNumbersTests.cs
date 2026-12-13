//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.IO;

using RetroIO.Protocols.Xmsg.Node.Services;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Hosting.Tests
{
    /// <summary>
    /// <see cref="SessionPortNumbers.Reserve"/>: each link start takes its own block of session port
    /// words, persisted in the state folder, so a new link or a new process does not use again the
    /// port words of the one before.
    /// </summary>
    /// <remarks>
    /// Measured 2026-12-13 on a private D100 copy: every live test started its ports at 0x0211 again,
    /// so the listing that D100's file server ended early (0788 ... 002C) ran on 0x0212, the same port
    /// word the cancelled listing just before it had used. D100's per-connection clean-up keys on our
    /// node and a second word (BUGS.md, the 002C row).
    /// </remarks>
    public sealed class SessionPortNumbersTests
    {
        [Fact]
        public void AFirstLinkStartsAt0x0211_AndRecordsWhereTheNextStarts()
        {
            using TempFolder folder = new TempFolder();
            string path = XmsgStateFiles.PathOf(folder.Path, XmsgStateFiles.SessionPort);

            ushort start = SessionPortNumbers.Reserve(path, null);

            Assert.Equal(0x0211, start);
            Assert.Equal((0x0211 + SessionPortNumbers.PortBlock).ToString(), File.ReadAllText(path));
        }

        [Fact]
        public void TwoLinksOnOneStateFolder_GetPortsThatDoNotOverlap()
        {
            using TempFolder folder = new TempFolder();
            string path = XmsgStateFiles.PathOf(folder.Path, XmsgStateFiles.SessionPort);

            XmsgServerHost first = new XmsgServerHost(19999);
            first.StartSessionPortsAt(SessionPortNumbers.Reserve(path, null));
            XmsgServerHost second = new XmsgServerHost(19999);
            second.StartSessionPortsAt(SessionPortNumbers.Reserve(path, null));

            ushort[] used = new ushort[SessionPortNumbers.PortBlock];
            for (int i = 0; i < used.Length; i++)
            {
                used[i] = first.AllocateSessionPort();
            }

            for (int i = 0; i < SessionPortNumbers.PortBlock; i++)
            {
                Assert.DoesNotContain(second.AllocateSessionPort(), used);
            }
        }

        [Fact]
        public void TheBlocksWrap_AndStayInsidePortNumberFour()
        {
            using TempFolder folder = new TempFolder();
            string path = XmsgStateFiles.PathOf(folder.Path, XmsgStateFiles.SessionPort);

            for (int run = 0; run < 40; run++)
            {
                ushort start = SessionPortNumbers.Reserve(path, null);
                ushort last = (ushort)(start + SessionPortNumbers.PortBlock - 1);

                // Port number 4 in the high nine bits, as every port word D100 has answered.
                Assert.Equal(4, start >> 7);
                Assert.Equal(4, last >> 7);
                Assert.True(start >= 0x0211);
            }
        }

        [Fact]
        public void AFileThatCannotBeRead_StartsAt0x0211()
        {
            using TempFolder folder = new TempFolder();
            string path = XmsgStateFiles.PathOf(folder.Path, XmsgStateFiles.SessionPort);
            File.WriteAllText(path, "not a number");

            Assert.Equal(0x0211, SessionPortNumbers.Reserve(path, null));
        }
    }
}
