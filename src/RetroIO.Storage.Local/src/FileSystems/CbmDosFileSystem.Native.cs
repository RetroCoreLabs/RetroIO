//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using RetroIO.Storage.Core;
using RetroIO.Storage.Local.BlockDevices;

namespace RetroIO.Storage.Local.FileSystems
{
    /// <summary>
    /// The native partitions of a CMD hard disk: up to 255 tracks of 256 sectors, with real folders.
    /// </summary>
    /// <remarks>
    /// Files are chains of blocks as on a Commodore disk; the header, the BAM and the folders differ.
    /// <para><b>Track 1</b></para>
    ///  - sector 1: header of the root folder; sectors 2 to 33: BAM;
    ///  - from sector 34: the root folder. Sectors below 64 are kept for it and not counted as free.
    /// <para><b>BAM</b></para>
    /// 32 bytes for each track, one bit for each sector, set when free. The highest bit is the lowest sector,
    /// the other way round from a 1581. There are no counts. Byte 8 of the first sector is the last track.
    /// <para><b>Folder</b></para>
    /// A directory entry of type 6 leads to a header block, and that to the first directory block. In the header:
    ///  - 0-1: the first directory block; 2: 48h; 4-19: the name; 22-23: the disk id;
    ///  - 32-33: this header itself; 34-35: the header of the folder around it;
    ///  - 36-38: the block of its directory entry, and the place of the type byte in that block.
    ///
    /// The entry counts the header and the directory blocks of the folder. The two blocks a new folder starts with
    /// are next to each other on one track.
    /// <para><b>Where this was read</b></para>
    /// CMD HD user's manual, chapter 4 and figures C14 to C17; P. Schepers, D2M-DNP.TXT, with dumps of a real
    /// disk. They differ on bytes 32-33: the manual says the root header, the real disk has the folder's own, and
    /// c1541 of VICE 3.9 writes the same as the real disk. The sectors below 64: the first file on a disk
    /// written by HD DOS 1.92 is at 1/64, and c1541 reports 192 free blocks on an empty one-track partition.
    /// </remarks>
    public partial class CbmDosFileSystem
    {
        private const int SectorsPerTrackNative = 256;
        private const int NativeDirectoryType = 6;
        private const int BamBytesPerTrack = 32;
        private const byte NativeFormat = 0x48; // 'H'
        private const int FirstRootBlock = 34;  // on track 1, so also the block number in the partition
        private const int FirstDataBlock = 64;
        private const int EntryDateOffset = 23; // in the directory entry, from the type byte

        private readonly bool _dated;   // HD DOS stamps the entries of all its partitions
        private byte _nativeHeaderTrack = 1;
        private byte _nativeHeaderSector = 1;
        private byte _nativeFirstSector;

        // The native layout: such a partition, or a folder in it. A 1581 partition can start at track 1 too.
        internal bool IsNative => _bamTrack == 1 && !IsD81;

        // A partition of a CMD hard disk. The directory track says its layout: 1 native, 18 or 40 as the disk
        // it stands for.
        internal CbmDosFileSystem(IBlockDevice disk, int directoryTrack, string path)
            : this(directoryTrack, directoryTrack)
        {
            _path = path;
            _dated = true;
            Initialize(disk);
        }

        // A folder in the native partition that parent reads.
        private CbmDosFileSystem(CbmDosFileSystem parent, byte headerTrack, byte headerSector, string path)
            : this(1, 1)
        {
            _path = path;
            _dated = true;
            _nativeHeaderTrack = headerTrack;
            _nativeHeaderSector = headerSector;
            Initialize(parent._disk!);
        }

        private bool IsNativeRoot => _nativeHeaderTrack == 1 && _nativeHeaderSector == 1;

        private CbmDosFileSystem EnterNative(CbmDirectoryEntry entry)
        {
            return new CbmDosFileSystem(this, entry.StartTrack, entry.StartSector, _path + "/" + entry.FileName);
        }

        private void ParseHeaderNative()
        {
            byte[] block = new byte[_disk!.BlockSize];
            _disk.ReadBlock(BlockAddress.FromTrackSector(1, 2), block);
            _lastTrack = Math.Min(block[8], _disk.GetBlockDeviceInfo().TrackCount);
            ReadLinkedBlock(_nativeHeaderTrack, _nativeHeaderSector, block);
            if (block[2] != NativeFormat)
            {
                throw new InvalidDataException($"Track {_nativeHeaderTrack} sector {_nativeHeaderSector} is not the header of a native folder. The disk is damaged.");
            }

            _directoryTrack = block[0];
            _nativeFirstSector = block[1];
            _volumeLabel = PetsciiToAscii(block, 4, 16);
        }

