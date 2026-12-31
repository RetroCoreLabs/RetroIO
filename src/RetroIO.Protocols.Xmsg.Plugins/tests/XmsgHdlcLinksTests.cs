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
        [InlineData("telnet")]
        [InlineData("x25")]
        public void ASecurityThatIsNotBuilt_IsRefused(string word)
        {
            Assert.False(XmsgHdlcLinks.TryParse("out 102 host:10362 " + word, out List<XmsgHdlcLink> links, out string? error));
            Assert.Empty(links);
            Assert.Contains("'" + word + "' is not built", error);
        }

        /// <summary>
        /// SSH is refused, and the reason says it is not built and what to use.
        /// </summary>
        [Fact]
        public void Ssh_IsRefusedAsNotBuilt()
        {
            Assert.False(XmsgHdlcLinks.TryParse("out 102 host:10362 ssh", out _, out string? error));
            Assert.Contains("SSH as the carrier of an HDLC line is not built. Use 'tls' or 'plain'.", error);
        }

        /// <summary>
        /// <c>tls</c> on both kinds of line, and <c>tls:PIN</c> on a dial-out line, are read with the pin in upper case.
        /// </summary>
        [Fact]
        public void TlsEntries_AreRead()
        {
            string pin = new string('a', 32) + new string('0', 32);
            Assert.True(XmsgHdlcLinks.TryParse("in 100 tls, out 102 h:1 TLS, out 103 h:2 tls:" + pin, out List<XmsgHdlcLink> links, out string? error), error);
            Assert.Equal(XmsgLinkSecurity.Tls, links[0].Security);
            Assert.Null(links[0].Pin);
            Assert.Equal(XmsgLinkSecurity.Tls, links[1].Security);
            Assert.Null(links[1].Pin);
            Assert.Equal(XmsgLinkSecurity.Tls, links[2].Security);
            Assert.Equal(pin.ToUpperInvariant(), links[2].Pin);
        }

        /// <summary>
        /// A line without a security word is plain.
        /// </summary>
        [Fact]
        public void NoWord_IsPlain()
        {
            Assert.True(XmsgHdlcLinks.TryParse("in 100, out 102 h:1", out List<XmsgHdlcLink> links, out _));
            Assert.Equal(XmsgLinkSecurity.Plain, links[0].Security);
            Assert.Equal(XmsgLinkSecurity.Plain, links[1].Security);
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
        [InlineData("in 100 host:1", "is not built")]
        [InlineData("in 100 tls extra", "a dial-in line is")]
        [InlineData("in 100 tls:00", "a pin belongs on a dial-out line")]
        [InlineData("out 102 h:1 tls:ABC", "not a SHA-256 thumbprint")]
        [InlineData("out 102 h:1 tls:" + "ZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZ", "not a SHA-256 thumbprint")]
        [InlineData("100", "is not 'in MACHINE'")]
        public void ABadEntry_IsRefused(string text, string said)
        {
            Assert.False(XmsgHdlcLinks.TryParse(text, out _, out string? error));
            Assert.Contains(said, error);
        }
    }
}
