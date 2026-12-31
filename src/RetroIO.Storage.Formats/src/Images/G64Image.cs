//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.IO;

namespace RetroIO.Storage.Formats.Images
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
    /// The data of a track begins with its length, 2 bytes. The blocks can be in any order.
    /// </para>
    /// <para>
    /// A track that is written goes to its old place, or behind the end of the file when it has none or does not fit there. The rest of
    /// the file stays as it was. Nothing reaches the disk of the computer before <see cref="Save"/>.
    /// </para>
    /// </remarks>
    public sealed class G64Image
    {
        private const int HeaderBytes = 12;
        private const int EntryBytes = 4;
        private const int LastZone = 3;
        private readonly G64Track?[] _tracks;
        private readonly string[] _problems;
        private byte[] _file;

        private G64Image(byte[] file, G64Track?[] tracks, string[] problems, int largestTrack)
        {
            _file = file;
            _problems = problems;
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
        /// Thrown when the file is of another kind, or its header or its lists are damaged.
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
        /// Thrown when the file is of another kind, or its header or its lists are damaged.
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
            string[] problems = new string[count];
            for (int i = 0; i < count; i++)
            {
                uint offset = BinaryPrimitives.ReadUInt32LittleEndian(offsets.Slice(i * EntryBytes));
                problems[i] = string.Empty;
                if (offset != 0)
                {
                    tracks[i] = ReadTrack(file, offset, BinaryPrimitives.ReadUInt32LittleEndian(speeds.Slice(i * EntryBytes)), largest, out problems[i]);
                }
            }

            return new G64Image(file.ToArray(), tracks, problems, largest);
        }

        /// <summary>
        /// Gives a half track.
        /// </summary>
        /// <param name="halfTrack">
        /// Its place, from 0: 0 is track 1, 1 is track 1.5, 2 is track 2, and 34 is track 18.
        /// </param>
        /// <returns>
        /// The track, or <see langword="null"/> when the file has none there, or one that cannot be read; <see cref="ProblemAt"/> tells which.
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

        /// <summary>
        /// Tells why a half track that is in the file cannot be read. The other tracks are not affected.
        /// </summary>
        /// <param name="halfTrack">
        /// Its place, as for <see cref="TrackAt"/>.
        /// </param>
        /// <returns>
        /// The reason, or an empty string when the track was read or the file has none there.
        /// </returns>
        /// <exception cref="ArgumentOutOfRangeException">
        /// Thrown when the place is not below <see cref="HalfTracks"/>.
        /// </exception>
        public string ProblemAt(int halfTrack)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(halfTrack);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(halfTrack, _problems.Length);
            return _problems[halfTrack];
        }

        /// <summary>
        /// Puts a track with one speed in the place of the old one, or where there was none.
        /// </summary>
        /// <param name="halfTrack">
        /// Its place, as for <see cref="TrackAt"/>.
        /// </param>
        /// <param name="data">
        /// The bytes of one turn, up to <see cref="LargestTrackBytes"/>.
        /// </param>
        /// <param name="speedZone">
        /// The speed, 0 to 3.
        /// </param>
        /// <exception cref="ArgumentOutOfRangeException">
        /// Thrown when the file has no such half track, or there is no such speed.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// Thrown when the track is empty or too long for the file.
        /// </exception>
        public void WriteTrack(int halfTrack, ReadOnlySpan<byte> data, int speedZone)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(speedZone);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(speedZone, LastZone);
            PutData(halfTrack, data);
            SetEntry(SpeedEntry(halfTrack), speedZone);
            _problems[halfTrack] = string.Empty;
            _tracks[halfTrack] = new G64Track(data.ToArray(), speedZone, null);
        }

        /// <summary>
        /// Puts a track whose speed changes in the place of the old one, or where there was none.
        /// </summary>
        /// <param name="halfTrack">
        /// Its place, as for <see cref="TrackAt"/>.
        /// </param>
        /// <param name="data">
        /// The bytes of one turn, up to <see cref="LargestTrackBytes"/>.
        /// </param>
        /// <param name="speedMap">
        /// The speed of each byte as in <see cref="G64Track.SpeedMap"/>, always for a track of <see cref="LargestTrackBytes"/>.
        /// </param>
        /// <exception cref="ArgumentOutOfRangeException">
        /// Thrown when the file has no such half track.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// Thrown when the track is empty or too long for the file, or the map has another length.
        /// </exception>
        public void WriteTrack(int halfTrack, ReadOnlySpan<byte> data, ReadOnlySpan<byte> speedMap)
        {
            int length = MapBytes(LargestTrackBytes);
            if (speedMap.Length != length)
            {
                throw new ArgumentException("The speed map has " + speedMap.Length + " bytes, and this file needs " + length, nameof(speedMap));
            }

            PutData(halfTrack, data);
            uint at = EntryAt(SpeedEntry(halfTrack));
            if (at <= LastZone || IsShared(at))
            {
                at = Append(length);
                SetEntry(SpeedEntry(halfTrack), (int)at);
            }

            speedMap.CopyTo(_file.AsSpan((int)at));
            _problems[halfTrack] = string.Empty;
            _tracks[halfTrack] = new G64Track(data.ToArray(), 0, speedMap.ToArray());
        }

        /// <summary>
        /// Writes the whole file.
        /// </summary>
        /// <param name="file">
        /// Where to write it, from the start. What was there is replaced. It stays open.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="file"/> is null.
        /// </exception>
        public void Save(Stream file)
        {
            ArgumentNullException.ThrowIfNull(file);
            file.Position = 0;
            file.Write(_file);
            if (file.Length > _file.Length)
            {
                file.SetLength(_file.Length);
            }

            file.Flush();
        }

        // Some files have tracks with a wrong length, and good ones beside them.
        private static G64Track? ReadTrack(ReadOnlySpan<byte> file, uint offset, uint speed, int largest, out string problem)
        {
            bool isThere = (long)offset + 2 <= file.Length;
            int length = isThere ? BinaryPrimitives.ReadUInt16LittleEndian(file.Slice((int)offset)) : 0;
            bool hasMap = speed > LastZone;
            problem = isThere && (length == 0 || length > largest) ? "the file gives it " + length + " bytes, and the largest track has " + largest
                : !isThere || (long)offset + 2 + length > file.Length ? "it is not all in the file"
                : hasMap && (long)speed + MapBytes(largest) > file.Length ? "its speed map is not all in the file"
                : string.Empty;
            if (problem.Length > 0)
            {
                return null;
            }

            byte[]? map = hasMap ? file.Slice((int)speed, MapBytes(largest)).ToArray() : null;
            return new G64Track(file.Slice((int)offset + 2, length).ToArray(), (int)speed, map);
        }

        // The map always covers the largest track: 1982 bytes for 7928.
        private static int MapBytes(int largest) => (largest + 3) / 4;

        private static int TrackEntry(int halfTrack) => HeaderBytes + halfTrack * EntryBytes;

        private int SpeedEntry(int halfTrack) => TrackEntry(_tracks.Length + halfTrack);

        private uint EntryAt(int entry) => BinaryPrimitives.ReadUInt32LittleEndian(_file.AsSpan(entry));

        private void SetEntry(int entry, int value) => BinaryPrimitives.WriteInt32LittleEndian(_file.AsSpan(entry), value);

        private void PutData(int halfTrack, ReadOnlySpan<byte> data)
        {
            G64Track? old = TrackAt(halfTrack);
            if (data.Length == 0 || data.Length > LargestTrackBytes)
            {
                throw new ArgumentException("A track of this file has 1 to " + LargestTrackBytes + " bytes, and not " + data.Length, nameof(data));
            }

            // Some programs leave no room between the tracks, and entries can point to the same data. Nothing of another track may change.
            uint at = EntryAt(TrackEntry(halfTrack));
            int needed = 2 + Math.Max(data.Length, old?.Length ?? 0);
            if (old == null || IsShared(at) || IsUsedAfter(at, needed))
            {
                at = Append(2 + LargestTrackBytes);
                SetEntry(TrackEntry(halfTrack), (int)at);
            }
            else if (at + needed > _file.Length)
            {
                Append((int)at + needed - _file.Length);
            }

            Span<byte> block = _file.AsSpan((int)at, needed);
            BinaryPrimitives.WriteUInt16LittleEndian(block, (ushort)data.Length);
            data.CopyTo(block.Slice(2));
            block.Slice(2 + data.Length).Clear(); // the end of a longer old track
        }

        // Makes the file longer with zeros, and gives the place where they begin.
        private uint Append(int count)
        {
            int end = _file.Length;
            Array.Resize(ref _file, end + count);
            return (uint)end;
        }

        // Whether more than one entry points to a block.
        private bool IsShared(uint at)
        {
            int found = 0;
            for (int i = 0; i < _tracks.Length * 2; i++)
            {
                found += EntryAt(TrackEntry(i)) == at ? 1 : 0;
            }

            return found > 1;
        }

        // Whether another block begins in the bytes from here.
        private bool IsUsedAfter(uint at, int count)
        {
            for (int i = 0; i < _tracks.Length * 2; i++)
            {
                uint other = EntryAt(TrackEntry(i));
                if (other > at && other < at + count)
                {
                    return true;
                }
            }

            return false;
        }

        private static ReadOnlySpan<byte> Part(ReadOnlySpan<byte> file, long offset, int length, string name)
        {
            return offset + length <= file.Length
                ? file.Slice((int)offset, length)
                : throw new InvalidDataException("The .g64 file is damaged or cut off: its " + name + " is not all there");
        }
    }
}