        // ===================================================================
        // FOLDERS
        // ===================================================================

        /// <summary>
        /// Makes an empty folder. Only a native partition of a CMD hard disk can hold one.
        /// </summary>
        /// <param name="path">
        /// Path of the new folder; the folder around it must be there.
        /// </param>
        /// <exception cref="NotSupportedException">
        /// Thrown for any other Commodore disk. A 1581 partition cannot be made here.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when the disk is read-only, the name is in use, or no two free blocks are next to each other.
        /// </exception>
        public void CreateDirectory(string path)
        {
            EnsureInitialized();
            path = (path ?? string.Empty).TrimEnd('/');
            if (EnterDirectory(path, out CbmDosFileSystem? inside, out string rest))
            {
                inside.CreateDirectory(rest);
                return;
            }

            EnsureNativeWrite();
            string name = NewFileName(path);
            if (FindEntry(name) != null)
            {
                throw new IOException($"The name is in use: {name}");
            }

            byte[][] bamBefore = ReadBam();
            byte track;
            byte sector;
            try
            {
                if (!AllocateNative(FirstDataBlock, 2, out track, out sector))
                {
                    throw new IOException("Disk full: no two free blocks next to each other for a new folder");
                }

                EnsureFreeDirSlot();
            }
            catch
            {
                WriteBam(bamBefore);
                _disk!.Flush();
                throw;
            }

            byte[] place = new byte[_disk!.BlockSize];
            FindFreeDirSlot(place, out byte entryTrack, out byte entrySector, out int slot);

            byte[] bam = new byte[_disk.BlockSize];
            _disk.ReadBlock(BlockAddress.FromTrackSector(1, 2), bam);
            byte[] header = NativeHeader(track, (byte)(sector + 1), name, bam[4], bam[5], track, sector);
            header[34] = _nativeHeaderTrack;
            header[35] = _nativeHeaderSector;
            header[36] = entryTrack;
            header[37] = entrySector;
            header[38] = (byte)(slot * DirectoryEntrySizeValue + 2);
            _disk.WriteBlock(BlockAddress.FromTrackSector(track, sector), header);

            byte[] empty = new byte[_disk.BlockSize];
            empty[1] = 0xFF;
            _disk.WriteBlock(BlockAddress.FromTrackSector(track, (byte)(sector + 1)), empty);

            byte[] entry = ProgramEntry(name, track, sector, 2);
            entry[0] = 0x80 | NativeDirectoryType;
            StampDate(entry);
            WriteDirectoryEntry(entry);
            _disk.Flush();
        }

        // The header of a folder: where its first block is, its name, the disk id, and its own place.
        private byte[] NativeHeader(byte firstTrack, byte firstSector, string name, byte id0, byte id1, byte track, byte sector)
        {
            byte[] header = new byte[_disk!.BlockSize];
            header[0] = firstTrack;
            header[1] = firstSector;
            header[2] = NativeFormat;
            WriteDiskName(header, 4, name);
            byte[] tail = { 0xA0, 0xA0, id0, id1, 0xA0, (byte)'1', NativeFormat, 0xA0, 0xA0 };
            tail.CopyTo(header, 20);
            header[32] = track;
            header[33] = sector;
            return header;
        }

        /// <summary>
        /// Formats a partition of a CMD hard disk, also one that has no file system yet.
        /// </summary>
        /// <param name="device">
        /// The blocks of the partition.
        /// </param>
        /// <param name="directoryTrack">
        /// Its layout: 1 native, 18 or 40 as the disk it stands for.
        /// </param>
        /// <param name="name">
        /// The name.
        /// </param>
        /// <param name="id">
        /// The two characters of the id.
        /// </param>
        internal static void FormatDevice(IBlockDevice device, int directoryTrack, string name, string id)
        {
            new CbmDosFileSystem(directoryTrack, directoryTrack) { _disk = device }.Format(name, id);
        }

