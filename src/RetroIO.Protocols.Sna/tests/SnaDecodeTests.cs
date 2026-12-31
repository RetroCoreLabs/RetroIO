//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using NUnit.Framework;

namespace RetroIO.Protocols.Sna.Tests
{
    /// <summary>
    /// Transmission header, request header, request names, sense data and PIU text tests. Expected
    /// values come from GA27-3136-5 (page numbers in each test).
    /// </summary>
    [TestFixture]
    public sealed class SnaDecodeTests
    {
        /// <summary>
        /// FID2 (pages 2-5): byte 0 FID/mapping/EFI, DAF' in byte 2, OAF' in byte 3, SNF in bytes 4-5.
        /// </summary>
        [Test]
        public void Fid2_AllFieldsAreRead()
        {
            byte[] piu = { 0x2D, 0x00, 0x02, 0x00, 0x12, 0x34 };
            Assert.That(SnaTransmissionHeader.TryDecode(piu, out SnaTransmissionHeader th), Is.True);
            Assert.That(th.Fid, Is.EqualTo(SnaFid.Fid2));
            Assert.That(th.Length, Is.EqualTo(6));
            Assert.That(th.Mapping, Is.EqualTo(SnaMapping.Only));
            Assert.That(th.Expedited, Is.True);
            Assert.That(th.Destination, Is.EqualTo(2));
            Assert.That(th.Origin, Is.EqualTo(0));
            Assert.That(th.SequenceNumber, Is.EqualTo(0x1234));
            Assert.That(th.ToString(), Is.EqualTo("FID2, only segment, expedited, DAF' 2, OAF' 0, SNF 4660"));
        }

        /// <summary>
        /// FID2 mapping field values: first, middle, last.
        /// </summary>
        [Test]
        public void Fid2_MappingField()
        {
            Assert.That(SnaTransmissionHeader.TryDecode(new byte[] { 0x28, 0, 0, 0, 0, 0 }, out SnaTransmissionHeader first), Is.True);
            Assert.That(first.Mapping, Is.EqualTo(SnaMapping.First));
            Assert.That(SnaTransmissionHeader.TryDecode(new byte[] { 0x20, 0, 0, 0, 0, 0 }, out SnaTransmissionHeader middle), Is.True);
            Assert.That(middle.Mapping, Is.EqualTo(SnaMapping.Middle));
            Assert.That(SnaTransmissionHeader.TryDecode(new byte[] { 0x24, 0, 0, 0, 0, 0 }, out SnaTransmissionHeader last), Is.True);
            Assert.That(last.Mapping, Is.EqualTo(SnaMapping.Last));
            Assert.That(last.Expedited, Is.False);
        }

