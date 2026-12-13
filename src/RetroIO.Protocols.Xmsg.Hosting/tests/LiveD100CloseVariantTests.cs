//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using RetroIO.Protocols.Xmsg.Live;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Hosting.Tests
{
    /// <summary>
    /// The live D100 tests' close variants for the error 27 measurement (BUGS.md): how the value of
    /// <c>RETROIO_D100_CLOSE_VARIANT</c> is read, and the line that holds back a DISC. Needs no D100.
    /// </summary>
    public sealed class LiveD100CloseVariantTests
    {
        [Theory]
        [InlineData(null, LiveD100CloseVariant.AsNow)]
        [InlineData("", LiveD100CloseVariant.AsNow)]
        [InlineData("keep-line", LiveD100CloseVariant.KeepLine)]
        [InlineData("no-disc", LiveD100CloseVariant.NoDisc)]
        public void TheValue_NamesTheVariant(string? value, LiveD100CloseVariant expected)
        {
            Assert.Equal(expected, LiveD100Close.Parse(value));
        }

        [Fact]
        public void AnUnknownValue_FailsLoudly()
        {
            // A typing error must not run the measurement as the ordinary close without saying so.
            Assert.Throws<ArgumentException>(() => LiveD100Close.Parse("nodisc"));
        }

        [Fact]
        public async Task TheNoDiscLine_DropsADisc_AndPassesEveryOtherFrame()
        {
            RecordingLine inner = new RecordingLine();
            List<string> notes = new List<string>();
            NoDiscLine line = new NoDiscLine(inner, notes.Add);
            byte[] disc = HdlcEncoder.Encode(new byte[] { 0x01, 0x53 });
            byte[] rr = HdlcEncoder.Encode(new byte[] { 0x01, 0x41 });
            byte[] info = HdlcEncoder.Encode(new byte[] { 0x01, 0x0A, 0x07, 0xC0 });

            await line.WriteAsync(disc, CancellationToken.None);
            await line.WriteAsync(rr, CancellationToken.None);
            await line.WriteAsync(info, CancellationToken.None);

            Assert.Equal(2, inner.Written.Count);
            Assert.Equal(rr, inner.Written[0]);
            Assert.Equal(info, inner.Written[1]);
            Assert.Single(notes);
        }

        [Fact]
        public async Task TheNoDiscLine_DropsADiscWithoutPoll_AndAnEscapedAddressDoesNotHideIt()
        {
            RecordingLine inner = new RecordingLine();
            NoDiscLine line = new NoDiscLine(inner, null);

            await line.WriteAsync(HdlcEncoder.Encode(new byte[] { 0x03, 0x43 }), CancellationToken.None);
            await line.WriteAsync(HdlcEncoder.Encode(new byte[] { 0x7D, 0x43 }), CancellationToken.None);

            Assert.Empty(inner.Written);
        }

        private sealed class RecordingLine : IByteDuplex
        {
            public List<byte[]> Written { get; } = new List<byte[]>();

            public Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                return Task.FromResult(0);
            }

            public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
            {
                Written.Add(data.ToArray());
                return Task.CompletedTask;
            }
        }
    }
}