        // An empty native partition. HD-TOOLS and c1541 of VICE 3.9 write the same bytes: the BAM always covers 255 tracks, and
        // byte 8 says how many there are. The other blocks are left as they are.
        private void FormatNative(string diskName, string diskId)
        {
            byte id0 = diskId.Length > 0 ? AsciiToPetscii(diskId[0]) : (byte)0xA0;
            byte id1 = diskId.Length > 1 ? AsciiToPetscii(diskId[1]) : (byte)0xA0;
            for (int sector = 2; sector < FirstRootBlock; sector++)
            {
                byte[] bam = new byte[_disk!.BlockSize];
                Array.Fill(bam, (byte)0xFF);
                if (sector == 2)
                {
                    // Sectors 0 to 34 are used: 0 and 1, the BAM, and the first block of the root folder.
                    Array.Clear(bam, 0, BamBytesPerTrack + 5);
                    byte[] start = { 0, 0, NativeFormat, 0xFF ^ NativeFormat, id0, id1, 0xC0, 0, (byte)Math.Min((int)_disk.GetBlockDeviceInfo().TrackCount, 255) };
                    start.CopyTo(bam, 0);
                    bam[BamBytesPerTrack + 4] = 0x1F;
                }

                _disk.WriteBlock(BlockAddress.FromTrackSector(1, (byte)sector), bam);
            }

            byte[] root = new byte[_disk!.BlockSize];
            root[1] = 0xFF;
            _disk.WriteBlock(BlockAddress.FromTrackSector(1, FirstRootBlock), root);
            _disk.WriteBlock(BlockAddress.FromTrackSector(1, 1), NativeHeader(1, FirstRootBlock, diskName, id0, id1, 1, 1));
        }

        /// <summary>
        /// Deletes an empty folder of a native partition and frees its blocks.
        /// </summary>
        /// <param name="path">
        /// Path of the folder.
        /// </param>
        /// <exception cref="NotSupportedException">
        /// Thrown for any other Commodore disk.
        /// </exception>
        /// <exception cref="DirectoryNotFoundException">
        /// Thrown when there is no such folder.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when the disk is read-only or the folder is not empty.
        /// </exception>
        public void DeleteDirectory(string path)
        {
            EnsureInitialized();
            path = (path ?? string.Empty).TrimEnd('/');
            if (EnterDirectory(path, out CbmDosFileSystem? inside, out string rest))
            {
                inside.DeleteDirectory(rest);
                return;
            }

            EnsureNativeWrite();
            CbmDirectoryEntry? entry = FindEntry(path.TrimStart('/'));
            if (entry == null || entry.FileType != "DIR")
            {
                throw new DirectoryNotFoundException($"There is no such folder on this disk: {path}");
            }

            // A file that was never closed is not listed, but it holds blocks.
            List<SlotPlace> slots = EnterNative(entry).ReadSlots();
            for (int i = 0; i < slots.Count; i++)
            {
                if (slots[i].Body[0] != 0)
                {
                    throw new IOException($"The folder {entry.FileName} is not empty");
                }
            }

            FreeChain(entry.StartTrack, entry.StartSector); // the header links to the directory blocks
            ScratchEntry(entry.FileName);
            _disk!.Flush();
        }

        private void EnsureNativeWrite()
        {
            if (!IsNative)
            {
                throw new NotSupportedException("Folders can be made and deleted only in a native partition of a CMD hard disk");
            }

            if (_disk!.IsReadOnly)
            {
                throw new IOException("Filesystem is mounted read-only");
            }
        }

        // The name for a new entry. HD DOS separates folders with a slash, so a slash left over here means
        // that the folder before it is not there.
        private string NewFileName(string path)
        {
            string name = NormalizeFileName(path);
            if (IsNative && name.Contains('/'))
            {
                throw new DirectoryNotFoundException($"There is no such folder on this disk: {path}");
            }

            return name;
        }

        // After this folder got one more directory block: counts it in the folder's entry. The root folder
        // has no entry.
        private void CountDirectoryBlock()
        {
            if (!IsNative || IsNativeRoot)
            {
                return;
            }

            byte[] block = new byte[_disk!.BlockSize];
            ReadLinkedBlock(_nativeHeaderTrack, _nativeHeaderSector, block);
            byte track = block[36];
            byte sector = block[37];
            int at = block[38];
            ReadLinkedBlock(track, sector, block);

            // Looked at first, because a wrong pointer here must not change another file's entry.
            if (at % DirectoryEntrySizeValue != 2 || (block[at] & 0x07) != NativeDirectoryType
                || block[at + 1] != _nativeHeaderTrack || block[at + 2] != _nativeHeaderSector)
            {
                return;
            }

            int count = (block[at + GeosConvertFile.EntryBlocksOffset] | block[at + GeosConvertFile.EntryBlocksOffset + 1] << 8) + 1;
            block[at + GeosConvertFile.EntryBlocksOffset] = (byte)count;
            block[at + GeosConvertFile.EntryBlocksOffset + 1] = (byte)(count >> 8);
            _disk.WriteBlock(BlockAddress.FromTrackSector(track, sector), block);
        }

        // ===================================================================
        // BAM
        // ===================================================================

