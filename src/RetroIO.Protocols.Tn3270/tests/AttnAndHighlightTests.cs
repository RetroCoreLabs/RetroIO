//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

using Xunit;

namespace RetroIO.Protocols.Tn3270.Tests
{
    /// <summary>
    /// ATTN locks the keyboard with the clock until the host answers (GA27-2890-4 p. 3-32;
    /// GA23-0059-4 p. 3-20), and extended highlight values are masked as the reference TN3270
    /// terminal does (GA23-0059-4 p. 4-18 calls most of them reserved).
    /// </summary>
    public class AttnAndHighlightTests
    {
        private static (Display3270 Display, List<string> Errors) Create()
        {
            var display = new Display3270(24, 80, 24, 80);
            var errors = new List<string>();
            display.ProtocolError += errors.Add;

            // A formatted screen written with keyboard restore: the keyboard is unlocked.
            Assert.True(display.ProcessOutbound(new byte[] { Command3270.EraseWrite, Wcc.KeyboardRestore, Order3270.StartField, 0x40 }));
            Assert.Equal(KeyboardLock.None, display.Lock);
            return (display, errors);
        }

        // A Write with WCC 0 and the given orders and data.
        private static byte[] Write(params byte[] ordersAndData)
        {
            var record = new byte[2 + ordersAndData.Length];
            record[0] = Command3270.Write;
            Array.Copy(ordersAndData, 0, record, 2, ordersAndData.Length);
            return record;
        }

        [Fact]
        public void AttnOnAnUnlockedKeyboardSetsTheClock()
        {
            var (d, _) = Create();
            d.Attn();
            Assert.Equal(KeyboardLock.WaitingForHost, d.Lock);
        }

        [Fact]
        public void TheTn3270EAttnSetsTheClockWithoutSending()
        {
            var (d, _) = Create();
            int sent = 0;
            d.InboundRecord += _ => sent++;
            d.LockForAttention();
            Assert.Equal(KeyboardLock.WaitingForHost, d.Lock);
            Assert.Equal(0, sent);
        }

        [Fact]
        public void AttnOnALockedKeyboardLeavesTheLockAsItWas()
        {
            // p. 3-32 speaks of the unlocked keyboard; an operator error stays what it was.
            var (d, _) = Create();
            d.RefuseFunction();
            d.Attn();
            Assert.Equal(KeyboardLock.MinusFunction, d.Lock);
        }

        [Fact]
        public void ResetLeavesTheAttnClockSet()
        {
            var (d, _) = Create();
            d.Attn();
            d.Reset();
            Assert.Equal(KeyboardLock.WaitingForHost, d.Lock);
        }

        [Fact]
        public void AWriteWithKeyboardRestoreClearsTheAttnClock()
        {
            var (d, _) = Create();
            d.Attn();
            Assert.True(d.ProcessOutbound(new byte[] { Command3270.Write, Wcc.KeyboardRestore }));
            Assert.Equal(KeyboardLock.None, d.Lock);
        }

        public static TheoryData<byte[]> AnsweringRecords => new TheoryData<byte[]>
        {
            // Write, Erase/Write and Erase/Write Alternate without keyboard restore.
            new byte[] { Command3270.Write, 0x00 },
            new byte[] { Command3270.EraseWrite, 0x00 },
            new byte[] { Command3270.EraseWriteAlternate, 0x00 },

            // Erase All Unprotected.
            new byte[] { Command3270.EraseAllUnprotected },

            // A WSF with no Read Partition: Set Reply Mode, partition 0, field mode (p. 5-55).
            new byte[] { Command3270.WriteStructuredField, 0x00, 0x05, StructuredFieldId.SetReplyMode, 0x00, 0x00 },
        };

        [Theory]
        [MemberData(nameof(AnsweringRecords))]
        public void EachAnsweringTransmissionClearsTheAttnClock(byte[] record)
        {
            var (d, errors) = Create();
            d.Attn();
            Assert.True(d.ProcessOutbound(record));
            Assert.Empty(errors);
            Assert.NotEqual(KeyboardLock.WaitingForHost, d.Lock);
            Assert.NotEqual(KeyboardLock.PartitionWait, d.Lock);
        }

        [Fact]
        public void AnSscpLuMessageClearsTheAttnClock()
        {
            // GA23-0061-2 p. 5-36: unlocked in contention or send-not-xmit.
            var (d, _) = Create();
            d.Attn();
            Assert.True(d.ProcessSscpLuData(new byte[] { 0xC1 }));
            Assert.Equal(KeyboardLock.None, d.Lock);
        }

        public static TheoryData<byte[]> ReadRecords => new TheoryData<byte[]>
        {
            new byte[] { Command3270.ReadBuffer },
            new byte[] { Command3270.ReadModified },
            new byte[] { Command3270.ReadModifiedAll },

            // A WSF holding Read Partition Query (p. 5-46).
            new byte[] { Command3270.WriteStructuredField, 0x00, 0x05, StructuredFieldId.ReadPartition, 0xFF, 0x02 },
        };

