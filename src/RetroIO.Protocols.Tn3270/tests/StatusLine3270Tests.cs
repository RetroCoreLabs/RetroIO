//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

using Xunit;

namespace RetroIO.Protocols.Tn3270.Tests
{
    /// <summary>
    /// Line 25 against the columns IBM gives in SY27-2512-6 p. 2-3, figures 2-4 and 2-5, with the
    /// symbols of figures 2-6, 2-7 and 2-10. IBM counts positions from 1, so position N is index
    /// N-1 here: the 4 at 0, A or B at 1, the box at 2, the Do Not Enter X at 8 and its reason
    /// from 10, insert at 51 with extended data stream.
    /// </summary>
    public class StatusLine3270Tests
    {
        // EW with keyboard restore, SBA(0) SF(unprotected) IC: one input field from address 1.
        private static readonly byte[] OneInputField =
        {
            Command3270.EraseWrite, 0x02,
            Order3270.SetBufferAddress, 0x40, 0x40,
            Order3270.StartField, 0x40,
            Order3270.InsertCursor,
        };

        private static string Line(Display3270 d, StatusLineConnection connection, bool tn3270e = false, bool extended = false)
        {
            Span<char> line = stackalloc char[80];
            StatusLine3270.Build(d, connection, tn3270e, extended, line);
            return new string(line);
        }

        // An 80-column line with IBM positions (counted from 1) filled in.
        private static string Expected(char online, char box, string inhibit = "", int insertPosition = 0)
        {
            char[] line = new string(' ', 80).ToCharArray();
            line[0] = '4';
            line[1] = online;
            line[2] = box;
            inhibit.CopyTo(0, line, 8, inhibit.Length);
            if (insertPosition != 0)
            {
                line[insertPosition - 1] = '^';
            }

            return new string(line);
        }

        [Fact]
        public void AnUnlockedConnectedScreenShowsOnlyTheReadinessSymbols()
        {
            var d = new Display3270();
            d.ProcessOutbound(OneInputField);

            // No LU name and no cursor position: IBM's line 25 has neither.
            Assert.Equal(Expected('A', ' '), Line(d, StatusLineConnection.Connected));
        }

        [Fact]
        public void UnderTn3270ePositionTwoIsB()
        {
            var d = new Display3270();
            d.ProcessOutbound(OneInputField);

            Assert.Equal(Expected('B', ' '), Line(d, StatusLineConnection.Connected, tn3270e: true));
        }

        [Fact]
        public void TheCursorIsAvailableAsRowAndColumnFromOne()
        {
            var d = new Display3270();
            d.ProcessOutbound(OneInputField);

            // Cursor at address 1: row 1, column 2.
            Assert.Equal(1, d.CursorRow);
            Assert.Equal(2, d.CursorColumn);
            d.MoveCursor(80 + 5);
            Assert.Equal(2, d.CursorRow);
            Assert.Equal(6, d.CursorColumn);
        }

        [Fact]
        public void WhileTheSscpOwnsTheScreenPositionThreeShowsTheSystemOperatorSymbol()
        {
            // GA23-0061-2 p. 5-35: when ownership passes to the SSCP-SLU session "the System
            // Operator symbol appears in column 3"; SY27-2512-6 figure 2-6, position 3.
            var d = new Display3270();
            Assert.True(d.ProcessSscpLuData(new byte[] { 0xC9, 0xD2, 0xD1 }));
            Span<char> line = stackalloc char[80];

            StatusLine3270.Build(d, StatusLineConnection.Connected, tn3270e: true, extendedDataStream: false, line);

            Assert.Equal(StatusLine3270.SystemOperatorSymbol, line[StatusLine3270.BoxColumn]);

            // 3270 data gives the screen back to the application: My Job, the solid box.
            d.LeaveSscpLuMode();
            StatusLine3270.Build(d, StatusLineConnection.Connected, tn3270e: true, extendedDataStream: false, line);
            Assert.Equal(' ', line[StatusLine3270.BoxColumn]);
        }

        [Fact]
        public void EnterShowsXAndTheClockThenAWriteWithoutRestoreShowsXSystem()
        {
            var d = new Display3270();
            d.ProcessOutbound(OneInputField);

            d.Attention(Aid.Enter);
            Assert.Equal("X " + StatusLine3270.ClockSymbol, StatusLine3270.Message(d, StatusLineConnection.Connected));
            Assert.Equal(Expected('A', ' ', "X " + StatusLine3270.ClockSymbol), Line(d, StatusLineConnection.Connected));

            d.ProcessOutbound(new byte[] { Command3270.Write, Wcc.ResetMdt });
            Assert.Equal("X SYSTEM", StatusLine3270.Message(d, StatusLineConnection.Connected));

            // X at position 9, SYSTEM from position 11 (figure 2-7).
            string line = Line(d, StatusLineConnection.Connected);
            Assert.Equal(Expected('A', ' ', "X SYSTEM"), line);
            Assert.Equal('X', line[8]);
            Assert.Equal("SYSTEM", line.Substring(10, 6));
        }

        [Fact]
        public void TypingOnAProtectedPositionShowsGoElsewhere()
        {
            var d = new Display3270();
            d.ProcessOutbound(OneInputField);
            d.MoveCursor(0); // the field attribute itself

            Assert.False(d.Type('x'));

            // Figure 2-7: X, then the operator figure between two arrows.
            Assert.Equal("X ←" + StatusLine3270.OperatorSymbol + "→", StatusLine3270.Message(d, StatusLineConnection.Connected));
        }

        [Fact]
        public void InsertModeIsACaretAtPosition52WithExtendedDataStream()
        {
            var d = new Display3270();
            d.ProcessOutbound(OneInputField);
            d.ToggleInsert();

            Assert.Equal(Expected('A', ' ', insertPosition: 52), Line(d, StatusLineConnection.Connected, extended: true));
        }

        [Fact]
        public void InsertModeIsAmongTheShiftsAndModesWithoutExtendedDataStream()
        {
            var d = new Display3270();
            d.ProcessOutbound(OneInputField);
            d.ToggleInsert();

            string line = Line(d, StatusLineConnection.Connected);

            // Figure 2-4: shifts and modes are positions 32 to 41.
            Assert.Equal(Expected('A', ' ', insertPosition: 41), line);
            Assert.Equal(' ', line[51]);
        }

        [Fact]
        public void NotConnectedShowsNoOnlineSymbolAndTheDoNotEnterX()
        {
            var d = new Display3270();

            Assert.Equal(Expected(' ', ' ', "X"), Line(d, StatusLineConnection.NotConnected));
            Assert.Equal(Expected(' ', ' ', "X"), Line(d, StatusLineConnection.Connecting));
        }

        [Fact]
        public void ALineNarrowerThanThePrinterStatusFieldIsRefused()
        {
            var d = new Display3270();
            char[] line = new char[63];

            Assert.Throws<ArgumentException>(() => StatusLine3270.Build(d, StatusLineConnection.Connected, line));
        }
    }
}
