//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Xmsg;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Tests
{
    /// <summary>
    /// Proves the [Flags] wire-byte enums (role send-options, frame-flags) produce the exact on-wire hex
    /// values observed in the captures, both for individual bits and for the canonical combinations. This
    /// is the "double check the enum values actually generate the expected hex" guard.
    /// </summary>
    public sealed class WireByteEnumTests
    {
        /// <summary>
        /// Each XmsgSendOptions bit maps to its documented power-of-two value.
        /// </summary>
        [Fact]
        public void SendOptions_Bits_MatchHex()
        {
            Assert.Equal(0x00, (byte)XmsgSendOptions.None);
            Assert.Equal(0x01, (byte)XmsgSendOptions.Tcm);
            Assert.Equal(0x02, (byte)XmsgSendOptions.Secure);
            Assert.Equal(0x04, (byte)XmsgSendOptions.RoutedLetter);
            Assert.Equal(0x08, (byte)XmsgSendOptions.Forward);
            Assert.Equal(0x10, (byte)XmsgSendOptions.Bounce);
            Assert.Equal(0x20, (byte)XmsgSendOptions.HighPriority);
            Assert.Equal(0x40, (byte)XmsgSendOptions.WakeOnStatus);
            Assert.Equal(0x80, (byte)XmsgSendOptions.WaitForTransfer);
        }

        /// <summary>
        /// Every observed role byte is reproduced by OR-ing the documented option bits.
        /// </summary>
        [Fact]
        public void SendOptions_ObservedRoles_Compose()
        {
            // Connect letter 0xE4.
            Assert.Equal(0xE4, (byte)(XmsgSendOptions.WaitForTransfer | XmsgSendOptions.WakeOnStatus
                | XmsgSendOptions.HighPriority | XmsgSendOptions.RoutedLetter));
            // Asker data 0x84.
            Assert.Equal(0x84, (byte)(XmsgSendOptions.WaitForTransfer | XmsgSendOptions.RoutedLetter));
            // Asker control 0x94.
            Assert.Equal(0x94, (byte)(XmsgSendOptions.WaitForTransfer | XmsgSendOptions.Bounce
                | XmsgSendOptions.RoutedLetter));
            // Host letter 0x40.
            Assert.Equal(0x40, (byte)XmsgSendOptions.WakeOnStatus);
            // XSGSY reply 0x60.
            Assert.Equal(0x60, (byte)(XmsgSendOptions.WakeOnStatus | XmsgSendOptions.HighPriority));
            // XSGSY request 0xC4.
            Assert.Equal(0xC4, (byte)(XmsgSendOptions.WaitForTransfer | XmsgSendOptions.WakeOnStatus
                | XmsgSendOptions.RoutedLetter));
            // 0xFD notify 0x54 - the anomaly: routed+bounce+wake, NOT an asker frame.
            Assert.Equal(0x54, (byte)(XmsgSendOptions.WakeOnStatus | XmsgSendOptions.Bounce
                | XmsgSendOptions.RoutedLetter));
        }

        /// <summary>
        /// Each XmsgFrameFlags bit maps to its documented power-of-two value.
        /// </summary>
        [Fact]
        public void FrameFlags_Bits_MatchHex()
        {
            Assert.Equal(0x02, (byte)XmsgFrameFlags.Marker01);
            Assert.Equal(0x04, (byte)XmsgFrameFlags.Letter);
            Assert.Equal(0x10, (byte)XmsgFrameFlags.DataPhase);
            Assert.Equal(0x80, (byte)XmsgFrameFlags.SystemMode);
        }

        /// <summary>
        /// The canonical frame-flags combos equal the exact observed bytes.
        /// </summary>
        [Fact]
        public void FrameFlags_Combos_MatchHex()
        {
            Assert.Equal(0x86, (byte)XmsgFrameFlags.Setup);
            Assert.Equal(0x82, (byte)XmsgFrameFlags.ControlBare);
            Assert.Equal(0x96, (byte)XmsgFrameFlags.DataA);
            Assert.Equal(0x92, (byte)XmsgFrameFlags.DataB);
        }

        /// <summary>
        /// The role byte follows the send options as a real SINTRAN sends them, measured on SINTRAN III VSX/500 L in
        /// nd100x on 2026-12-06 (nd-lang 036977fc, docs/measurements/xmsg-remote-hdlc-2026-12-06.md section 3): none
        /// 00h, XFSEC 84h, XFHIP 10h, both 94h, XROUT's forward (XFFWD and XFSEC) E4h. The old rule, the high byte of
        /// the option word, gave 02h and 20h.
        /// </summary>
        [Theory]
        [InlineData((ushort)0, 0x00)]
        [InlineData((ushort)XmsgOption.XFSEC, 0x84)]
        [InlineData((ushort)XmsgOption.XFHIP, 0x10)]
        [InlineData((ushort)(XmsgOption.XFSEC | XmsgOption.XFHIP), 0x94)]
        [InlineData((ushort)(XmsgOption.XFFWD | XmsgOption.XFSEC), 0xE4)]
        public void RoleByte_IsTheMeasuredOne_BothWays(ushort options, int role)
        {
            Assert.True(XmsgOptionConversion.TryToRoleByte((XmsgOption)options, out byte sent));
            Assert.Equal(role, sent);
            Assert.True(XmsgOptionConversion.TryFromRoleByte((byte)role, out XmsgOption back));
            Assert.Equal((XmsgOption)options, back);

            // The function code and XFSYS, below bit 8, never reach the role byte (MONYQ sent XFSND as 14B).
            Assert.True(XmsgOptionConversion.TryToRoleByte((XmsgOption)(options | 0x0C | (ushort)XmsgOption.XFSYS), out byte withLow));
            Assert.Equal(role, withLow);
        }

        /// <summary>
        /// The send options measured in the second slice (nd-lang docs/measurements/xmsg-remote-hdlc-2-2026-12-06.md
        /// section 6): XFTCM, XFWTF and XFWAK add no role bit, XFBNC gives 08h, XFROU with XFRRO gives 00h. Send only:
        /// an incoming 08h is not measured.
        /// </summary>
        [Theory]
        [InlineData((ushort)XmsgOption.XFTCM, 0x00)]
        [InlineData((ushort)XmsgOption.XFWTF, 0x00)]
        [InlineData((ushort)XmsgOption.XFWAK, 0x00)]
        [InlineData((ushort)(XmsgOption.XFROU | XmsgOption.XFRRO), 0x00)]
        [InlineData((ushort)XmsgOption.XFBNC, 0x08)]
        public void RoleByte_SecondSlice_SendOnly(ushort options, int role)
        {
            Assert.True(XmsgOptionConversion.TryToRoleByte((XmsgOption)options, out byte sent));
            Assert.Equal(role, sent);
            Assert.False(XmsgOptionConversion.TryFromRoleByte(0x08, out _));
        }

        /// <summary>
        /// Options and bytes that were never measured are not given a meaning.
        /// </summary>
        [Fact]
        public void UnmeasuredOptionsAndBytes_AreNotGuessed()
        {
            Assert.False(XmsgOptionConversion.TryToRoleByte(XmsgOption.XFROU, out _));
            Assert.False(XmsgOptionConversion.TryToRoleByte(XmsgOption.XFROU | XmsgOption.XFRRO | XmsgOption.XFSEC, out _));
            Assert.False(XmsgOptionConversion.TryToRoleByte(XmsgOption.XFSEC | XmsgOption.XFBNC, out _));
            Assert.False(XmsgOptionConversion.TryFromRoleByte(0x60, out _));
            Assert.False(XmsgOptionConversion.TryFromRoleByte(0x02, out _));
        }
    }
}
