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
using System.Numerics;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.FileSystems
{
    // Blocks, checksums and the bitmap of free blocks.
    public sealed partial class AmigaDosFileSystem
    {
        private const int BitmapFlagAt = -200;      // FFFFFFFFh when the bitmap can be trusted
        private const int BitmapPagesAt = -196;
        private const int BitmapPages = 25;
        private const int BitmapExtensionAt = -96;
        private const int NoChecksum = -1;

        // The blocks of the change that is being made, by number.
        private readonly Dictionary<uint, ChangedBlock> _changed = new Dictionary<uint, ChangedBlock>();

        // One bit for each block after the reserved ones, 1 is free, in the order of the bitmap blocks. Null until
        // it is needed.
        private uint[]? _free;
        private List<uint> _bitmapBlocks = new List<uint>(); // in order; kept together with the map
        private uint _allocateFrom;

        private sealed class ChangedBlock
        {
            public required byte[] Data { get; init; }

            public required int Checksum { get; init; } // where the checksum goes, or NoChecksum
        }

        private static uint Get(ReadOnlySpan<byte> block, int at) => BinaryPrimitives.ReadUInt32BigEndian(block.Slice(at < 0 ? block.Length + at : at, 4));

        private static void Set(byte[] block, int at, uint value) => BinaryPrimitives.WriteUInt32BigEndian(block.AsSpan(at < 0 ? block.Length + at : at, 4), value);

        // The sum of all longs, 0 for a block with a right checksum (ADF FAQ 4.2). The boot block has another rule.
        private static uint Sum(ReadOnlySpan<byte> block)
        {
            uint sum = 0;
            for (int i = 0; i < block.Length; i += 4)
            {
                sum = unchecked(sum + BinaryPrimitives.ReadUInt32BigEndian(block.Slice(i, 4)));
            }

            return sum;
        }

        // ===================================================================
        // READING AND CHANGING BLOCKS
        // ===================================================================

        private byte[] ReadBlock(uint block)
        {
            if (_changed.TryGetValue(block, out ChangedBlock? changed))
            {
                return changed.Data;
            }

            if (block >= _blocks)
            {
                throw new InvalidDataException($"The disk is damaged: block {block} is asked for, and the disk has {_blocks}");
            }

            byte[] data = new byte[_blockSize];
            _device!.ReadBlock(BlockAddress.FromLBA(block), data);
            return data;
        }

        // The block of a directory, file or link.
        private byte[] ReadHeader(uint block, bool checkSum = true)
        {
            return TryReadHeader(block, checkSum, out byte[] data)
                ? data
                : throw new InvalidDataException($"The disk is damaged: block {block} should hold a file or directory, and it does not");
        }

        private bool TryReadHeader(uint block, bool checkSum, out byte[] data)
        {
            data = Array.Empty<byte>();
            if (block < _reserved || block >= _blocks)
            {
                return false;
            }

            data = ReadBlock(block);
            int kind = (int)Get(data, SecondTypeAt);
            bool known = kind == RootKind ? block == _root : (kind >= DirectoryKind && kind <= DirectoryLinkKind) || kind == FileKind || kind == FileLinkKind;
            bool sumIsRight = !checkSum || _changed.ContainsKey(block) || Sum(data) == 0; // a block of this change gets its sum at the end
            return known && Get(data, TypeAt) == HeaderType && sumIsRight;
        }

        // The bytes of a block, to be changed; they are written at the end of the change.
        private byte[] Edit(uint block, int checksum = ChecksumAt)
        {
            byte[] data = ReadBlock(block);
            _changed[block] = new ChangedBlock { Data = data, Checksum = checksum };
            return data;
        }

        // The same for a block that was just taken: it starts empty.
        private byte[] EditNew(uint block, int checksum = ChecksumAt)
        {
            byte[] data = new byte[_blockSize];
            _changed[block] = new ChangedBlock { Data = data, Checksum = checksum };
            return data;
        }

        // Does work and then writes the blocks it changed. When it fails nothing is written.
        private void Change(Action work)
        {
            EnsureMounted();
            if (_device!.IsReadOnly)
            {
                throw new IOException("The disk is mounted read-only");
            }

            try
            {
                LoadBitmap();
                _allocateFrom = _root;
                work();
                SetDate(Edit(_root), DiskDateAt, DateTime.Now);
                WriteChanges();
            }
            catch
            {
                ForgetBitmap(); // it can hold blocks of the change that was dropped
                throw;
            }
            finally
            {
                _changed.Clear();
            }
        }

        private void WriteChanges()
        {
            using Dictionary<uint, ChangedBlock>.Enumerator e = _changed.GetEnumerator();
            while (e.MoveNext())
            {
                byte[] data = e.Current.Value.Data;
                int at = e.Current.Value.Checksum;
                if (at != NoChecksum)
                {
                    Set(data, at, 0);
                    Set(data, at, unchecked(0u - Sum(data)));
                }

                _device!.WriteBlock(BlockAddress.FromLBA(e.Current.Key), data);
            }

            _device!.Flush();
        }

        // ===================================================================
        // THE BITMAP
        // ===================================================================

        /// <inheritdoc/>
        public int GetBlocksFree()
        {
            EnsureMounted();
            uint[] map = _free ?? ReadBitmap(out _);
            int count = 0;
            for (int i = 0; i < map.Length; i++)
            {
                count += BitOperations.PopCount(map[i]);
            }

            return count;
        }

        /// <summary>
        /// Gives the free space and the size of the file system in bytes, headers of files counted as space.
        /// </summary>
        /// <param name="freeBytes">
        /// Receives the bytes in free blocks.
        /// </param>
        /// <param name="totalBytes">
        /// Receives the bytes in all blocks but the boot blocks.
        /// </param>
        /// <returns>
        /// Always <see langword="true"/>.
        /// </returns>
        public bool TryGetSpace(out long freeBytes, out long totalBytes)
        {
            freeBytes = (long)GetBlocksFree() * _blockSize;
            totalBytes = ((long)_blocks - _reserved) * _blockSize;
            return true;
        }

        private void ForgetBitmap()
        {
            _free = null;
            _bitmapBlocks = new List<uint>();
        }

        private int MapLongs => _blockSize / 4 - 1; // in one bitmap block; the first long is its checksum

        private void LoadBitmap()
        {
            if (_free != null)
            {
                return;
            }

            _bitmapBlocks = BitmapBlocks(null);
            _free = ReadBitmap(out bool rebuilt);
            if (!rebuilt)
            {
                return;
            }

            // The disk was not closed properly the last time it was written: AmigaDOS also makes the bitmap again
            // before it writes on such a disk.
            for (int page = 0; page < _bitmapBlocks.Count; page++)
            {
                byte[] data = EditNew(_bitmapBlocks[page], 0);
                for (int i = 0; i < MapLongs && page * MapLongs + i < _free.Length; i++)
                {
                    Set(data, 4 + 4 * i, _free[page * MapLongs + i]);
                }
            }

            Set(Edit(_root), BitmapFlagAt, uint.MaxValue);
        }

        private uint[] ReadBitmap(out bool rebuilt)
        {
            uint count = _blocks - _reserved;
            uint[] map = new uint[(count + 31) / 32];
            rebuilt = Get(ReadHeader(_root), BitmapFlagAt) != uint.MaxValue;
            if (rebuilt)
            {
                FindUsedBlocks(map);
            }
            else
            {
                List<uint> pages = BitmapBlocks(null);
                byte[] data = Array.Empty<byte>();
                for (int i = 0; i < map.Length; i++)
                {
                    if (i % MapLongs == 0)
                    {
                        data = ReadBlock(pages[i / MapLongs]);
                        if (Sum(data) != 0)
                        {
                            throw new InvalidDataException($"The disk is damaged: bitmap block {pages[i / MapLongs]} has a wrong checksum");
                        }
                    }

                    map[i] = Get(data, 4 + 4 * (i % MapLongs));
                }
            }

            if (count % 32 != 0)
            {
                map[^1] &= (1u << (int)(count % 32)) - 1; // bits past the end of the disk stand for no block
            }

            return map;
        }

        // The bitmap blocks in order; the blocks that list them past the first 25 are added to extensions.
        private List<uint> BitmapBlocks(List<uint>? extensions)
        {
            long needed = ((long)_blocks - _reserved + MapLongs * 32L - 1) / (MapLongs * 32L);
            List<uint> pages = new List<uint>();
            byte[] list = ReadHeader(_root);
            uint next = Get(list, BitmapExtensionAt);
            int at = _blockSize + BitmapPagesAt;
            int end = at + 4 * BitmapPages;
            while (pages.Count < needed)
            {
                if (at == end)
                {
                    if (next == 0)
                    {
                        break;
                    }

                    extensions?.Add(next);
                    list = ReadBlock(next);
                    at = 0;
                    end = _blockSize - 4;
                    next = Get(list, end);
                }

                uint page = Get(list, at);
                if (page < _reserved || page >= _blocks)
                {
                    break;
                }

                pages.Add(page);
                at += 4;
            }

            return pages.Count == needed ? pages : throw new InvalidDataException("The disk is damaged: the root block does not list all bitmap blocks");
        }

        // Makes the map from the files and directories themselves.
        private void FindUsedBlocks(uint[] map)
        {
            Array.Fill(map, uint.MaxValue);
            List<uint> used = new List<uint>();
            used.AddRange(BitmapBlocks(used));
            Stack<uint> directories = new Stack<uint>();
            directories.Push(_root);
            used.Add(_root);
            while (directories.Count > 0)
            {
                uint directory = directories.Pop();
                AddCacheBlocks(directory, used);
                List<uint> entries = EntriesOf(directory);
                for (int i = 0; i < entries.Count; i++)
                {
                    AddOwnBlocks(entries[i], used);
                    if (KindOf(ReadHeader(entries[i])) == DirectoryKind)
                    {
                        directories.Push(entries[i]);
                    }
                }

                // Marked after each directory, so that a circle of directories is found on its second round.
                for (int i = 0; i < used.Count; i++)
                {
                    uint bit = used[i] - _reserved;
                    if (used[i] < _reserved || used[i] >= _blocks || (map[bit / 32] & (1u << (int)(bit % 32))) == 0)
                    {
                        throw new InvalidDataException($"The disk is damaged: block {used[i]} is used twice, or is not on the disk");
                    }

                    map[bit / 32] &= ~(1u << (int)(bit % 32));
                }

                used.Clear();
            }
        }

        // Every block that goes when an entry is deleted: its header, and the data, pointer, comment and cache blocks.
        private void AddOwnBlocks(uint block, List<uint> blocks)
        {
            byte[] entry = ReadHeader(block);
            blocks.Add(block);
            if (HasLongNames && Get(entry, CommentBlockAt) != 0)
            {
                blocks.Add(Get(entry, CommentBlockAt));
            }

            if (KindOf(entry) == FileKind)
            {
                blocks.AddRange(DataBlocksOf(block, blocks));
            }
        }

        private void SetFree(uint block, bool free)
        {
            uint bit = block - _reserved;
            if (block < _reserved || block >= _blocks)
            {
                throw new InvalidDataException($"The disk is damaged: block {block} is not on the disk");
            }

            uint mask = 1u << (int)(bit % 32);
            _free![bit / 32] = free ? _free[bit / 32] | mask : _free[bit / 32] & ~mask;
            int page = (int)(bit / 32) / MapLongs;
            Set(Edit(_bitmapBlocks[page], 0), 4 + 4 * ((int)(bit / 32) % MapLongs), _free[bit / 32]);
        }

        private void Free(uint block)
        {
            SetFree(block, true);
            _changed.Remove(block);
        }

        // Takes the next free block, from the root block to the end and then from the start, which is where AmigaDOS
        // puts new blocks (ADF FAQ 4.4). The middle of a floppy is the shortest way from the directory.
        private uint Allocate()
        {
            uint count = _blocks - _reserved;
            for (uint i = 0; i < count; i++)
            {
                uint bit = (_allocateFrom - _reserved + i) % count;
                if ((_free![bit / 32] & (1u << (int)(bit % 32))) != 0)
                {
                    uint block = bit + _reserved;
                    SetFree(block, false);
                    _allocateFrom = block;
                    return block;
                }
            }

            throw new IOException("The disk is full");
        }
    }
}
