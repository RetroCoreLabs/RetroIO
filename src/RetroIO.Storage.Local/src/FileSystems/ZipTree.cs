//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Local.FileSystems
{
    /// <summary>
    /// Reads the names and files of a .zip archive.
    /// </summary>
    /// <remarks>
    /// <see cref="ZipArchive"/> reads the archive, unpacks the files and checks their checksums. This class makes the folders, reads
    /// names of DOS and checks the sizes. The marks at the start of the file are from section 4.3 of PKWARE's APPNOTE.TXT.
    /// </remarks>
    internal sealed class ZipTree : IDisposable
    {
        /// <summary>
        /// How many bytes from the start of the file are needed to recognise it.
        /// </summary>
        internal const int HeaderBytes = 4;

        private const int RegularFile = 0x8; // the kind of file in the top four bits of a Unix mode

        private readonly ZipArchive _archive;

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
            ZipArchive? archive = null;
            try
            {
                archive = new ZipArchive(image, ZipArchiveMode.Read, leaveOpen: true, new NameEncoding());
                IReadOnlyList<ZipArchiveEntry> entries = archive.Entries;
                for (int i = 0; i < entries.Count; i++)
                {
                    Place(entries[i]);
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
        private void Place(ZipArchiveEntry entry)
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
                node.Read = () => Unpack(entry);
            }

            Root.Place(names, node);
        }

        // The archive keeps the time a clock on the wall showed, without a time zone, and it is given as that.
        private static uint? SecondsOf(DateTime time)
        {
            long seconds = new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Unspecified), TimeSpan.Zero).ToUnixTimeSeconds();
            return seconds is >= 0 and <= uint.MaxValue ? (uint)seconds : null;
        }

        private static byte[] Unpack(ZipArchiveEntry entry)
        {
            if (entry.IsEncrypted)
            {
                throw new InvalidDataException("the file is locked with a password, which is not supported");
            }

            if (entry.Length > Array.MaxLength)
            {
                throw new InvalidDataException("the file is too large to read: " + entry.Length + " bytes");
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
