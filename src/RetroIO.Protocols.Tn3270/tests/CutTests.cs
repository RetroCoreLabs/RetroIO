//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Xunit;

namespace RetroIO.Protocols.Tn3270.Tests
{
    // Cut of a selected cell (Display3270.CutCharacter), as x3270's Cut_xaction does it
    // (x3270\select.c): a space in each selected cell of an unprotected field, the field's MDT set,
    // the character's own attributes kept, and no look at the keyboard lock.
    public class CutTests
    {
        // EW restore; protected label at 0 "AB" (attribute at 0, A at 1, B at 2); input field
        // attribute at 3, input 4..9 holding "XYZ" drawn red (SA colour X'F2') then nulls;
        // protected stop attribute at 10.
        private static Display3270 Screen()
        {
            var d = new Display3270();
            d.ProcessOutbound(new byte[]
            {
                Command3270.EraseWrite, 0x02,
                Order3270.StartField, 0x60, 0xC1, 0xC2,
                Order3270.StartField, 0x40, Order3270.InsertCursor,
                Order3270.SetAttribute, 0x42, 0xF2, 0xE7, 0xE8, 0xE9,
                Order3270.SetBufferAddress, 0x40, 0x4A, Order3270.StartField, 0x60,
            });
            return d;
        }

        [Fact]
        public void AnInputCellBecomesASpaceItsFieldIsChangedAndItsColourStays()
        {
            Display3270 d = Screen();
            Assert.Equal(0, d.GetByte(3) & FieldAttribute.Mdt);
            Assert.Equal(0xF2, d.ActivePartition.GetCharacterColor(5));

            Assert.True(d.CutCharacter(5));

            Assert.Equal(0x40, d.GetByte(5));
            Assert.Equal(0xE7, d.GetByte(4));
            Assert.Equal(0xE9, d.GetByte(6));
            Assert.Equal(FieldAttribute.Mdt, d.GetByte(3) & FieldAttribute.Mdt);
            Assert.Equal(0xF2, d.ActivePartition.GetCharacterColor(5));
        }

        [Fact]
        public void AProtectedCellAndAFieldAttributeAreLeftAlone()
        {
            Display3270 d = Screen();
            Assert.False(d.CutCharacter(1));
            Assert.Equal(0xC1, d.GetByte(1));
            Assert.False(d.CutCharacter(3));
            Assert.True(d.ActivePartition.IsFieldAttribute(3));
            Assert.Equal(0, d.GetByte(3) & FieldAttribute.Mdt);
        }

        [Fact]
        public void ALockedKeyboardDoesNotStopACut()
        {
            Display3270 d = Screen();
            d.Attention(Aid.Enter);
            Assert.NotEqual(KeyboardLock.None, d.Lock);

            Assert.True(d.CutCharacter(4));
            Assert.Equal(0x40, d.GetByte(4));
        }
    }
}
