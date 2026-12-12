//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Xmsg;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Tests
{
    /// <summary>
    /// Checks the generated SINTRAN error table against codes established independently.
    /// </summary>
    /// <remarks>
    /// <para><b>What this can and cannot prove</b></para>
    /// The table is generated from ND's <c>systemerrors.h</c>, so a test cannot show it is "right" -
    /// it would only be comparing the file to itself. What it CAN do is confirm the generator read
    /// the file correctly, by checking the handful of codes whose meaning was established from
    /// somewhere else entirely: captures of a real machine, matched against what its terminal
    /// printed.
    /// <para>
    /// Those few are the anchors. If the parser mis-indexed the table - an off-by-one between the
    /// <c>#define</c> comments and the row list would be the obvious way - the anchors move and
    /// these fail.
    /// </para>
    /// </remarks>
    public sealed class SintranErrorsTests
    {
        /// <summary>
        /// The codes read off real captures land on the text the terminal actually printed.
        /// </summary>
        [Theory]
        [InlineData(46, "NO SUCH FILE NAME")]
        [InlineData(48, "WRONG PASSWORD")]
        [InlineData(197, "OBJECT INDEX TOO LARGE")]
        public void CapturedCodesCarryTheTextTheTerminalPrinted(int code, string expected)
        {
            Assert.Equal(expected, SintranErrors.Describe(code));
        }

        /// <summary>
        /// The message a real terminal printed at us when we refused an unimplemented operation.
        /// </summary>
        /// <remarks>
        /// This one is the strongest anchor in the file. While the server had no
        /// <c>Set-block-size</c>, a live client gave up with this exact wording - so the table's
        /// entry for 180 is confirmed by a machine we did not consult when generating it.
        /// </remarks>
        [Fact]
        public void Code180IsTheAbortMessageWeSawOnALiveTerminal()
        {
            Assert.Equal(
                "NO ANSWER FROM REMOTE SYSTEM; FILE-ACCESS CONNECTION ABORTED",
                SintranErrors.Describe(180));
        }

        /// <summary>
        /// The codes this server chooses to send name the condition they stand for.
        /// </summary>
        [Theory]
        [InlineData(129, "ILLEGAL FUNCTION CODE")]
        [InlineData(211, "FILE-ACCESS INTERNAL ERROR; INVALID PARAMETER VALUE")]
        [InlineData(97, "TRANSFER ERROR")]
        public void TheCodesWeSendSayWhatWeMean(int code, string expected)
        {
            Assert.Equal(expected, SintranErrors.Describe(code));
        }

        /// <summary>
        /// Code 3 is END OF FILE, which is why it must never carry a refusal.
        /// </summary>
        /// <remarks>
        /// Recorded as a test because this was a live defect: <c>BadRequest</c> was 3, so a client
        /// whose request we failed to parse was told its read had finished normally.
        /// </remarks>
        [Fact]
        public void CodeThreeIsEndOfFile()
        {
            Assert.Equal("END OF FILE", SintranErrors.Describe(3));
        }

        /// <summary>
        /// The table covers the whole byte range a reply can carry.
        /// </summary>
        [Fact]
        public void TheTableCoversEveryByteValue()
        {
            Assert.Equal(256, SintranErrors.Count);
        }

        /// <summary>
        /// A code outside the table is reported as such rather than guessed at.
        /// </summary>
        [Theory]
        [InlineData(-1)]
        [InlineData(256)]
        [InlineData(9999)]
        public void OutsideTheTableIsSaidPlainly(int code)
        {
            Assert.Equal("(outside SINTRAN's error table)", SintranErrors.Describe(code));
            Assert.Equal(XmsgErrorDisposition.Unknown, SintranErrors.DispositionOf(code));
            Assert.False(SintranErrors.IsMeaningful(code));
        }

        /// <summary>
        /// ND's filler codes are flagged, so one is never chosen to send.
        /// </summary>
        /// <remarks>
        /// ND fills the unused numbers with "ERROR CODE OUTSIDE RANGE". Sending one would make a
        /// real machine print exactly that, which tells a user nothing at all.
        /// </remarks>
        [Fact]
        public void FillerCodesAreNotMarkedMeaningful()
        {
            // 0 and 1 are ND's own filler entries.
            Assert.False(SintranErrors.IsMeaningful(0));
            Assert.False(SintranErrors.IsMeaningful(1));

            // While the ones we actually use are real.
            Assert.True(SintranErrors.IsMeaningful(46));
            Assert.True(SintranErrors.IsMeaningful(129));
            Assert.True(SintranErrors.IsMeaningful(211));
            Assert.True(SintranErrors.IsMeaningful(97));
        }

        /// <summary>
        /// Dispositions come through, and 46 is the give-up ND says it is.
        /// </summary>
        /// <remarks>
        /// Most SINTRAN codes are <c>SIII_RETRY</c>, so a give-up is the useful thing to assert -
        /// it would survive a bug that defaulted everything to retry.
        /// </remarks>
        [Fact]
        public void DispositionsAreCarriedThrough()
        {
            Assert.Equal(XmsgErrorDisposition.GiveUp, SintranErrors.DispositionOf(46));
            Assert.Equal(XmsgErrorDisposition.Retry, SintranErrors.DispositionOf(197));
        }

        /// <summary>
        /// Error 18, measured on D100 as the refusal of block 0 of a file with no pages, is ND's "NO SUCH PAGE", and the
        /// file server's own short list names it the same way.
        /// </summary>
        /// <remarks>
        /// Measured 2026-12-06 with RCVER:DATA;2, a version made by CREATE-FILE and never written. The file server's list
        /// (<see cref="Fa.FaSintranError"/>) names only numbers seen on the wire, so this checks that its new name agrees
        /// with ND's table and has not been typed in differently.
        /// </remarks>
        [Fact]
        public void Error18_IsNoSuchPage_InBothLists()
        {
            Assert.Equal("NO SUCH PAGE", SintranErrors.Describe(18));
            Assert.Equal(" (No such page)", Fa.FaSintranError.Describe(18));
        }

        /// <summary>
        /// Error 63, measured on a D100 copy as the refusal of a create for a user whose directory held its 256 files,
        /// is ND's "ATTEMPT TO CREATE TOO MANY FILES", and the file server's own short list names it the same way.
        /// </summary>
        /// <remarks>
        /// Measured 2026-12-12: xmsg-sync's create of a second new file for SYSTEM on the copy (MAXIMUM NUMBER OF FILES
        /// 256) came back with 63 every time, after the first new file had been made.
        /// </remarks>
        [Fact]
        public void Error63_IsTooManyFiles_InBothLists()
        {
            Assert.Equal("ATTEMPT TO CREATE TOO MANY FILES", SintranErrors.Describe(63));
            Assert.Equal(" (Attempt to create too many files)", Fa.FaSintranError.Describe(63));
        }

        /// <summary>
        /// Errors 73, 75 and 97, measured on a D100 copy through <c>*FA-SERVER</c>, are named in the file server's short
        /// list with ND's words.
        /// </summary>
        /// <remarks>
        /// Measured 2026-12-12 (copy block 20400, xmsg-sync's live tests), each the answer to the open request:
        /// 73 (NOT READ ACCESS) to SYSTEM reading another user's file with public access NONE; 75 (NOT READ AND WRITE
        /// ACCESS) to SYSTEM replacing the same file; 97 (TRANSFER ERROR) to a create on a write-protected pack, where
        /// the terminal printed TRANSFER ERROR for the same create.
        /// </remarks>
        [Fact]
        public void Errors73_75_97_AreNamedAsMeasured_InBothLists()
        {
            Assert.Equal("NOT READ ACCESS", SintranErrors.Describe(73));
            Assert.Equal(" (Not read access)", Fa.FaSintranError.Describe(73));
            Assert.Equal("NOT READ AND WRITE ACCESS", SintranErrors.Describe(75));
            Assert.Equal(" (Not read and write access)", Fa.FaSintranError.Describe(75));
            Assert.Equal("TRANSFER ERROR", SintranErrors.Describe(97));
            Assert.Equal(" (Transfer error)", Fa.FaSintranError.Describe(97));
        }

        /// <summary>
        /// C7 (Ronny, 2026-12-12): a SINTRAN error the file server's short list has not seen on a machine used to show
        /// only its number. It now shows ND's words from NDIX's table, marked as not seen on a machine yet; a number the
        /// table has no words for says so.
        /// </summary>
        [Fact]
        public void AnErrorNotInTheShortList_ShowsNdixsWords_MarkedAsNotSeenYet()
        {
            // 3 is "END OF FILE" in NDIX's systemerrors.h, and is not in the file server's measured list.
            Assert.Equal(" (End of file - ND's text from NDIX's table, not seen from a machine yet)", Fa.FaSintranError.Describe(3));
            Assert.Equal(" (not in SINTRAN's error table)", Fa.FaSintranError.Describe(0));
            Assert.Equal(" (not in SINTRAN's error table)", Fa.FaSintranError.Describe(300));
        }
    }
}
