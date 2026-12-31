//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RetroIO.Storage.Formats.FileSystems
{
    // Names, comments, dates and the directory cache.
    public sealed partial class AmigaDosFileSystem
    {
        private const int ShortNameAt = -80;        // length byte and 30 characters
        private const int ShortCommentAt = -184;    // length byte and 79 characters
        private const int NameAndCommentAt = -184;  // DOS\6 and 7: name, then comment, each with a length byte
        private const int NameAndCommentRoom = 112;
        private const int CommentBlockAt = -72;     // DOS\6 and 7: the block of a comment that did not fit
        private const int ShortDateAt = -92;
        private const int LongDateAt = -60;
        private const int DiskDateAt = -40;
        private const int FormatDateAt = -28;

        private const int CommentBlockType = 64;
        private const int CacheType = 33;
        private const int CacheParentAt = 8;
        private const int CacheCountAt = 12;
        private const int CacheNextAt = 16;
        private const int CacheRecordsAt = 24;
        private const int CacheRecordFixed = 25;    // bytes of a record besides name and comment

        private const int TicksPerSecond = 50;      // on every machine, PAL or NTSC (ADF FAQ 4.2)

        private static readonly Encoding Latin1 = Encoding.Latin1;
        private static readonly DateTime FirstDay = new DateTime(1978, 1, 1);

        /// <summary>
        /// The most characters in the name of a file or directory on this disk.
        /// </summary>
        public int LongestName => HasLongNames ? 107 : 30;

        // ===================================================================
        // NAMES
        // ===================================================================

        private int Hash(string name)
        {
            uint hash = (uint)name.Length;
            for (int i = 0; i < name.Length; i++)
            {
                hash = (hash * 13 + Upper(name[i])) & 0x7FF;
            }

            return (int)(hash % (uint)TableSize);
        }

        // The rule of the disk, not of the host: on DOS\0 and DOS\1 only a to z have capitals (ADF FAQ 5.4).
        private char Upper(char c)
        {
            bool small = c is >= 'a' and <= 'z' || (IsInternational && c is >= '\u00E0' and <= '\u00FE' && c != '\u00F7');
            return small ? (char)(c - 32) : c;
        }

        private bool SameName(string a, string b)
        {
            if (a.Length != b.Length)
            {
                return false;
            }

            for (int i = 0; i < a.Length; i++)
            {
                if (Upper(a[i]) != Upper(b[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private void CheckName(string name, int longest)
        {
            if (name.Length == 0 || name.Length > longest)
            {
                throw new ArgumentException($"A name on this disk has 1 to {longest} characters: {name}");
            }

            for (int i = 0; i < name.Length; i++)
            {
                if (name[i] < ' ' || name[i] > '\u00FF' || name[i] == '/' || name[i] == ':')
                {
                    throw new ArgumentException($"The character {(name[i] < ' ' ? "with code " + (int)name[i] : name[i].ToString())} cannot be in an Amiga name: {name}");
                }
            }
        }

        private static string ReadText(byte[] block, int at)
        {
            int length = Math.Min(block[at], block.Length - at - 1);
            return Latin1.GetString(block, at + 1, length);
        }

        private static void WriteText(byte[] block, int at, string text)
        {
            block[at] = (byte)text.Length;
            Latin1.GetBytes(text, 0, text.Length, block, at + 1);
        }

        private string NameOf(byte[] entry) => ReadText(entry, _blockSize + (HasLongNames ? NameAndCommentAt : ShortNameAt));

        private string CommentOf(byte[] entry)
        {
            if (!HasLongNames)
            {
                return ReadText(entry, _blockSize + ShortCommentAt);
            }

            uint block = Get(entry, CommentBlockAt);
            return block != 0
                ? ReadText(ReadBlock(block), TableAt)
                : ReadText(entry, _blockSize + NameAndCommentAt + 1 + entry[_blockSize + NameAndCommentAt]);
        }

        // Puts name and comment in the header block, which the caller has opened for change.
        private void SetNameAndComment(uint block, byte[] entry, string name, string comment)
        {
            if (!HasLongNames)
            {
                entry.AsSpan(_blockSize + ShortCommentAt, LongestComment + 1).Clear();
                entry.AsSpan(_blockSize + ShortNameAt, 31).Clear();
                WriteText(entry, _blockSize + ShortCommentAt, comment);
                WriteText(entry, _blockSize + ShortNameAt, name);
                return;
            }

            int at = _blockSize + NameAndCommentAt;
            entry.AsSpan(at, NameAndCommentRoom).Clear();
            WriteText(entry, at, name);
            uint own = Get(entry, CommentBlockAt);
            if (name.Length + comment.Length + 2 <= NameAndCommentRoom)
            {
                WriteText(entry, at + 1 + name.Length, comment);
                if (own != 0)
                {
                    Free(own);
                    Set(entry, CommentBlockAt, 0);
                }

                return;
            }

            own = own != 0 ? own : Allocate();
            Set(entry, CommentBlockAt, own);
            byte[] data = EditNew(own);
            Set(data, TypeAt, CommentBlockType);
            Set(data, OwnKeyAt, own);
            Set(data, CacheParentAt, block);
            WriteText(data, TableAt, comment);
        }

        // ===================================================================
        // DATES
        // ===================================================================

        private int DateAt(byte[] entry) => HasLongNames && KindOf(entry) != RootKind ? LongDateAt : ShortDateAt;

        // Null when the date was never set, or is not one.
        private static DateTime? GetDate(byte[] block, int at)
        {
            uint days = Get(block, at);
            uint minutes = Get(block, at + 4);
            uint ticks = Get(block, at + 8);
            if ((days | minutes | ticks) == 0 || days > (DateTime.MaxValue - FirstDay).Days - 1 || minutes >= 24 * 60 || ticks >= 60 * TicksPerSecond)
            {
                return null;
            }

            return FirstDay.AddDays(days).AddMinutes(minutes).AddMilliseconds(ticks * 1000 / TicksPerSecond);
        }

        private static void SetDate(byte[] block, int at, DateTime? date)
        {
            TimeSpan span = (date ?? FirstDay) - FirstDay;
            if (span < TimeSpan.Zero)
            {
                throw new ArgumentException("A date on an Amiga disk cannot be before 1978");
            }

            Set(block, at, (uint)span.Days);
            Set(block, at + 4, (uint)(span.Hours * 60 + span.Minutes));
            Set(block, at + 8, (uint)(span.Seconds * TicksPerSecond + span.Milliseconds * TicksPerSecond / 1000));
        }

        // ===================================================================
        // THE DIRECTORY CACHE (DOS\4 and DOS\5)
        // ===================================================================

        private void AddCacheBlocks(uint directory, List<uint> blocks)
        {
            if (!HasDirectoryCache)
            {
                return;
            }

            uint block = Get(ReadHeader(directory), ExtensionAt);
            for (uint steps = 0; block != 0; steps++)
            {
                StopLoop(steps);
                byte[] data = ReadBlock(block);
                if (block < _reserved || Get(data, TypeAt) != CacheType)
                {
                    throw new InvalidDataException($"The disk is damaged: block {block} should hold a directory cache, and it does not");
                }

                blocks.Add(block);
                block = Get(data, CacheNextAt);
            }
        }

        // Writes the whole cache of a directory again from the entries. It is only a copy of them, and this way it
        // cannot drift away from them.
        private void WriteCache(uint directory)
        {
            if (!HasDirectoryCache)
            {
                return;
            }

            List<uint> blocks = new List<uint>();
            AddCacheBlocks(directory, blocks);
            List<uint> entries = EntriesOf(directory);
            int used = 0;
            byte[] data = NextCacheBlock(directory, blocks, ref used);
            int at = CacheRecordsAt;
            uint count = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                byte[] entry = ReadHeader(entries[i]);
                string name = NameOf(entry);
                string comment = CommentOf(entry);
                int length = (CacheRecordFixed + name.Length + comment.Length + 1) & ~1;
                if (at + length > _blockSize)
                {
                    data = NextCacheBlock(directory, blocks, ref used);
                    at = CacheRecordsAt;
                    count = 0;
                }

                Set(data, at, entries[i]);
                Set(data, at + 4, KindOf(entry) == FileKind ? Get(entry, FileSizeAt) : 0);
                Set(data, at + 8, Get(entry, ProtectionAt));
                Set(data, at + 12, Get(entry, OwnerAt));
                for (int part = 0; part < 3; part++)
                {
                    // Days, minutes and ticks, cut to 16 bits.
                    entry.AsSpan(_blockSize + DateAt(entry) + 4 * part + 2, 2).CopyTo(data.AsSpan(at + 16 + 2 * part));
                }

                data[at + 22] = (byte)KindOf(entry);
                WriteText(data, at + 23, name);
                WriteText(data, at + 24 + name.Length, comment);
                Set(data, CacheCountAt, ++count);
                at += length;
            }

            for (int i = used; i < blocks.Count; i++)
            {
                Free(blocks[i]);
            }
        }

        // An empty cache block after the ones already used: the next of the old ones, or a new one.
        private byte[] NextCacheBlock(uint directory, List<uint> blocks, ref int used)
        {
            if (used == blocks.Count)
            {
                blocks.Add(Allocate());
            }

            uint block = blocks[used];
            Set(used == 0 ? Edit(directory) : Edit(blocks[used - 1]), used == 0 ? ExtensionAt : CacheNextAt, block);
            used++;
            byte[] data = EditNew(block);
            Set(data, TypeAt, CacheType);
            Set(data, OwnKeyAt, block);
            Set(data, CacheParentAt, directory);
            return data;
        }
    }
}
