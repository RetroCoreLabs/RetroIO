//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.FileSystems
{
    /// <summary>
    /// Reads the names and files of a .zip archive.
    /// </summary>
    /// <remarks>
    /// <see cref="ZipArchive"/> reads the archive, unpacks the files and checks their checksums. This class makes the folders, reads
    /// names of DOS and checks the sizes. Files packed with the methods Shrink and Implode of PKZIP 1, which .NET does not unpack, are
    /// found and unpacked here. The marks and the places of the fields are from section 4.3 of PKWARE's APPNOTE.TXT.
    /// </remarks>
    internal sealed class ZipTree : IDisposable
    {
        /// <summary>
        /// How many bytes from the start of the file are needed to recognise it.
        /// </summary>
        internal const int HeaderBytes = 4;

        private const int RegularFile = 0x8; // the kind of file in the top four bits of a Unix mode

        // The list of files at the end of the archive, and the entry in front of each file.
        private const uint ListMark = 0x02014B50;
        private const int ListEntryBytes = 46;
        private const uint EndMark = 0x06054B50;
        private const int EndBytes = 22;
        private const int LongestComment = ushort.MaxValue;
        private const uint FileMark = 0x04034B50;
        private const int FileEntryBytes = 30;

        private readonly ZipArchive _archive;
        private readonly Stream _image;
        private OldFile[]? _oldFiles;

        /// <summary>
        /// Reads the names in an archive.
        /// </summary>
        /// <param name="image">
        /// The file. It is not closed.
        /// </param>
        /// <exception cref="InvalidDataException">
        /// Thrown when it is no such archive, or when the list of files at its end is missing or damaged.
        /// </exception>
        internal ZipTree(Stream image)
        {
            byte[] start = new byte[Math.Min(image.Length, HeaderBytes)];
            image.Position = 0;
            image.ReadExactly(start);
            if (!IsArchive(start))
            {
                throw new InvalidDataException("This is not a .zip archive");
            }

            image.Position = 0;
            _image = image;
            ZipArchive? archive = null;
            try
            {
                archive = new ZipArchive(image, ZipArchiveMode.Read, leaveOpen: true, new NameEncoding());
                IReadOnlyList<ZipArchiveEntry> entries = archive.Entries;
                for (int i = 0; i < entries.Count; i++)
                {
                    Place(entries[i], i);
                }

                Count = entries.Count;
                _archive = archive;
            }
            catch (InvalidDataException problem)
            {
                archive?.Dispose();
                throw new InvalidDataException("The list of files at the end of the .zip archive is missing or damaged: " + problem.Message, problem);
            }
        }

        /// <summary>
        /// The root folder.
        /// </summary>
        internal TreeNode Root { get; } = new TreeNode { Mode = UnixFileProperties.TypeDirectory << 12 };

        /// <summary>
        /// How many files and folders the archive lists.
        /// </summary>
        internal int Count { get; }

        /// <summary>
        /// The note that is kept with the archive, or an empty string.
        /// </summary>
        internal string Comment => _archive.Comment;

        /// <summary>
        /// Says whether a file is such an archive.
        /// </summary>
        /// <param name="start">
        /// Its first <see cref="HeaderBytes"/> bytes, or all when it is shorter.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when it starts with the mark of a file (PK 3 4), or of the end of an empty archive (PK 5 6).
        /// </returns>
        internal static bool IsArchive(ReadOnlySpan<byte> start)
            => start.Length >= HeaderBytes && start[0] == 'P' && start[1] == 'K' && ((start[2] == 3 && start[3] == 4) || (start[2] == 5 && start[3] == 6));

        /// <summary>
        /// Lets go of the archive. The file stays open.
        /// </summary>
        public void Dispose() => _archive.Dispose();

        // Many programs list no folders, only the files in them. A backslash between names is written by some Windows programs.
        private void Place(ZipArchiveEntry entry, int index)
        {
            string path = entry.FullName.Replace('\\', '/');
            string[] names = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (names.Length == 0)
            {
                return;
            }

            bool folder = path.EndsWith('/');
            TreeNode node = new TreeNode
            {
                Mode = (folder ? UnixFileProperties.TypeDirectory : RegularFile) << 12,
                Links = 1,
                Size = folder ? 0 : entry.Length,
                Modified = SecondsOf(entry.LastWriteTime.DateTime),
            };
            if (!folder)
            {
                node.Read = () => Unpack(entry, index);
            }

            Root.Place(names, node);
        }

        // The archive keeps the time a clock on the wall showed, without a time zone, and it is given as that.
        private static uint? SecondsOf(DateTime time)
        {
            long seconds = new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Unspecified), TimeSpan.Zero).ToUnixTimeSeconds();
            return seconds is >= 0 and <= uint.MaxValue ? (uint)seconds : null;
        }

        private byte[] Unpack(ZipArchiveEntry entry, int index)
        {
            if (entry.IsEncrypted)
            {
                throw new InvalidDataException("the file is locked with a password, which is not supported");
            }

            if (entry.Length > Array.MaxLength)
            {
                throw new InvalidDataException("the file is too large to read: " + entry.Length + " bytes");
            }

            _oldFiles ??= FindOldFiles(_archive.Entries.Count);
            if (index < _oldFiles.Length && _oldFiles[index].Method != 0)
            {
                return UnpackOld(entry, _oldFiles[index]);
            }

            // The size in the list is a claim: memory is taken as the bytes come, and never for more than one byte too many.
            using Stream from = entry.Open();
            using MemoryStream to = new MemoryStream();
            byte[] part = new byte[81920];
            int got;
            while (to.Length <= entry.Length && (got = from.Read(part, 0, part.Length)) > 0)
            {
                to.Write(part, 0, got);
            }

            if (to.Length != entry.Length)
            {
                throw new InvalidDataException("the file is damaged: its size is not the one in the archive");
            }

            return to.ToArray();
        }

        // .NET does not say how a file is packed or where it is, so the list is read again. An archive in the 64-bit form is newer than
        // the old methods; none are looked for there, and .NET then says that it does not know the method.
        private OldFile[] FindOldFiles(int count)
        {
            byte[] end = new byte[(int)Math.Min(_image.Length, EndBytes + LongestComment)];
            _image.Position = _image.Length - end.Length;
            _image.ReadExactly(end);
            int at = end.Length - EndBytes;
            while (at >= 0 && BinaryPrimitives.ReadUInt32LittleEndian(end.AsSpan(at)) != EndMark)
            {
                at--;
            }

            if (at < 0)
            {
                return [];
            }

            uint size = BinaryPrimitives.ReadUInt32LittleEndian(end.AsSpan(at + 12));
            uint start = BinaryPrimitives.ReadUInt32LittleEndian(end.AsSpan(at + 16));
            if ((long)start + size > _image.Length || size > Array.MaxLength)
            {
                return [];
            }

            byte[] list = new byte[size];
            _image.Position = start;
            _image.ReadExactly(list);
            OldFile[] files = new OldFile[count];
            ReadOnlySpan<byte> entry = list;
            for (int i = 0; i < count; i++)
            {
                if (entry.Length < ListEntryBytes || BinaryPrimitives.ReadUInt32LittleEndian(entry) != ListMark)
                {
                    return [];
                }

                int method = BinaryPrimitives.ReadUInt16LittleEndian(entry[10..]);
                if (PkzipUnpacker.Knows(method))
                {
                    files[i] = new OldFile(method, BinaryPrimitives.ReadUInt16LittleEndian(entry[8..]), BinaryPrimitives.ReadUInt32LittleEndian(entry[42..]));
                }

                int length = ListEntryBytes + BinaryPrimitives.ReadUInt16LittleEndian(entry[28..]) + BinaryPrimitives.ReadUInt16LittleEndian(entry[30..]) + BinaryPrimitives.ReadUInt16LittleEndian(entry[32..]);
                if (length > entry.Length)
                {
                    return [];
                }

                entry = entry[length..];
            }

            return files;
        }

        private byte[] UnpackOld(ZipArchiveEntry entry, OldFile file)
        {
            byte[] start = new byte[FileEntryBytes];
            long content = file.Start + (long)FileEntryBytes;
            if (content <= _image.Length)
            {
                _image.Position = file.Start;
                _image.ReadExactly(start);
                content += BinaryPrimitives.ReadUInt16LittleEndian(start.AsSpan(26)) + BinaryPrimitives.ReadUInt16LittleEndian(start.AsSpan(28));
            }

            if (BinaryPrimitives.ReadUInt32LittleEndian(start) != FileMark || content + entry.CompressedLength > _image.Length)
            {
                throw new InvalidDataException("the file is damaged: it is not where the archive says");
            }

            byte[] packed = new byte[entry.CompressedLength];
            _image.Position = content;
            _image.ReadExactly(packed);
            byte[] data = PkzipUnpacker.Unpack(packed, (int)entry.Length, file.Method, file.Flags);
            if (Crc32.Of(data) != entry.Crc32)
            {
                throw new InvalidDataException("the file is damaged: its checksum is not the one in the archive");
            }

            return data;
        }

        /// <summary>
        /// A file packed with a method of PKZIP 1. The method is 0 for every other file.
        /// </summary>
        private readonly record struct OldFile(int Method, int Flags, uint Start);

        /// <summary>
        /// Reads a name that is not marked as UTF-8. By the format such a name has the characters of the IBM PC (code page 437), but
        /// many programs write UTF-8 without the mark. Bytes above 127 that are good UTF-8 are therefore read as that.
        /// </summary>
        private sealed class NameEncoding : Encoding
        {
            private static readonly Encoding s_utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            private static readonly Encoding s_dos = CodePagesEncodingProvider.Instance.GetEncoding(437)!;

            public override int GetByteCount(char[] chars, int index, int count) => s_utf8.GetByteCount(chars, index, count);

            public override int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex) => s_utf8.GetBytes(chars, charIndex, charCount, bytes, byteIndex);

            public override int GetCharCount(byte[] bytes, int index, int count) => For(bytes, index, count).GetCharCount(bytes, index, count);

            public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex) => For(bytes, byteIndex, byteCount).GetChars(bytes, byteIndex, byteCount, chars, charIndex);

            public override int GetMaxByteCount(int charCount) => s_utf8.GetMaxByteCount(charCount);

            public override int GetMaxCharCount(int byteCount) => s_utf8.GetMaxCharCount(byteCount);

            private static Encoding For(byte[] bytes, int index, int count) => System.Text.Unicode.Utf8.IsValid(bytes.AsSpan(index, count)) ? s_utf8 : s_dos;
        }
    }
}
