//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.FileSystems
{
    /// <summary>
    /// Reads an .lzx archive of the Amiga.
    /// </summary>
    /// <remarks>
    /// The layout was read from the source of unlzx, as it is in libxmp 4.5.0 (src/depackers/unlzx.c) and WinUAE
    /// (archivers/lzx/unlzx.cpp). After 10 bytes for the whole archive, each file has a header of 31 bytes, its name and its note.
    /// Files can be packed together: then only the last one of the group has data behind its header, for all of them.
    /// </remarks>
    internal sealed class LzxArchive : IAmigaArchive
    {
        /// <summary>
        /// How many bytes from the start of the file are needed to recognise it: up to the end of the longest first header.
        /// </summary>
        internal const int HeaderBytes = FirstHeader + LongestHeader;

        private const int FirstHeader = 10;
        private const int FixedHeader = 31;
        private const int LongestHeader = FixedHeader + byte.MaxValue + byte.MaxValue;
        private const int HeaderSumOffset = 26;
        private const byte Amiga = 10;
        private const byte Stored = 0;
        private const byte Packed = 2;
        private const byte InGroup = 1;

        // The bits of a file in the order of the bits of the archive: r, w, d, e, a, h, s, p. Each is the bit in the Amiga.
        private static readonly byte[] ProtectionBits = { 3, 2, 0, 1, 4, 7, 6, 5 };
        private const uint NotAllowedBits = 0x0F; // these four are set in the Amiga when the action is NOT allowed

        private readonly Stream _image;
        private Group? _unpacked;
        private byte[] _unpackedData = Array.Empty<byte>();

        /// <summary>
        /// Reads the names in an archive.
        /// </summary>
        /// <param name="image">
        /// The file.
        /// </param>
        /// <exception cref="InvalidDataException">
        /// Thrown when it is no such archive.
        /// </exception>
        internal LzxArchive(Stream image)
        {
            _image = image;
            if (!IsArchive(ReadAt(0, HeaderBytes)))
            {
                throw new InvalidDataException("This is not an .lzx archive");
            }

            long at = FirstHeader;
            string name = string.Empty;
            Group group = new Group();
            while (Damage.Length == 0 && at < image.Length)
            {
                Damage = ReadEntry(ref at, ref name, ref group);
            }

            if (group.Files.Count != 0)
            {
                group.Fail("the archive ends before the data of this file");
                Damage = Damage.Length == 0 ? "the archive ends after " + name + ", before its data" : Damage;
            }
        }

        /// <inheritdoc/>
        public TreeNode Root { get; } = new TreeNode { Mode = UnixFileProperties.TypeDirectory << 12 };

        /// <inheritdoc/>
        public int Count { get; private set; }

        /// <inheritdoc/>
        public string Damage { get; } = string.Empty;

        /// <summary>
        /// Says whether a file is such an archive.
        /// </summary>
        /// <param name="start">
        /// Its first <see cref="HeaderBytes"/> bytes, or all when it is shorter.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when it starts with LZX and a good header of a file.
        /// </returns>
        internal static bool IsArchive(ReadOnlySpan<byte> start)
        {
            return start.StartsWith("LZX"u8) && start.Length > FirstHeader && HeaderLength(start.Slice(FirstHeader)) != 0;
        }

        // The length of the header with the name and the note, or 0 when it is not good. Its checksum is made with zeros in the
        // place of the checksum.
        private static int HeaderLength(ReadOnlySpan<byte> start)
        {
            if (start.Length < FixedHeader)
            {
                return 0;
            }

            int length = FixedHeader + start[30] + start[14];
            if (start.Length < length)
            {
                return 0;
            }

            byte[] header = start.Slice(0, length).ToArray();
            header.AsSpan(HeaderSumOffset, 4).Clear();
            return Crc32.Of(header) == Get(start, HeaderSumOffset) ? length : 0;
        }

        // Up to that many bytes; fewer at the end of the file.
        private byte[] ReadAt(long at, int most)
        {
            byte[] data = new byte[(int)Math.Min(most, _image.Length - at)];
            _image.Position = at;
            _image.ReadExactly(data);
            return data;
        }

        // Reads a header and goes to the next. Gives the reason when that is not possible.
        private string ReadEntry(ref long at, ref string name, ref Group group)
        {
            byte[] header = ReadAt(at, LongestHeader);
            int length = HeaderLength(header);
            if (length == 0)
            {
                return "the archive is damaged " + (Count == 0 ? "at the start" : "after " + name);
            }

            name = Encoding.Latin1.GetString(header, FixedHeader, header[30]);
            uint size = Get(header, 2);
            uint packed = Get(header, 6);
            uint sum = Get(header, 22);

            // An empty file with a slash at the end of its name is a folder (libxmp, unlzx.c).
            bool folder = size == 0 && packed == 0 && name.EndsWith('/');
            TreeNode node = new TreeNode
            {
                Mode = (folder ? UnixFileProperties.TypeDirectory : 0x8) << 12,
                Size = size,
                Modified = TimeOf(BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(18))),
                Comment = Encoding.Latin1.GetString(header, FixedHeader + header[30], header[14]),
                Protection = header[10] == Amiga ? ProtectionOf(header[0]) : null,
            };
            Root.Place(name.Split('/', StringSplitOptions.RemoveEmptyEntries), node);
            Count++;
            at += length;

            // An empty file on its own has no data and belongs to no group.
            if (size == 0 && packed == 0 && header[12] != InGroup)
            {
                return string.Empty;
            }

            Group mine = group;
            long place = mine.Size;
            node.Read = () => ReadData(mine, place, (int)size, sum);
            mine.Files.Add(node);
            mine.Size += size;
            if (packed == 0)
            {
                return string.Empty;
            }

            mine.Start = at;
            mine.PackedSize = packed;
            mine.Method = header[11];
            group = new Group();
            at += packed;
            return Finish(mine, at > _image.Length, name);
        }

        // Says of all files of a group why they cannot be read, if so.
        private static string Finish(Group group, bool cut, string name)
        {
            if (cut)
            {
                group.Fail("the archive ends in the data of this file");
                return "the archive ends in " + name;
            }

            if (group.Method is not (Stored or Packed))
            {
                group.Fail("it is packed with method " + group.Method.ToString(CultureInfo.InvariantCulture) + ", which RetroIO does not read");
            }
            else if (group.Size > Array.MaxLength || group.PackedSize > Array.MaxLength || (group.Method == Stored && group.Size != group.PackedSize))
            {
                group.Fail("its length is wrong, the archive is damaged");
            }

            return string.Empty;
        }

        private byte[] ReadData(Group group, long place, int size, uint sum)
        {
            // The files of a group are often read one after the other, and one group can have hundreds. The last group is kept, so
            // that it is not unpacked again for each file.
            if (_unpacked != group)
            {
                byte[] packed = ReadAt(group.Start, (int)group.PackedSize);
                _unpackedData = group.Method == Stored ? packed : LzxUnpacker.Unpack(packed, (int)group.Size);
                _unpacked = group;
            }

            byte[] data = _unpackedData.AsSpan((int)place, size).ToArray();
            return Crc32.Of(data) == sum ? data : throw new InvalidDataException("its checksum is wrong, the archive is damaged");
        }

        private static uint ProtectionOf(byte attributes)
        {
            uint protection = 0;
            for (int i = 0; i < ProtectionBits.Length; i++)
            {
                protection |= (uint)(attributes >> i & 1) << ProtectionBits[i];
            }

            return protection ^ NotAllowedBits;
        }

        // Day, month from 0, year, hour, minute and second, from the highest bit down, by the clock of the machine that packed the
        // file. The six bits of the year are not one row of years: LZX counts from 1970 up to 1999, writes 2000 to 2005 as 58 to
        // 63, and 2006 and later as 30 and up. A later repair of LZX uses 0 to 7 for 2034 to 2041. (Source: amiga-lzx 0.1.3,
        // src/archive/datetime.rs, checked there against the test archive of that repair. The archive of WHDLoad 19.2 fits: 49
        // is 2025.) Null when it is no time.
        private static uint? TimeOf(uint time)
        {
            uint year = time >> 17 & 63;
            year += year switch { < 8 => 2034, < 30 => 1970, < 58 => 1976, _ => 1942 };
            string text = string.Create(CultureInfo.InvariantCulture, $"{year}-{(time >> 23 & 15) + 1}-{time >> 27} {time >> 12 & 31}:{time >> 6 & 63}:{time & 63}");
            bool good = DateTime.TryParseExact(text, "yyyy-M-d H:m:s", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime date);
            return good ? (uint)new DateTimeOffset(date).ToUnixTimeSeconds() : null;
        }

        private static uint Get(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(at));

        /// <summary>
        /// Files that are packed together. A file that is packed alone is a group of one.
        /// </summary>
        private sealed class Group
        {
            internal readonly List<TreeNode> Files = new List<TreeNode>();
            internal long Start;
            internal uint PackedSize;
            internal long Size;
            internal byte Method;

            internal void Fail(string problem)
            {
                for (int i = 0; i < Files.Count; i++)
                {
                    Files[i].Problem = problem;
                }
            }
        }
    }
}
