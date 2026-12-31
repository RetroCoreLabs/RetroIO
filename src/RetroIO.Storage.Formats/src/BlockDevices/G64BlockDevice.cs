//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Images;

namespace RetroIO.Storage.Formats.BlockDevices
{
    /// <summary>
    /// The normal sectors of a <see cref="G64Image"/>, by track and sector as on a .d64. It is only read.
    /// </summary>
    /// <remarks>
    /// A sector that cannot be read gives an <see cref="IOException"/> with its place and the reason; the others are not affected.
    /// </remarks>
    internal sealed class G64BlockDevice : IBlockDevice
    {
        private const int NormalTracks = 35;
        private const int DriveTracks = 42; // the 1541 can step to it
        private readonly Dictionary<int, GcrSectors.Sector>[] _tracks; // by track number, from 1
        private readonly string[] _problems = new string[DriveTracks + 1];
        private readonly BlockDeviceDescriptor _layout;
        private Stream? _file;

        /// <summary>
        /// Opens a disk.
        /// </summary>
        /// <param name="file">
        /// The .g64 file. The device owns it from here on, when it could be read.
        /// </param>
        /// <exception cref="InvalidDataException">
        /// Thrown when the file is damaged.
        /// </exception>
        internal G64BlockDevice(Stream file)
        {
            G64Image image = G64Image.Read(file);
            int last = NormalTracks;
            _tracks = new Dictionary<int, GcrSectors.Sector>[DriveTracks + 1];
            for (int track = 1; track < _tracks.Length; track++)
            {
                int place = (track - 1) * 2;
                G64Track? raw = place < image.HalfTracks ? image.TrackAt(place) : null;
                _problems[track] = place < image.HalfTracks ? image.ProblemAt(place) : string.Empty;
                _tracks[track] = raw == null ? new Dictionary<int, GcrSectors.Sector>() : GcrSectors.Find(raw.Data.Span, track);
                last = _tracks[track].Count > 0 ? Math.Max(last, track) : last;
            }

            // Tracks after 35 count only when they have sectors: many disks have an empty track 36 or more in the file.
            _layout = last == NormalTracks ? BlockDeviceDescriptor.D64_35Track : last <= 40 ? BlockDeviceDescriptor.D64_40Track : BlockDeviceDescriptor.D64_42Track;
            _file = file;
        }

        /// <inheritdoc/>
        public int BlockSize => GcrSectors.SectorBytes;

        /// <inheritdoc/>
        public uint TotalBlocks => _layout.TotalBlocks;

        /// <inheritdoc/>
        public bool IsReadOnly => true;

        /// <inheritdoc/>
        public bool IsMounted => _file != null;

        /// <inheritdoc/>
        public bool SupportsVariableGeometry => true;

        /// <inheritdoc/>
        public void Mount(Stream imageStream, bool readOnly) => throw new NotSupportedException("This disk is open already");

        /// <inheritdoc/>
        public int ReadBlock(BlockAddress address, Span<byte> buffer)
        {
            if (address.Mode != BlockAddressMode.TrackSector)
            {
                throw new ArgumentException("A sector of this disk is given by track and sector", nameof(address));
            }

            int track = address.Track;
            int sector = address.Sector;
            if (sector >= GetBlocksPerTrack(track))
            {
                throw new ArgumentOutOfRangeException(nameof(address), "Track " + track + " has no sector " + sector);
            }

            if (_problems[track].Length > 0)
            {
                throw new IOException($"Sector {sector} of track {track} cannot be read, like the whole track: {_problems[track]}");
            }

            GcrSectors.Sector found = _tracks[track].TryGetValue(sector, out GcrSectors.Sector there) ? there : new GcrSectors.Sector(null, "is not on the disk");
            byte[] data = found.Data ?? throw new IOException($"Sector {sector} of track {track} {found.Problem}. On a disk with copy protection that can be on purpose");
            data.CopyTo(buffer);
            return data.Length;
        }

        /// <inheritdoc/>
        public void WriteBlock(BlockAddress address, ReadOnlySpan<byte> data) => throw new InvalidOperationException("Cannot write to read-only device");

        /// <inheritdoc/>
        public BlockDeviceInfo GetBlockDeviceInfo()
        {
            return new BlockDeviceInfo
            {
                AddressMode = BlockAddressMode.TrackSector,
                BlockSize = BlockSize,
                TrackCount = (byte)_layout.TotalTracks,
                SectorsPerTrack = (byte)GetBlocksPerTrack(1), // the outer tracks have the most
                TotalBlocks = TotalBlocks,
                TotalSize = (long)TotalBlocks * BlockSize,
                GeometryDescription = "Commodore 1541 raw tracks (" + _layout.TotalTracks + " tracks)",
            };
        }

        /// <inheritdoc/>
        public int GetBlocksPerTrack(int track)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(track, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(track, _layout.TotalTracks);
            return _layout.GetSectorsPerTrack(track);
        }

        /// <inheritdoc/>
        public void Flush()
        {
        }

        /// <summary>
        /// Closes the file.
        /// </summary>
        public void Dispose()
        {
            _file?.Dispose();
            _file = null;
        }
    }
}
