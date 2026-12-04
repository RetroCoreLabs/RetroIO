//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using NUnit.Framework;

namespace RetroIO.Protocols.Sna.Tests
{
    /// <summary>
    /// XID format 0 to 3 and BIND tests.
    /// </summary>
    [TestFixture]
    public sealed class SnaXidBindTests
    {
        /// <summary>
        /// The BIND a 3274 LU 2 receives, byte for byte. No manual gives a complete BIND as bytes, so
        /// every field is checked against the layout on GA27-3136-5 pages 4-19 to 4-27 and, for the
        /// screen size, GA23-0061-2 Figure 1-11.
        /// </summary>
        private static readonly byte[] Lu2Bind =
        {
            0x31, 0x01, 0x03, 0x03, 0xB1, 0x90, 0x30, 0x80, 0x00, 0x00, 0x87, 0x87, 0x00, 0x00,
            0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x02, 0x00, 0x00,
        };

        /// <summary>
        /// Format 0 (page 4-195): six bytes, block number and ID number.
        /// </summary>
        [Test]
        public void Xid_Format0()
        {
            byte[] field = { 0x02, 0x00, 0x01, 0x70, 0x00, 0x01, 0xFF };
            Assert.That(SnaXid.TryDecode(field, out SnaXid xid), Is.True);
            Assert.That(xid.Bytes.Length, Is.EqualTo(6));
            Assert.That(xid.Format, Is.EqualTo(0));
            Assert.That(xid.NodeType, Is.EqualTo(2));
            Assert.That(xid.BlockNumber, Is.EqualTo(0x017));
            Assert.That(xid.IdNumber, Is.EqualTo(0x00001));
            Assert.That(xid.Describe(), Is.EqualTo("XID format 0, PU T2, block X'017' ID X'00001'"));
            Assert.That(SnaXid.TryDecode(new byte[] { 0x02, 0, 0, 0, 0 }, out _), Is.False);
        }

        /// <summary>
        /// Format 1 (pages 4-196 to 4-199): link flags, maximum I-field, window and assigned address.
        /// </summary>
        [Test]
        public void Xid_Format1()
        {
            byte[] field =
            {
                0x12, 20, 0x01, 0x70, 0x00, 0x01, 0x00, 0x00,
                0x01,           // byte 8: secondary, two-way simultaneous
                0x10,           // byte 9: segments assembled per link station
                0x01, 0x09,     // bytes 10-11: 265
                0x00, 0x00, 0x00, 0x00,
                0x07,           // byte 16: window 7
                0x00,
                0x01, 0xC1,     // bytes 18-19: address X'C1'
            };
            Assert.That(SnaXid.TryDecode(field, out SnaXid xid), Is.True);
            Assert.That(xid.Format, Is.EqualTo(1));
            Assert.That(xid.Format1SenderIsPrimary, Is.False);
            Assert.That(xid.TwoWaySimultaneous, Is.True);
            Assert.That(xid.SegmentAssembly, Is.EqualTo(1));
            Assert.That(xid.MaximumReceive, Is.EqualTo(265));
            Assert.That(xid.Profile, Is.EqualTo(0));
            Assert.That(xid.MaximumOutstanding, Is.EqualTo(7));
            Assert.That(xid.AssignedAddress.ToArray(), Is.EqualTo(new byte[] { 0xC1 }));
            Assert.That(xid.Describe(), Is.EqualTo(
                "XID format 1, PU T2, block X'017' ID X'00001', length 20, sender is secondary, two-way simultaneous, max receive 265, window 7 (modulo 8), assigns address X'C1'"));

            field[8] = 0x20;
            Assert.That(SnaXid.TryDecode(field, out SnaXid primary), Is.True);
            Assert.That(primary.Format1SenderIsPrimary, Is.True);
            Assert.That(primary.TwoWaySimultaneous, Is.False);
        }