        private BlockAddress[] BamSectorsNative()
        {
            BlockAddress[] sectors = new BlockAddress[_lastTrack * BamBytesPerTrack / 256 + 1];
            for (int i = 0; i < sectors.Length; i++)
            {
                sectors[i] = BlockAddress.FromTrackSector(1, (byte)(2 + i));
            }

            return sectors;
        }

        // The BAM sector, byte and bit of a block, counted from the start of the partition.
        private static BlockAddress BamPlaceNative(int block, out int at, out int mask)
        {
            int place = BamBytesPerTrack + (block >> 3); // the first 32 bytes, those of track 0, hold other things
            at = place & 0xFF;
            mask = 0x80 >> (block & 7);
            return BlockAddress.FromTrackSector(1, (byte)(2 + (place >> 8)));
        }

        // Takes the first count free blocks in a row on one track, from block number first on.
        private bool AllocateNative(int first, int count, out byte track, out byte sector)
        {
            byte[][] bam = ReadBam();
            int end = _lastTrack * SectorsPerTrackNative;
            int run = 0;
            for (int block = first; block < end; block++)
            {
                BlockAddress address = BamPlaceNative(block, out int at, out int mask);
                if ((bam[address.Sector - 2][at] & mask) == 0)
                {
                    run = 0;
                    if (bam[address.Sector - 2][at] == 0)
                    {
                        block |= 7; // the other sectors of this byte are in use as well
                    }

                    continue;
                }

                run = block % SectorsPerTrackNative == 0 ? 1 : run + 1;
                if (run == count)
                {
                    int start = block - count + 1;
                    for (int i = start; i <= block; i++)
                    {
                        MarkNative(i, free: false);
                    }

                    track = (byte)(start / SectorsPerTrackNative + 1);
                    sector = (byte)start;
                    return true;
                }
            }

            track = 0;
            sector = 0;
            return false;
        }

        // The root folder grows in the sectors kept for it, and after that anywhere, as other folders do.
        private bool AllocateDirSectorNative(out byte track, out byte sector)
        {
            return AllocateNative(IsNativeRoot ? FirstRootBlock : FirstDataBlock, 1, out track, out sector);
        }

        private void FreeSectorNative(byte track, byte sector)
        {
            MarkNative((track - 1) * SectorsPerTrackNative + sector, free: true);
        }

        private void MarkNative(int block, bool free)
        {
            byte[] bam = new byte[_disk!.BlockSize];
            BlockAddress address = BamPlaceNative(block, out int at, out int mask);
            _disk.ReadBlock(address, bam);
            bam[at] = (byte)(free ? bam[at] | mask : bam[at] & ~mask);
            _disk.WriteBlock(address, bam);
        }

        private int GetBlocksFreeNative()
        {
            byte[][] bam = ReadBam();
            int free = 0;
            for (int block = FirstDataBlock; block < _lastTrack * SectorsPerTrackNative; block += 8)
            {
                BlockAddress address = BamPlaceNative(block, out int at, out _);
                free += BitOperations.PopCount(bam[address.Sector - 2][at]);
            }

            return free;
        }

        // ===================================================================
        // DATES - five bytes in the directory entry: year without the century, month, day, hour, minute
        // ===================================================================

        private void StampDate(Span<byte> entry)
        {
            if (_dated)
            {
                DateTime now = DateTime.Now;
                entry[EntryDateOffset] = (byte)(now.Year % 100);
                entry[EntryDateOffset + 1] = (byte)now.Month;
                entry[EntryDateOffset + 2] = (byte)now.Day;
                entry[EntryDateOffset + 3] = (byte)now.Hour;
                entry[EntryDateOffset + 4] = (byte)now.Minute;
            }
        }

        // An entry without a date has five zero bytes. The century is not stored; there was no CMD HD before 1980.
        private void SetDate(FileMetadata metadata, ReadOnlySpan<byte> entry)
        {
            ReadOnlySpan<byte> date = entry.Slice(EntryDateOffset, 5);
            int year = date[0] + (date[0] < 80 ? 2000 : 1900);
            if (_dated && date[0] < 100 && date[1] is >= 1 and <= 12 && date[2] >= 1 && date[2] <= DateTime.DaysInMonth(year, date[1]) && date[3] < 24 && date[4] < 60)
            {
                metadata.ModifiedTime = new DateTime(year, date[1], date[2], date[3], date[4], 0);
            }
        }

        // The name of a file type; type 6 means something only in a native partition.
        private string TypeName(byte type) => IsNative && type == NativeDirectoryType ? "DIR" : GetFileTypeString(type);
    }
}
