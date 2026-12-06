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
    /// The setting for machines reached through a neighbour (<see cref="XmsgReachedThrough"/>).
    /// </summary>
    public sealed class XmsgReachedThroughTests
    {
        /// <summary>
        /// Our system number in these tests.
        /// </summary>
        private const ushort Self = 19999;

        /// <summary>
        /// Pairs separated by commas, with spaces, are read in order; blank means none.
        /// </summary>
        [Fact]
        public void Pairs_AreReadInOrder()
        {
            Assert.True(XmsgReachedThrough.TryParse(" 102:100, 103 : 100 ,", Self, out List<KeyValuePair<ushort, ushort>> pairs, out string? error));
            Assert.Null(error);
            Assert.Equal(2, pairs.Count);
            Assert.Equal(new KeyValuePair<ushort, ushort>(102, 100), pairs[0]);
            Assert.Equal(new KeyValuePair<ushort, ushort>(103, 100), pairs[1]);

            Assert.True(XmsgReachedThrough.TryParse("  ", Self, out pairs, out error));
            Assert.Empty(pairs);
            Assert.True(XmsgReachedThrough.TryParse(null, Self, out pairs, out error));
            Assert.Empty(pairs);
        }

        /// <summary>
        /// Bad text is refused with a reason, and no pairs.
        /// </summary>
        /// <param name="text">
        /// The setting.
        /// </param>
        /// <param name="reasonPart">
        /// Words the reason must hold.
        /// </param>
        [Theory]
        [InlineData("102", "is not machine:neighbour")]
        [InlineData("102:abc", "is not machine:neighbour")]
        [InlineData("102:70000", "is not machine:neighbour")]
        [InlineData("102:-1", "is not machine:neighbour")]
        [InlineData("0:100", "system number 0")]
        [InlineData("100:100", "through itself")]
        [InlineData("19999:100", "is this node")]
        [InlineData("102:19999", "is this node")]
        [InlineData("102:100,102:101", "named twice")]
        public void BadText_IsRefused(string text, string reasonPart)
        {
            Assert.False(XmsgReachedThrough.TryParse(text, Self, out List<KeyValuePair<ushort, ushort>> pairs, out string? error));
            Assert.Empty(pairs);
            Assert.NotNull(error);
            Assert.Contains(reasonPart, error, System.StringComparison.Ordinal);
        }
    }
}
