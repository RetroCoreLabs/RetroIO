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

namespace RetroIO.Storage.Formats.FileSystems
{
    // Everything that changes the disk.
    public sealed partial class AmigaDosFileSystem
    {
        private const uint ArchiveBit = 0x10;
        private const uint DeleteBit = 0x01; // set when deleting is not allowed
        private const uint WriteBit = 0x04;  // set when writing is not allowed

        // ===================================================================
        // FORMATTING
        // ===================================================================

        /// <summary>
        /// Writes an empty file system on a disk. The disk is not made bootable: the boot program is not written.
        /// </summary>
        /// <param name="device">
        /// The disk. Only the blocks of the empty file system are written; what is in the others does not matter.
        /// </param>
        /// <param name="variant">
        /// The number after DOS in the boot block, 0 to 7.
        /// </param>
        /// <param name="name">
        /// The name of the disk, 1 to 30 characters.
        /// </param>
        /// <param name="date">
        /// The date the disk is given.
        /// </param>
        /// <param name="bootable">
        /// Whether to add the program that makes the machine start AmigaDOS from this disk. It loads nothing else: a disk without system
        /// files gives no Workbench.
        /// </param>
        /// <exception cref="ArgumentException">
        /// The name cannot be used, or the disk is too small.
        /// </exception>
        public void Format(IBlockDevice device, byte variant, string name, DateTime date, bool bootable = false)
        {
            ArgumentNullException.ThrowIfNull(device);
            ArgumentNullException.ThrowIfNull(name);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(variant, 7);
            Attach(device);
            _variant = variant;
            CheckName(name, 30);
            long count = _blocks - _reserved;
            int pages = (int)((count + MapLongs * 32L - 1) / (MapLongs * 32L));
            int perList = _blockSize / 4 - 1;
            int lists = (Math.Max(pages - BitmapPages, 0) + perList - 1) / perList; // blocks that list the bitmap blocks past the first 25
            uint lastOwn = _root + (uint)(pages + lists);
            if (_blocks <= _reserved || lastOwn + 2 > _blocks)
            {
                throw new ArgumentException("A disk of " + _blocks + " blocks is too small for this file system");
            }

            try
            {
                // With no boot program the checksum stays 0: the ROM then does not try to start from the disk.
                byte[] boot = EditNew(0, NoChecksum);
                boot[0] = (byte)'D';
                boot[1] = (byte)'O';
                boot[2] = (byte)'S';
                boot[3] = variant;
                if (_reserved > 1)
                {
                    // Written also without a boot program, so that nothing stays there of what was in a used partition.
                    byte[] second = EditNew(1, NoChecksum);
                    if (bootable)
                    {
                        AddBootProgram(boot, second);
                    }
                }

                byte[] root = EditNew(_root);
                Set(root, TypeAt, HeaderType);
                Set(root, SecondTypeAt, RootKind);
                Set(root, TableSizeAt, (uint)TableSize);
                Set(root, BitmapFlagAt, uint.MaxValue);
                WriteText(root, _blockSize + ShortNameAt, name);
                SetDate(root, ShortDateAt, date);
                SetDate(root, DiskDateAt, date);
                SetDate(root, FormatDateAt, date);
                if (HasLongNames)
                {
                    Set(root, HashChainAt, 0x444F5300u | variant); // in these two types the root block repeats the type
                }

                _free = new uint[(count + 31) / 32];
                for (int page = 0; page < pages; page++)
                {
                    uint block = _root + 1 + (uint)page;
                    _bitmapBlocks.Add(block);
                    AddToBitmapList(root, page, block, _root + 1 + (uint)pages);
                    byte[] data = EditNew(block, 0);
                    for (int i = 0; i < MapLongs && page * MapLongs + i < _free.Length; i++)
                    {
                        long left = count - (page * MapLongs + i) * 32L;
                        uint bits = left >= 32 ? uint.MaxValue : (1u << (int)left) - 1;
                        _free[page * MapLongs + i] = bits;
                        Set(data, 4 + 4 * i, bits);
                    }
                }

                for (uint block = _root; block <= lastOwn; block++)
                {
                    SetFree(block, false);
                }

                _allocateFrom = _root;
                WriteCache(_root);
                WriteChanges();
            }
            finally
            {
                _changed.Clear();
            }
        }

