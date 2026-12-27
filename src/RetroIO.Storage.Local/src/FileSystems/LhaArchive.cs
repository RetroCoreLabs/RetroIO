//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Local.FileSystems
{
    /// <summary>
    /// Reads an .lha or .lzh archive, the usual archive of the Amiga.
    /// </summary>
    /// <remarks>
    /// The layout was read from the source of lhasa (github.com/fragglet/lhasa, lib/lha_file_header.c and lib/ext_header.c). There
    /// are four forms of the header, called levels. Levels 0, 1 and 2 are read. Install archives of WHDLoad have level 1.
    /// </remarks>
    internal sealed class LhaArchive
    {
        /// <summary>
        /// How many bytes from the start of the file are needed to recognise it: the longest header of level 0 and 1.
        /// </summary>
        internal const int HeaderBytes = 2 + byte.MaxValue;

        private const int ShortestHeader = 24;
        private const int LevelOffset = 20;
        private const int NameOffset = 22; // in level 0 and 1, after its length
        private const int MostHeaders = 1024 * 1024; // the added headers of one file, all together
        private const string FolderMethod = "-lhd-";

        // The kinds of added header that are used here.
        private const byte SumHeader = 0x00;
        private const byte NameHeader = 0x01;
        private const byte PathHeader = 0x02;
        private const byte CommentHeader = 0x3F;
        private const byte TimeHeader = 0x54;
        private const char PathMark = (char)0xFF; // between the names of a path in an added header
        private const byte Amiga = (byte)'A';

        private readonly Stream _image;

        /// <summary>
        /// Reads the names in an archive.
        /// </summary>
        /// <param name="image">
        /// The file.
        /// </param>
        /// <exception cref="InvalidDataException">
        /// Thrown when it is no such archive.
        /// </exception>
        internal LhaArchive(Stream image)
        {
            _image = image;
            byte[] start = new byte[Math.Min(image.Length, HeaderBytes)];
            image.Position = 0;
            image.ReadExactly(start);
            if (!IsArchive(start))
            {
                throw new InvalidDataException("This is not an .lha archive");
            }

            long at = 0;
            string name = string.Empty;
            while (Damage.Length == 0 && at < image.Length && ByteAt(at) != 0)
            {
                Damage = ReadEntry(ref at, ref name);
            }
        }

        /// <summary>
        /// The root folder.
        /// </summary>
        internal TreeNode Root { get; } = new TreeNode { Mode = UnixFileProperties.TypeDirectory << 12 };

        /// <summary>
        /// How many files and folders are in the archive.
        /// </summary>
        internal int Count { get; private set; }

        /// <summary>
        /// Why the archive is not complete, or an empty string.
        /// </summary>
        internal string Damage { get; } = string.Empty;

        /// <summary>
        /// Says whether a file is such an archive.
        /// </summary>
        /// <param name="start">
        /// Its first <see cref="HeaderBytes"/> bytes, or all when it is shorter.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when it starts with a good header.
        /// </returns>
        internal static bool IsArchive(ReadOnlySpan<byte> start)
        {
            if (start.Length < ShortestHeader || start[2] != '-' || start[3] != 'l' || start[4] is not ((byte)'h' or (byte)'z') || start[6] != '-')
            {
                return false;
            }

            // Level 2 has no sum of its first part.
            return start[LevelOffset] == 2 || (start[LevelOffset] < 2 && start.Length >= start[0] + 2 && SumIsRight(start));
        }

        // The length of the header without its first two bytes, and the sum of the bytes after them.
        private static bool SumIsRight(ReadOnlySpan<byte> header)
        {
            byte sum = 0;
            for (int i = 2; i < header[0] + 2; i++)
            {
                sum += header[i];
            }

            return sum == header[1];
        }

        private int ByteAt(long at)
        {
            _image.Position = at;
            return _image.ReadByte();
        }

        // Reads a header and goes to the next. Gives the reason when that is not possible.
        private string ReadEntry(ref long at, ref string name)
        {
            string damaged = "the archive is damaged " + (Count == 0 ? "at the start" : "after " + name);
            byte[] header = new byte[(int)Math.Min(HeaderBytes, _image.Length - at)];
            _image.Position = at;
            _image.ReadExactly(header);
            if (!IsArchive(header))
            {
                return damaged;
            }

            int level = header[LevelOffset];
            int length = level == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(header) : header[0] + 2;
            uint packed = Get(header, 7);
            uint time = Get(header, 15);
            Entry entry = new Entry { Method = Encoding.Latin1.GetString(header, 2, 5), Size = Get(header, 11), Attributes = header[19] };
            int added;
            if (level == 2)
            {
                entry.Sum = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(21));
                entry.System = header[23];
                entry.Modified = time;
                added = ShortestHeader;
            }
            else
            {
                int afterName = NameOffset + header[21];
                if (afterName + 2 > length)
                {
                    return damaged;
                }

                entry.SetName(header.AsSpan(NameOffset, header[21]));
                entry.Sum = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(afterName));
                entry.System = afterName + 2 < length ? header[afterName + 2] : (byte)0;
                entry.Modified = FromDosTime(time);
                added = level == 1 ? length - 2 : 0;
            }

            // Level 1 counts the added headers as part of the data, level 2 as part of the header.
            long start = at + length;
            if (added != 0)
            {
                byte[]? all = ReadAdded(at, added, level == 2 ? length : 0, out int end);
                if (all == null || !entry.UseAdded(all, added))
                {
                    return damaged;
                }

                if (level == 1)
                {
                    start = at + end;
                    packed = (uint)Math.Max(0, packed - (long)(end - length));
                }
            }

            name = entry.Name.Length == 0 ? entry.Path : entry.Name;
            bool cut = start + packed > _image.Length;
            Root.Place(entry.FullPath(), NodeOf(entry, start, packed, cut));
            Count++;
            at = start + packed;
            return cut ? "the archive ends in " + name : string.Empty;
        }

        // An added header is the length of itself, its kind, its data, and the length of the next one, which is 0 at the end.
        // Gives everything from the start of the entry to the end of them, or null when they do not fit.
        private byte[]? ReadAdded(long at, int added, int whole, out int end)
        {
            end = added;
            byte[] two = new byte[2];
            while (true)
            {
                if (at + end + 2 > _image.Length || end > MostHeaders || (whole != 0 && end + 2 > whole))
                {
                    return null;
                }

                _image.Position = at + end;
                _image.ReadExactly(two);
                int size = BinaryPrimitives.ReadUInt16LittleEndian(two);
                end += size == 0 ? 2 : size;
                if (size == 0)
                {
                    break;
                }

                if (size < 3)
                {
                    return null;
                }
            }

            // In level 2 a byte can follow, so that the header does not end on a length that looks like the end of the archive.
            byte[] all = new byte[Math.Max(end, whole)];
            if (at + all.Length > _image.Length)
            {
                return null;
            }

            _image.Position = at;
            _image.ReadExactly(all);
            return all;
        }

        private TreeNode NodeOf(Entry entry, long start, uint packed, bool cut)
        {
            // Old programs for the Amiga wrote a folder as an empty file without a name (lhasa, lha_file_header.c).
            bool folder = entry.Method == FolderMethod || (entry.Name.Length == 0 && entry.Size == 0);
            TreeNode node = new TreeNode
            {
                Mode = (folder ? UnixFileProperties.TypeDirectory : 0x8) << 12,
                Size = entry.Size,
                Modified = entry.Modified,
                Comment = entry.Comment,
                Protection = entry.System == Amiga ? entry.Attributes : null,
            };
            if (folder)
            {
                return node;
            }

            bool stored = entry.Method is "-lh0-" or "-lz4-";
            if (!stored && entry.Method is not ("-lh4-" or "-lh5-" or "-lh6-" or "-lh7-"))
            {
                node.Problem = "it is packed with " + entry.Method.Trim('-') + ", which RetroIO does not read";
            }
            else if (cut || (stored && packed != entry.Size) || entry.Size > Array.MaxLength || packed > Array.MaxLength)
            {
                node.Problem = cut ? "the archive ends in this file" : "its length is wrong, the archive is damaged";
            }

            node.Read = () => ReadData(entry, start, (int)packed, stored);
            return node;
        }

        private byte[] ReadData(Entry entry, long start, int packed, bool stored)
        {
            byte[] data = new byte[packed];
            _image.Position = start;
            _image.ReadExactly(data);
            data = stored ? data : LzhUnpacker.Unpack(data, (int)entry.Size, entry.Method[3]);
            return Sum(data) == entry.Sum ? data : throw new InvalidDataException("its checksum is wrong, the archive is damaged");
        }

        // CRC-16 with the polynomial 8005h, lowest bit first, starting at 0.
        private static ushort Sum(ReadOnlySpan<byte> data)
        {
            int sum = 0;
            for (int i = 0; i < data.Length; i++)
            {
                sum ^= data[i];
                for (int bit = 0; bit < 8; bit++)
                {
                    sum = (sum & 1) != 0 ? sum >> 1 ^ 0xA001 : sum >> 1;
                }
            }

            return (ushort)sum;
        }

        // The time as MS-DOS keeps it, by the clock of the machine that packed the file. Null when it is no time.
        private static uint? FromDosTime(uint time)
        {
            string text = string.Create(CultureInfo.InvariantCulture, $"{1980 + (time >> 25)}-{time >> 21 & 15}-{time >> 16 & 31} {time >> 11 & 31}:{time >> 5 & 63}:{(time & 31) * 2}");
            bool good = DateTime.TryParseExact(text, "yyyy-M-d H:m:s", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime date);
            return good && date.Year < 2106 ? (uint)new DateTimeOffset(date).ToUnixTimeSeconds() : null;
        }

        private static uint Get(byte[] data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));

        /// <summary>
        /// What the headers say of a file.
        /// </summary>
        private sealed class Entry
        {
            internal string Method = string.Empty;
            internal uint Size;
            internal byte Attributes;
            internal ushort Sum;
            internal byte System;
            internal uint? Modified;
            internal string Name = string.Empty;
            internal string Path = string.Empty;
            internal string Comment = string.Empty;

            // The programs for the Amiga put the note of a file after its name, with a zero between them.
            internal void SetName(ReadOnlySpan<byte> field)
            {
                int end = field.IndexOf((byte)0);
                Name = Encoding.Latin1.GetString(end < 0 ? field : field.Slice(0, end));
                Comment = end < 0 ? Comment : Encoding.Latin1.GetString(field.Slice(end + 1)).TrimEnd('\0');
            }

            internal bool UseAdded(byte[] all, int at)
            {
                int sumAt = -1;
                for (int size = BinaryPrimitives.ReadUInt16LittleEndian(all.AsSpan(at)); size != 0; size = BinaryPrimitives.ReadUInt16LittleEndian(all.AsSpan(at)))
                {
                    Span<byte> data = all.AsSpan(at + 3, size - 3);
                    switch (all[at + 2])
                    {
                        case SumHeader when data.Length >= 2:
                            sumAt = at + 3;
                            break;
                        case NameHeader:
                            SetName(data);
                            break;
                        case PathHeader:
                            Path = Encoding.Latin1.GetString(data).Replace(PathMark, '/');
                            break;
                        case CommentHeader:
                            Comment = Encoding.Latin1.GetString(data).TrimEnd('\0');
                            break;
                        case TimeHeader when data.Length >= 4:
                            Modified = BinaryPrimitives.ReadUInt32LittleEndian(data);
                            break;
                    }

                    at += size;
                }

                return sumAt < 0 || HeaderSumIsRight(all, sumAt);
            }

            // The checksum of all headers of the file is made with zeros in its own place.
            private static bool HeaderSumIsRight(byte[] all, int at)
            {
                ushort sum = BinaryPrimitives.ReadUInt16LittleEndian(all.AsSpan(at));
                all[at] = 0;
                all[at + 1] = 0;
                return LhaArchive.Sum(all) == sum;
            }

            // Archives made on MS-DOS have a backslash between names. On an Amiga that is a letter like any other.
            internal string[] FullPath()
            {
                string name = System == Amiga ? Name : Name.Replace('\\', '/');
                return (Path + "/" + name).Split('/', StringSplitOptions.RemoveEmptyEntries);
            }
        }
    }
}
