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
using System.Text;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.FileSystems
{
    /// <summary>
    /// Reads the "s5" file system of AT&amp;T Unix System V, high byte first, as Amiga Unix has it on its root floppy.
    /// </summary>
    /// <remarks>
    /// The layout is from include/linux/sysv_fs.h and fs/sysv/super.c of Linux 6.1 (the "sysv4" form), compared with the root
    /// floppies of Amiga Unix 1.1, 2.01, 2.03 and 2.1. Two things were measured there, because Linux does not say them: a block
    /// number in an inode has its high byte first, and how a device number is kept (see <see cref="DeviceOf"/>).
    /// </remarks>
    internal sealed class S5FileSystem
    {
        /// <summary>
        /// How many bytes from the start of the disk are needed to recognise it.
        /// </summary>
        internal const int HeaderBytes = 1024;

        private const int SuperblockOffset = 512;
        private const int SizeOffset = SuperblockOffset + 4;
        private const int FreeOffset = SuperblockOffset + 432;
        private const int NameOffset = SuperblockOffset + 440;
        private const int NameLength = 6;
        private const int MagicOffset = SuperblockOffset + 504;
        private const int TypeOffset = SuperblockOffset + 508;
        private const uint Magic = 0xFD187E20;

        private const int FirstInodeBlock = 2;
        private const int InodeSize = 64;
        private const int RootInode = 2;
        private const int BlockNumbers = 13; // in an inode: ten blocks, then one block of numbers, two deep and three deep
        private const int DirectBlocks = 10;
        private const int EntrySize = 16;

        private readonly Stream _image;
        private readonly int _blockSize;
        private readonly uint _blocks;
        private readonly uint _firstDataBlock;

        /// <summary>
        /// Opens the file system.
        /// </summary>
        /// <param name="image">
        /// The disk.
        /// </param>
        /// <exception cref="InvalidDataException">
        /// Thrown when it holds no s5 file system.
        /// </exception>
        internal S5FileSystem(Stream image)
        {
            byte[] header = new byte[HeaderBytes];
            if (image.Length >= HeaderBytes)
            {
                image.Position = 0;
                image.ReadExactly(header);
            }

            if (!IsS5(header, image.Length))
            {
                throw new InvalidDataException("This disk has no System V (s5) file system");
            }

            _image = image;
            _blockSize = BlockSizeOf(header);
            _blocks = Get(header, SizeOffset);
            _firstDataBlock = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(SuperblockOffset));
            FreeBytes = Get(header, FreeOffset) * (long)_blockSize;
            DataBytes = (_blocks - _firstDataBlock) * (long)_blockSize;
            Name = Encoding.Latin1.GetString(header, NameOffset, NameLength).TrimEnd('\0', ' ');
        }

        /// <summary>
        /// The name of the file system, often empty.
        /// </summary>
        internal string Name { get; }

        /// <summary>
        /// The free room, as the superblock counts it.
        /// </summary>
        internal long FreeBytes { get; }

        /// <summary>
        /// The room for files and folders.
        /// </summary>
        internal long DataBytes { get; }

        /// <summary>
        /// Says whether a disk starts with an s5 file system.
        /// </summary>
        /// <param name="header">
        /// Its first <see cref="HeaderBytes"/> bytes.
        /// </param>
        /// <param name="imageSize">
        /// The size of the disk.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when the mark is there and the sizes fit the disk.
        /// </returns>
        internal static bool IsS5(ReadOnlySpan<byte> header, long imageSize)
        {
            if (header.Length < HeaderBytes || Get(header, MagicOffset) != Magic || BlockSizeOf(header) == 0)
            {
                return false;
            }

            uint firstData = BinaryPrimitives.ReadUInt16BigEndian(header.Slice(SuperblockOffset));
            uint blocks = Get(header, SizeOffset);
            return firstData > FirstInodeBlock && firstData < blocks && blocks * (long)BlockSizeOf(header) <= imageSize;
        }

        // The type in the superblock: 1 for blocks of 512 bytes, 2 for 1024. No other one is in the Linux reader for this form.
        private static int BlockSizeOf(ReadOnlySpan<byte> header)
        {
            uint type = Get(header, TypeOffset);
            return type is 1 or 2 ? 256 << (int)type : 0;
        }

        /// <summary>
        /// Reads all names.
        /// </summary>
        /// <returns>
        /// The root folder.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// Thrown when the root folder is damaged. A damaged folder or file further on says so itself when it is opened.
        /// </exception>
        internal TreeNode ReadTree()
        {
            TreeNode root = ReadInode(RootInode, out uint[] rootBlocks);
            if (root.Type != UnixFileProperties.TypeDirectory)
            {
                throw new InvalidDataException("The root folder of this s5 file system is damaged");
            }

            // A folder is read once. One that is in the tree twice would never end when it holds itself.
            Dictionary<uint, TreeNode> seen = new Dictionary<uint, TreeNode> { { RootInode, root } };
            Queue<(TreeNode Folder, uint[] Blocks)> folders = new Queue<(TreeNode, uint[])>();
            folders.Enqueue((root, rootBlocks));
            while (folders.Count > 0)
            {
                (TreeNode folder, uint[] blocks) = folders.Dequeue();
                try
                {
                    ReadFolder(folder, blocks, seen, folders);
                }
                catch (InvalidDataException problem) when (folder != root)
                {
                    folder.Problem = problem.Message;
                }
            }

            return root;
        }

        private void ReadFolder(TreeNode folder, uint[] blocks, Dictionary<uint, TreeNode> seen, Queue<(TreeNode Folder, uint[] Blocks)> folders)
        {
            byte[] data = ReadData(blocks, folder.Size);
            for (int at = 0; at + EntrySize <= data.Length; at += EntrySize)
            {
                uint number = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));
                string name = Encoding.Latin1.GetString(data, at + 2, EntrySize - 2);
                int end = name.IndexOf('\0');
                name = end < 0 ? name : name.Substring(0, end);
                if (number == 0 || name.Length == 0 || name == "." || name == "..")
                {
                    continue;
                }

                if (seen.TryGetValue(number, out TreeNode? known))
                {
                    folder.Add(name, known.Type == UnixFileProperties.TypeDirectory ? Broken(known.Mode, "this folder is in the disk more than once") : known);
                    continue;
                }

                if (number > (_firstDataBlock - FirstInodeBlock) * (uint)(_blockSize / InodeSize))
                {
                    folder.Add(name, Broken(0x8000, "its inode " + number + " does not exist on this disk"));
                    continue;
                }

                TreeNode node = ReadInode(number, out uint[] itsBlocks);
                seen.Add(number, node);
                folder.Add(name, node);
                if (node.Type == UnixFileProperties.TypeDirectory)
                {
                    folders.Enqueue((node, itsBlocks));
                }
            }
        }

        private static TreeNode Broken(int mode, string problem) => new TreeNode { Mode = mode, Problem = problem };

        private TreeNode ReadInode(uint number, out uint[] blocks)
        {
            byte[] inode = new byte[InodeSize];
            _image.Position = FirstInodeBlock * _blockSize + (number - 1) * (long)InodeSize;
            _image.ReadExactly(inode);
            uint[] numbers = new uint[BlockNumbers];
            for (int i = 0; i < numbers.Length; i++)
            {
                int at = 12 + 3 * i;
                numbers[i] = (uint)(inode[at] << 16 | inode[at + 1] << 8 | inode[at + 2]);
            }

            TreeNode node = new TreeNode
            {
                Mode = BinaryPrimitives.ReadUInt16BigEndian(inode),
                Links = BinaryPrimitives.ReadUInt16BigEndian(inode.AsSpan(2)),
                Uid = BinaryPrimitives.ReadUInt16BigEndian(inode.AsSpan(4)),
                Gid = BinaryPrimitives.ReadUInt16BigEndian(inode.AsSpan(6)),
                Size = Get(inode, 8),
                Accessed = Get(inode, 52),
                Modified = Get(inode, 56),
            };
            if (node.Type is UnixFileProperties.TypeCharacterDevice or UnixFileProperties.TypeBlockDevice)
            {
                node.Device = DeviceOf(numbers);
            }
            else if (node.Size > _blocks * (long)_blockSize)
            {
                node.Problem = "its size of " + node.Size + " bytes is more than the disk holds";
            }
            else if (node.Type is 0x8 or UnixFileProperties.TypeSymbolicLink)
            {
                node.Read = () => ReadData(numbers, node.Size);
            }

            blocks = numbers;
            return node;
        }

        // A device has numbers where a file has its blocks: the second is 1 when the third is the major and the fourth the minor
        // number, and otherwise the first holds both, 8 bits each, as older systems kept them. Measured: of the 349 devices on the
        // root floppies of Amiga Unix 2.01, 2.03 and 2.1 that are on the install tape too, all have the numbers cpio has for them.
        // The floppy of 1.1 has the older form only.
        private static (int Major, int Minor) DeviceOf(uint[] numbers)
        {
            return numbers[1] == 1 ? ((int)numbers[2], (int)numbers[3]) : ((int)(numbers[0] >> 8) & 0xFF, (int)numbers[0] & 0xFF);
        }

        private byte[] ReadData(uint[] numbers, long size)
        {
            byte[] data = new byte[size];
            byte[] block = new byte[_blockSize];
            int at = 0;
            for (int i = 0; i < BlockNumbers && at < data.Length; i++)
            {
                ReadBlocks(numbers[i], Math.Max(0, i - DirectBlocks + 1), data, ref at, block);
            }

            return at >= data.Length ? data : throw new InvalidDataException("it is larger than an s5 file can be");
        }

        // depth 0 is a block of the file, 1 a block with the numbers of such blocks, and so on.
        private void ReadBlocks(uint number, int depth, byte[] data, ref int at, byte[] block)
        {
            if (number != 0 && (number < _firstDataBlock || number >= _blocks))
            {
                throw new InvalidDataException("its block " + number + " is outside the disk");
            }

            // Number 0 is a hole: zeros that take no room on the disk.
            if (number != 0)
            {
                _image.Position = number * (long)_blockSize;
                _image.ReadExactly(block);
            }
            else
            {
                Array.Clear(block);
            }

            if (depth == 0)
            {
                int count = Math.Min(block.Length, data.Length - at);
                block.AsSpan(0, count).CopyTo(data.AsSpan(at));
                at += count;
                return;
            }

            byte[] inner = new byte[_blockSize];
            for (int i = 0; i < _blockSize && at < data.Length; i += 4)
            {
                ReadBlocks(Get(block, i), depth - 1, data, ref at, inner);
            }
        }

        private static uint Get(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32BigEndian(data.Slice(at));
    }
}