        // The standard program of AmigaDOS 2.0 and later; its first part is skipped on an older Kickstart. The bytes are those of
        // boot-block.md of the Amiga Internals documents, from ADF FAQ section 5.2.
        private static readonly byte[] BootProgram =
        [
            0x43, 0xFA, 0x00, 0x3E, 0x70, 0x25, 0x4E, 0xAE, 0xFD, 0xD8, 0x4A, 0x80, 0x67, 0x0C, 0x22, 0x40,
            0x08, 0xE9, 0x00, 0x06, 0x00, 0x22, 0x4E, 0xAE, 0xFE, 0x62, 0x43, 0xFA, 0x00, 0x18, 0x4E, 0xAE,
            0xFF, 0xA0, 0x4A, 0x80, 0x67, 0x0A, 0x20, 0x40, 0x20, 0x68, 0x00, 0x16, 0x70, 0x00, 0x4E, 0x75,
            0x70, 0xFF, 0x4E, 0x75, .. "dos.library\0expansion.library"u8,
        ];

        // Fills in the rest of the two boot blocks. Their sum is not that of the other blocks: a carry is added again, and the sum is stored
        // with all bits turned over (boot-block.md, "Checksum").
        private static void AddBootProgram(byte[] first, byte[] second)
        {
            const int SumAt = 4;
            Set(first, 8, 880); // the root block of a double density floppy; high density disks have the same number here
            BootProgram.CopyTo(first, 12);
            uint sum = 0;
            for (int i = 0; i < first.Length + second.Length; i += 4)
            {
                uint next = i < first.Length ? Get(first, i) : Get(second, i - first.Length);
                sum = unchecked(sum + next);
                if (sum < next)
                {
                    sum++;
                }
            }

            Set(first, SumAt, ~sum);
        }

        // Lists a bitmap block on a new disk: the first 25 in the root block, the others in blocks from firstList on.
        private void AddToBitmapList(byte[] root, int page, uint block, uint firstList)
        {
            if (page < BitmapPages)
            {
                Set(root, BitmapPagesAt + 4 * page, block);
                return;
            }

            int perList = _blockSize / 4 - 1;
            int place = (page - BitmapPages) % perList;
            uint list = firstList + (uint)((page - BitmapPages) / perList);
            if (place > 0)
            {
                Set(Edit(list, NoChecksum), 4 * place, block);
                return;
            }

            Set(EditNew(list, NoChecksum), 0, block);
            if (page == BitmapPages)
            {
                Set(root, BitmapExtensionAt, list);
            }
            else
            {
                Set(Edit(list - 1, NoChecksum), -4, list);
            }
        }

        // ===================================================================
        // FILES
        // ===================================================================

        /// <inheritdoc/>
        /// <remarks>
        /// A file that is there already keeps its comment, its protection bits and the hard links to it.
        /// </remarks>
        /// <exception cref="DirectoryNotFoundException">
        /// The directory the file goes in does not exist.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// The name cannot be used on this disk.
        /// </exception>
        /// <exception cref="IOException">
        /// The disk is full or read-only, the file is protected against writing, or there is a directory with this name.
        /// </exception>
        public void WriteFile(string path, byte[] data)
        {
            ArgumentNullException.ThrowIfNull(data);
            Change(() =>
            {
                uint parent = FindParent(path, out string name);
                uint block = FindIn(parent, name);
                if (block == 0)
                {
                    block = AddEntry(parent, name, FileKind);
                }
                else
                {
                    block = RealFile(block, path);
                    CheckAllowed(ReadHeader(block), WriteBit, $"{path} is protected against writing; allow \"write\" in its properties first");
                    parent = Get(ReadHeader(block), ParentAt); // of the file itself, when the path was a link
                    List<uint> old = new List<uint>();
                    old.AddRange(DataBlocksOf(block, old));
                    FreeAll(old);
                }

                byte[] header = Edit(block);
                StoreData(block, header, data);
                Set(header, ProtectionAt, Get(header, ProtectionAt) & ~ArchiveBit); // it is no longer the file that was backed up
                SetDate(header, DateAt(header), DateTime.Now);
                Touch(parent);
            });
        }