        /// <summary>
        /// FID4 (pages 2-6 to 2-8): routes, subareas, element addresses, counts and byte 16.
        /// </summary>
        [Test]
        public void Fid4_AllFieldsAreRead()
        {
            byte[] piu = new byte[26];
            piu[0] = 0x4D;                // FID4, TG sweep, ER/VR support, network priority
            piu[2] = 0x21;                // IERN 2, ERN 1
            piu[3] = 0x32;                // VRN 3, TPF 2 (high)
            piu[4] = 0x80 | 0x05;         // VR change window decrement, TG SNF high bits 5
            piu[5] = 0x67;                // TG SNF X'567'
            piu[6] = 0x80 | 0x01;         // VR pacing request, VR SNF high bits 1
            piu[7] = 0x23;                // VR SNF X'123'
            piu[11] = 0x03;               // DSAF 3
            piu[15] = 0x01;               // OSAF 1
            piu[16] = 0x1C;               // SNAI, mapping only, normal flow
            piu[18] = 0x00; piu[19] = 0x42;   // DEF
            piu[20] = 0x00; piu[21] = 0x01;   // OEF
            piu[22] = 0x00; piu[23] = 0x07;   // SNF
            piu[24] = 0x00; piu[25] = 0x10;   // DCF
            Assert.That(SnaTransmissionHeader.TryDecode(piu, out SnaTransmissionHeader th), Is.True);
            Assert.That(th.Fid, Is.EqualTo(SnaFid.Fid4));
            Assert.That(th.Length, Is.EqualTo(26));
            Assert.That(th.TgSweep, Is.True);
            Assert.That(th.ErVrSupport, Is.True);
            Assert.That(th.VrPacingCountZero, Is.False);
            Assert.That(th.NetworkPriority, Is.True);
            Assert.That(th.InitialExplicitRoute, Is.EqualTo(2));
            Assert.That(th.ExplicitRoute, Is.EqualTo(1));
            Assert.That(th.VirtualRoute, Is.EqualTo(3));
            Assert.That(th.TransmissionPriority, Is.EqualTo(2));
            Assert.That(th.VrChangeWindowDecrement, Is.True);
            Assert.That(th.TgSequenceNumber, Is.EqualTo(0x567));
            Assert.That(th.VrPacingRequest, Is.True);
            Assert.That(th.VrSendSequenceNumber, Is.EqualTo(0x123));
            Assert.That(th.DestinationSubarea, Is.EqualTo(3u));
            Assert.That(th.OriginSubarea, Is.EqualTo(1u));
            Assert.That(th.SnaIndicator, Is.True);
            Assert.That(th.Mapping, Is.EqualTo(SnaMapping.Only));
            Assert.That(th.Expedited, Is.False);
            Assert.That(th.Destination, Is.EqualTo(0x42));
            Assert.That(th.Origin, Is.EqualTo(1));
            Assert.That(th.SequenceNumber, Is.EqualTo(7));
            Assert.That(th.DataCount, Is.EqualTo(16));
        }

