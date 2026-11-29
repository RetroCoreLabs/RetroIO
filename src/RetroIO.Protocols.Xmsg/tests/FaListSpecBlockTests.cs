//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Text;
using RetroIO.Protocols.Xmsg.Fa;
using Xunit;

namespace RetroIO.Protocols.Xmsg.Tests
{
    /// <summary>
    /// The 62-byte block of a directory-walk request, built by the rule measured on D100 on
    /// 2026-11-29: the string with its 0x27, a copy of its last 7 bytes, then zero.
    /// </summary>
    public sealed class FaListSpecBlockTests
    {
        [Fact]
        public void UserOnly_IsTheString_ThenItsLast7Bytes_ThenZero()
        {
            byte[] block = FaListSpecBlock.Build("(SYSTEM)");

            // "(SYSTEM)'" (n = 9), then "YSTEM)'" at offset 9: the bytes sent to D100 in the walk
            // that listed its SYSTEM files on 2026-11-29.
            byte[] expected = new byte[62];
            Encoding.ASCII.GetBytes("(SYSTEM)'YSTEM)'").CopyTo(expected, 0);
            Assert.Equal(Convert.ToHexString(expected), Convert.ToHexString(block));
            Assert.Equal("2853595354454D2927595354454D2927", Convert.ToHexString(block, 0, 16));
        }

        [Fact]
        public void UserAndFile_CopiesTheLast7BytesOfTheWholeString()
        {
            byte[] block = FaListSpecBlock.Build("(SYSTEM)ABC:DATA");

            byte[] expected = new byte[62];
            Encoding.ASCII.GetBytes("(SYSTEM)ABC:DATA'C:DATA'").CopyTo(expected, 0);
            Assert.Equal(Convert.ToHexString(expected), Convert.ToHexString(block));
        }

        [Fact]
        public void Block_GoesIntoTheRequest_AndTheServerReadsTheNameUpToTheTerminator()
        {
            byte[] body = FaListFilesCodec.BuildRequest(2, 1, FaListSpecBlock.Build("(SYSTEM)ABC:DATA"));

            Assert.True(FaListFilesCodec.TryReadRequestedFileName(body, out string name));
            Assert.Equal("ABC:DATA", name);
        }

        [Fact]
        public void TooShortForTheCopy_OrTooLong_OrATerminatorInside_IsRefused()
        {
            Assert.Throws<ArgumentException>(() => FaListSpecBlock.Build("(A)"));
            Assert.Throws<ArgumentException>(() => FaListSpecBlock.Build(new string('A', 60)));
            Assert.Throws<ArgumentException>(() => FaListSpecBlock.Build("(SYSTEM)A'B"));
        }
    }
}