        private void StoreData(uint file, byte[] header, byte[] data)
        {
            header.AsSpan(TableAt, 4 * TableSize).Clear();
            Set(header, CountAt, 0);
            Set(header, FirstDataAt, 0);
            Set(header, ExtensionAt, 0);
            Set(header, FileSizeAt, (uint)data.Length);
            byte[] table = header;
            byte[]? previous = null;
            int count = BlocksFor(data.Length);
            for (int i = 0; i < count; i++)
            {
                int place = i % TableSize;
                if (i > 0 && place == 0)
                {
                    uint next = Allocate();
                    Set(table, ExtensionAt, next);
                    table = EditNew(next);
                    Set(table, TypeAt, ListType);
                    Set(table, OwnKeyAt, next);
                    Set(table, ParentAt, file);
                    Set(table, SecondTypeAt, unchecked((uint)FileKind));
                }

                uint block = Allocate();
                Set(table, PointerAt(place), block);
                Set(table, CountAt, (uint)place + 1);
                int from = i * DataPerBlock;
                int length = Math.Min(DataPerBlock, data.Length - from);
                byte[] content = EditNew(block, IsFast ? NoChecksum : ChecksumAt);
                data.AsSpan(from, length).CopyTo(content.AsSpan(_blockSize - DataPerBlock));
                if (i == 0)
                {
                    Set(header, FirstDataAt, block);
                }

                if (IsFast)
                {
                    continue;
                }

                Set(content, TypeAt, DataType);
                Set(content, OwnKeyAt, file);
                Set(content, CountAt, (uint)i + 1);
                Set(content, TableSizeAt, (uint)length);
                if (previous != null)
                {
                    Set(previous, FirstDataAt, block); // the same place holds the next data block here
                }

                previous = content;
            }
        }

        private void FreeAll(List<uint> blocks)
        {
            for (int i = 0; i < blocks.Count; i++)
            {
                Free(blocks[i]);
            }
        }

        /// <inheritdoc/>
        /// <exception cref="FileNotFoundException">
        /// There is no such file.
        /// </exception>
        /// <exception cref="IOException">
        /// The path is a directory, the file is protected against deletion, or hard links to it exist.
        /// </exception>
        public void DeleteFile(string path)
        {
            Change(() =>
            {
                uint block = FindFile(path);
                if (IsDirectory(KindOf(ReadHeader(block))))
                {
                    throw new IOException(path + " is a directory");
                }

                Delete(block, path);
            });
        }

        // ===================================================================
        // DIRECTORIES
        // ===================================================================

        /// <inheritdoc/>
        /// <exception cref="IOException">
        /// There is already something with this name, or the disk is full.
        /// </exception>
        public void CreateDirectory(string path)
        {
            Change(() =>
            {
                uint parent = FindParent(path, out string name);
                if (FindIn(parent, name) != 0)
                {
                    throw new IOException("There is already a file or directory with this name: " + path);
                }

                uint block = AddEntry(parent, name, DirectoryKind);
                WriteCache(block);
                Touch(parent);
            });
        }

        /// <inheritdoc/>
        /// <exception cref="DirectoryNotFoundException">
        /// There is no such directory.
        /// </exception>
        /// <exception cref="IOException">
        /// The directory is not empty or protected against deletion, or hard links to it exist.
        /// </exception>
        public void DeleteDirectory(string path)
        {
            Change(() =>
            {
                uint block = Find(path);
                int kind = block == 0 ? 0 : KindOf(ReadHeader(block));
                if (kind != DirectoryKind && kind != DirectoryLinkKind)
                {
                    throw kind == RootKind ? new IOException("The disk itself cannot be deleted") : new DirectoryNotFoundException("There is no such directory: " + path);
                }

                if (kind == DirectoryKind && EntriesOf(block).Count > 0)
                {
                    throw new IOException("The directory is not empty: " + path);
                }

                Delete(block, path);
            });
        }

