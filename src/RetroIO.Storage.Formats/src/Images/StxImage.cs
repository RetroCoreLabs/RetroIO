//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using RetroIO.Storage.Formats.Drivers;

namespace RetroIO.Storage.Formats.Images
{
    /// <summary>
    /// A floppy of the Atari ST with its copy protection, in the format of the program Pasti (.stx): what the floppy controller read
    /// from each track, also sectors with a wrong checksum, with bits that change, or without data.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The author of the format did not describe it. The numbers here are those of the Pasti File Documentation of Jean Louis-Guerin,
    /// version 0.5. They are stored low byte first.
    /// </para>
    /// <list type="table">
    /// <listheader><term>Offset</term><description>What</description></listheader>
    /// <item><term>File, 0</term><description><c>RSY</c> and a zero, the version (3), and at 10 the number of tracks</description></item>
    /// <item><term>Track, 0</term><description>Its length with this header, and at 4 the length of the masks for weak bits</description></item>
    /// <item><term>Track, 8</term><description>The number of sectors, flags, at 14 the track with the side in bit 7</description></item>
    /// <item><term>Sector, 0</term><description>Where its data is, counted from behind the masks; at 8 the address on the disk: track, side,
    /// number, size; at 14 what the controller reported</description></item>
    /// </list>
    /// <para>
    /// Without flag 0 the track has no list of sectors: they follow in order, 512 bytes each.
    /// </para>
    /// <para>
    /// A disk for both the Amiga and the Atari (the cover disk of the magazine Zero, issue 14) has sectors of 256 bytes on the first
    /// track, to leave room for the Amiga. TOS needs only the numbers at the start of the boot sector, and reads the second table of
    /// files, which is on the next track. So the boot sector may have any size here.
    /// </para>
    /// </remarks>
    internal sealed class StxImage
    {
        internal const int SectorBytes = 512;
        private const int HeaderBytes = 16;
        private const int TrackHeaderBytes = 16;
        private const int DescriptorBytes = 16;
        private const int KnownVersion = 3;
        private const int HasSectorList = 1;
        private const int WeakBits = 0x80;
        private const int NoData = 0x10;
        private const int ChecksumError = 0x08;

        // By track, side and number. A sector without data has the reason why.
        private readonly Dictionary<int, Sector> _sectors = new Dictionary<int, Sector>();
        private readonly byte[] _boot;
        private readonly int _perTrack;
        private readonly int _sides;

