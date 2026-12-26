//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// A floppy image seen as tracks of raw bits, the way a disk controller sees the disk.
    /// </summary>
    /// <remarks>
    /// An emulated floppy drive reads and writes through this, whatever file is behind it. A format with sectors only
    /// makes the tracks as they are asked for, and a format with raw tracks hands them out as they are.
    /// </remarks>
    public interface IFloppyTrackImage : IDisposable
    {
        /// <summary>
        /// Gets the number of cylinders in the image.
        /// </summary>
        int Cylinders { get; }

        /// <summary>
        /// Gets the number of sides.
        /// </summary>
        int Heads { get; }

        /// <summary>
        /// Gets a value indicating whether the disk is write protected.
        /// </summary>
        bool IsReadOnly { get; }

        /// <summary>
        /// Gets one turn of a track.
        /// </summary>
        /// <param name="cylinder">
        /// The cylinder, 0 at the outer edge. One past the last cylinder of the image is an unformatted track.
        /// </param>
        /// <param name="head">
        /// The side, 0 or 1.
        /// </param>
        /// <returns>
        /// The track. The caller can change it; the image does not see that until it is written.
        /// </returns>
        FloppyTrack ReadTrack(int cylinder, int head);

        /// <summary>
        /// Stores one turn of a track.
        /// </summary>
        /// <param name="cylinder">
        /// The cylinder, 0 at the outer edge.
        /// </param>
        /// <param name="head">
        /// The side, 0 or 1.
        /// </param>
        /// <param name="track">
        /// The whole turn, with what was written to it. It can start at any place.
        /// </param>
        /// <returns>
        /// <see langword="false"/> when this kind of image cannot hold the track, such as a track with a sector missing in
        /// an image with sectors only. The image is then as it was.
        /// </returns>
        bool WriteTrack(int cylinder, int head, FloppyTrack track);
    }

    /// <summary>
    /// The bits of one turn of a track, clock bits included, in the order they pass the head.
    /// </summary>
    public sealed class FloppyTrack
    {
        /// <summary>
        /// Makes a track.
        /// </summary>
        /// <param name="bits">
        /// The bits, the highest bit of each byte first.
        /// </param>
        /// <param name="bitCount">
        /// How many of the bits belong to the turn. After the last one the first follows again.
        /// </param>
        public FloppyTrack(byte[] bits, int bitCount)
        {
            ArgumentNullException.ThrowIfNull(bits);
            ArgumentOutOfRangeException.ThrowIfNegative(bitCount);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(bitCount, bits.Length * 8);
            Bits = bits;
            BitCount = bitCount;
        }

        /// <summary>
        /// Gets the bits, the highest bit of each byte first.
        /// </summary>
        public byte[] Bits { get; }

        /// <summary>
        /// Gets the number of bits in the turn.
        /// </summary>
        public int BitCount { get; }
    }
}