        /// <summary>
        /// Format 2 (pages 4-199 to 4-202): TG, maximum PIU, subarea, load module name, SDLC part.
        /// </summary>
        [Test]
        public void Xid_Format2()
        {
            byte[] field =
            {
                0x24, 39, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0xB0,                   // byte 8: TG active, whole BIUs only
                0x08,                   // byte 9: FID4
                0x00,
                0x07, 0xD0,             // bytes 11-12: 2000
                0x01,                   // byte 13: TG 1
                0x00, 0x00, 0x00, 0x03, // bytes 14-17: subarea 3
                0x00, 0x00,
                0xD5, 0xC3, 0xD7, 0xF3, 0xF7, 0xF0, 0xF5, 0x40, // bytes 20-27: "NCP3705 "
                0x00, 0x00,
                0x01,                   // byte 30: SDLC
                0x31,                   // byte 31: can be secondary or primary, two-way simultaneous
                0x01, 0x09,             // bytes 32-33: 265
                0x00, 0x00, 0x00, 0x00,
                0x7F,                   // byte 38: window 127
            };
            Assert.That(SnaXid.TryDecode(field, out SnaXid xid), Is.True);
            Assert.That(xid.Format, Is.EqualTo(2));
            Assert.That(xid.NodeType, Is.EqualTo(4));
            Assert.That(xid.SegmentAssembly, Is.EqualTo(3));
            Assert.That(xid.MaximumPiu, Is.EqualTo(2000));
            Assert.That(xid.TransmissionGroup, Is.EqualTo(1));
            Assert.That(xid.SubareaAddress, Is.EqualTo(3u));
            Assert.That(xid.DlcType, Is.EqualTo(1));
            Assert.That(xid.MaximumReceive, Is.EqualTo(265));
            Assert.That(xid.MaximumOutstanding, Is.EqualTo(127));
            Assert.That(xid.Describe(), Is.EqualTo(
                "XID format 2, subarea node (PU T4 or T5), block X'000' ID X'00000', length 39, TG active, max PIU 2000, TG 1, subarea 3, IPL module NCP3705, SDLC, two-way simultaneous, max receive 265, window 127 (modulo 128)"));
        }

        /// <summary>
        /// Format 3 (GA27-3136-10 pages 2-4 to 2-7): DLC type, role, ABM, BTU size and window.
        /// </summary>
        [Test]
        public void Xid_Format3()
        {
            byte[] field =
            {
                0x32, 28, 0x01, 0x70, 0x00, 0x02, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x01,           // byte 17: SDLC
                10,             // byte 18: DLC dependent section length
                0x70,           // byte 19: ABM capable, role negotiable, two-way alternating
                0x00,
                0x04, 0x00,     // bytes 21-22: 1024
                0x00,
                0x20,           // byte 24: SIM and RIM supported
                0x00, 0x00,
                0x07,           // byte 27: window 7
            };
            Assert.That(SnaXid.TryDecode(field, out SnaXid xid), Is.True);
            Assert.That(xid.Format, Is.EqualTo(3));
            Assert.That(xid.DlcType, Is.EqualTo(1));
            Assert.That(xid.MaximumReceive, Is.EqualTo(1024));
            Assert.That(xid.MaximumOutstanding, Is.EqualTo(7));
            Assert.That(xid.TwoWaySimultaneous, Is.False);
            Assert.That(xid.Describe(), Is.EqualTo(
                "XID format 3, PU T2, block X'017' ID X'00002', length 28, role negotiable, ABM capable, SDLC, two-way alternating, max receive 1024, window 7 (modulo 8)"));
            Assert.That(SnaXid.TryDecode(new byte[] { 0x32, 40, 0, 0, 0, 0, 0, 0 }, out _), Is.False);
        }