        // ===================================================================
        // ENTRIES
        // ===================================================================

        // A new, empty file or directory. The caller calls Touch when it is complete.
        private uint AddEntry(uint parent, string name, int kind)
        {
            CheckName(name, LongestName);
            uint block = Allocate();
            byte[] entry = EditNew(block);
            Set(entry, TypeAt, HeaderType);
            Set(entry, OwnKeyAt, block);
            Set(entry, SecondTypeAt, unchecked((uint)kind));
            SetNameAndComment(block, entry, name, string.Empty);
            SetDate(entry, DateAt(entry), DateTime.Now);
            Insert(parent, block, entry);
            return block;
        }

        // Puts an entry in the chain of its hash, in the order of the block numbers, which AmigaDOS keeps
        // according to a note in ADF FAQ 4.3.
        private void Insert(uint parent, uint block, byte[] entry)
        {
            byte[] previous = Edit(parent);
            int at = TableAt + 4 * Hash(NameOf(entry));
            uint next = Get(previous, at);
            while (next != 0 && next < block)
            {
                previous = Edit(next);
                at = HashChainAt;
                next = Get(previous, at);
            }

            Set(previous, at, block);
            Set(entry, HashChainAt, next);
            Set(entry, ParentAt, parent);
        }

        private void Remove(uint parent, uint block, byte[] entry)
        {
            byte[] previous = Edit(parent);
            int at = TableAt + 4 * Hash(NameOf(entry));
            uint next = Get(previous, at);
            for (uint steps = 0; next != block; steps++)
            {
                StopLoop(steps);
                previous = Edit(next != 0 ? next : throw new InvalidDataException($"The disk is damaged: block {block} is not in the chain of its directory"));
                at = HashChainAt;
                next = Get(previous, at);
            }

            Set(previous, at, Get(entry, HashChainAt));
        }

        // The AmigaOS manual, "AmigaDOS Error Messages": error 222 when the "d" bit of a file or directory is off, and 223 for writing over a
        // file whose "w" bit is off. The stored bit is set when the action is NOT allowed.
        private static void CheckAllowed(byte[] entry, uint notAllowedBit, string message)
        {
            if ((Get(entry, ProtectionAt) & notAllowedBit) != 0)
            {
                throw new IOException(message);
            }
        }

        private void Delete(uint block, string path)
        {
            byte[] entry = ReadHeader(block);
            CheckAllowed(entry, DeleteBit, $"{path} is protected against deletion; allow \"delete\" in its properties first");
            int kind = KindOf(entry);
            if ((kind == FileKind || kind == DirectoryKind) && Get(entry, NewestLinkAt) != 0)
            {
                throw new IOException($"There are hard links to {path}; delete them first");
            }

            if (kind == FileLinkKind || kind == DirectoryLinkKind)
            {
                RemoveLink(block, entry);
            }

            List<uint> blocks = new List<uint>();
            AddOwnBlocks(block, blocks);
            if (kind == DirectoryKind)
            {
                AddCacheBlocks(block, blocks);
            }

            uint parent = Get(entry, ParentAt);
            Remove(parent, block, entry);
            FreeAll(blocks);
            Touch(parent);
        }

        // Takes a hard link out of the chain that starts at the entry it stands for.
        private void RemoveLink(uint link, byte[] entry)
        {
            byte[] previous = Edit(FollowLink(link));
            for (uint steps = 0; Get(previous, NewestLinkAt) != link; steps++)
            {
                StopLoop(steps);
                uint next = Get(previous, NewestLinkAt);
                previous = Edit(next != 0 ? next : throw new InvalidDataException($"The disk is damaged: the hard link in block {link} is not in the chain of its file"));
            }

            Set(previous, NewestLinkAt, Get(entry, NewestLinkAt));
        }

