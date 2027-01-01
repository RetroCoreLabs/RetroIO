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
    /// <summary>
    /// The AmigaDOS file system, DOS\0 to DOS\7: old (OFS) and fast (FFS), with international names, directory
    /// cache or long names.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every directory and file has a header block. A directory finds its entries through a hash table of the names;
    /// entries with the same hash are chained. A file's header points to its data blocks. The layouts are those of
    /// "The .ADF format FAQ" 1.14 by Laurent Clevy, sections 4 and 5, and for DOS\4 to DOS\7 "DCFS and LNFS Low Level
    /// Data Structures" by Olaf Barthel on the AmigaOS wiki.
    /// </para>
    /// <para>
    /// A change is collected in memory and written when all of it has succeeded, so a full disk or a damaged block
    /// leaves the image as it was.
    /// </para>
    /// </remarks>
    public sealed partial class AmigaDosFileSystem : IBlockFileSystem, IDirectoryDamageReport, IFileDamageReport
    {
        /// <summary>
        /// The number of blocks kept for the boot block at the start of a floppy.
        /// </summary>
        public const int FloppyReservedBlocks = 2;

        /// <summary>
        /// The most characters in a comment.
        /// </summary>
        public const int LongestComment = 79;

        // Offsets in a header block. A negative one is counted from the end of the block, as in the documents,
        // because a hard disk partition can have larger blocks.
        private const int TypeAt = 0;
        private const int OwnKeyAt = 4;
        private const int CountAt = 8;          // pointers used in this block
        private const int TableSizeAt = 12;     // root block only
        private const int FirstDataAt = 16;
        private const int ChecksumAt = 20;
        private const int TableAt = 24;         // hash table of a directory, data pointers of a file, path of a soft link
        private const int OwnerAt = -196;       // user number and group number, two bytes each
        private const int ProtectionAt = -192;
        private const int FileSizeAt = -188;
        private const int NewestLinkAt = -40;   // first in the chain of hard links to this entry
        private const int LinkTargetAt = -44;
        private const int HashChainAt = -16;
        private const int ParentAt = -12;
        private const int ExtensionAt = -8;     // next pointer block of a file, first cache block of a directory
        private const int SecondTypeAt = -4;

        private const int TableOverhead = 56;   // longs of a header block that are not the table

        private const int HeaderType = 2;
        private const int DataType = 8;
        private const int ListType = 16;

        private const int RootKind = 1;
        private const int DirectoryKind = 2;
        private const int SoftLinkKind = 3;
        private const int DirectoryLinkKind = 4;
        private const int FileKind = -3;
        private const int FileLinkKind = -4;

        private const int DataHeader = 24;      // in front of the data in every OFS data block

        private readonly uint _reserved;
        private readonly string _path;
        private IBlockDevice? _device;
        private int _blockSize;
        private uint _blocks;
        private uint _root;
        private byte _variant;                  // the fourth byte of the boot block, 0 to 7

        /// <summary>
        /// Makes the file system of a floppy.
        /// </summary>
        public AmigaDosFileSystem()
            : this(FloppyReservedBlocks, string.Empty)
        {
        }

        /// <summary>
        /// Makes the file system of a floppy or partition.
        /// </summary>
        /// <param name="reservedBlocks">
        /// The number of blocks kept for the boot block. The place of the root block follows from it.
        /// </param>
        /// <param name="path">
        /// What goes before the paths of the files, such as "/DH0" for a partition; empty for none.
        /// </param>
        public AmigaDosFileSystem(int reservedBlocks, string path)
        {
            ArgumentNullException.ThrowIfNull(path);
            ArgumentOutOfRangeException.ThrowIfLessThan(reservedBlocks, 1);
            _reserved = (uint)reservedBlocks;
            _path = path;
        }

        private bool IsFast => (_variant & 1) != 0;

        private bool HasLongNames => _variant >= 6;

        private bool HasDirectoryCache => _variant == 4 || _variant == 5;

        private bool IsInternational => _variant >= 2;

        private int TableSize => _blockSize / 4 - TableOverhead;

        private int DataPerBlock => IsFast ? _blockSize : _blockSize - DataHeader;

        /// <inheritdoc/>
        public string FileSystemType => (IsFast ? "FFS" : "OFS")
            + (HasLongNames ? " long names" : HasDirectoryCache ? " directory cache" : IsInternational ? " international" : string.Empty);

        /// <inheritdoc/>
        public string ExtensionSeparator => ".";

        /// <inheritdoc/>
        public string VolumeLabel => _device == null ? string.Empty : ReadText(ReadBlock(_root), _blockSize + ShortNameAt);

        // ===================================================================
        // OPENING
        // ===================================================================

        /// <inheritdoc/>
        public bool CanHandle(IBlockDevice device)
        {
            ArgumentNullException.ThrowIfNull(device);
            byte[] boot = new byte[device.BlockSize];
            byte[] root = new byte[device.BlockSize];
            if (device.TotalBlocks <= _reserved)
            {
                return false;
            }

            device.ReadBlock(BlockAddress.FromLBA(0), boot);
            device.ReadBlock(BlockAddress.FromLBA(RootBlockOf(device.TotalBlocks, _reserved)), root);
            return IsAmigaDos(boot, root);
        }

        /// <summary>
        /// Says whether two blocks are the boot block and the root block of an AmigaDOS disk.
        /// </summary>
        /// <remarks>
        /// The boot block alone proves nothing: a game with its own format, and the boot floppy of Amiga Unix, also
        /// start with DOS and a number, because the ROM starts no other disk.
        /// </remarks>
        /// <param name="boot">
        /// The first block, or at least its first four bytes.
        /// </param>
        /// <param name="root">
        /// The whole block in the middle of the disk.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when the type is known and the root block has the right types, table size and checksum.
        /// </returns>
        public static bool IsAmigaDos(ReadOnlySpan<byte> boot, ReadOnlySpan<byte> root)
        {
            return boot.Length >= 4 && boot[0] == 'D' && boot[1] == 'O' && boot[2] == 'S' && boot[3] <= 7
                && root.Length >= 512
                && Get(root, TypeAt) == HeaderType && (int)Get(root, SecondTypeAt) == RootKind
                && Get(root, TableSizeAt) == root.Length / 4 - TableOverhead && Sum(root) == 0;
        }

        /// <summary>
        /// The block number of the root directory: the middle of the disk.
        /// </summary>
        /// <param name="blocks">
        /// The number of blocks of the disk or partition.
        /// </param>
        /// <param name="reservedBlocks">
        /// The number of blocks kept for the boot block.
        /// </param>
        /// <returns>
        /// The block number.
        /// </returns>
        public static uint RootBlockOf(uint blocks, uint reservedBlocks) => (uint)(((ulong)reservedBlocks + blocks - 1) / 2);

        /// <inheritdoc/>
        public void Initialize(IBlockDevice device)
        {
            if (!CanHandle(device))
            {
                throw new InvalidDataException("This is not an AmigaDOS disk: the boot block or the root block in the middle of the disk is not right");
            }

            Attach(device);
            _variant = ReadBlock(0)[3];
        }

        private void Attach(IBlockDevice device)
        {
            _device = device;
            _blockSize = device.BlockSize;
            _blocks = device.TotalBlocks;
            _root = RootBlockOf(_blocks, _reserved);
            ForgetBitmap();
            _changed.Clear();
        }

        // ===================================================================
        // FINDING ENTRIES
        // ===================================================================

        private static string[] Split(string? path) => (path ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries);

        // The entry block a path stands for; 0 when there is none. A hard link on the way is followed, the last part
        // is not, so that a link itself can be renamed or deleted.
        private uint Find(string[] parts, int count, List<uint>? above = null)
        {
            EnsureMounted();
            uint block = _root;
            for (int i = 0; i < count; i++)
            {
                block = Enter(block, above);
                if (!IsDirectory(KindOf(ReadHeader(block))))
                {
                    return 0;
                }

                block = FindIn(block, parts[i]);
                if (block == 0)
                {
                    return 0;
                }
            }

            return block;
        }

        private uint Find(string path)
        {
            string[] parts = Split(path);
            return Find(parts, parts.Length);
        }

        // The directory a new entry goes in.
        private uint FindParent(string path, out string name)
        {
            string[] parts = Split(path);
            if (parts.Length == 0)
            {
                throw new IOException("The disk itself is not a file");
            }

            name = parts[^1];
            uint parent = Find(parts, parts.Length - 1);
            parent = parent == 0 ? 0 : FollowLink(parent);
            if (parent == 0 || !IsDirectory(KindOf(ReadHeader(parent))))
            {
                throw new DirectoryNotFoundException("There is no such directory: " + path);
            }

            return parent;
        }

        // The file or directory a hard link stands for, and any other entry itself. A link always points to the real
        // entry, never to another link (ADF FAQ 4.6).
        private uint FollowLink(uint block)
        {
            byte[] entry = ReadHeader(block);
            int kind = KindOf(entry);
            if (kind != FileLinkKind && kind != DirectoryLinkKind)
            {
                return block;
            }

            uint target = Get(entry, LinkTargetAt);
            int targetKind = KindOf(ReadHeader(target));
            if (targetKind != (kind == FileLinkKind ? FileKind : DirectoryKind) && !(kind == DirectoryLinkKind && targetKind == RootKind))
            {
                throw new InvalidDataException($"The hard link {NameOf(entry)} in block {block} points to block {target}, which is not what it links to");
            }

            return target;
        }

        private static bool IsDirectory(int kind) => kind == RootKind || kind == DirectoryKind;

        private static int KindOf(byte[] entry) => (int)Get(entry, SecondTypeAt);

        // The blocks of all entries of a directory, for what must not miss one: counting the used blocks, deleting the directory. It
        // stops at a bad block. ReadFolder goes on.
        private List<uint> EntriesOf(uint directory)
        {
            byte[] table = ReadHeader(directory);
            List<uint> entries = new List<uint>();
            for (int i = 0; i < TableSize; i++)
            {
                uint block = Get(table, TableAt + 4 * i);
                while (block != 0)
                {
                    StopLoop((uint)entries.Count);
                    entries.Add(block);
                    block = Get(ReadHeader(block, checkSum: false), HashChainAt);
                }
            }

            return entries;
        }

        private void StopLoop(uint steps)
        {
            if (steps > _blocks)
            {
                throw new InvalidDataException("The disk is damaged: a chain of blocks runs in a circle");
            }
        }

        // ===================================================================
        // LISTING AND READING
        // ===================================================================

        /// <inheritdoc/>
        public FileMetadata? GetMetadata(string path)
        {
            string[] parts = Split(path);
            uint block = Find(parts, parts.Length);
            if (block == 0)
            {
                return null;
            }

            byte[] entry = ReadHeader(block, checkSum: false);
            string pathName = parts.Length == 0 ? string.Empty : SameName(NameOf(entry), parts[^1]) ? NameOf(entry) : parts[^1];
            return Describe(block, entry, "/" + string.Join('/', parts, 0, Math.Max(parts.Length - 1, 0)), pathName);
        }

        // pathName is the name as it is in the path, which can have a number after it.
        private FileMetadata Describe(uint block, byte[] entry, string folder, string pathName)
        {
            int kind = KindOf(entry);
            string name = kind == RootKind ? string.Empty : NameOf(entry);
            FileMetadata metadata = new FileMetadata
            {
                Name = name,
                Path = _path + (folder == "/" ? "/" + pathName : folder + "/" + pathName),
                IsDirectory = IsDirectory(kind) || (kind == DirectoryLinkKind && !LinksToItsOwnParent(entry)),
                ModifiedTime = GetDate(entry, DateAt(entry)),
                UrnIdentifier = UrnIdentifier.Encode(name),
            };
            if (kind == RootKind)
            {
                return metadata;
            }

            switch (kind)
            {
                case FileKind:
                    metadata.Size = Get(entry, FileSizeAt);
                    break;
                case FileLinkKind:
                    metadata.Size = Get(ReadHeader(FollowLink(block), checkSum: false), FileSizeAt);
                    metadata.FileType = "HARD LINK";
                    break;
                case DirectoryLinkKind:
                    metadata.FileType = "HARD LINK";
                    break;
                case SoftLinkKind:
                    metadata.FileType = "SOFT LINK";
                    metadata.SetProperty("LinkTarget", SoftLinkPath(entry));
                    break;
            }

            uint protection = Get(entry, ProtectionAt);
            metadata.Attributes = ProtectionText(protection);
            metadata.SetProperty("Protection", protection);
            metadata.SetProperty("Owner", Get(entry, OwnerAt));
            metadata.SetProperty("Comment", CommentOf(entry));
            return metadata;
        }

        // A link to a directory it is itself inside of would give a program that walks the tree an endless one, so it
        // is not shown as a directory.
        private bool LinksToItsOwnParent(byte[] link)
        {
            uint target = Get(link, LinkTargetAt);
            uint block = Get(link, ParentAt);
            for (uint steps = 0; block != 0; steps++)
            {
                if (block == target)
                {
                    return true;
                }

                StopLoop(steps);
                block = Get(ReadHeader(block, checkSum: false), ParentAt);
            }

            return false;
        }

        // The eight letters the List command shows. Bits 0 to 3 are set when the action is NOT allowed.
        private static string ProtectionText(uint protection)
        {
            const string Letters = "hsparwed";
            char[] text = new char[Letters.Length];
            for (int i = 0; i < text.Length; i++)
            {
                bool set = (protection & (0x80u >> i)) != 0;
                text[i] = set != (i >= 4) ? Letters[i] : '-';
            }

            return new string(text);
        }

        private string SoftLinkPath(byte[] entry)
        {
            int length = 0;
            int room = TableSize * 4;
            while (length < room && entry[TableAt + length] != 0)
            {
                length++;
            }

            return Latin1.GetString(entry, TableAt, length);
        }

        /// <inheritdoc/>
        /// <remarks>
        /// Blocks that belong to another file are given too; <see cref="GetFileDamage"/> tells that they are there.
        /// </remarks>
        /// <exception cref="FileNotFoundException">
        /// There is no such file.
        /// </exception>
        /// <exception cref="IOException">
        /// The path is a directory or a soft link.
        /// </exception>
        /// <exception cref="InvalidDataException">
        /// A block of the file is damaged.
        /// </exception>
        public byte[] ReadFile(string path) => ReadFile(path, out _);

        /// <inheritdoc/>
        /// <remarks>
        /// Only the Old File System notes in a data block which file it belongs to and which number it has in that file. On a disk with
        /// the Fast File System nothing is found.
        /// </remarks>
        public string GetFileDamage(string path)
        {
            if (IsFast)
            {
                RealFile(FindFile(path), path);
                return string.Empty;
            }

            ReadFile(path, out string damage);
            return damage;
        }

        private byte[] ReadFile(string path, out string damage)
        {
            uint block = RealFile(FindFile(path), path);
            byte[] header = ReadHeader(block);
            uint size = Get(header, FileSizeAt);
            if (size > (ulong)_blocks * (uint)DataPerBlock)
            {
                throw new InvalidDataException($"The size of the file {path} is {size} bytes, more than the disk holds");
            }

            byte[] data = new byte[size];
            List<uint> blocks = DataBlocksOf(block, null);
            if (blocks.Count != BlocksFor(size))
            {
                throw new InvalidDataException($"The file {path} has {blocks.Count} data blocks, and its size needs {BlocksFor(size)}");
            }

            int done = 0;
            int foreign = 0;
            int misplaced = 0;
            for (int i = 0; i < blocks.Count; i++)
            {
                byte[] content = ReadBlock(blocks[i]);
                if (!IsFast && (Get(content, TypeAt) != DataType || Sum(content) != 0))
                {
                    throw new InvalidDataException($"Data block {blocks[i]} of the file {path} is damaged");
                }

                if (!IsFast && Get(content, OwnKeyAt) != block)
                {
                    foreign++;
                }
                else if (!IsFast && Get(content, CountAt) != i + 1)
                {
                    misplaced++; // in a data block this place has its number in the file, from 1
                }

                int count = Math.Min(DataPerBlock, data.Length - done);
                content.AsSpan(_blockSize - DataPerBlock, count).CopyTo(data.AsSpan(done));
                done += count;
            }

            damage = foreign == 0 && misplaced == 0 ? string.Empty
                : foreign == 0 ? $"{misplaced} of its {blocks.Count} blocks are not in their place"
                : misplaced == 0 ? $"{foreign} of its {blocks.Count} blocks belong to another file"
                : $"{foreign} of its {blocks.Count} blocks belong to another file, and {misplaced} are not in their place";
            return data;
        }

        private int BlocksFor(long size) => (int)((size + DataPerBlock - 1) / DataPerBlock);

        private uint FindFile(string path)
        {
            uint block = Find(path);
            return block != 0 ? block : throw new FileNotFoundException("There is no such file: " + path);
        }

        private uint RealFile(uint block, string path)
        {
            byte[] entry = ReadHeader(block);
            if (KindOf(entry) == SoftLinkKind)
            {
                throw new IOException($"{path} is a soft link to {SoftLinkPath(entry)}; open that file");
            }

            block = FollowLink(block);
            return KindOf(ReadHeader(block)) == FileKind ? block : throw new IOException(path + " is a directory");
        }

        // The data blocks of a file in order. The pointers are stored from the end of the table towards the start.
        // The blocks that hold the pointers past the header are added to pointerBlocks when it is given.
        private List<uint> DataBlocksOf(uint file, List<uint>? pointerBlocks)
        {
            List<uint> blocks = new List<uint>();
            byte[] table = ReadHeader(file);
            long needed = BlocksFor(Get(table, FileSizeAt));
            for (uint steps = 0; ; steps++)
            {
                uint count = Get(table, CountAt);
                if (count > TableSize && needed > blocks.Count)
                {
                    // Some disks have the number of blocks of the whole file here, where that of this table belongs. The size of the
                    // file says how many of the places are used.
                    count = (uint)Math.Min(TableSize, needed - blocks.Count);
                }

                if (count > TableSize)
                {
                    throw new InvalidDataException($"The file in block {file} has a pointer block with {count} pointers");
                }

                for (int i = 0; i < count; i++)
                {
                    uint data = Get(table, PointerAt(i));
                    if (data < _reserved || data >= _blocks)
                    {
                        throw new InvalidDataException($"The file in block {file} points to block {data} for its data, which cannot be");
                    }

                    blocks.Add(data);
                }

                uint next = Get(table, ExtensionAt);
                if (next == 0)
                {
                    return blocks;
                }

                StopLoop(steps);
                table = ReadBlock(next);
                if (Get(table, TypeAt) != ListType || Sum(table) != 0)
                {
                    throw new InvalidDataException($"Pointer block {next} of the file in block {file} is damaged");
                }

                pointerBlocks?.Add(next);
            }
        }

        private int PointerAt(int index) => TableAt + 4 * (TableSize - 1 - index);

        private void EnsureMounted()
        {
            if (_device == null)
            {
                throw new InvalidOperationException("Disk image not mounted");
            }
        }
    }
}