        /// <summary>
        /// The LU 2 BIND, every field against the manual layout.
        /// </summary>
        [Test]
        public void Bind_Lu2FieldsMatchTheManual()
        {
            Assert.That(SnaBind.TryDecode(Lu2Bind, out SnaBind bind), Is.True);

            // Byte 1: format 0, type 0001 nonnegotiable. Bytes 2-3: FM profile 3, TS profile 3.
            Assert.That(bind.Format, Is.EqualTo(0));
            Assert.That(bind.Nonnegotiable, Is.True);
            Assert.That(bind.FmProfile, Is.EqualTo(3));
            Assert.That(bind.TsProfile, Is.EqualTo(3));

            // Byte 4 X'B1' = 1011 0001: multiple-RU chains, immediate mode, definite or exception, may send EB.
            Assert.That(bind.Primary.MultipleRuChains, Is.True);
            Assert.That(bind.Primary.DelayedRequestMode, Is.False);
            Assert.That(bind.Primary.ChainResponse, Is.EqualTo(3));
            Assert.That(bind.Primary.TwoPhaseCommit, Is.False);
            Assert.That(bind.Primary.Compression, Is.False);
            Assert.That(bind.Primary.MaySendEndBracket, Is.True);

            // Byte 5 X'90' = 1001 0000: multiple-RU chains, immediate mode, exception response, no EB.
            Assert.That(bind.Secondary.MultipleRuChains, Is.True);
            Assert.That(bind.Secondary.DelayedRequestMode, Is.False);
            Assert.That(bind.Secondary.ChainResponse, Is.EqualTo(1));
            Assert.That(bind.Secondary.MaySendEndBracket, Is.False);

            // Byte 6 X'30' = 0011 0000: no FM headers, brackets with reset state BETB, rule 1.
            Assert.That(bind.FmHeaders, Is.False);
            Assert.That(bind.BracketsUsed, Is.True);
            Assert.That(bind.BracketResetBetweenBrackets, Is.True);
            Assert.That(bind.BracketRule1, Is.True);
            Assert.That(bind.AlternateCode, Is.False);

            // Byte 7 X'80' = 10..: half-duplex flip-flop, contention loser recovers, secondary wins, secondary sends first.
            Assert.That(bind.SendReceiveMode, Is.EqualTo(2));
            Assert.That(bind.SymmetricRecovery, Is.False);
            Assert.That(bind.PrimaryContentionWinner, Is.False);
            Assert.That(bind.PrimarySendsFirst, Is.False);

            // Bytes 8, 9, 12, 13: no pacing. Bytes 10-11 X'87' = 8 * 2**7 = 1024.
            Assert.That(bind.SecondarySendWindow, Is.EqualTo(0));
            Assert.That(bind.SecondaryReceiveWindow, Is.EqualTo(0));
            Assert.That(bind.PrimarySendWindow, Is.EqualTo(0));
            Assert.That(bind.PrimaryReceiveWindow, Is.EqualTo(0));
            Assert.That(bind.SecondaryMaxRu, Is.EqualTo(1024));
            Assert.That(bind.PrimaryMaxRu, Is.EqualTo(1024));

            // Byte 14: LU type 2. Byte 24 X'02': base model 2 default, 24 x 80.
            Assert.That(bind.LuType, Is.EqualTo(2));
            Assert.That(bind.Lu2ScreenSize, Is.EqualTo((24, 80)));

            // Byte 26 X'00': no cryptography, and nothing after it.
            Assert.That(bind.SessionCryptography, Is.EqualTo(0));
            Assert.That(bind.PrimaryLuName.Length, Is.EqualTo(0));

            Assert.That(bind.Describe(), Is.EqualTo(
                "BIND nonnegotiable, FM profile 3, TS profile 3\n" +
                "  primary: multiple-RU chains, immediate request mode, chains ask for definite or exception response, may send EB\n" +
                "  secondary: multiple-RU chains, immediate request mode, chains ask for exception response, will not send EB\n" +
                "  common: FM headers not allowed, brackets used, reset state BETB, rule 1 (conditional termination), half-duplex flip-flop, contention loser recovers, secondary wins contention, secondary sends first\n" +
                "  pacing: secondary send 0 receive 0, primary send 0 receive 0\n" +
                "  max RU: secondary sends 1024, primary sends 1024\n" +
                "  LU type 2, screen 24x80\n" +
                "  cryptography: none"));
        }

