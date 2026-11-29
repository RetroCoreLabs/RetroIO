//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using RetroIO.Protocols.Xmsg.Fa;
using Xunit;

namespace RetroIO.Protocols.Xmsg.Tests
{
    /// <summary>
    /// The three walk values ahead of each entry in a reply from a real SINTRAN file server,
    /// from frames D100 sent to system 19999 on 2026-11-29.
    /// </summary>
    public sealed class FaListWalkReplyTests
    {
        // SYSTEM's entry PHILIPS-S, the first of its three versions.
        private const string PhilipsVersion3 =
            "2113000E4E1F006401A400628E55210082844E1F0212006406CA006207F00002CA0090BB92000C9200CBF200028C4BA20000A200C9A20003B04080005048494C4950532D53270000000000002700000000C900F21CFF000403D9000000C900000000C2FB6103000000000000000000000000FFFFFFFF000078DAF200FF00";

        // The same walk, PHILIPS-S version 1.
        private const string PhilipsVersion1 =
            "2113000E4E1F0064020600628DF3210082844E1F0212006406CA006207F00002FB0090BB92000C9200FCF200028C4BA20000A200FAA20001B04080005048494C4950532D53270000000000002700000000F200FA1CFF000403D9000000FA00000000C2EE1ACE000000000000000000000000FFFFFFFF000078DAF200FF00";

        [Fact]
        public void Reply_GivesAreaPositionAndVersion()
        {
            Assert.True(FaListFilesCodec.TryReadReplyPosition(Qform(PhilipsVersion3), out ushort area, out ushort position, out ushort version));
            Assert.Equal(0, area);
            Assert.Equal(0x00C9, position);
            Assert.Equal(3, version);

            Assert.True(FaListFilesCodec.TryReadReplyPosition(Qform(PhilipsVersion1), out _, out position, out version));
            Assert.Equal(0x00FA, position);
            Assert.Equal(1, version);
        }

        [Fact]
        public void NextRequest_CarriesAreaAndCursorAtTheEnd()
        {
            byte[] body = FaListFilesCodec.BuildRequest(3, 2, 0x00CA, FaListSpecBlock.Build("(UTILITY)"));

            // ... A2 area A2 cursor F2 00FF: the two walk values close the request.
            Assert.EndsWith("A20002A200CAF200FF", Convert.ToHexString(body));
        }

        private static byte[] Qform(string frameHex)
        {
            byte[] frame = Convert.FromHexString(frameHex);

            // The FA message starts after the 14-byte SINTRAN header and the 14-byte sub-header.
            return frame.AsSpan(28 + FaExchangeCodec.QformOffset).ToArray();
        }
    }
}
