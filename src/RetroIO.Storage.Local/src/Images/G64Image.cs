//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.IO;

namespace RetroIO.Storage.Local.Images
{
    /// <summary>
    /// A floppy of the Commodore 1541 as the head of the drive sees it (.g64): the raw bytes of each track and half track, with the speed
    /// they were written at. Disks with copy protection keep what a .d64 cannot hold.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The format is described in the VICE manual, section 17.3.1. Numbers are stored low byte first.
    /// </para>
    /// <list type="table">
    /// <listheader><term>Offset</term><description>What</description></listheader>
    /// <item><term>0</term><description><c>GCR-1541</c>, then the version (0)</description></item>
    /// <item><term>9</term><description>The number of half tracks, usually 84, and at 10 the largest size of a track, usually 7928</description></item>
    /// <item><term>12</term><description>For each half track the offset of its data, 4 bytes, or 0 when there is none</description></item>
    /// <item><term>After it</term><description>For each half track its speed zone, 4 bytes, or the offset of a map with the speed of each byte when it is over 3</description></item>
    /// </list>
    /// <para>
    /// The data of a track begins with its length, 2 bytes. Nothing is written by this class.
    /// </para>
    /// </remarks>
    public sealed class G64Image
    {
        private const int HeaderBytes = 12;
        private const int EntryBytes = 4;
        private const int LastZone = 3;
        private readonly G64Track?[] _tracks;

        private G64Image(G64Track?[] tracks, int largestTrack)
        {
            _tracks = tracks;
            LargestTrackBytes = largestTrack;
        }

        /// <summary>
        /// Gets the number of half tracks the file has a place for, also those without data.
        /// </summary>
        public int HalfTracks => _tracks.Length;

        /// <summary>
        /// Gets the number of bytes the file keeps for each track; no track is longer.
        /// </summary>
        public int LargestTrackBytes { get; }

        /// <summary>
        /// Tells whether a file begins as a .g64 file of the 1541 does.
        /// </summary>
        /// <param name="start">
        /// The first bytes of the file, 8 or more.
        /// </param>
        /// <returns>
        /// Whether they are <c>GCR-1541</c>.
        /// </returns>
        public static bool IsG64(ReadOnlySpan<byte> start) => start.StartsWith("GCR-1541"u8);

        /// <summary>
        /// Reads a disk from a stream, from its start to its end.
        /// </summary>
        /// <param name="file">
        /// The file. It stays open.
        /// </param>
        /// <returns>
        /// The disk.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="file"/> is null.
        /// </exception>
        /// <exception cref="InvalidDataException">
        /// Thrown when the file is of another kind or is damaged.
        /// </exception>
        public static G64Image Read(Stream file)
        {
            ArgumentNullException.ThrowIfNull(file);
            const int MostBytes = 1 << 24; // a disk is under 1 MB; a large file with the wrong name must not take all memory
            if (file.Length > MostBytes)
            {
                throw new InvalidDataException("This file is too large for a .g64 file: " + file.Length + " bytes");
            }

            byte[] bytes = new byte[file.Length];
            file.Position = 0;
            file.ReadExactly(bytes);
            return Read(bytes);
        }

        /// <summary>
        /// Reads a disk from the bytes of a file.
        /// </summary>
        /// <param name="file">
        /// The whole file. The tracks are copied out of it.
        /// </param>
        /// <returns>
        /// The disk.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// Thrown when the file is of another kind or is damaged.
        /// </exception>
        public static G64Image Read(ReadOnlySpan<byte> file)
        {
            if (!IsG64(file))
            {
                throw new InvalidDataException("Not a .g64 file of the 1541: it does not start with GCR-1541");
            }

            ReadOnlySpan<byte> header = Part(file, 0, HeaderBytes, "header");
            if (header[8] != 0)
            {
                throw new InvalidDataException("This .g64 file has version " + header[8] + ", and only version 0 is known");
            }

            int count = header[9];
            int largest = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(10));
            ReadOnlySpan<byte> offsets = Part(file, HeaderBytes, count * EntryBytes, "list of tracks");
            ReadOnlySpan<byte> speeds = Part(file, HeaderBytes + count * EntryBytes, count * EntryBytes, "list of speeds");
            G64Track?[] tracks = new G64Track?[count];
            for (int i = 0; i < count; i++)
            {
                uint offset = BinaryPrimitives.ReadUInt32LittleEndian(offsets.Slice(i * EntryBytes));
                if (offset != 0)
                {
                    tracks[i] = ReadTrack(file, offset, BinaryPrimitives.ReadUInt32LittleEndian(speeds.Slice(i * EntryBytes)), largest, "track " + NameOf(i));
                }
            }

            return new G64Image(tracks, largest);
        }

        /// <summary>
        /// Gives a half track.
        /// </summary>
        /// <param name="halfTrack">
        /// Its place, from 0: 0 is track 1, 1 is track 1.5, 2 is track 2, and 34 is track 18.
        /// </param>
        /// <returns>
        /// The track, or <see langword="null"/> when the file has none there.
        /// </returns>
        /// <exception cref="ArgumentOutOfRangeException">
        /// Thrown when the place is not below <see cref="HalfTracks"/>.
        /// </exception>
        public G64Track? TrackAt(int halfTrack)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(halfTrack);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(halfTrack, _tracks.Length);
            return _tracks[halfTrack];
        }

        private static string NameOf(int halfTrack) => (halfTrack / 2 + 1) + (halfTrack % 2 == 0 ? string.Empty : ".5");

        private static G64Track ReadTrack(ReadOnlySpan<byte> file, uint offset, uint speed, int largest, string name)
        {
            int length = BinaryPrimitives.ReadUInt16LittleEndian(Part(file, offset, 2, name));
            if (length == 0 || length > largest)
            {
                throw new InvalidDataException("The .g64 file is damaged: " + name + " has " + length + " bytes, and the largest track " + largest);
            }

            // The map covers the largest track: 1982 bytes for 7928.
            byte[]? map = speed > LastZone ? Part(file, speed, (largest + 3) / 4, "speed map of " + name).ToArray() : null;
            return new G64Track(Part(file, (long)offset + 2, length, name).ToArray(), (int)speed, map);
        }

        private static ReadOnlySpan<byte> Part(ReadOnlySpan<byte> file, long offset, int length, string name)
        {
            return offset + length <= file.Length
                ? file.Slice((int)offset, length)
                : throw new InvalidDataException("The .g64 file is damaged or cut off: its " + name + " is not all there");
        }
    }
}
