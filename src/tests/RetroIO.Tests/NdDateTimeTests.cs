//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using NUnit.Framework;
using RetroIO.Storage.Ndfs.Elements;

namespace RetroIO.Tests
{
    /// <summary>
    /// Tests for the packed 32-bit SINTRAN/ND-100 date codec. The algorithm was verified against
    /// an independent legacy C# reference implementation (Emulated.Lib/DateHelper.cs), an
    /// independent TypeScript port (ndfs-ts/nd-time.ts, executed live during the same investigation),
    /// and a real disk-dump sample — see [[retrocommander-ndfs-metadata-export]] session notes.
    /// </summary>
    [TestFixture]
    public class NdDateTimeTests
    {
        [Test]
        public void FromNdDate_KnownValue_DecodesCorrectly()
        {
            // 0xB9469AE4 / 3108412132: a real value captured from a live-exported NDFS .xat
            // sidecar, cross-verified against ndfs-ts/nd-time.ts (executed live via Node) to
            // decode to exactly 1996-05-03 09:43:36.
            DateTime? result = NdDateTime.FromNdDate(3108412132u);

            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Value, Is.EqualTo(new DateTime(1996, 5, 3, 9, 43, 36)));
        }

        [Test]
        public void ToNdDate_KnownValue_EncodesCorrectly()
        {
            uint raw = NdDateTime.ToNdDate(new DateTime(1996, 5, 3, 9, 43, 36));

            Assert.That(raw, Is.EqualTo(3108412132u));
        }

        [Test]
        public void FromNdDate_Zero_ReturnsNull()
        {
            Assert.That(NdDateTime.FromNdDate(0), Is.Null);
        }

        [Test]
        public void RoundTrip_EpochBoundaries_Survive()
        {
            var min = new DateTime(1950, 1, 1, 0, 0, 0);
            var max = new DateTime(2013, 12, 31, 23, 59, 59);

            Assert.That(NdDateTime.FromNdDate(NdDateTime.ToNdDate(min)), Is.EqualTo(min));
            Assert.That(NdDateTime.FromNdDate(NdDateTime.ToNdDate(max)), Is.EqualTo(max));
        }