        /// <summary>
        /// FID0, FID1 and FID3 are recognised with their lengths; reserved FIDs are refused.
        /// </summary>
        [Test]
        public void OtherFids_AreRecognised()
        {
            byte[] fid1 = { 0x1C, 0x00, 0x00, 0x05, 0x00, 0x01, 0x00, 0x09, 0x00, 0x03 };
            Assert.That(SnaTransmissionHeader.TryDecode(fid1, out SnaTransmissionHeader th1), Is.True);
            Assert.That(th1.Fid, Is.EqualTo(SnaFid.Fid1));
            Assert.That(th1.Length, Is.EqualTo(10));
            Assert.That(th1.Destination, Is.EqualTo(5));
            Assert.That(th1.Origin, Is.EqualTo(1));
            Assert.That(th1.SequenceNumber, Is.EqualTo(9));
            Assert.That(th1.DataCount, Is.EqualTo(3));

            Assert.That(SnaTransmissionHeader.TryDecode(new byte[10], out SnaTransmissionHeader th0), Is.True);
            Assert.That(th0.Fid, Is.EqualTo(SnaFid.Fid0));

            Assert.That(SnaTransmissionHeader.TryDecode(new byte[] { 0x3C, 0x01 }, out SnaTransmissionHeader th3), Is.True);
            Assert.That(th3.Fid, Is.EqualTo(SnaFid.Fid3));
            Assert.That(th3.Length, Is.EqualTo(2));
            Assert.That(th3.LocalSessionId, Is.EqualTo(0x01));

            Assert.That(SnaTransmissionHeader.TryDecode(new byte[] { 0x50, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, out _), Is.False);
            Assert.That(SnaTransmissionHeader.TryDecode(new byte[] { 0x2C, 0, 0 }, out _), Is.False);
        }

        /// <summary>
        /// Every RH bit of a request, one at a time (pages 3-1 to 3-7).
        /// </summary>
        [Test]
        public void RequestHeader_EveryRequestBitIsNamed()
        {
            SnaRequestHeader rh = new SnaRequestHeader(0x6B, 0x80, 0x00);
            Assert.That(rh.IsResponse, Is.False);
            Assert.That(rh.Category, Is.EqualTo(SnaRuCategory.SessionControl));
            Assert.That(rh.FormatIndicator, Is.True);
            Assert.That(rh.SenseDataIncluded, Is.False);
            Assert.That(rh.BeginChain, Is.True);
            Assert.That(rh.EndChain, Is.True);
            Assert.That(rh.DefiniteResponse1, Is.True);
            Assert.That(rh.ToString(), Is.EqualTo("request, SC, FI, only in chain, definite response (DR1)"));

            Assert.That(new SnaRequestHeader(0x20, 0, 0).Category, Is.EqualTo(SnaRuCategory.NetworkControl));
            Assert.That(new SnaRequestHeader(0x40, 0, 0).Category, Is.EqualTo(SnaRuCategory.DataFlowControl));
            Assert.That(new SnaRequestHeader(0x00, 0, 0).Category, Is.EqualTo(SnaRuCategory.FunctionManagementData));
            Assert.That(new SnaRequestHeader(0x04, 0, 0).SenseDataIncluded, Is.True);
            Assert.That(new SnaRequestHeader(0, 0x20, 0).DefiniteResponse2, Is.True);
            Assert.That(new SnaRequestHeader(0, 0x10, 0).ExceptionResponse, Is.True);
            Assert.That(new SnaRequestHeader(0, 0x02, 0).QueuedResponse, Is.True);
            Assert.That(new SnaRequestHeader(0, 0x01, 0).Pacing, Is.True);
            Assert.That(new SnaRequestHeader(0, 0, 0x80).BeginBracket, Is.True);
            Assert.That(new SnaRequestHeader(0, 0, 0x40).EndBracket, Is.True);
            Assert.That(new SnaRequestHeader(0, 0, 0x20).ChangeDirection, Is.True);
            Assert.That(new SnaRequestHeader(0, 0, 0x08).CodeSelection, Is.True);
            Assert.That(new SnaRequestHeader(0, 0, 0x04).Enciphered, Is.True);
            Assert.That(new SnaRequestHeader(0, 0, 0x02).Padded, Is.True);
            Assert.That(new SnaRequestHeader(0x02, 0, 0).ToString(), Does.Contain("first in chain"));
            Assert.That(new SnaRequestHeader(0x00, 0, 0).ToString(), Does.Contain("middle of chain"));
            Assert.That(new SnaRequestHeader(0x01, 0, 0).ToString(), Does.Contain("last in chain"));
            Assert.That(new SnaRequestHeader(0x03, 0x90, 0xA0).ToString(),
                Is.EqualTo("request, FMD, only in chain, exception response (DR1), begin bracket, change direction"));
        }

        /// <summary>
        /// Reserved bits are reported, and the response bits are read as response bits.
        /// </summary>
        [Test]
        public void RequestHeader_ResponseAndReservedBits()
        {
            SnaRequestHeader positive = new SnaRequestHeader(0xEB, 0x80, 0x00);
            Assert.That(positive.IsResponse, Is.True);
            Assert.That(positive.Negative, Is.False);
            Assert.That(positive.ToString(), Is.EqualTo("positive response, SC, FI, only in chain, DR1"));

            SnaRequestHeader negative = new SnaRequestHeader(0xEF, 0x90, 0x00);
            Assert.That(negative.Negative, Is.True);
            Assert.That(negative.ExceptionResponse, Is.False);
            Assert.That(negative.ToString(), Is.EqualTo("negative response, SC, FI, sense data included, only in chain, DR1"));

            Assert.That(new SnaRequestHeader(0x10, 0, 0).ToString(), Does.Contain("reserved bits set (X'100000')"));
            Assert.That(new SnaRequestHeader(0, 0, 0x01).ToString(), Does.Contain("reserved bits set"));
        }

        /// <summary>
        /// Every request name the brief lists, by category and code (page 4-13 and pages 4-10 to 4-12).
        /// </summary>
        /// <param name="category">
        /// The RU category.
        /// </param>
        /// <param name="code">
        /// The request code or NS header.
        /// </param>
        /// <param name="name">
        /// The expected abbreviation.
        /// </param>
        [TestCase(SnaRuCategory.SessionControl, 0x11u, "ACTPU")]
        [TestCase(SnaRuCategory.SessionControl, 0x12u, "DACTPU")]
        [TestCase(SnaRuCategory.SessionControl, 0x0Du, "ACTLU")]
        [TestCase(SnaRuCategory.SessionControl, 0x0Eu, "DACTLU")]
        [TestCase(SnaRuCategory.SessionControl, 0x31u, "BIND")]
        [TestCase(SnaRuCategory.SessionControl, 0x32u, "UNBIND")]
        [TestCase(SnaRuCategory.SessionControl, 0xA0u, "SDT")]
        [TestCase(SnaRuCategory.SessionControl, 0xA1u, "CLEAR")]
        [TestCase(SnaRuCategory.SessionControl, 0xA3u, "RQR")]
        [TestCase(SnaRuCategory.SessionControl, 0xA2u, "STSN")]
        [TestCase(SnaRuCategory.SessionControl, 0xC0u, "CRV")]
        [TestCase(SnaRuCategory.SessionControl, 0x14u, "ACTCDRM")]
        [TestCase(SnaRuCategory.SessionControl, 0x15u, "DACTCDRM")]
        [TestCase(SnaRuCategory.DataFlowControl, 0x84u, "CHASE")]
        [TestCase(SnaRuCategory.DataFlowControl, 0xC0u, "SHUTD")]
        [TestCase(SnaRuCategory.DataFlowControl, 0xC1u, "SHUTC")]
        [TestCase(SnaRuCategory.DataFlowControl, 0xC2u, "RSHUTD")]
        [TestCase(SnaRuCategory.DataFlowControl, 0x04u, "LUSTAT")]
        [TestCase(SnaRuCategory.DataFlowControl, 0xC9u, "SIG")]
        [TestCase(SnaRuCategory.DataFlowControl, 0xC8u, "BID")]
        [TestCase(SnaRuCategory.DataFlowControl, 0x05u, "RTR")]
        [TestCase(SnaRuCategory.DataFlowControl, 0x83u, "CANCEL")]
        [TestCase(SnaRuCategory.DataFlowControl, 0x80u, "QEC")]
        [TestCase(SnaRuCategory.DataFlowControl, 0x81u, "QC")]
        [TestCase(SnaRuCategory.DataFlowControl, 0x82u, "RELQ")]
        [TestCase(SnaRuCategory.DataFlowControl, 0x70u, "BIS")]
        [TestCase(SnaRuCategory.DataFlowControl, 0x71u, "SBI")]
        [TestCase(SnaRuCategory.NetworkControl, 0x0Du, "NC-ACTVR")]
        [TestCase(SnaRuCategory.NetworkControl, 0x05u, "LSA")]
        [TestCase(SnaRuCategory.FunctionManagementData, 0x810620u, "NOTIFY")]
        [TestCase(SnaRuCategory.FunctionManagementData, 0x818620u, "NOTIFY")]
        [TestCase(SnaRuCategory.FunctionManagementData, 0x010681u, "INIT-SELF")]
        [TestCase(SnaRuCategory.FunctionManagementData, 0x810681u, "INIT-SELF")]
        [TestCase(SnaRuCategory.FunctionManagementData, 0x010683u, "TERM-SELF")]
        [TestCase(SnaRuCategory.FunctionManagementData, 0x810683u, "TERM-SELF")]
        [TestCase(SnaRuCategory.FunctionManagementData, 0x810601u, "CINIT")]
        [TestCase(SnaRuCategory.FunctionManagementData, 0x810602u, "CTERM")]
        [TestCase(SnaRuCategory.FunctionManagementData, 0x010201u, "CONTACT")]
        [TestCase(SnaRuCategory.FunctionManagementData, 0x010280u, "CONTACTED")]
        [TestCase(SnaRuCategory.FunctionManagementData, 0x010202u, "DISCONTACT")]
        [TestCase(SnaRuCategory.FunctionManagementData, 0x010281u, "INOP")]
        [TestCase(SnaRuCategory.FunctionManagementData, 0x41038Du, "NMVT")]
        [TestCase(SnaRuCategory.FunctionManagementData, 0x810629u, "CLEANUP")]
        [TestCase(SnaRuCategory.FunctionManagementData, 0x810686u, "SESSST")]
        [TestCase(SnaRuCategory.FunctionManagementData, 0x810688u, "SESSEND")]
        [TestCase(SnaRuCategory.FunctionManagementData, 0x810685u, "BINDF")]
        [TestCase(SnaRuCategory.FunctionManagementData, 0x810687u, "UNBINDF")]
        public void RequestCodes_NameEveryListedRequest(SnaRuCategory category, uint code, string name)
        {
            Assert.That(SnaRequestCodes.TryLookup(category, code, out SnaRequestInfo info), Is.True);
            Assert.That(info.Name, Is.EqualTo(name));
            Assert.That(info.Category, Is.EqualTo(category));
        }

        /// <summary>
        /// SIGNAL is the full name of SIG; every table entry is found again by its own code, and no
        /// category holds the same code twice.
        /// </summary>
        [Test]
        public void RequestCodes_TableIsConsistent()
        {
            Assert.That(SnaRequestCodes.TryFind("SIG", out SnaRequestInfo sig), Is.True);
            Assert.That(sig.FullName, Is.EqualTo("SIGNAL"));
            ReadOnlySpan<SnaRequestInfo> all = SnaRequestCodes.All;
            Assert.That(all.Length, Is.EqualTo(131));
            for (int i = 0; i < all.Length; i++)
            {
                Assert.That(SnaRequestCodes.TryLookup(all[i].Category, all[i].Code, out SnaRequestInfo found), Is.True);
                Assert.That(found.Name, Is.EqualTo(all[i].Name));
                Assert.That(found.FullName, Is.EqualTo(all[i].FullName), "category " + all[i].Category + " code " + all[i].Code.ToString("X"));
                Assert.That(all[i].Page, Does.StartWith("4-"));
            }
        }

        /// <summary>
        /// The same code names different requests in different categories (page 4-10).
        /// </summary>
        [Test]
        public void RequestCodes_CategoryDecides()
        {
            Assert.That(SnaRequestCodes.TryLookup(SnaRuCategory.SessionControl, new byte[] { 0x0D }, out SnaRequestInfo sc), Is.True);
            Assert.That(sc.Name, Is.EqualTo("ACTLU"));
            Assert.That(SnaRequestCodes.TryLookup(SnaRuCategory.NetworkControl, new byte[] { 0x0D }, out SnaRequestInfo nc), Is.True);
            Assert.That(nc.Name, Is.EqualTo("NC-ACTVR"));
            Assert.That(SnaRequestCodes.TryLookup(SnaRuCategory.FunctionManagementData, new byte[] { 0x81, 0x06 }, out _), Is.False);
            Assert.That(SnaRequestCodes.TryLookup(SnaRuCategory.SessionControl, new byte[] { 0x99 }, out _), Is.False);
        }

        /// <summary>
        /// Sense data: category, modifier and title (chapter 8).
        /// </summary>
        [Test]
        public void Sense_IsNamed()
        {
            Assert.That(SnaSense.TryDecode(new byte[] { 0x08, 0x01, 0x00, 0x00 }, out SnaSense sense), Is.True);
            Assert.That(sense.Category, Is.EqualTo(0x08));
            Assert.That(sense.Modifier, Is.EqualTo(0x01));
            Assert.That(sense.Code, Is.EqualTo(0x0801));
            Assert.That(sense.ToString(), Is.EqualTo("X'08010000' request reject: resource not available"));
            Assert.That(new SnaSense(0x10030000).ToString(), Is.EqualTo("X'10030000' request error: function not supported"));
            Assert.That(new SnaSense(0x20010000).ToString(), Is.EqualTo("X'20010000' state error: sequence number"));
            Assert.That(new SnaSense(0x40010000).ToString(), Is.EqualTo("X'40010000' request header usage error: invalid SC or NC RH"));
            Assert.That(new SnaSense(0x80050000).ToString(), Is.EqualTo("X'80050000' path error: no session"));
            Assert.That(new SnaSense(0x08210000).ToString(), Does.EndWith("invalid session parameters"));
            Assert.That(new SnaSense(0x00001234).ToString(), Is.EqualTo("X'00001234' user sense data only (user sense data X'1234')"));
            Assert.That(new SnaSense(0x08FF0000).ToString(), Does.EndWith("modifier X'FF' not in the table"));
            Assert.That(SnaSense.TryDecode(new byte[] { 0x08, 0x01, 0x00 }, out _), Is.False);
        }

        /// <summary>
        /// An ACTPU request PIU on FID2, in plain words.
        /// </summary>
        [Test]
        public void Piu_ActpuRequestText()
        {
            byte[] piu = { 0x2D, 0x00, 0x00, 0x00, 0x00, 0x01, 0x6B, 0x80, 0x00, 0x11, 0x01, 0x01, 0x05, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01 };
            Assert.That(SnaPiu.TryDecode(piu, out SnaPiu decoded), Is.True);
            Assert.That(decoded.HasRequestHeader, Is.True);
            Assert.That(decoded.TryName(out SnaRequestInfo info), Is.True);
            Assert.That(info.Name, Is.EqualTo("ACTPU"));
            Assert.That(decoded.Describe(), Is.EqualTo(
                "TH: FID2, only segment, expedited, DAF' 0, OAF' 0, SNF 1\n" +
                "RH: request, SC, FI, only in chain, definite response (DR1)\n" +
                "RU: ACTPU (ACTIVATE PHYSICAL UNIT), 10 bytes"));
        }

        /// <summary>
        /// A positive and a negative response PIU: the code after the sense data names the request.
        /// </summary>
        [Test]
        public void Piu_ResponsesText()
        {
            byte[] positive = { 0x2D, 0x00, 0x00, 0x00, 0x00, 0x01, 0xEB, 0x80, 0x00, 0x0D };
            Assert.That(SnaPiu.TryDecode(positive, out SnaPiu pos), Is.True);
            Assert.That(pos.Describe(), Does.EndWith("RU: +RSP(ACTLU) to ACTIVATE LOGICAL UNIT, 1 bytes"));

            byte[] negative = { 0x2D, 0x00, 0x00, 0x00, 0x00, 0x02, 0xEF, 0x90, 0x00, 0x08, 0x21, 0x00, 0x00, 0x31 };
            Assert.That(SnaPiu.TryDecode(negative, out SnaPiu neg), Is.True);
            Assert.That(neg.Describe(), Does.EndWith(
                "RU: -RSP(BIND) to BIND SESSION, 5 bytes\nsense: X'08210000' request reject: invalid session parameters"));
        }

        /// <summary>
        /// A middle segment carries no RH; an LU-LU data RU is shown as data.
        /// </summary>
        [Test]
        public void Piu_SegmentAndData()
        {
            Assert.That(SnaPiu.TryDecode(new byte[] { 0x20, 0, 2, 1, 0, 3, 0xC1, 0xC2 }, out SnaPiu middle), Is.True);
            Assert.That(middle.HasRequestHeader, Is.False);
            Assert.That(middle.Describe(), Does.EndWith("RU segment: 2 bytes"));

            Assert.That(SnaPiu.TryDecode(new byte[] { 0x2C, 0, 2, 1, 0, 3, 0x03, 0x80, 0x00, 0xF5, 0xC3 }, out SnaPiu data), Is.True);
            Assert.That(data.TryName(out _), Is.False);
            Assert.That(data.Describe(), Does.EndWith("RU: FMD data, 2 bytes"));
            Assert.That(SnaPiu.TryDecode(new byte[] { 0x2C, 0, 2, 1, 0, 3, 0x03 }, out _), Is.False);
        }
    }
}
