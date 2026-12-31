//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Storage.Formats.Images
{
    /// <summary>
    /// One half track of a <see cref="G64Image"/>: the bytes that pass the head in one turn of the disk, as they are in the file.
    /// </summary>
    public sealed class G64Track
    {
        private readonly byte[] _data;
        private readonly byte[]? _speedMap;

        internal G64Track(byte[] data, int zone, byte[]? speedMap)
        {
            _data = data;
            _speedMap = speedMap;
            SpeedZone = speedMap == null ? zone : null;
        }

        /// <summary>
        /// Gets the bytes of the track. The track is a ring: after the last byte comes the first.
        /// </summary>
        public ReadOnlyMemory<byte> Data => _data;

        /// <summary>
        /// Gets the number of bytes in the track.
        /// </summary>
        public int Length => _data.Length;

        /// <summary>
        /// Gets the speed zone of the whole track, 0 (slowest) to 3 (fastest), or <see langword="null"/> when it changes inside the track;
        /// then <see cref="SpeedMap"/> has it.
        /// </summary>
        public int? SpeedZone { get; }

        /// <summary>
        /// Gets the speed of each byte as it is in the file, or nothing when the whole track has one speed.
        /// </summary>
        /// <remarks>
        /// Two bits for each byte of the track, the first byte in the two highest bits. <see cref="SpeedZoneAt"/> takes them apart.
        /// </remarks>
        public ReadOnlyMemory<byte> SpeedMap => _speedMap;

        /// <summary>
        /// Gives the speed zone of one byte, also when the whole track has one speed.
        /// </summary>
        /// <param name="index">
        /// The place of the byte in <see cref="Data"/>.
        /// </param>
        /// <returns>
        /// The zone, 0 to 3.
        /// </returns>
        /// <exception cref="ArgumentOutOfRangeException">
        /// Thrown when the track has no such byte.
        /// </exception>
        public int SpeedZoneAt(int index)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _data.Length);
            return _speedMap == null ? SpeedZone!.Value : (_speedMap[index >> 2] >> (6 - 2 * (index & 3))) & 3;
        }
    }
}