        [Test]
        public void ToNdDate_YearOutOfRange_Throws()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => NdDateTime.ToNdDate(new DateTime(1949, 1, 1)));
            Assert.Throws<ArgumentOutOfRangeException>(() => NdDateTime.ToNdDate(new DateTime(2014, 1, 1)));
        }

        [Test]
        public void ToNdDateOrUnset_YearOutOfRange_ReturnsZeroInsteadOfThrowing()
        {
            // The real-world "now" is permanently out of range from 2014 onward (the format's
            // year field is only 6 bits, 1950-2013) — this is the normal case for any code
            // stamping a creation/modified timestamp today, not a rare edge case, so it must
            // never throw. Regression test: NdfsFileSystem.CreateNewFile originally called the
            // throwing ToNdDate directly with DateTime.Now, which broke every NDFS write once run
            // in a year past 2013 (caught by the full RetroIO.Tests suite going red after the
            // date-decode feature first landed).
            Assert.That(NdDateTime.ToNdDateOrUnset(new DateTime(2026, 7, 2)), Is.EqualTo(0u));
            Assert.That(NdDateTime.ToNdDateOrUnset(new DateTime(1949, 1, 1)), Is.EqualTo(0u));
        }

        [Test]
        public void ToNdDateOrUnset_YearInRange_MatchesToNdDate()
        {
            var dt = new DateTime(1996, 5, 3, 9, 43, 36);
            Assert.That(NdDateTime.ToNdDateOrUnset(dt), Is.EqualTo(NdDateTime.ToNdDate(dt)));
        }

        /// <summary>
        /// Ronny's rule (2026-11-07): before 1950 becomes the same day in 1950; after 2013 moves
        /// back 30 years until it fits. Month and time never change; 29 February becomes
        /// 28 February in a year without one. The same cases are in the norskdata-ndfs C, Python
        /// and TypeScript tests.
        /// </summary>
        [TestCase(2026, 11, 7, 1996, 7)]    // today
        [TestCase(2014, 1, 1, 1984, 1)]     // first year that does not fit
        [TestCase(2043, 12, 31, 2013, 31)]  // still one step
        [TestCase(2044, 1, 1, 1984, 1)]     // two steps
        [TestCase(2013, 12, 31, 2013, 31)]  // in range: unchanged
        [TestCase(1950, 1, 1, 1950, 1)]
        [TestCase(1949, 6, 15, 1950, 15)]   // too old
        [TestCase(1800, 3, 2, 1950, 2)]
        [TestCase(2028, 2, 29, 1998, 28)]   // 1998 has no 29 February
        [TestCase(2044, 2, 29, 1984, 29)]   // 1984 has one
        [TestCase(1948, 2, 29, 1950, 28)]
        public void FitNdRange_MovesTheYearAndKeepsTheRest(int year, int month, int day, int wantYear, int wantDay)
        {
            DateTime got = NdDateTime.FitNdRange(new DateTime(year, month, day, 13, 45, 30));
            Assert.That(got, Is.EqualTo(new DateTime(wantYear, month, wantDay, 13, 45, 30)));
        }

        /// <summary>
        /// The rule of 2026-12-02 for a host date: 30 years back, fixed; before 1982 is 1 January
        /// 1982, 00:00:00; the year field runs round after 2013. The same cases are in the
        /// norskdata-ndfs C, Python and TypeScript tests.
        /// </summary>
        [TestCase(2026, 11, 7, 1996, 11, 7)]
        [TestCase(2014, 1, 1, 1984, 1, 1)]
        [TestCase(2013, 12, 31, 1983, 12, 31)]  // moved too: no range is left alone
        [TestCase(2012, 1, 1, 1982, 1, 1)]      // the first that is not before 1982
        [TestCase(2031, 1, 1, 2001, 1, 1)]      // on past 2000
        [TestCase(2043, 12, 31, 2013, 12, 31)]  // the last year that fits
        [TestCase(2044, 1, 1, 1950, 1, 1)]      // 2014 is 1950
        [TestCase(2050, 6, 15, 1956, 6, 15)]
        [TestCase(2028, 2, 29, 1998, 2, 28)]    // 1998 has no 29 February
        [TestCase(2044, 2, 29, 1950, 2, 28)]
        public void HostToSintran_Is30YearsBack(int year, int month, int day, int wantYear, int wantMonth, int wantDay)
        {
            DateTime got = NdDateTime.HostToSintran(new DateTime(year, month, day, 13, 45, 30));
            Assert.That(got, Is.EqualTo(new DateTime(wantYear, wantMonth, wantDay, 13, 45, 30)));
        }

        [TestCase(2011, 12, 31)]
        [TestCase(1996, 5, 3)]
        [TestCase(1, 1, 1)]
        public void HostToSintran_Before1982_IsTheFirstOfJanuary1982(int year, int month, int day)
        {
            DateTime got = NdDateTime.HostToSintran(new DateTime(year, month, day, 13, 45, 30));
            Assert.That(got, Is.EqualTo(new DateTime(1982, 1, 1)));
        }

        /// <summary>
        /// "Now" always packs into a valid, nonzero ND date.
        /// </summary>
        [Test]
        public void Now_IsInRange()
        {
            DateTime? decoded = NdDateTime.FromNdDate(NdDateTime.Now());
            Assert.That(decoded, Is.Not.Null);
            Assert.That(decoded!.Value.Year, Is.InRange(1950, 2013));
        }

        [Test]
        public void FromNdDate_HourField24To31_ClampsToZero()
        {
            // Bits 16-12 (hour) can legally hold 0-31; the source system is known to encode
            // 24-31 in this field. Build a raw word with hour=24 the same way ToNdDate would if
            // it didn't validate hour, to exercise the decode-side clamp directly.
            var withHour0 = new DateTime(1996, 5, 3, 0, 43, 36);
            uint raw = NdDateTime.ToNdDate(withHour0) | (24u << 12);

            DateTime? decoded = NdDateTime.FromNdDate(raw);

            Assert.That(decoded, Is.Not.Null);
            Assert.That(decoded!.Value.Hour, Is.EqualTo(0));
        }

        [Test]
        public void FromNdDate_InvalidMonth_ReturnsNull()
        {
            // Month field (bits 25-22) can hold 0-15; 0 and 13-15 are not valid calendar months.
            uint raw = 0u | (0u << 22); // month = 0, everything else zero -> still fails (year=1950 ok, month=0 invalid)
            raw |= (1u << 17); // day = 1, to isolate the month failure
            Assert.That(NdDateTime.FromNdDate(raw), Is.Null);
        }
    }
}