        [Theory]
        [MemberData(nameof(ReadRecords))]
        public void AReadDoesNotClearTheAttnClock(byte[] record)
        {
            // A read makes the display send: it does not leave it in SEND or CONTENTION state for
            // the operator (p. 3-20).
            var (d, _) = Create();
            d.Attn();
            Assert.True(d.ProcessOutbound(record));
            Assert.Equal(KeyboardLock.WaitingForHost, d.Lock);
        }

        [Theory]
        [InlineData(0x00)]
        [InlineData(0xF0)]
        [InlineData(0xF1)]
        [InlineData(0xF2)]
        [InlineData(0xF4)]
        public void EachListedHighlightValueIsAccepted(byte value)
        {
            var (d, errors) = Create();
            Assert.True(d.ProcessOutbound(Write(Order3270.SetBufferAddress, 0x40, 0x50, Order3270.SetAttribute, 0x41, value, 0xC1)));
            Assert.True(d.ProcessOutbound(Write(Order3270.SetBufferAddress, 0x40, 0x60, Order3270.StartFieldExtended, 0x02, 0xC0, 0x40, 0x41, value)));
            Assert.True(d.ProcessOutbound(Write(Order3270.SetBufferAddress, 0x40, 0x60, Order3270.ModifyField, 0x01, 0x41, value)));
            Assert.Empty(errors);
            Assert.Equal(value, d.GetCharacterHighlight(0x10));
            Assert.Equal(value, d.GetFieldHighlight(0x20));
        }

        // Highlight values outside the manual's list are not refused: like the reference TN3270
        // terminal, the display keeps the low bits (mask 0x0F in SA and MF, 0x07 in SFE) and reads
        // the rest of the record (Ronny's decision, 2026-12-07; SDSF on TK5 sends X'40').
        [Theory]
        [InlineData(0xF8, 0xF8)]
        [InlineData(0xF3, 0xF3)]
        [InlineData(0x01, 0xF1)]
        [InlineData(0x40, 0x00)]
        public void AnyHighlightValueIsMaskedInSa(byte value, byte stored)
        {
            var (d, errors) = Create();
            Assert.True(d.ProcessOutbound(Write(Order3270.SetBufferAddress, 0x40, 0x50, Order3270.SetAttribute, 0x41, value, 0xC1)));
            Assert.Empty(errors);
            Assert.Equal(stored, d.GetCharacterHighlight(0x10));
        }

        [Theory]
        [InlineData(0xF8, 0x00)]
        [InlineData(0xF3, 0xF3)]
        [InlineData(0x01, 0xF1)]
        [InlineData(0x40, 0x00)]
        public void AnyHighlightValueIsMaskedInSfe(byte value, byte stored)
        {
            var (d, errors) = Create();
            Assert.True(d.ProcessOutbound(Write(Order3270.SetBufferAddress, 0x40, 0x60, Order3270.StartFieldExtended, 0x02, 0xC0, 0x40, 0x41, value)));
            Assert.Empty(errors);
            Assert.Equal(stored, d.GetFieldHighlight(0x20));
        }

        [Theory]
        [InlineData(0xF8, 0xF8)]
        [InlineData(0xF3, 0xF3)]
        [InlineData(0x40, 0x00)]
        public void AnyHighlightValueIsMaskedInMf(byte value, byte stored)
        {
            var (d, errors) = Create();
            Assert.True(d.ProcessOutbound(Write(Order3270.SetBufferAddress, 0x40, 0x60, Order3270.StartFieldExtended, 0x01, 0xC0, 0x40)));
            Assert.True(d.ProcessOutbound(Write(Order3270.SetBufferAddress, 0x40, 0x60, Order3270.ModifyField, 0x01, 0x41, value)));
            Assert.Empty(errors);
            Assert.Equal(stored, d.GetFieldHighlight(0x20));
        }

        // SDSF's status screen on TK5: highlighting X'40' in the middle of an Erase/Write with
        // keyboard restore. The rest of the record must still be read: the text after it shows
        // and the keyboard unlocks.
        [Fact]
        public void HighlightX40DoesNotStopTheRecord()
        {
            var (d, errors) = Create();
            Assert.True(d.ProcessOutbound(new byte[] { Command3270.Write, 0x00 }));
            d.Attn();
            Assert.Equal(KeyboardLock.WaitingForHost, d.Lock);
            Assert.True(d.ProcessOutbound(new byte[]
            {
                Command3270.EraseWrite, Wcc.KeyboardRestore,
                Order3270.SetBufferAddress, 0x40, 0x40, Order3270.SetAttribute, 0x41, 0x40,
                0xC1, 0xC2,
            }));
            Assert.Empty(errors);
            Assert.Equal(KeyboardLock.None, d.Lock);
            Assert.Equal(0x00, d.GetCharacterHighlight(0));
        }

        // An attribute type the display does not know is skipped, the rest of the order is read.
        [Fact]
        public void AnUnknownAttributeTypeIsSkippedInSa()
        {
            var (d, errors) = Create();
            Assert.True(d.ProcessOutbound(Write(Order3270.SetBufferAddress, 0x40, 0x50, Order3270.SetAttribute, 0x47, 0x01, Order3270.SetAttribute, 0x41, 0xF2, 0xC1)));
            Assert.Empty(errors);
            Assert.Equal(0xF2, d.GetCharacterHighlight(0x10));
        }
    }
}
