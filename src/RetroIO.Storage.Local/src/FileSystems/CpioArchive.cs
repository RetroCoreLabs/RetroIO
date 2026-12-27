//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Local.FileSystems
{
    /// <summary>
    /// Reads a cpio archive of the "new ASCII" kind, as <c>cpio -c</c> of Unix System V Release 4 writes it, plain or packed with <c>compress</c>.
    /// </summary>
    /// <remarks>
    /// The layout is from the manual page cpio(5) of libarchive, section "New ASCII Format", compared with the 79 tape files of
    /// Amiga Unix 2.01, 2.03 and 2.1.
    /// </remarks>
    internal sealed class CpioArchive
    {
        /// <summary>
        /// Where the archive starts in a file that has a shell script in front, as the patch disk of Amiga Unix 2.1 has. The
        /// script says so itself ("THIS FILE 1024 CHARACTERS MAX") and unpacks from there.
        /// </summary>
        internal const int AfterScript = 1024;

        // Enough of a packed file to see whether a cpio header is in it.
        private const int PeekBytes = 512;

        private const int HeaderSize = 110;
        private const int FieldCount = 13;
        private const int LongestName = 4096;
        private const string LastName = "TRAILER!!!";

        private readonly Stream _data;

        /// <summary>
        /// Reads the names in an archive.
        /// </summary>
        /// <param name="image">
        /// The file.
        /// </param>
        /// <exception cref="InvalidDataException">
        /// Thrown when it is not such an archive, also not a packed one.
        /// </exception>
        internal CpioArchive(Stream image)
        {
            bool whole = true;
            _data = image;
            byte[] start = Start(_data);
            if (UnixCompress.IsPacked(start) && image.Length <= Array.MaxLength)
            {
                byte[] packed = new byte[image.Length];
                image.Position = 0;
                image.ReadExactly(packed);
                _data = new MemoryStream();
                whole = UnixCompress.Unpack(packed, _data);
                IsPacked = true;
                start = Start(_data);
            }

            long at = 0;
            if (!IsHeader(start) && HasScript(start))
            {
                at = AfterScript;
                _data.Position = at;
                start = new byte[6];
                _data.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
            }

            if (!IsHeader(start))
            {
                throw new InvalidDataException("This is not a cpio archive of the kind cpio -c writes");
            }

            Root = new UnixNode { Mode = UnixFileProperties.TypeDirectory << 12, Links = 1 };
            Damage = ReadAll(at);
            if (!whole && Damage.Length == 0)
            {
                Damage = "the packed data is damaged after the last file";
            }
        }

        /// <summary>
        /// The root folder.
        /// </summary>
        internal UnixNode Root { get; }

        /// <summary>
        /// How many files and folders are in the archive.
        /// </summary>
        internal int Count { get; private set; }

        /// <summary>
        /// Says whether the archive is packed with <c>compress</c>.
        /// </summary>
        internal bool IsPacked { get; }

        /// <summary>
        /// Why the archive is not complete, or an empty string.
        /// </summary>
        internal string Damage { get; }

        /// <summary>
        /// Says whether a file is such an archive.
        /// </summary>
        /// <param name="start">
        /// Its first bytes, at least 6. With 1030 a script in front is seen too.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when it is, also when it is packed with compress.
        /// </returns>
        internal static bool IsArchive(byte[] start)
        {
            if (UnixCompress.IsPacked(start))
            {
                using MemoryStream unpacked = new MemoryStream();
                UnixCompress.Unpack(start.AsSpan(0, Math.Min(start.Length, PeekBytes)), unpacked);
                return IsHeader(unpacked.ToArray());
            }

            return IsHeader(start) || (HasScript(start) && start.Length >= AfterScript + 6 && IsHeader(start.AsSpan(AfterScript)));
        }

        // "070701", or "070702" when the sum of the bytes of each file is in its header.
        private static bool IsHeader(ReadOnlySpan<byte> data) => data.StartsWith("070701"u8) || data.StartsWith("070702"u8);

        private static bool HasScript(ReadOnlySpan<byte> data) => data.StartsWith("#!"u8);

        private static byte[] Start(Stream data)
        {
            byte[] start = new byte[Math.Min(data.Length, HeaderSize)];
            data.Position = 0;
            data.ReadExactly(start);
            return start;
        }

        // Reads all headers. Gives the reason when it stops before the end of the archive.
        private string ReadAll(long at)
        {
            Dictionary<(uint, uint, uint), UnixNode> linked = new Dictionary<(uint, uint, uint), UnixNode>();
            byte[] header = new byte[HeaderSize];
            uint[] fields = new uint[FieldCount];
            string name = string.Empty;
            while (true)
            {
                string where = Count == 0 ? "at the start" : "after " + name;
                if (at + HeaderSize > _data.Length)
                {
                    return "the archive ends " + where;
                }

                _data.Position = at;
                _data.ReadExactly(header);
                if (!IsHeader(header) || !ReadFields(header, fields) || fields[11] == 0 || fields[11] > LongestName || at + HeaderSize + fields[11] > _data.Length)
                {
                    return "the archive is damaged " + where;
                }

                byte[] nameBytes = new byte[fields[11] - 1]; // without the zero at its end
                _data.ReadExactly(nameBytes);
                name = Encoding.Latin1.GetString(nameBytes);
                if (name == LastName)
                {
                    return string.Empty;
                }

                // The name and the data are each filled up to a multiple of four, counted from the header.
                long start = at + ((HeaderSize + fields[11] + 3L) & ~3L);
                bool cut = start + fields[6] > _data.Length;
                Add(name, fields, header[5] == '2', start, cut, linked);
                Count++;
                if (cut)
                {
                    return "the archive ends in " + name;
                }

                at = start + ((fields[6] + 3L) & ~3L);
            }
        }

        // The numbers: inode, mode, owner, group, links, time, size, device (2), number of a device (2), length of the name, sum.
        private static bool ReadFields(byte[] header, uint[] fields)
        {
            for (int i = 0; i < fields.Length; i++)
            {
                if (!uint.TryParse(header.AsSpan(6 + 8 * i, 8), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out fields[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private void Add(string path, uint[] fields, bool hasSum, long start, bool cut, Dictionary<(uint, uint, uint), UnixNode> linked)
        {
            uint size = fields[6];
            uint sum = fields[12];
            UnixNode node = new UnixNode
            {
                Mode = (int)(fields[1] & 0xFFFF),
                Uid = (int)fields[2],
                Gid = (int)fields[3],
                Links = (int)fields[4],
                Modified = fields[5],
                Size = size,
                Problem = cut ? "the archive ends in this file" : string.Empty,
                Read = () => ReadData(start, size, hasSum ? sum : null),
            };
            if (node.Type is UnixFileProperties.TypeCharacterDevice or UnixFileProperties.TypeBlockDevice)
            {
                node.Device = ((int)fields[9], (int)fields[10]);
            }
            else if (node.Type == 0x8 && fields[4] > 1)
            {
                // Names of one file. Only one of them has the data; on the tapes of Amiga Unix it is always the last.
                (uint, uint, uint) file = (fields[7], fields[8], fields[0]);
                if (linked.TryGetValue(file, out UnixNode? known))
                {
                    if (size != 0)
                    {
                        known.Size = size;
                        known.Read = node.Read;
                        known.Problem = node.Problem;
                    }

                    node = known;
                }
                else
                {
                    linked.Add(file, node);
                }
            }

            Place(path, node);
        }

        // Puts a file or folder where its path says, as unpacking in an empty folder would: ".." never leaves the root.
        private void Place(string path, UnixNode node)
        {
            List<UnixNode> way = new List<UnixNode> { Root };
            string[] names = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            int last = names.Length - 1;
            while (last >= 0 && names[last] == ".")
            {
                last--;
            }

            for (int i = 0; i < last; i++)
            {
                if (names[i] == "..")
                {
                    way.RemoveRange(Math.Max(1, way.Count - 1), way.Count > 1 ? 1 : 0);
                }
                else if (names[i] != ".")
                {
                    UnixNode? next = way[^1].Find(names[i]);
                    if (next == null || next.Type != UnixFileProperties.TypeDirectory)
                    {
                        // A folder that the archive does not list itself: its rights are not known.
                        next = new UnixNode { Mode = UnixFileProperties.TypeDirectory << 12, Links = 1, Modified = node.Modified };
                        way[^1].Add(names[i], next);
                    }

                    way.Add(next);
                }
            }

            UnixNode? there = last < 0 ? Root : names[last] == ".." ? way[Math.Max(0, way.Count - 2)] : way[^1].Find(names[last]);
            if (there != null && there.Type == UnixFileProperties.TypeDirectory && node.Type == UnixFileProperties.TypeDirectory)
            {
                there.Mode = node.Mode;
                there.Uid = node.Uid;
                there.Gid = node.Gid;
                there.Links = node.Links;
                there.Modified = node.Modified;
            }
            else if (last >= 0 && names[last] != "..")
            {
                way[^1].Add(names[last], node);
            }
        }

        private byte[] ReadData(long start, uint size, uint? sum)
        {
            byte[] data = new byte[size];
            _data.Position = start;
            _data.ReadExactly(data);
            uint found = 0;
            for (int i = 0; i < data.Length && sum != null; i++)
            {
                found += data[i];
            }

            return sum == null || sum == found ? data : throw new InvalidDataException("its checksum is wrong, the archive is damaged");
        }
    }
}