        /// <summary>
        /// RU size encoding (page 4-24) and the extended screen sizes (GA23-0061-2 Figure 1-11).
        /// </summary>
        [Test]
        public void Bind_RuSizesAndExtendedScreen()
        {
            Assert.That(SnaBind.RuSize(0x00), Is.EqualTo(0));
            Assert.That(SnaBind.RuSize(0x85), Is.EqualTo(256));
            Assert.That(SnaBind.RuSize(0xF8), Is.EqualTo(3840));
            Assert.That(SnaBind.RuSize(0x75), Is.EqualTo(0));

            byte[] extended = (byte[])Lu2Bind.Clone();
            extended[20] = 24; extended[21] = 80; extended[22] = 32; extended[23] = 80; extended[24] = 0x7F;
            Assert.That(SnaBind.TryDecode(extended, out SnaBind alt), Is.True);
            Assert.That(alt.Lu2ScreenSize, Is.EqualTo((32, 80)));
            extended[24] = 0x7E;
            Assert.That(SnaBind.TryDecode(extended, out SnaBind def), Is.True);
            Assert.That(def.Lu2ScreenSize, Is.EqualTo((24, 80)));
            extended[24] = 0x01;
            Assert.That(SnaBind.TryDecode(extended, out SnaBind model1), Is.True);
            Assert.That(model1.Lu2ScreenSize, Is.EqualTo((12, 40)));
        }

        /// <summary>
        /// The names after byte 26 (page 4-27): primary LU name, user data, URC, secondary LU name.
        /// </summary>
        [Test]
        public void Bind_NamesAfterTheFixedPart()
        {
            byte[] bind = new byte[Lu2Bind.Length + 6 + 1 + 1 + 6];
            Lu2Bind.CopyTo(bind, 0);
            int i = Lu2Bind.Length;
            bind[i++] = 5; bind[i++] = 0xC3; bind[i++] = 0xC9; bind[i++] = 0xC3; bind[i++] = 0xE2; bind[i++] = 0xF1; // CICS1
            bind[i++] = 0;   // no user data
            bind[i++] = 0;   // no URC
            bind[i++] = 5; bind[i++] = 0xD3; bind[i++] = 0xE4; bind[i++] = 0xF0; bind[i++] = 0xF0; bind[i++] = 0xF2; // LU002
            Assert.That(SnaBind.TryDecode(bind, out SnaBind decoded), Is.True);
            Assert.That(SnaEbcdic.Decode(decoded.PrimaryLuName), Is.EqualTo("CICS1"));
            Assert.That(decoded.UserData.Length, Is.EqualTo(0));
            Assert.That(SnaEbcdic.Decode(decoded.SecondaryLuName), Is.EqualTo("LU002"));
            Assert.That(decoded.Describe(), Does.EndWith("\n  primary LU CICS1\n  secondary LU LU002"));
            Assert.That(SnaBind.TryDecode(new byte[25], out _), Is.False);
        }

        /// <summary>
        /// A BIND inside a PIU is decoded in the PIU text.
        /// </summary>
        [Test]
        public void Piu_BindIsDecoded()
        {
            byte[] piu = new byte[6 + 3 + Lu2Bind.Length];
            piu[0] = 0x2D; piu[2] = 0x02; piu[5] = 0x01;
            piu[6] = 0x6B; piu[7] = 0x80;
            Lu2Bind.CopyTo(piu, 9);
            Assert.That(SnaPiu.TryDecode(piu, out SnaPiu decoded), Is.True);
            Assert.That(decoded.Describe(), Does.Contain("RU: BIND (BIND SESSION), 27 bytes\nBIND nonnegotiable"));
        }
    }
}
