//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Xmsg.Plugins.Server;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Plugins.Tests
{
    /// <summary>
    /// The setting for the names of far machines (<see cref="XmsgRemoteNames"/>).
    /// </summary>
    public sealed class XmsgRemoteNamesTests
    {
        [Fact]
        public void SeveralNamesForOneMachine_TheFirstIsItsName_AndEachIsFound()
        {
            Assert.True(XmsgRemoteNames.TryParse(" ARCHIVE:102, D102 : 102 ,D100:100,", out XmsgRemoteNames table, out string? error));
            Assert.Null(error);
            Assert.Equal(3, table.Pairs.Count);
            Assert.Equal("ARCHIVE", table.NameFor(102));
            Assert.Equal("D100", table.NameFor(100));

            Assert.True(table.TryFind("d102", out ushort machine, out string spelling));
            Assert.Equal(102, machine);
            Assert.Equal("D102", spelling);
            Assert.False(table.TryFind("NOSUCH", out _, out _));
        }

        [Fact]
        public void AMachineWithNoName_IsNamedDAndItsNumber()
        {
            Assert.True(XmsgRemoteNames.TryParse(null, out XmsgRemoteNames table, out _));
            Assert.Equal("D19999", table.NameFor(19999));
            Assert.True(XmsgRemoteNames.TryParse("  ", out table, out _));
            Assert.Empty(table.Pairs);
        }

        [Theory]
        [InlineData("D102")]
        [InlineData("D102:")]
        [InlineData(":102")]
        [InlineData("D102:0")]
        [InlineData("D102:70000")]
        [InlineData("MY NAME:102")]
        [InlineData("123:102")]
        [InlineData("D102:102, d102:100")]
        public void BadText_IsRefused_WithAReason(string text)
        {
            Assert.False(XmsgRemoteNames.TryParse(text, out XmsgRemoteNames table, out string? error));
            Assert.Empty(table.Pairs);
            Assert.False(string.IsNullOrEmpty(error));
        }
    }
}
