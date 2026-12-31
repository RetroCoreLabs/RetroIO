//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.Images
{
    /// <summary>
    /// The tracks of an Amiga floppy image with sectors only (.adf), for an emulated floppy drive.
    /// </summary>
    /// <remarks>
    /// Any .adf works, also one without a file system. A track is made from its sectors when it is read, and is stored
    /// only when all its sectors are found in what was written.
    /// </remarks>
    public sealed class AdfTrackImage : IFloppyTrackImage
    {
        private const int Sides = 2;
        private const int MostCylinders = 83; // some drives step this far; the limit of WinUAE, disk.cpp line 159

        // One turn without a flux change, for a track the file does not have.
        private const int UnformattedBytes = 12668;

        private readonly Stream _image;
        private readonly int _sectorsPerTrack;
        private readonly int _tracks;

        /// <summary>
        /// Opens an image.
        /// </summary>
        /// <param name="image">
        /// The image. It is closed together with this object.
        /// </param>
        /// <param name="readOnly">
        /// <see langword="true"/> to refuse every write.
        /// </param>
        /// <exception cref="InvalidDataException">
        /// The size is not that of an image with 11 or 22 sectors on a track.
        /// </exception>
        public AdfTrackImage(Stream image, bool readOnly)
        {
            ArgumentNullException.ThrowIfNull(image);
            if (!TryGetLayout(image.Length, out _sectorsPerTrack, out _tracks))
            {
                throw new InvalidDataException($"An image of {image.Length} bytes is not an Amiga floppy with 11 or 22 sectors on a track");
            }

            _image = image;
            IsReadOnly = readOnly || !image.CanWrite;
        }

        /// <inheritdoc/>
        public int Cylinders => (_tracks + Sides - 1) / Sides;

        /// <inheritdoc/>
        public int Heads => Sides;

        /// <inheritdoc/>
        public bool IsReadOnly { get; }

        /// <summary>
        /// Gets a value indicating whether it is a high density disk, with 22 sectors on a track.
        /// </summary>
        public bool IsHighDensity => _sectorsPerTrack == AmigaTrackCoder.HighDensitySectors;

        // A file up to 80 cylinders of double density is taken as a disk with fewer tracks, and stray bytes at its end
        // are left alone. Larger files must have whole cylinders. As WinUAE, disk.cpp lines 1720 to 1785.
        private static bool TryGetLayout(long size, out int sectorsPerTrack, out int tracks)
        {
            const int Track = AmigaTrackCoder.DoubleDensitySectors * AmigaTrackCoder.SectorSize;
            const int FullDisk = 80 * Sides * Track;
            sectorsPerTrack = AmigaTrackCoder.DoubleDensitySectors;
            tracks = (int)Math.Min(size / Track, int.MaxValue);
            if (size < FullDisk + AmigaTrackCoder.SectorSize)
            {
                return tracks > 0;
            }

            if (size % (Sides * Track) == 0 && tracks <= MostCylinders * Sides)
            {
                return true;
            }

            sectorsPerTrack = AmigaTrackCoder.HighDensitySectors;
            tracks /= 2;
            return size % (Sides * 2 * Track) == 0 && tracks >= 80 * Sides && tracks <= MostCylinders * Sides;
        }

        /// <inheritdoc/>
        public FloppyTrack ReadTrack(int cylinder, int head)
        {
            int track = TrackNumber(cylinder, head);
            if (track >= _tracks)
            {
                byte[] empty = new byte[IsHighDensity ? 2 * UnformattedBytes : UnformattedBytes];
                return new FloppyTrack(empty, empty.Length * 8);
            }

            byte[] sectors = new byte[_sectorsPerTrack * AmigaTrackCoder.SectorSize];
            _image.Position = (long)track * sectors.Length;
            _image.ReadExactly(sectors, 0, sectors.Length);
            return AmigaTrackCoder.Encode(sectors, track);
        }

        /// <inheritdoc/>
        public bool WriteTrack(int cylinder, int head, FloppyTrack track)
        {
            ArgumentNullException.ThrowIfNull(track);
            int number = TrackNumber(cylinder, head);
            byte[] sectors = new byte[_sectorsPerTrack * AmigaTrackCoder.SectorSize];
            if (IsReadOnly || number >= _tracks || !AmigaTrackCoder.TryDecode(track, number, sectors))
            {
                return false;
            }

            _image.Position = (long)number * sectors.Length;
            _image.Write(sectors, 0, sectors.Length);
            _image.Flush();
            return true;
        }

        private static int TrackNumber(int cylinder, int head)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(cylinder);
            ArgumentOutOfRangeException.ThrowIfNegative(head);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(head, Sides);
            return cylinder * Sides + head;
        }

        /// <inheritdoc/>
        public void Dispose() => _image.Dispose();
    }
}
