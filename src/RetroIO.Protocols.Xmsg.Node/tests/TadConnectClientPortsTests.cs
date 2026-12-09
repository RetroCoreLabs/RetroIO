//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using RetroIO.Protocols.Xmsg.Node.Tad;
using RetroIO.Protocols.Xmsg;
using Xunit;

namespace RetroIO.Protocols.Xmsg.Node.Tests
{
    /// <summary>
    /// The connect-to client sends to the far side's ports as the far side names them, never to fixed numbers.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The frames are copied byte for byte from a real CONNECT-TO between two real SINTRAN III systems, 100 (A,
    /// CONNECT-TO on port 0571) and 200 (B, TADADM on port 04D5): nd-lang
    /// docs/measurements/connect-to-remote-lane2-2026-12-08.md, rows 3, 5 and 7.
    /// </para>
    /// <para>
    /// Before 2026-12-09 the client sent the TAD open to 0156 and the TAD's input to 0211, the ports one D102
    /// happened to use. Against sintranx (TADADM on 00CC) the open then went to a port nobody had named, and
    /// `connect N` could reach no system (docs/measurements/retroserver-sintranx-2026-12-08.md, section 4 rows 4
    /// and 5).
    /// </para>
    /// </remarks>
    public sealed class TadConnectClientPortsTests
    {
        // Row 3, 854.255 B>A: TADADM's answer to the letter, from 200:04D5 to 100:0571.
        private const string TadadmAnswer =
            "2113000E006400C800040400D9AE" + "210086400064057100C804D50400" + "00410008010200000202000A";

        // Row 7, 854.456 B>A: the 7CORS accept; 07 05 00 00 C8 05 68 names the TAD 200:0568.
        private const string CorsAccept =
            "2113000E006400C800050400D9AD" + "210086400064057100C804D50400"
            + "000000180007050000C805681F034C0000000B02030015020108FF00";

        /// <summary>
        /// The TAD open goes to the port TADADM answered from (04D5), and the input to the TAD the 7CORS names
        /// (0568).
        /// </summary>
        [Fact]
        public void TheOpen_GoesToTadadmsPort_AndInput_ToTheTadTheAcceptNames()
        {
            TadConnectClient client = new TadConnectClient(100, 200, 0x0571, seed: 0x14);

            client.NoteServerFrame(XmsgFrame.Parse(Convert.FromHexString(TadadmAnswer)));
            Assert.Equal(0x04D5, client.TadadmPort);
            Assert.Equal(0x04D5, client.BuildSessionSetup().SubHeader!.DestinationPort);

            client.NoteServerFrame(XmsgFrame.Parse(Convert.FromHexString(CorsAccept)));
            Assert.Equal(0x0568, client.ServerSessionPort);
            Assert.Equal(0x0568, client.BuildInput("SYSTEM").SubHeader!.DestinationPort);
        }
    }
}
