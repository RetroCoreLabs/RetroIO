//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//
using System.Collections.Generic;

using RetroIO.Protocols.Xmsg.Plugins.Server;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Plugins.Tests
{
    /// <summary>
    /// The node's list of HDLC lines (setting <c>HdlcLinks</c>): dial-in and dial-out entries, and the link security
    /// words that are refused because nothing carries them.
    /// </summary>
    public sealed class XmsgHdlcLinksTests
    {
        /// <summary>
        /// Two dial-in lines and two dial-out lines, one with the security word written out.
        /// </summary>
        [Fact]
        public void InAndOutEntries_AreRead()
        {
            Assert.True(XmsgHdlcLinks.TryParse("in 100, IN 101 , out 102 10.0.0.5:10362, out 103 [::1]:2000 plain",
                out List<XmsgHdlcLink> links, out string? error), error);

            Assert.Equal(4, links.Count);
            Assert.Equal(100, links[0].Machine);
            Assert.Equal(XmsgHdlcLinkDirection.DialIn, links[0].Direction);
            Assert.Equal(101, links[1].Machine);
            Assert.Equal(XmsgHdlcLinkDirection.DialOut, links[2].Direction);
            Assert.Equal("10.0.0.5", links[2].Host);
            Assert.Equal(10362, links[2].Port);
            Assert.Equal("::1", links[3].Host);
            Assert.Equal(2000, links[3].Port);
        }

        /// <summary>
        /// Blank means no lines.
        /// </summary>
        [Fact]
        public void Blank_IsNoLines()
        {
            Assert.True(XmsgHdlcLinks.TryParse("  ", out List<XmsgHdlcLink> links, out _));
            Assert.Empty(links);
        }

        /// <summary>
        /// A security that has no transport behind it is refused by name, never taken and ignored.
        /// </summary>
        /// <param name="word">
        /// The security word.
        /// </param>
        [Theory]
        [InlineData("tls")]
        [InlineData("ssh")]
        [InlineData("telnet")]
        public void ASecurityThatIsNotBuilt_IsRefused(string word)
        {
            Assert.False(XmsgHdlcLinks.TryParse("out 102 host:10362 " + word, out List<XmsgHdlcLink> links, out string? error));
            Assert.Empty(links);
            Assert.Contains("'" + word + "' is not built", error);
        }

        /// <summary>
        /// Entries that cannot be read are refused with a reason.
        /// </summary>
        /// <param name="text">
        /// The setting.
        /// </param>
        /// <param name="said">
        /// Part of the reason.
        /// </param>
        [Theory]
        [InlineData("in 100, out 100 host:1", "given twice")]
        [InlineData("in 0", "not a system number")]
        [InlineData("both 100", "is not 'in'")]
        [InlineData("out 102 host", "not HOST:PORT")]
        [InlineData("out 102 host:70000", "not HOST:PORT")]
        [InlineData("out 102", "a dial-out line is")]
        [InlineData("in 100 host:1", "a dial-in line is only")]
        [InlineData("100", "is not 'in MACHINE'")]
        public void ABadEntry_IsRefused(string text, string said)
        {
            Assert.False(XmsgHdlcLinks.TryParse(text, out _, out string? error));
            Assert.Contains(said, error);
        }
    }
}
