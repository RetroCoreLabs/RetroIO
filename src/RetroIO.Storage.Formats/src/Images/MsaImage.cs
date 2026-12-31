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
    /// A floppy packed by the Magic Shadow Archiver of the Atari ST (.msa): a header of five words, high byte first, and then the
    /// tracks, each with its length before it.
    /// </summary>
    /// <remarks>
    /// Sources: "Atari Image File Formats" by DrCoolZic (info-coach.fr), after Damien Burke 1997, and msa.c of the emulator Hatari.
    /// A track as long as its sectors is stored as it is. In a shorter one the byte E5h starts a run: the byte that is repeated, and a
    /// word that says how often.
    /// </remarks>
    public sealed class MsaImage
    {
        /// <summary>
        /// The length of the header.
        /// </summary>
        public const int HeaderBytes = 10;

        private const ushort Mark = 0x0E0F;
        private const byte RunMark = 0xE5;
        private const int SectorBytes = 512;
        private const int ShortestRun = 4; // a run takes four bytes itself

        private MsaImage(int sectorsPerTrack, int sides, int firstTrack, int lastTrack)
        {
            SectorsPerTrack = sectorsPerTrack;
            Sides = sides;
            FirstTrack = firstTrack;
            Tracks = lastTrack - firstTrack + 1;
        }

        /// <summary>
        /// Gets the sectors on a track.
        /// </summary>
        public int SectorsPerTrack { get; }

        /// <summary>
        /// Gets the number of sides, 1 or 2.
        /// </summary>
        public int Sides { get; }

        /// <summary>
        /// Gets the first track in the file. It is not 0 when the disk was cut into several files.
        /// </summary>
        public int FirstTrack { get; }

        /// <summary>
        /// Gets the number of tracks in the file.
        /// </summary>
        public int Tracks { get; }

        /// <summary>
        /// Gets the bytes of a track with all its sectors.
        /// </summary>
        public int TrackBytes => SectorsPerTrack * SectorBytes;

        /// <summary>
        /// Describes a whole disk.
        /// </summary>
        /// <param name="tracks">
        /// The tracks on a side.
        /// </param>
        /// <param name="sides">
        /// The sides.
        /// </param>
        /// <param name="sectorsPerTrack">
        /// The sectors on a track.
        /// </param>
        /// <returns>
        /// The description.
        /// </returns>
        public static MsaImage Of(int tracks, int sides, int sectorsPerTrack) => new MsaImage(sectorsPerTrack, sides, 0, tracks - 1);

        /// <summary>
        /// Reads the header. The limits are those of Hatari.
        /// </summary>
        /// <param name="header">
        /// The first bytes of the file.
        /// </param>
        /// <returns>
        /// The description, or <c>null</c> when this is not the header of an .msa file.
        /// </returns>
        public static MsaImage? ReadHeader(ReadOnlySpan<byte> header)
        {
            if (header.Length < HeaderBytes || Word(header, 0) != Mark)
            {
                return null;
            }

            int sectors = Word(header, 2);
            int sides = Word(header, 4) + 1;
            int first = Word(header, 6);
            int last = Word(header, 8);
            return sectors is < 1 or > 56 || sides > 2 || last > 86 || first > last ? null : new MsaImage(sectors, sides, first, last);
        }

        /// <summary>
        /// Takes the sectors out of a file.
        /// </summary>
        /// <param name="file">
        /// The whole file.
        /// </param>
        /// <param name="mostTracks">
        /// How many tracks to take out, counted over both sides; the rest is not looked at.
        /// </param>
        /// <returns>
        /// The sectors, track after track and side after side.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// Thrown when the file is cut off or damaged.
        /// </exception>
        public byte[] Unpack(ReadOnlySpan<byte> file, int mostTracks = int.MaxValue)
        {
            int count = Math.Min(Tracks * Sides, mostTracks);
            byte[] sectors = new byte[count * TrackBytes];
            int at = HeaderBytes;
            for (int track = 0; track < count; track++)
            {
                int length = at + 2 <= file.Length ? Word(file, at) : int.MaxValue;
                at += 2;
                if (length > file.Length - at)
                {
                    throw new InvalidDataException("The .msa file is cut off in track " + (FirstTrack + track / Sides) + ", side " + track % Sides);
                }

                if (!UnpackTrack(file.Slice(at, length), sectors.AsSpan(track * TrackBytes, TrackBytes)))
                {
                    throw new InvalidDataException("The .msa file is damaged in track " + (FirstTrack + track / Sides) + ", side " + track % Sides);
                }

                at += length;
            }

            return sectors;
        }

        /// <summary>
        /// Makes the file.
        /// </summary>
        /// <param name="sectors">
        /// The sectors of all tracks.
        /// </param>
        /// <param name="pack">
        /// Whether tracks are packed. A file without packing is as good, and its length is known beforehand.
        /// </param>
        /// <returns>
        /// The file.
        /// </returns>
        public byte[] ToFile(ReadOnlySpan<byte> sectors, bool pack)
        {
            byte[] file = new byte[HeaderBytes + Tracks * Sides * (2 + TrackBytes)];
            Put(file, 0, Mark);
            Put(file, 2, SectorsPerTrack);
            Put(file, 4, Sides - 1);
            Put(file, 6, FirstTrack);
            Put(file, 8, FirstTrack + Tracks - 1);
            int at = HeaderBytes;
            for (int track = 0; track < Tracks * Sides; track++)
            {
                ReadOnlySpan<byte> data = sectors.Slice(track * TrackBytes, TrackBytes);
                Span<byte> target = file.AsSpan(at + 2, TrackBytes);
                int length = pack ? PackTrack(data, target) : TrackBytes;
                if (length == TrackBytes)
                {
                    data.CopyTo(target); // packing does not make it shorter
                }

                Put(file, at, length);
                at += 2 + length;
            }

            return file.AsSpan(0, at).ToArray();
        }

        private static bool UnpackTrack(ReadOnlySpan<byte> packed, Span<byte> track)
        {
            if (packed.Length == track.Length)
            {
                packed.CopyTo(track);
                return true;
            }

            int to = 0;
            int from = 0;
            while (from < packed.Length)
            {
                byte value = packed[from++];
                int count = 1;
                if (value == RunMark)
                {
                    if (from + 3 > packed.Length)
                    {
                        return false;
                    }

                    value = packed[from];
                    count = Word(packed, from + 1);
                    from += 3;
                }

                if (count > track.Length - to)
                {
                    return false;
                }

                track.Slice(to, count).Fill(value);
                to += count;
            }

            return to == track.Length;
        }

        // Gives the length, or that of the whole track when the packed one is not shorter.
        private static int PackTrack(ReadOnlySpan<byte> track, Span<byte> packed)
        {
            int to = 0;
            int from = 0;
            while (from < track.Length)
            {
                byte value = track[from];
                int count = 1;
                while (from + count < track.Length && track[from + count] == value)
                {
                    count++;
                }

                // The mark itself is always written as a run, also a single one.
                bool run = value == RunMark || count >= ShortestRun;
                int needed = run ? 4 : count;
                if (to + needed >= track.Length)
                {
                    return track.Length;
                }

                if (run)
                {
                    packed[to] = RunMark;
                    packed[to + 1] = value;
                    Put(packed, to + 2, count);
                }
                else
                {
                    packed.Slice(to, count).Fill(value);
                }

                to += needed;
                from += count;
            }

            return to;
        }

        private static int Word(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16BigEndian(data.Slice(at));

        private static void Put(Span<byte> data, int at, int value) => BinaryPrimitives.WriteUInt16BigEndian(data.Slice(at), (ushort)value);
    }
}
