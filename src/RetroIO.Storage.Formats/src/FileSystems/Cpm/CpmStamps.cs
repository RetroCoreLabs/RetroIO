//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Storage.Formats.FileSystems.Cpm
{
    /// <summary>
    /// Which CP/M 3 stamps a disk keeps: the stamp bits of its label's mode byte (byte 12).
    /// </summary>
    /// <remarks>
    /// Measured on disks CP/M 3 stamped: SET [CREATE=ON,UPDATE=ON] leaves 31h and
    /// SET [ACCESS=ON,UPDATE=ON] leaves 61h (bit 0 is the label itself). Create and access share the
    /// first half of a stamp slot, so a disk keeps one of the two.
    /// </remarks>
    [Flags]
    public enum CpmStampMode
    {
        /// <summary>
        /// No stamps: no label, or a label with no stamp bit set.
        /// </summary>
        None = 0,

        /// <summary>
        /// Create stamps, in the first half of each slot.
        /// </summary>
        Create = 0x10,

        /// <summary>
        /// Update stamps, in the second half of each slot.
        /// </summary>
        Update = 0x20,

        /// <summary>
        /// Access stamps, in the first half of each slot instead of create stamps.
        /// </summary>
        Access = 0x40,
    }

    /// <summary>
    /// Gives the time a file is stamped with when it is written.
    /// </summary>
    /// <returns>
    /// The local date and time, as a CP/M machine's clock would give it.
    /// </returns>
    public delegate DateTime CpmClock();

    /// <summary>
    /// Reads and writes the 4-byte CP/M 3 stamp.
    /// </summary>
    /// <remarks>
    /// A day number, low byte first, counting 1 January 1978 as day 1, then the hour and the minute
    /// in BCD (CP/M 3 Programmer's Guide; checked on disks CP/M 3 stamped on 28 November 2026, which
    /// hold day 45C8h, 17864). Day 0 is an empty slot.
    /// </remarks>
    internal static class CpmStamps
    {
        // Day 1 is 1 January 1978, so day 0 is the day before.
        private static readonly DateTime DayZero = new DateTime(1977, 12, 31);

        // The stamp at an offset, or null for an empty one (day 0) or one that is not a valid time.
        public static DateTime? Read(byte[] bytes, int at)
        {
            int day = bytes[at] | (bytes[at + 1] << 8);
            int hour = FromBcd(bytes[at + 2]);
            int minute = FromBcd(bytes[at + 3]);
            if (day == 0 || hour < 0 || hour > 23 || minute < 0 || minute > 59)
            {
                return null;
            }

            return DayZero.AddDays(day).AddHours(hour).AddMinutes(minute);
        }

        // Writes a stamp; seconds are not kept.
        public static void Write(byte[] bytes, int at, DateTime time)
        {
            int day = (time.Date - DayZero).Days;
            if (day < 1 || day > 0xFFFF)
            {
                throw new ArgumentOutOfRangeException(nameof(time), time, "a CP/M 3 stamp holds dates from 1 January 1978 to 5 June 2157");
            }

            bytes[at] = (byte)day;
            bytes[at + 1] = (byte)(day >> 8);
            bytes[at + 2] = ToBcd(time.Hour);
            bytes[at + 3] = ToBcd(time.Minute);
        }

        // -1 when either digit is not 0 to 9.
        private static int FromBcd(byte value)
        {
            int high = value >> 4;
            int low = value & 0x0F;
            return high > 9 || low > 9 ? -1 : (high * 10) + low;
        }

        private static byte ToBcd(int value) => (byte)(((value / 10) << 4) | (value % 10));
    }
}