        /// <inheritdoc/>
        /// <remarks>
        /// The new path can be in another directory; the entry is then moved there.
        /// </remarks>
        /// <exception cref="FileNotFoundException">
        /// There is nothing with the old name.
        /// </exception>
        /// <exception cref="IOException">
        /// There is already something with the new name, or a directory would go inside itself.
        /// </exception>
        public void Rename(string oldPath, string newPath)
        {
            Change(() =>
            {
                uint block = FindFile(oldPath);
                if (block == _root)
                {
                    throw new IOException("The disk itself is not renamed this way");
                }

                uint newParent = FindParent(newPath, out string name);
                CheckName(name, LongestName);
                uint there = FindIn(newParent, name);
                if (there != 0 && there != block)
                {
                    throw new IOException("There is already a file or directory with this name: " + newPath);
                }

                for (uint above = newParent; above != 0; above = Get(ReadHeader(above), ParentAt))
                {
                    if (above == block)
                    {
                        throw new IOException("A directory cannot be moved into itself: " + newPath);
                    }
                }

                byte[] entry = Edit(block);
                uint oldParent = Get(entry, ParentAt);
                Remove(oldParent, block, entry);
                SetNameAndComment(block, entry, name, CommentOf(entry));
                Insert(newParent, block, entry);
                Touch(newParent);
                if (oldParent != newParent)
                {
                    Touch(oldParent);
                }
            });
        }

        // After an entry of a directory changed: the date of the directory and the copy of its entries.
        private void Touch(uint directory)
        {
            byte[] entry = Edit(directory);
            SetDate(entry, DateAt(entry), DateTime.Now);
            WriteCache(directory);
            if (HasDirectoryCache && directory != _root)
            {
                WriteCache(Get(entry, ParentAt)); // it holds the date of this directory
            }
        }

        /// <summary>
        /// Changes what a directory entry says about a file or directory. What is not given stays as it is.
        /// </summary>
        /// <param name="path">
        /// The file, directory or link.
        /// </param>
        /// <param name="protection">
        /// The 32 protection bits as stored, where bits 0 to 3 are set when the action is not allowed; or <see langword="null"/>.
        /// </param>
        /// <param name="owner">
        /// The user number in the high 16 bits and the group number in the low 16; or <see langword="null"/>.
        /// </param>
        /// <param name="comment">
        /// The comment, at most <see cref="LongestComment"/> characters; or <see langword="null"/>.
        /// </param>
        /// <param name="date">
        /// The date of the last change, in the time of the Amiga's clock; or <see langword="null"/>.
        /// </param>
        /// <exception cref="FileNotFoundException">
        /// There is no such file or directory.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// The comment or date cannot be stored.
        /// </exception>
        public void SetAttributes(string path, uint? protection, uint? owner, string? comment, DateTime? date)
        {
            Change(() =>
            {
                uint block = FindFile(path);
                if (block == _root)
                {
                    throw new IOException("The disk itself has no such properties");
                }

                byte[] entry = Edit(block);
                Set(entry, ProtectionAt, protection ?? Get(entry, ProtectionAt));
                Set(entry, OwnerAt, owner ?? Get(entry, OwnerAt));
                if (comment != null)
                {
                    CheckComment(comment);
                    SetNameAndComment(block, entry, NameOf(entry), comment);
                }

                if (date.HasValue)
                {
                    SetDate(entry, DateAt(entry), date);
                }

                WriteCache(Get(entry, ParentAt));
            });
        }

        private static void CheckComment(string comment)
        {
            if (comment.Length > LongestComment)
            {
                throw new ArgumentException($"A comment has at most {LongestComment} characters");
            }

            for (int i = 0; i < comment.Length; i++)
            {
                if (comment[i] == 0 || comment[i] > '\u00FF')
                {
                    throw new ArgumentException("A comment on an Amiga disk can only have the characters of ISO 8859-1");
                }
            }
        }
    }
}
