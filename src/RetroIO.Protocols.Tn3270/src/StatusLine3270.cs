//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Protocols.Tn3270
{
    /// <summary>
    /// Where the connection to the host is, as the status line shows it.
    /// </summary>
    public enum StatusLineConnection
    {
        /// <summary>
        /// No connection.
        /// </summary>
        NotConnected,

        /// <summary>
        /// The TCP connection is being made.
        /// </summary>
        Connecting,

        /// <summary>
        /// Connected, with the 3270 data stream running.
        /// </summary>
        Connected,
    }

    /// <summary>
    /// Builds line 25, the operator information area under the screen, as plain text in the
    /// columns IBM gives for it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The columns come from the 3274 Control Unit Maintenance Concepts manual, SY27-2512-6
    /// (December 1983), p. 2-3: figure 2-4 (without extended data stream) and figure 2-5 (with
    /// extended data stream), and the symbol tables that follow them, figures 2-6 to 2-12
    /// (p. 2-3 to 2-7). IBM counts positions from 1; the constants here are columns counted from 0,
    /// so position N is column N-1. Ronny chose IBM's columns over x3270/wc3270's on
    /// 29 November 2026. The groups, as IBM positions:
    /// </para>
    ///  - 1 to 7, readiness and system connection (figure 2-6): the boxed "4" at 1 (3274 ready),
    ///    the underlined "A" or "B" at 2 (online under A or B rules), at 3 the My Job block, the
    ///    "?" Unowned box or the System Operator symbol; TEST at 3 to 6; the X.25 "N" at 7.
    ///  - 9 to 17, Do Not Enter (figure 2-7): the X always at 9, the reason in 11 to 17. When
    ///    several conditions hold, the one of highest priority is shown.
    ///  - 21 to 27, reminders (figure 2-8).
    ///  - 31 to 34, programmed symbols (figure 2-9), with extended data stream only.
    ///  - shifts and modes (figure 2-10): 32 to 41 without extended data stream, 36 to 44 with it.
    ///  - 46 and 47, extended highlighting (figure 2-11), and 49 and 50, extended colour; insert
    ///    mode at 52; all three with extended data stream only.
    ///  - 60 to 64, printer status (figure 2-12).
    /// <para>
    /// IBM's line 25 has no LU name and no cursor position. A terminal program that wants them
    /// shows them elsewhere: the cursor is <see cref="Display3270.CursorRow"/> and
    /// <see cref="Display3270.CursorColumn"/>, and the LU name is the one the TN3270E negotiation
    /// gave the program.
    /// </para>
    /// <para>
    /// Several of IBM's symbols are pictures with no character code: the operator figure, the clock
    /// and the System Operator symbol. One character stands in for each in the text
    /// (<see cref="OperatorSymbol"/>, <see cref="ClockSymbol"/>, <see cref="SystemOperatorSymbol"/>)
    /// so a copy of line 25 still shows something there; a renderer that can draw shapes draws the
    /// picture the manual shows instead.
    /// </para>
    /// <para>
    /// Reminders, programmed symbols, the keyboard shifts, extended highlighting and colour
    /// selection and printer status are not tracked by <see cref="Display3270"/>, so those columns
    /// stay blank, as they are on a real display when nothing is set.
    /// </para>
    /// <para>
    /// Mandatory fill, mandatory entry, an invalid trigger field and a full keystroke queue lock the
    /// keyboard (GA23-0059-4 p. 4-21, 4-22, 4-24, 4-25), but figure 2-7 has no symbol for any of
    /// them. Only the X is shown for those; the missing reason is a known gap, not a guess.
    /// </para>
    /// </remarks>
    public static class StatusLine3270
    {
        /// <summary>
        /// The column of the boxed "4" (position 1, 3274 Ready).
        /// </summary>
        public const int ReadyColumn = 0;

        /// <summary>
        /// The column of the underlined "A" or "B" (position 2, Online A or Online B).
        /// </summary>
        public const int OnlineColumn = 1;

        /// <summary>
        /// The column of the My Job block, the "?" Unowned box or the System Operator symbol
        /// (position 3).
        /// </summary>
        public const int BoxColumn = 2;

        /// <summary>
        /// What <see cref="BoxColumn"/> holds while the SSCP-LU session owns the screen: the System
        /// Operator symbol, a stick figure in a box (SY27-2512-6 figure 2-6; GA23-0061-2 Appendix B
        /// p. B-2, and p. 5-35: "At this time the System Operator symbol appears in column 3",
        /// column 3 counted from 1).
        /// </summary>
        /// <remarks>
        /// No character set held names a code for this symbol: the manuals only draw it, and
        /// Unicode has no stick figure in a box. U+25A1 (a white square) stands in the text so a
        /// copy of line 25 shows a box there; a renderer that can draw shapes draws the figure the
        /// manual shows instead. The manual draws it as an outline, not in reverse video as the My
        /// Job box is.
        /// </remarks>
        public const char SystemOperatorSymbol = '□';

        /// <summary>
        /// The column of the Do Not Enter X (position 9, SY27-2512-6 p. 2-4: "All the symbols
        /// contain an X in position 9").
        /// </summary>
        public const int InputInhibitedColumn = 8;

        /// <summary>
        /// The first column of the reason the input is inhibited (position 11).
        /// </summary>
        public const int ReasonColumn = 10;

        /// <summary>
        /// How many columns the reason has (positions 11 to 17).
        /// </summary>
        public const int ReasonWidth = 7;

        /// <summary>
        /// The column of the insert-mode symbol with extended data stream (position 52,
        /// SY27-2512-6 figure 2-5 and figure 2-10).
        /// </summary>
        public const int InsertColumnExtended = 51;

        /// <summary>
        /// The column of the insert-mode symbol without extended data stream (position 41).
        /// </summary>
        /// <remarks>
        /// Figure 2-10 puts insert among the shifts and modes, positions 32 to 41, but does not say
        /// which of those ten positions it takes. The last one is this display's choice; no IBM
        /// manual held here names the position.
        /// </remarks>
        public const int InsertColumnBasic = 40;

        /// <summary>
        /// The insert-mode symbol, a caret (SY27-2512-6 figure 2-10).
        /// </summary>
        public const char InsertSymbol = '^';

        /// <summary>
        /// What stands in the text for IBM's operator figure, the small stick man in the Do Not
        /// Enter symbols (figure 2-7: Go Elsewhere, More Than, What Number, Numeric).
        /// </summary>
        /// <remarks>
        /// U+263A (a white smiling face): Unicode has no stick figure in the range a status line
        /// can hold as one character. A renderer that draws shapes draws the figure instead.
        /// </remarks>
        public const char OperatorSymbol = '☺';

        /// <summary>
        /// What stands in the text for IBM's clock (figure 2-7, Time: "Time is required for the
        /// system to perform a function").
        /// </summary>
        /// <remarks>
        /// U+231A (a watch). A renderer that draws shapes draws the clock the manual shows.
        /// </remarks>
        public const char ClockSymbol = '⌚';

        /// <summary>
        /// The fewest columns the layout needs: printer status ends at position 64.
        /// </summary>
        public const int MinimumWidth = 64;

        /// <summary>
        /// Writes line 25 into <paramref name="line"/> for a display without extended data stream,
        /// under the A rules.
        /// </summary>
        /// <param name="display">
        /// The screen whose keyboard lock and insert mode are shown.
        /// </param>
        /// <param name="connection">
        /// Where the connection to the host is.
        /// </param>
        /// <param name="line">
        /// The characters of the line, one per column; every column is written.
        /// </param>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="line"/> is narrower than <see cref="MinimumWidth"/>.
        /// </exception>
        public static void Build(Display3270 display, StatusLineConnection connection, Span<char> line)
        {
            Build(display, connection, tn3270e: false, extendedDataStream: false, line);
        }

        /// <summary>
        /// Writes line 25 into <paramref name="line"/>, which must be as wide as the screen.
        /// </summary>
        /// <param name="display">
        /// The screen whose keyboard lock and insert mode are shown.
        /// </param>
        /// <param name="connection">
        /// Where the connection to the host is.
        /// </param>
        /// <param name="tn3270e">
        /// True while the connection runs TN3270E, which is SNA: position 2 then shows "B" (Online B,
        /// "in systems that use SNA protocol", figure 2-6) instead of "A".
        /// </param>
        /// <param name="extendedDataStream">
        /// True when the display takes the extended data stream (a model with the extended
        /// attributes): insert mode is then at position 52 (figure 2-5) instead of among the shifts
        /// and modes (figure 2-4).
        /// </param>
        /// <param name="line">
        /// The characters of the line, one per column; every column is written.
        /// </param>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="line"/> is narrower than <see cref="MinimumWidth"/>.
        /// </exception>
        public static void Build(Display3270 display, StatusLineConnection connection, bool tn3270e, bool extendedDataStream, Span<char> line)
        {
            ArgumentNullException.ThrowIfNull(display);
            if (line.Length < MinimumWidth)
            {
                throw new ArgumentException("line 25 needs at least 64 columns", nameof(line));
            }

            line.Fill(' ');
            bool connected = connection == StatusLineConnection.Connected;

            // Position 1: the boxed 4, the control unit and the display are ready. This display is
            // its own control unit, so it is always ready.
            line[ReadyColumn] = '4';

            if (connected)
            {
                // Position 2: Online A or B. IBM turns A off when there is no host communication
                // (figure 2-6), so it shows only while connected.
                line[OnlineColumn] = tn3270e ? 'B' : 'A';

                // Position 3: My Job (a solid block, drawn here as a blank in reverse video) while
                // the application owns the screen; the System Operator symbol while the SSCP-LU
                // session owns it (TN3270E SSCP-LU-DATA, RFC 2355 10.5.2; GA23-0061-2 p. 5-35).
                line[BoxColumn] = display.SscpLuMode ? SystemOperatorSymbol : ' ';
            }

            Write(line, InputInhibitedColumn, Message(display, connection), ReasonColumn + ReasonWidth - InputInhibitedColumn);

            if (connected && display.InsertMode)
            {
                line[extendedDataStream ? InsertColumnExtended : InsertColumnBasic] = InsertSymbol;
            }
        }

        /// <summary>
        /// The Do Not Enter field, positions 9 to 17, for the connection and keyboard state: "X",
        /// a blank, then the reason. Empty when input is not inhibited.
        /// </summary>
        /// <param name="display">
        /// The screen whose keyboard lock is shown.
        /// </param>
        /// <param name="connection">
        /// Where the connection to the host is.
        /// </param>
        /// <returns>
        /// The text for positions 9 onwards, at most 9 characters, without trailing blanks.
        /// </returns>
        public static string Message(Display3270 display, StatusLineConnection connection)
        {
            ArgumentNullException.ThrowIfNull(display);
            if (connection != StatusLineConnection.Connected)
            {
                // No host: nothing can be sent. Figure 2-7 has no symbol of its own for this (its
                // Communication Check is a link error with a three-digit code), so the X alone.
                return "X";
            }

            switch (display.Lock)
            {
                case KeyboardLock.WaitingForHost:
                case KeyboardLock.QueryReplySent:
                    // TWAIT, X and the clock: figure 2-7 "Time", GA23-0059-4 p. 3-20 "X Clock".
                    return "X " + ClockSymbol;
                case KeyboardLock.SystemLock:
                    // Figure 2-7 "System Lock".
                    return "X SYSTEM";
                case KeyboardLock.OperatorError:
                    // Figure 2-7 "Go Elsewhere": the operator figure between two arrows.
                    return "X ←" + OperatorSymbol + "→";
                case KeyboardLock.TooMuchData:
                    // Figure 2-7 "More Than": the operator figure and ">".
                    return "X " + OperatorSymbol + ">";
                case KeyboardLock.PartitionWait:
                    // PWAIT: X, then the clock between two arrows pointing outwards (GA23-0059-4
                    // p. 3-20).
                    return "X ←" + ClockSymbol + "→";
                case KeyboardLock.MinusFunction:
                    // Figure 2-7 "Minus Function".
                    return "X -f";
                case KeyboardLock.MandatoryFill:
                case KeyboardLock.MandatoryEntry:
                case KeyboardLock.InvalidField:
                case KeyboardLock.KeystrokeQueueFull:
                    // Figure 2-7 has no symbol for these; see the class remarks.
                    return "X";
                default:
                    return string.Empty;
            }
        }

        private static void Write(Span<char> line, int column, string text, int width)
        {
            for (int i = 0; i < text.Length && i < width && column + i < line.Length; i++)
            {
                line[column + i] = text[i];
            }
        }
    }
}