        private StxImage(byte[] boot)
        {
            _boot = boot;
            _perTrack = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(24));
            _sides = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(26));
            Sectors = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(19));
        }

        // The data, or why there is none. Start is what a good sector of another size begins with, filled up with zeros.
        private readonly record struct Sector(byte[]? Data, string Problem, byte[]? Start = null);

        /// <summary>
        /// Reads bytes of the file at an offset; gives <see langword="false"/> when they are not there.
        /// </summary>
        internal delegate bool Reader(long offset, byte[] buffer);

        /// <summary>
        /// Gets the number of sectors of the file system.
        /// </summary>
        internal uint Sectors { get; }

        /// <summary>
        /// Tells whether this is an .stx file with files of TOS on it.
        /// </summary>
        /// <param name="read">
        /// Reads the file.
        /// </param>
        /// <returns>
        /// Whether the boot sector can be read and describes a file system.
        /// </returns>
        internal static bool HasFiles(Reader read)
        {
            try
            {
                return ReadBoot(read) != null;
            }
            catch (InvalidDataException)
            {
                return false;
            }
        }

        /// <summary>
        /// Reads the whole disk.
        /// </summary>
        /// <param name="read">
        /// Reads the file.
        /// </param>
        /// <returns>
        /// The disk.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// Thrown when the file is of another kind, is damaged, or has no files.
        /// </exception>
        internal static StxImage Read(Reader read)
        {
            byte[] boot = ReadBoot(read) ?? throw new InvalidDataException("This disk has no files: the program on it loads itself from the tracks");
            StxImage image = new StxImage(boot);
            List<long> tracks = FindTracks(read);
            for (int i = 0; i < tracks.Count; i++)
            {
                AddSectors(image._sectors, ReadTrack(read, tracks[i]));
            }

            return image;
        }

        /// <summary>
        /// Gives a sector by its place in the file system.
        /// </summary>
        /// <param name="number">
        /// The number, from 0.
        /// </param>
        /// <returns>
        /// The 512 bytes.
        /// </returns>
        /// <exception cref="IOException">
        /// Thrown when the sector cannot be read; the message says where it is and why.
        /// </exception>
        internal byte[] SectorAt(uint number)
        {
            if (number == 0)
            {
                return _boot;
            }

            int track = (int)(number / (uint)(_perTrack * _sides));
            int side = (int)(number / (uint)_perTrack) % _sides;
            int sector = (int)(number % (uint)_perTrack) + 1;
            Sector found = _sectors.TryGetValue(KeyOf(track, side, sector), out Sector there) ? there : new Sector(null, "is not on the disk");
            return found.Data ?? throw new IOException($"Sector {sector} of track {track}, side {side}, {found.Problem}. On a disk with copy protection that can be on purpose");
        }

        // The first sector, or null when it cannot be read or does not describe files that fit in 512-byte sectors.
        private static byte[]? ReadBoot(Reader read)
        {
            List<long> tracks = FindTracks(read);
            byte[] number = new byte[1];
            for (int i = 0; i < tracks.Count; i++)
            {
                if (!read(tracks[i] + 14, number) || number[0] != 0)
                {
                    continue;
                }

                Dictionary<int, Sector> sectors = new Dictionary<int, Sector>();
                AddSectors(sectors, ReadTrack(read, tracks[i]));
                byte[]? boot = sectors.TryGetValue(KeyOf(0, 0, 1), out Sector first) ? first.Data ?? first.Start : null;
                bool good = boot != null && AtariFloppyLayout.HasFiles(boot, long.MaxValue)
                    && BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(24)) is > 0 and <= 56
                    && BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(26)) is 1 or 2;
                return good ? boot : null;
            }

            return null;
        }

        private static List<long> FindTracks(Reader read)
        {
            byte[] header = new byte[HeaderBytes];
            if (!read(0, header) || !header.AsSpan(0, 4).SequenceEqual("RSY\0"u8))
            {
                throw new InvalidDataException("Not an .stx file: it does not start with RSY");
            }

            int version = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(4));
            if (version != KnownVersion)
            {
                throw new InvalidDataException("This .stx file has version " + version + ", and only version 3 is known");
            }

            List<long> tracks = new List<long>();
            byte[] length = new byte[4];
            long at = HeaderBytes;
            for (int i = 0; i < header[10]; i++)
            {
                if (!read(at, length) || BinaryPrimitives.ReadUInt32LittleEndian(length) < TrackHeaderBytes)
                {
                    throw new InvalidDataException("The .stx file is damaged or cut off at track record " + i);
                }

                tracks.Add(at);
                at += BinaryPrimitives.ReadUInt32LittleEndian(length);
            }

            return tracks;
        }

        private static byte[] ReadTrack(Reader read, long at)
        {
            const uint MostBytes = 1 << 20; // a track has about 6250 bytes; a wrong length must not take all memory
            byte[] length = new byte[4];
            uint size = read(at, length) ? BinaryPrimitives.ReadUInt32LittleEndian(length) : 0;
            byte[] record = new byte[Math.Min(size, MostBytes)];
            if (size is < TrackHeaderBytes or > MostBytes || !read(at, record))
            {
                throw new InvalidDataException("The .stx file is damaged or cut off at byte " + at);
            }

            return record;
        }

        private static void AddSectors(Dictionary<int, Sector> sectors, byte[] record)
        {
            int count = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(8));
            int flags = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(10));
            int track = record[14] & 0x7F;
            int side = record[14] >> 7;
            bool hasList = (flags & HasSectorList) != 0;
            long data = TrackHeaderBytes + (hasList ? (long)count * DescriptorBytes + BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(4)) : 0);
            for (int i = 0; i < count; i++)
            {
                if (!hasList)
                {
                    Add(sectors, KeyOf(track, side, i + 1), DataAt(record, data + (long)i * SectorBytes));
                    continue;
                }

                int at = TrackHeaderBytes + i * DescriptorBytes;
                if (at + DescriptorBytes > record.Length)
                {
                    throw new InvalidDataException("The .stx file is damaged in track " + track);
                }

                // The controller looks for the track and the number, and does not compare the side. A sector with another track in its
                // address is there for the protection and is never found.
                if (record[at + 8] == track)
                {
                    int status = record[at + 14];
                    Sector sector = (status & NoData) != 0 ? new Sector(null, "has no data")
                        : (status & ChecksumError) != 0 ? new Sector(null, "has a wrong checksum")
                        : (status & WeakBits) != 0 ? new Sector(null, "has weak bits, which are different each time they are read")
                        : DataAt(record, data + BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(at)), 128 << (record[at + 11] & 3));
                    Add(sectors, KeyOf(track, side, record[at + 10]), sector);
                }
            }
        }

        // A number can be on the track twice; the one that can be read is the one with the files.
        private static void Add(Dictionary<int, Sector> sectors, int key, Sector sector)
        {
            if (!sectors.TryGetValue(key, out Sector earlier) || earlier.Data == null)
            {
                sectors[key] = sector;
            }
        }

        private static Sector DataAt(byte[] record, long at, int size = SectorBytes)
        {
            if (at + size > record.Length)
            {
                return new Sector(null, "is cut off in the file");
            }

            byte[] data = new byte[SectorBytes];
            record.AsSpan((int)at, Math.Min(size, SectorBytes)).CopyTo(data);
            return size == SectorBytes ? new Sector(data, string.Empty) : new Sector(null, "has " + size + " bytes in place of 512", data);
        }

        private static int KeyOf(int track, int side, int number) => track << 16 | side << 8 | number;
    }
}
