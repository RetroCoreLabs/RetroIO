//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Images;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// The raw tracks made from an .adf image, and the way back.
    /// </summary>
    [TestFixture]
    [Category("Amiga")]
    public sealed class AmigaTrackTests
    {
        private const int Gap = 700;        // of a double density track of 12,668 bytes
        private const int DoubleDensity = 901120;

        // Sector 0 of track 0 of a blank disk, worked out in the Amiga Internals documents: floppy-track.md,
        // "A worked example".
        [Test]
        public void FirstSector_IsTheOneInTheDocuments()
        {
            byte[] disk = new byte[DoubleDensity];
            "DOS"u8.CopyTo(disk);
            using AdfTrackImage image = new AdfTrackImage(new MemoryStream(disk), false);
            FloppyTrack track = image.ReadTrack(0, 0);
            Assert.That(track.BitCount, Is.EqualTo(12668 * 8));
            Assert.That(track.Bits.AsSpan(0, Gap).IndexOfAnyExcept((byte)0xAA), Is.EqualTo(-1), "the gap");
            uint[] expected =
            {
                0xAAAAAAAA, 0x44894489, 0x552AAAA5, 0x552AAAA9, 0x2AAAAAAA, 0xAAAAAAAA, 0xAAAAAAAA, 0xAAAAAAAA,
                0xAAAAAAAA, 0xAAAAAAAA, 0xAAAAAAAA, 0xAAAAAAAA, 0xAAAAAAAA, 0xAAAAAAA4, 0xAAAAAAAA, 0x444A52AA, 0xAAA5292A,
            };
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.That(Long(track, Gap + 4 * i), Is.EqualTo(expected[i]), "offset " + 4 * i);
            }

            Assert.That(Long(track, Gap + 576), Is.EqualTo(0x4445512Au), "even data bits");
        }

        // No more than three zero bits in a row, and never two ones, also over the end of the turn. The sync words keep
        // that too, so it holds for every bit of the track.
        [Test]
        public void EveryTrack_KeepsTheClockRule([Values(DoubleDensity, 2 * DoubleDensity)] int size)
        {
            using AdfTrackImage image = new AdfTrackImage(new MemoryStream(Content(size)), false);
            FloppyTrack track = image.ReadTrack(17, 1);
            int zeros = 0;
            int previous = 0;
            for (int i = 0; i < track.BitCount + 100; i++)
            {
                int at = i % track.BitCount;
                int bit = (track.Bits[at >> 3] >> (7 - (at & 7))) & 1;
                Assert.That(bit + previous, Is.LessThan(2), "two ones at bit " + i);
                zeros = bit == 1 ? 0 : zeros + 1;
                Assert.That(zeros, Is.LessThan(4), "four zeros at bit " + i);
                previous = bit;
            }
        }

        // The whole disk goes out as tracks, each turned to start at another bit, and comes back the same.
        [Test]
        public void EveryTrack_ComesBack_FromAnyStartingBit([Values(DoubleDensity, 2 * DoubleDensity, 83 * 2 * 11 * 512)] int size)
        {
            byte[] disk = Content(size);
            MemoryStream copy = new MemoryStream();
            copy.SetLength(size);
            using AdfTrackImage from = new AdfTrackImage(new MemoryStream(disk), true);
            using AdfTrackImage to = new AdfTrackImage(copy, false);
            Assert.That(from.IsHighDensity, Is.EqualTo(size == 2 * DoubleDensity));
            Random random = new Random(4);
            for (int cylinder = 0; cylinder < from.Cylinders; cylinder++)
            {
                for (int head = 0; head < from.Heads; head++)
                {
                    FloppyTrack track = from.ReadTrack(cylinder, head);
                    Assert.That(to.WriteTrack(cylinder, head, Turn(track, random.Next(track.BitCount))), Is.True);
                }
            }

            Assert.That(copy.ToArray().AsSpan().SequenceEqual(disk), Is.True);
        }

        [Test]
        public void TracksThatCannotBeStored_AreRefused_AndNothingChanges()
        {
            byte[] disk = Content(DoubleDensity);
            MemoryStream stream = new MemoryStream((byte[])disk.Clone());
            using AdfTrackImage image = new AdfTrackImage(stream, false);
            FloppyTrack good = image.ReadTrack(5, 0);
            Assert.That(image.WriteTrack(5, 1, good), Is.False, "the sectors say another track");

            FloppyTrack damaged = image.ReadTrack(5, 0);
            damaged.Bits[Gap + 3 * 1088 + 600] ^= 0x10; // a data bit
            Assert.That(image.WriteTrack(5, 0, damaged), Is.False, "a checksum is wrong");

            FloppyTrack otherSync = image.ReadTrack(5, 0);
            otherSync.Bits[Gap + 4] = 0x55;
            otherSync.Bits[Gap + 6] = 0x55;
            Assert.That(image.WriteTrack(5, 0, otherSync), Is.False, "a sector is missing");
            Assert.That(image.WriteTrack(5, 0, new FloppyTrack(new byte[10], 80)), Is.False);
            Assert.That(image.WriteTrack(80, 0, good), Is.False, "past the end");
            Assert.That(image.ReadTrack(80, 0).Bits.AsSpan().IndexOfAnyExcept((byte)0), Is.EqualTo(-1), "unformatted");
            Assert.That(stream.ToArray().AsSpan().SequenceEqual(disk), Is.True);

            using AdfTrackImage locked = new AdfTrackImage(new MemoryStream(disk), true);
            Assert.That(locked.WriteTrack(5, 0, good), Is.False);
        }

        [Test]
        public void Sizes_AreCheckedAsTheDocumentsSay()
        {
            Assert.That(CylindersOf(DoubleDensity + 511), Is.EqualTo(80));
            Assert.That(CylindersOf(40 * 2 * 5632), Is.EqualTo(40));
            Assert.That(CylindersOf(82 * 2 * 5632), Is.EqualTo(82));
            Assert.Throws<InvalidDataException>(() => CylindersOf(DoubleDensity + 512));
            Assert.Throws<InvalidDataException>(() => CylindersOf(84 * 2 * 5632));
            Assert.Throws<InvalidDataException>(() => CylindersOf(100));
        }

        private static int CylindersOf(int size)
        {
            using AdfTrackImage image = new AdfTrackImage(new MemoryStream(new byte[size]), true);
            return image.Cylinders;
        }

        private static byte[] Content(int length)
        {
            byte[] data = new byte[length];
            new Random(length).NextBytes(data);
            return data;
        }

        private static uint Long(FloppyTrack track, int at) => BinaryPrimitives.ReadUInt32BigEndian(track.Bits.AsSpan(at));

        // The same turn, starting at another bit.
        private static FloppyTrack Turn(FloppyTrack track, int start)
        {
            byte[] bits = new byte[track.Bits.Length];
            for (int i = 0; i < track.BitCount; i++)
            {
                int from = (start + i) % track.BitCount;
                if ((track.Bits[from >> 3] & (0x80 >> (from & 7))) != 0)
                {
                    bits[i >> 3] |= (byte)(0x80 >> (i & 7));
                }
            }

            return new FloppyTrack(bits, track.BitCount);
        }
    }
}
