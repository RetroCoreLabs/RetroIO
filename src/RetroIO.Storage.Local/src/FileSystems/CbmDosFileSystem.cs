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
using RetroIO.Storage.Core;
using RetroIO.Storage.Local.BlockDevices;

namespace RetroIO.Storage.Local.FileSystems
{
    /// <summary>
    /// CBM DOS filesystem format (versions 2.x, 3.0, and 10.0).
    /// Works with D64 (CBM DOS 2.6), D71 (CBM DOS 3.0), and D81 (CBM DOS 10.0), and with the native
    /// partitions of a CMD hard disk.
    /// Operates on block devices using Track/Sector addressing.
    /// </summary>
    public partial class CbmDosFileSystem : IBlockFileSystem
    {
        private IBlockDevice? _disk;
        private string _volumeLabel = string.Empty;
        private int _directoryTrack;
        private readonly int _bamTrack;
        private readonly int _firstTrack; // 1581 and native layout: the tracks that hold files, all or those of a 1581 partition
        private int _lastTrack;
        private bool _isD71;   // double-sided 1571 (set from the BAM's double-sided flag)

        private const int DirectoryEntrySizeValue = 32;
        // A directory sector holds EIGHT 32-byte entries (256 / 32 = 8). The sector's first two
        // bytes are entry 0's track/sector-link field, which also serves as the pointer to the next
        // directory sector. Earlier code used 7 here and silently dropped the 8th entry of every
        // directory sector. Confirmed against VICE (vdrive-dir.c) and MAME (fs_cbmdos.cpp).
        private const int EntriesPerDirectorySectorValue = 8;

        /// <summary>
        /// Gets the file system type identifier: <c>CBM-DOS</c>.
        /// </summary>
        public string FileSystemType => "CBM-DOS";
        /// <summary>
        /// Gets the disk name read from the header sector, or an empty string before initialization.
        /// </summary>
        public string VolumeLabel => _volumeLabel;
        /// <summary>
        /// Gets an empty string, because CBM DOS keeps the file type apart from the file name.
        /// </summary>
        public string ExtensionSeparator => "";  // CBM DOS uses FileType as separate metadata, not part of filename

        /// <summary>
        /// Creates a CBM DOS filesystem with specified directory and BAM locations.
        /// </summary>
        /// <param name="directoryTrack">
        /// Track containing directory (18 for D64/D71, 40 for D81)
        /// </param>
        /// <param name="bamTrack">
        /// Track containing BAM (18 for D64/D71, 40 for D81)
        /// </param>
        public CbmDosFileSystem(int directoryTrack = 18, int bamTrack = 18)
        {
            _directoryTrack = directoryTrack;
            _bamTrack = bamTrack;
            IsD81 = bamTrack == 40;
            _firstTrack = 1;
            _lastTrack = 80; // used for a 1581 layout only
        }

        /// <summary>
        /// Attaches the file system to a block device and reads the disk header.
        /// </summary>
        /// <param name="device">
        /// Block device holding the disk image, addressed by track and sector.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="device"/> is <c>null</c>.
        /// </exception>
        public void Initialize(IBlockDevice device)
        {
            if (device == null)
            {
                throw new ArgumentNullException(nameof(device));
            }

            _disk = device;
            ParseHeader();
        }

        /// <summary>
        /// Checks whether the device looks like a CBM DOS disk with the directory track this instance expects.
        /// </summary>
        /// <remarks>
        /// Reads sector 0 of the BAM track and checks that its link points to the expected directory track
        /// and to a sector from 1 to 3. The device is not changed. Any exception while reading gives <c>false</c>.
        /// </remarks>
        /// <param name="device">
        /// Block device to inspect.
        /// </param>
        /// <returns>
        /// <c>true</c> when the BAM sector link matches; otherwise <c>false</c>.
        /// </returns>
        public bool CanHandle(IBlockDevice device)
        {
            try
            {
                // Check for CBM DOS signature in BAM sector
                Span<byte> bam = stackalloc byte[device.BlockSize];
                device.ReadBlock(BlockAddress.FromTrackSector((byte)_bamTrack, 0), bam);

                // CBM DOS BAM sector has:
                // - Byte 0: Track of first directory sector (should be 18 for D64/D71, 40 for D81)
                // - Byte 1: Sector of first directory sector (should be 1-3)
                // - Byte 2: DOS version ('A' = 0x41 for CBM DOS)

                byte dirTrack = bam[0];
                byte dirSector = bam[1];
                byte dosVersion = bam[2];

                // Simple heuristic: directory track should match expected value
                // and sector should be reasonable (1-3 typically)
                return dirTrack == _directoryTrack && dirSector >= 1 && dirSector <= 3;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Lists the closed files in the disk directory, following the chain of directory sectors.
        /// </summary>
        /// <remarks>
        /// Scratched, unclosed and empty entries are skipped.
        /// </remarks>
        /// <param name="path">
        /// <c>null</c>, empty or <c>/</c> for the disk directory; on a 1581 disk also a partition that is
        /// formatted as a sub-directory, such as <c>/PART</c>. A 1541 or 1571 disk has one flat directory.
        /// </param>
        /// <returns>
        /// The directory entries in disk order.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the file system is not initialized.
        /// </exception>
        /// <exception cref="DirectoryNotFoundException">
        /// Thrown when <paramref name="path"/> is no directory on the disk.
        /// </exception>
        public DirectoryEntry[] ListDirectory(string path)
        {
            EnsureInitialized();

            // A listing of the root for any path that is no partition would be a wrong answer.
            if (!string.IsNullOrEmpty(path) && path != "/")
            {
                if (EnterDirectory(path.TrimEnd('/') + "/", out CbmDosFileSystem? inside, out string rest))
                {
                    return inside.ListDirectory(rest);
                }

                throw new DirectoryNotFoundException($"There is no such directory on this disk: {path}");
            }

            List<DirectoryEntry> entries = new List<DirectoryEntry>();

            // Directory starts at:
            // - D64/D71: Track 18, Sector 1
            // - D81: Track 40, Sector 3 (sectors 0-2 are BAM)
            byte track = (byte)_directoryTrack;
            byte sector = FirstDirSector;

            byte[] sectorData = new byte[_disk!.BlockSize];

            while (track != 0)
            {
                ReadLinkedBlock(track, sector, sectorData);

                for (int i = 0; i < EntriesPerDirectorySectorValue; i++)
                {
                    int offset = 2 + (i * DirectoryEntrySizeValue);
                    byte typeFlags = sectorData[offset];

                    // Check if entry is valid (bit 7 SET = closed/valid, bit 7 CLEAR = scratched/unclosed/empty)
                    if ((typeFlags & 0x80) == 0)
                    {
                        continue; // Skip unclosed, scratched, or empty entries
                    }

                    DirectoryEntry entry = ParseDirectoryEntry(sectorData, offset, entries.Count);
                    entries.Add(entry);
                }

                // Get next directory sector
                track = sectorData[0];
                sector = sectorData[1];
            }

            return entries.ToArray();
        }

        /// <summary>
        /// Reads a whole file by following its chain of data sectors. A GEOS file is given as a .CVT file.
        /// </summary>
        /// <remarks>
        /// The chain of a GEOS file is only a part of it, so all its parts are put in the one-file form of
        /// the GEOS program CONVERT. <see cref="WriteFile"/> makes the same GEOS file from it again.
        /// </remarks>
        /// <param name="path">
        /// File name, with or without a leading <c>/</c>.
        /// </param>
        /// <returns>
        /// The file contents.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the file system is not initialized.
        /// </exception>
        /// <exception cref="FileNotFoundException">
        /// Thrown when no directory entry has the name in <paramref name="path"/>.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when the entry is a 1581 partition.
        /// </exception>
        public byte[] ReadFile(string path)
        {
            EnsureInitialized();
            if (EnterDirectory(path, out CbmDosFileSystem? inside, out string rest))
            {
                return inside.ReadFile(rest);
            }

            if (path.StartsWith("/"))
            {
                path = path.Substring(1);
            }

            CbmDirectoryEntry? entry = FindEntry(path);
            if (entry == null)
            {
                throw new FileNotFoundException($"File not found: {path}");
            }

            RefuseDirectory(entry);
            if (IsGeos(entry))
            {
                return ReadGeosFile(entry).ToBytes();
            }

            return ReadFileData(entry.StartTrack, entry.StartSector);
        }

        // ==============================================================
        // Write support (Phase 2). Currently implements the D64 (1541)
        // layout: BAM at track 18/0, 35 tracks, single side. D71/D81 write
        // builds on this and is added in later phases.
        // ==============================================================

        /// <summary>
        /// Writes a file as a PRG file, or as a GEOS file when the bytes are a .CVT file, replacing a file
        /// with the same name, and flushes the device.
        /// </summary>
        /// <remarks>
        /// The name is trimmed and upper-cased. Every file takes at least one block of 254 data bytes.
        /// Room for the blocks and for the directory entry is made sure of before the old file is touched. When
        /// the disk or the directory is full, the old file is kept and no blocks are lost.
        /// </remarks>
        /// <param name="path">
        /// File name, with or without a leading <c>/</c>; at most 16 characters.
        /// </param>
        /// <param name="data">
        /// The file contents.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="data"/> is <c>null</c>.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// Thrown when the name is empty, longer than 16 characters or holds a character CBM DOS does not allow.
        /// </exception>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the file system is not initialized.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when the device is read-only, the disk or the directory is full, or the name is that of a 1581 partition.
        /// </exception>
        public void WriteFile(string path, byte[] data)
        {
            StoreFile(path, data, unpackGeos: true);
        }

        // With unpackGeos false, a .CVT file is stored as the plain bytes it is. A record length other than
        // 0 makes a REL file.
        internal void StoreFile(string path, byte[] data, bool unpackGeos, byte recordLength = 0)
        {
            EnsureInitialized();
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }
            if (_disk!.IsReadOnly)
            {
                throw new IOException("Filesystem is mounted read-only");
            }
            EnsureWritableFormat();
            if (EnterDirectory(path, out CbmDosFileSystem? inside, out string rest))
            {
                inside.StoreFile(rest, data, unpackGeos, recordLength);
                return;
            }

            string name = NewFileName(path);

            // A file with this name is replaced, as CBM "save-and-replace" does.
            CbmDirectoryEntry? old = FindEntry(name);
            if (old != null)
            {
                RefuseDirectory(old);
            }

            GeosConvertFile? geos = null;
            byte[] geosName = Array.Empty<byte>();
            if (unpackGeos && GeosConvertFile.TryParse(data, out geos))
            {
                geosName = GeosNameField(geos, path);
            }

            BlockChain plain = geos == null ? BlockChain.FromBytes(data) : default;
            int blockCount = geos?.TotalBlocks ?? plain.Blocks;
            if (recordLength != 0)
            {
                blockCount += SideSectorCount(plain.Blocks);
            }

            // Until the new file is sure to fit, only the BAM is changed. When something fails, putting
            // the BAM back as it was leaves the disk with the old file and the same free blocks.
            byte[][] bamBefore = ReadBam();
            byte[] chainTracks = new byte[blockCount];
            byte[] chainSectors = new byte[blockCount];
            try
            {
                if (old != null)
                {
                    FreeFile(old); // its blocks count as room for the new file
                }

                for (int i = 0; i < blockCount; i++)
                {
                    if (!AllocateSector(out chainTracks[i], out chainSectors[i]))
                    {
                        throw new IOException("Disk full: not enough free blocks");
                    }
                }

                if (old == null)
                {
                    EnsureFreeDirSlot();
                }
            }
            catch
            {
                WriteBam(bamBefore);
                _disk!.Flush();
                throw;
            }

            if (old != null)
            {
                ScratchEntry(name); // leaves a free slot, so the new entry always has a place
            }

            byte[] entry;
            if (geos != null)
            {
                entry = WriteGeosBlocks(geos, geosName, chainTracks, chainSectors);
            }
            else
            {
                WriteChain(plain, chainTracks, chainSectors, 0);
                entry = ProgramEntry(name, chainTracks[0], chainSectors[0], blockCount);
                if (recordLength != 0)
                {
                    WriteSideSectors(chainTracks, chainSectors, plain.Blocks, recordLength);
                    entry[0] = 0x80 | RelativeType;
                    entry[EntrySideSectorOffset] = chainTracks[plain.Blocks];
                    entry[EntrySideSectorOffset + 1] = chainSectors[plain.Blocks];
                    entry[EntryRecordLengthOffset] = recordLength;
                }

                StampDate(entry);
            }

            WriteDirectoryEntry(entry);
            _disk!.Flush();
        }

        /// <summary>
        /// Scratches a file: frees its data blocks, marks its directory entry as scratched and flushes the device.
        /// </summary>
        /// <param name="path">
        /// File name, with or without a leading <c>/</c>.
        /// </param>
        /// <exception cref="ArgumentException">
        /// Thrown when the name is empty, longer than 16 characters or holds a character CBM DOS does not allow.
        /// </exception>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the file system is not initialized.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when the device is read-only, or the entry is a 1581 partition.
        /// </exception>
        /// <exception cref="FileNotFoundException">
        /// Thrown when the file does not exist.
        /// </exception>
        public void DeleteFile(string path)
        {
            EnsureInitialized();
            if (_disk!.IsReadOnly)
            {
                throw new IOException("Filesystem is mounted read-only");
            }
            EnsureWritableFormat();
            if (EnterDirectory(path, out CbmDosFileSystem? inside, out string rest))
            {
                inside.DeleteFile(rest);
                return;
            }

            string name = NormalizeFileName(path);
            CbmDirectoryEntry? entry = FindEntry(name);
            if (entry == null)
            {
                throw new FileNotFoundException($"File not found: {name}");
            }

            RefuseDirectory(entry);
            byte[][] bamBefore = ReadBam();
            try
            {
                FreeFile(entry);
            }
            catch
            {
                WriteBam(bamBefore); // a damaged link: the file stays, with all its blocks
                _disk!.Flush();
                throw;
            }

            ScratchEntry(name);
            _disk!.Flush();
        }

        // Marks every block of a file free. The directory entry is not touched.
        private void FreeFile(CbmDirectoryEntry entry)
        {
            if (IsGeos(entry))
            {
                FreeGeosFile(entry);
            }
            else
            {
                FreeChain(entry.StartTrack, entry.StartSector);
                if (IsRelative(entry))
                {
                    FreeChain(entry.Raw[EntrySideSectorOffset], entry.Raw[EntrySideSectorOffset + 1]);
                }
            }
        }

        // Marks the directory entry of a file as scratched (type 0). The file's blocks are not touched.
        private void ScratchEntry(string name)
        {
            if (!LocateDirSlot(name, out byte dirTrack, out byte dirSector, out int slot))
            {
                throw new FileNotFoundException($"File not found: {name}");
            }

            byte[] sec = new byte[_disk!.BlockSize];
            _disk!.ReadBlock(BlockAddress.FromTrackSector(dirTrack, dirSector), sec);
            sec[slot * 32 + 2] = 0x00;
            _disk!.WriteBlock(BlockAddress.FromTrackSector(dirTrack, dirSector), sec);
        }

        // A 1581 partition (type CBM) is a range of blocks, not a chain of linked ones. Following its
        // first two bytes as a link would read, or mark free, blocks that have nothing to do with it.
        private static void RefuseDirectory(CbmDirectoryEntry entry)
        {
            if (entry.FileType == "DIR")
            {
                throw new IOException($"{entry.FileName} is a folder, not a file");
            }

            if (entry.FileType == "CBM")
            {
                throw new IOException($"{entry.FileName} is a 1581 partition, not a file");
            }
        }

        // The sectors that hold the BAM: 18/0 on a 1541, 18/0 and 53/0 on a 1571, 40/1 and 40/2 on a 1581,
        // from 1/2 on in a native partition.
        private BlockAddress[] BamSectors()
        {
            if (IsNative)
            {
                return BamSectorsNative();
            }

            if (IsD81)
            {
                return new[] { BlockAddress.FromTrackSector((byte)_bamTrack, 1), BlockAddress.FromTrackSector((byte)_bamTrack, 2) };
            }

            return _isD71
                ? new[] { BlockAddress.FromTrackSector(18, 0), BlockAddress.FromTrackSector(53, 0) }
                : new[] { BlockAddress.FromTrackSector(18, 0) };
        }

        private byte[][] ReadBam()
        {
            BlockAddress[] sectors = BamSectors();
            byte[][] bam = new byte[sectors.Length][];
            for (int i = 0; i < sectors.Length; i++)
            {
                bam[i] = new byte[_disk!.BlockSize];
                _disk!.ReadBlock(sectors[i], bam[i]);
            }

            return bam;
        }

        private void WriteBam(byte[][] bam)
        {
            BlockAddress[] sectors = BamSectors();
            for (int i = 0; i < sectors.Length; i++)
            {
                _disk!.WriteBlock(sectors[i], bam[i]);
            }
        }

        // The 1581 layout: a whole .d81, or a partition on one.
        private bool IsD81 { get; }

        // First directory sector: 3 in the 1581 layout (sectors 0-2 are header and BAM), 1 on track 18 of a D64/D71.
        // In a native partition the header of each directory says it.
        private byte FirstDirSector => IsNative ? _nativeFirstSector : (byte)(IsD81 ? 3 : 1);

        /// <summary>
        /// Formats the mounted (read-write) device as a blank CBM DOS disk: zeroes all sectors and
        /// writes a fresh BAM, disk header (name + id + "2A" DOS type) and an empty first directory
        /// sector. Currently implements the D64 (35-track 1541) layout.
        /// </summary>
        /// <param name="diskName">
        /// Disk name (max 16 chars, PETSCII-encoded).
        /// </param>
        /// <param name="diskId">
        /// Two-character disk id.
        /// </param>
        public void Format(string diskName, string diskId)
        {
            EnsureInitialized();
            if (_disk!.IsReadOnly)
            {
                throw new InvalidOperationException("Filesystem is mounted read-only");
            }
            string name = diskName ?? string.Empty;
            string id = diskId ?? string.Empty;
            if (_bamTrack == 40)
            {
                FormatD81(name, id);
            }
            else
            {
                int maxTrack = MaxTrack();
                if (maxTrack >= 70)
                {
                    FormatD71(name, id);
                }
                else if (maxTrack == 35)
                {
                    FormatD64(name, id);
                }
                else
                {
                    throw new NotSupportedException("CBM format: unsupported disk geometry");
                }
            }
            _disk!.Flush();
            ParseHeader(); // refresh volume label + format flags from the freshly written BAM
        }

        // All-free bitmap for a track with the given sector count (bit set = free).
        private static uint AllFreeBits(int sectorsPerTrack)
        {
            return sectorsPerTrack >= 32 ? 0xFFFFFFFFu : ((1u << sectorsPerTrack) - 1);
        }

        // Writes the 16-byte disk name (0xA0-padded) at the given offset.
        private static void WriteDiskName(byte[] buffer, int offset, string name)
        {
            for (int i = 0; i < 16; i++)
            {
                buffer[offset + i] = 0xA0;
            }
            for (int i = 0; i < name.Length && i < 16; i++)
            {
                buffer[offset + i] = AsciiToPetscii(name[i]);
            }
        }

        private void FormatD64(string diskName, string diskId)
        {
            // 1) Zero every sector (so a re-format wipes any prior content).
            byte[] zero = new byte[_disk!.BlockSize];
            for (int t = 1; t <= 35; t++)
            {
                int spt = _disk!.GetBlocksPerTrack(t);
                for (int s = 0; s < spt; s++)
                {
                    _disk!.WriteBlock(BlockAddress.FromTrackSector((byte)t, (byte)s), zero);
                }
            }

            // 2) Build the BAM at track 18 sector 0.
            byte[] bam = new byte[_disk!.BlockSize];
            bam[0] = 18;   // first directory track
            bam[1] = 1;    // first directory sector
            bam[2] = 0x41; // 'A' = CBM DOS format
            bam[3] = 0;    // single-sided (D64)

            for (int t = 1; t <= 35; t++)
            {
                int spt = _disk!.GetBlocksPerTrack(t);
                int e = 4 * t;
                int free = spt;
                uint bits = spt >= 32 ? 0xFFFFFFFFu : ((1u << spt) - 1); // all sectors free
                if (t == 18)
                {
                    bits &= ~3u; // sectors 0 (BAM) and 1 (directory) allocated
                    free -= 2;
                }
                bam[e] = (byte)free;
                bam[e + 1] = (byte)(bits & 0xFF);
                bam[e + 2] = (byte)((bits >> 8) & 0xFF);
                bam[e + 3] = (byte)((bits >> 16) & 0xFF);
            }

            // Disk name (16 bytes, 0xA0-padded), id, and DOS type "2A".
            for (int i = 0; i < 16; i++)
            {
                bam[0x90 + i] = 0xA0;
            }
            for (int i = 0; i < diskName.Length && i < 16; i++)
            {
                bam[0x90 + i] = AsciiToPetscii(diskName[i]);
            }
            bam[0xA0] = 0xA0;
            bam[0xA1] = 0xA0;
            bam[0xA2] = diskId.Length > 0 ? AsciiToPetscii(diskId[0]) : (byte)0xA0;
            bam[0xA3] = diskId.Length > 1 ? AsciiToPetscii(diskId[1]) : (byte)0xA0;
            bam[0xA4] = 0xA0;
            bam[0xA5] = 0x32; // '2'
            bam[0xA6] = 0x41; // 'A'
            bam[0xA7] = 0xA0;
            bam[0xA8] = 0xA0;
            bam[0xA9] = 0xA0;
            bam[0xAA] = 0xA0;
            _disk!.WriteBlock(BlockAddress.FromTrackSector(18, 0), bam);

            // 3) Empty first directory sector: no next sector (track 0), sector marker 0xFF.
            byte[] dir = new byte[_disk!.BlockSize];
            dir[0] = 0;
            dir[1] = 0xFF;
            _disk!.WriteBlock(BlockAddress.FromTrackSector(18, 1), dir);
        }

        // Blank D71 (1571): side-1 BAM on track 18 (with the double-sided flag and the side-2 free
        // counts at 0xDD), side-2 bitmaps on track 53, empty directory at 18/1. Tracks 18 and 53 are
        // fully reserved (giving the canonical 1328 free). Layout verified by hexdumping a c1541 image.
        private void FormatD71(string diskName, string diskId)
        {
            byte[] zero = new byte[_disk!.BlockSize];
            for (int t = 1; t <= 70; t++)
            {
                int spt = _disk!.GetBlocksPerTrack(t);
                for (int s = 0; s < spt; s++)
                {
                    _disk!.WriteBlock(BlockAddress.FromTrackSector((byte)t, (byte)s), zero);
                }
            }

            byte[] bam18 = new byte[_disk!.BlockSize];
            bam18[0] = 18;
            bam18[1] = 1;
            bam18[2] = 0x41;
            bam18[3] = 0x80; // double-sided flag

            // Side-1 per-track entries (tracks 1-35).
            for (int t = 1; t <= 35; t++)
            {
                int spt = _disk!.GetBlocksPerTrack(t);
                int e = 4 * t;
                int free = spt;
                uint bits = AllFreeBits(spt);
                if (t == 18)
                {
                    bits &= ~3u;
                    free -= 2;
                }
                bam18[e] = (byte)free;
                bam18[e + 1] = (byte)(bits & 0xFF);
                bam18[e + 2] = (byte)((bits >> 8) & 0xFF);
                bam18[e + 3] = (byte)((bits >> 16) & 0xFF);
            }

            // Side-2 free counts at 0xDD (tracks 36-70); track 53 is fully reserved (count 0).
            for (int t = 36; t <= 70; t++)
            {
                int spt = _disk!.GetBlocksPerTrack(t);
                bam18[0xDD + (t - 36)] = t == 53 ? (byte)0 : (byte)spt;
            }

            WriteDiskName(bam18, 0x90, diskName);
            bam18[0xA0] = 0xA0;
            bam18[0xA1] = 0xA0;
            bam18[0xA2] = diskId.Length > 0 ? AsciiToPetscii(diskId[0]) : (byte)0xA0;
            bam18[0xA3] = diskId.Length > 1 ? AsciiToPetscii(diskId[1]) : (byte)0xA0;
            bam18[0xA4] = 0xA0;
            bam18[0xA5] = 0x32;
            bam18[0xA6] = 0x41;
            bam18[0xA7] = 0xA0;
            bam18[0xA8] = 0xA0;
            bam18[0xA9] = 0xA0;
            bam18[0xAA] = 0xA0;
            _disk!.WriteBlock(BlockAddress.FromTrackSector(18, 0), bam18);

            // Side-2 bitmaps on track 53 (3 bytes/track from offset 0); track 53 fully allocated.
            byte[] bam53 = new byte[_disk!.BlockSize];
            for (int t = 36; t <= 70; t++)
            {
                int spt = _disk!.GetBlocksPerTrack(t);
                int b = (t - 36) * 3;
                uint bits = t == 53 ? 0u : AllFreeBits(spt);
                bam53[b] = (byte)(bits & 0xFF);
                bam53[b + 1] = (byte)((bits >> 8) & 0xFF);
                bam53[b + 2] = (byte)((bits >> 16) & 0xFF);
            }
            _disk!.WriteBlock(BlockAddress.FromTrackSector(53, 0), bam53);

            byte[] dir = new byte[_disk!.BlockSize];
            dir[0] = 0;
            dir[1] = 0xFF;
            _disk!.WriteBlock(BlockAddress.FromTrackSector(18, 1), dir);
        }

        // Blank D81 (1581): header at 40/0, split BAM at 40/1 (tracks 1-40) and 40/2 (tracks 41-80,
        // 6-byte entries from 0x10), empty directory at 40/3. Track 40 is not counted as free (3160 free).
        // Layout (incl. the 0x44/0xBB/id/0xC0 BAM headers) verified by hexdumping a c1541 image.
        private void FormatD81(string diskName, string diskId)
        {
            byte[] zero = new byte[_disk!.BlockSize];
            for (int t = 1; t <= 80; t++)
            {
                for (int s = 0; s < 40; s++)
                {
                    _disk!.WriteBlock(BlockAddress.FromTrackSector((byte)t, (byte)s), zero);
                }
            }

            byte id0 = diskId.Length > 0 ? AsciiToPetscii(diskId[0]) : (byte)0xA0;
            byte id1 = diskId.Length > 1 ? AsciiToPetscii(diskId[1]) : (byte)0xA0;

            // Header (40,0).
            byte[] hdr = new byte[_disk!.BlockSize];
            hdr[0] = 0x28; // 40 (first dir track)
            hdr[1] = 0x03; // first dir sector
            hdr[2] = 0x44; // 'D'
            hdr[3] = 0x00;
            WriteDiskName(hdr, 0x04, diskName);
            hdr[0x14] = 0xA0;
            hdr[0x15] = 0xA0;
            hdr[0x16] = id0;
            hdr[0x17] = id1;
            hdr[0x18] = 0xA0;
            hdr[0x19] = 0x33; // '3'
            hdr[0x1A] = 0x44; // 'D'
            hdr[0x1B] = 0xA0;
            hdr[0x1C] = 0xA0;
            _disk!.WriteBlock(BlockAddress.FromTrackSector(40, 0), hdr);

            // BAM sector 1 (tracks 1-40); links to BAM sector 2.
            byte[] bam1 = new byte[_disk!.BlockSize];
            bam1[0] = 0x28;
            bam1[1] = 0x02;
            bam1[2] = 0x44;
            bam1[3] = 0xBB;
            bam1[4] = id0;
            bam1[5] = id1;
            bam1[6] = 0xC0;
            FillD81BamEntries(bam1, 1, 40);
            _disk!.WriteBlock(BlockAddress.FromTrackSector(40, 1), bam1);

            // BAM sector 2 (tracks 41-80); end of chain.
            byte[] bam2 = new byte[_disk!.BlockSize];
            bam2[0] = 0x00;
            bam2[1] = 0xFF;
            bam2[2] = 0x44;
            bam2[3] = 0xBB;
            bam2[4] = id0;
            bam2[5] = id1;
            bam2[6] = 0xC0;
            FillD81BamEntries(bam2, 41, 80);
            _disk!.WriteBlock(BlockAddress.FromTrackSector(40, 2), bam2);

            byte[] dir = new byte[_disk!.BlockSize];
            dir[0] = 0;
            dir[1] = 0xFF;
            _disk!.WriteBlock(BlockAddress.FromTrackSector(40, 3), dir);
        }

        // Fills the 6-byte-per-track D81 BAM entries (from offset 0x10) for the given track range.
        // All sectors are free (40 each), except sectors 0-3 of directory track 40: header, two BAM
        // sectors and the first directory sector. The other 36 stay free in the BAM so the directory can
        // grow past 8 files. c1541 (VICE 3.9) writes the same six bytes for track 40: 24 F0 FF FF FF FF.
        private static void FillD81BamEntries(byte[] bam, int firstTrack, int lastTrack)
        {
            for (int t = firstTrack; t <= lastTrack; t++)
            {
                int entry = 0x10 + (t - firstTrack) * 6;
                if (t == 40)
                {
                    bam[entry] = 36;
                    bam[entry + 1] = 0xF0; // sectors 0-3 used, 4-7 free
                    for (int k = 2; k <= 5; k++)
                    {
                        bam[entry + k] = 0xFF;
                    }
                }
                else
                {
                    bam[entry] = 40; // all 40 sectors free
                    for (int k = 1; k <= 5; k++)
                    {
                        bam[entry + k] = 0xFF;
                    }
                }
            }
        }

        // Write is supported for D64 (1541), D71 (1571) and D81 (1581).
        private void EnsureWritableFormat()
        {
            if (IsD81 || IsNative || _bamTrack == 18)
            {
                return; // D81, native, or D64/D71 (18)
            }
            throw new NotSupportedException("CBM write: unsupported disk layout");
        }

        // Dispatches sector allocation/free to the format-specific BAM implementation.
        private bool AllocateSector(out byte outTrack, out byte outSector)
        {
            if (IsNative)
            {
                return AllocateNative(FirstDataBlock, 1, out outTrack, out outSector);
            }
            if (IsD81)
            {
                return AllocateSectorD81(out outTrack, out outSector);
            }
            if (_isD71)
            {
                return AllocateSectorD71(out outTrack, out outSector);
            }
            return AllocateSectorD64(out outTrack, out outSector);
        }

        private void FreeSector(byte track, byte sector)
        {
            if (IsNative)
            {
                FreeSectorNative(track, sector);
                return;
            }
            if (IsD81)
            {
                FreeSectorD81(track, sector);
                return;
            }
            if (_isD71)
            {
                FreeSectorD71(track, sector);
                return;
            }
            FreeSectorD64(track, sector);
        }

        // D71 BAM: side 1 (tracks 1-35) is the standard 1541 BAM on track 18 (4 bytes/track at
        // 4*track). Side 2 (tracks 36-70) keeps its free COUNTS on track 18 at 0xDD+(t-36) and its
        // BITMAPS on track 53/0 at (t-36)*3 (3 bytes/track). Verified by hexdumping a c1541 image.
        // Tracks 18 and 53 (the two BAM/directory tracks) are skipped for data allocation.
        private bool AllocateSectorD71(out byte outTrack, out byte outSector)
        {
            outTrack = 0;
            outSector = 0;

            // ---- Side 1: tracks 1-35 ----
            byte[] bam18 = new byte[_disk!.BlockSize];
            _disk!.ReadBlock(BlockAddress.FromTrackSector(18, 0), bam18);
            for (int track = 1; track <= 35; track++)
            {
                if (track == _directoryTrack)
                {
                    continue;
                }
                if (bam18[4 * track] == 0)
                {
                    continue;
                }
                int spt1 = _disk!.GetBlocksPerTrack(track);
                for (int sec = 0; sec < spt1; sec++)
                {
                    int byteIdx = 4 * track + 1 + (sec >> 3);
                    int mask = 1 << (sec & 7);
                    if ((bam18[byteIdx] & mask) != 0)
                    {
                        bam18[byteIdx] = (byte)(bam18[byteIdx] & ~mask);
                        bam18[4 * track] = (byte)(bam18[4 * track] - 1);
                        _disk!.WriteBlock(BlockAddress.FromTrackSector(18, 0), bam18);
                        outTrack = (byte)track;
                        outSector = (byte)sec;
                        return true;
                    }
                }
            }

            // ---- Side 2: tracks 36-70 (counts on track 18 @0xDD, bitmaps on track 53) ----
            byte[] bam53 = new byte[_disk!.BlockSize];
            _disk!.ReadBlock(BlockAddress.FromTrackSector(53, 0), bam53);
            for (int track = 36; track <= 70; track++)
            {
                if (track == 53)
                {
                    continue; // side-2 BAM/directory track
                }
                int countIdx = 0xDD + (track - 36);
                if (bam18[countIdx] == 0)
                {
                    continue;
                }
                int spt2 = _disk!.GetBlocksPerTrack(track);
                int bmBase = (track - 36) * 3;
                for (int sec = 0; sec < spt2; sec++)
                {
                    int byteIdx = bmBase + (sec >> 3);
                    int mask = 1 << (sec & 7);
                    if ((bam53[byteIdx] & mask) != 0)
                    {
                        bam53[byteIdx] = (byte)(bam53[byteIdx] & ~mask);
                        bam18[countIdx] = (byte)(bam18[countIdx] - 1);
                        _disk!.WriteBlock(BlockAddress.FromTrackSector(53, 0), bam53);
                        _disk!.WriteBlock(BlockAddress.FromTrackSector(18, 0), bam18);
                        outTrack = (byte)track;
                        outSector = (byte)sec;
                        return true;
                    }
                }
            }
            return false;
        }

        private void FreeSectorD71(byte track, byte sector)
        {
            if (track <= 35)
            {
                FreeSectorD64(track, sector); // side 1 is identical to D64
                return;
            }

            byte[] bam18 = new byte[_disk!.BlockSize];
            byte[] bam53 = new byte[_disk!.BlockSize];
            _disk!.ReadBlock(BlockAddress.FromTrackSector(18, 0), bam18);
            _disk!.ReadBlock(BlockAddress.FromTrackSector(53, 0), bam53);

            int countIdx = 0xDD + (track - 36);
            int bmBase = (track - 36) * 3;
            int byteIdx = bmBase + (sector >> 3);
            int mask = 1 << (sector & 7);
            if ((bam53[byteIdx] & mask) == 0) // currently allocated
            {
                bam53[byteIdx] = (byte)(bam53[byteIdx] | mask);
                bam18[countIdx] = (byte)(bam18[countIdx] + 1);
                _disk!.WriteBlock(BlockAddress.FromTrackSector(53, 0), bam53);
                _disk!.WriteBlock(BlockAddress.FromTrackSector(18, 0), bam18);
            }
        }

        // 1581 BAM: sector 1 of the BAM track covers tracks 1-40, sector 2 covers tracks 41-80. Per-track entry
        // = 6 bytes from offset 0x10 (byte0 = free count, bytes 1-5 = 40-bit bitmap, LSB = sector 0). The BAM
        // of a partition has the same places for all 80 tracks; only its own tracks have free sectors.
        private bool AllocateSectorD81(out byte outTrack, out byte outSector)
        {
            for (int track = _firstTrack; track <= _lastTrack; track++)
            {
                if (track != _directoryTrack && AllocateOnTrackD81((byte)track, out outSector))
                {
                    outTrack = (byte)track;
                    return true;
                }
            }

            outTrack = 0;
            outSector = 0;
            return false;
        }

        private bool AllocateOnTrackD81(byte track, out byte outSector)
        {
            byte[] bam = new byte[_disk!.BlockSize];
            BlockAddress address = BamPlaceD81(track, out int entry);
            _disk!.ReadBlock(address, bam);
            outSector = 0;
            if (bam[entry] == 0)
            {
                return false;
            }

            for (int sec = 0; sec < SectorsPerTrackD81; sec++)
            {
                int byteIdx = entry + 1 + (sec >> 3);
                int mask = 1 << (sec & 7);
                if ((bam[byteIdx] & mask) != 0)
                {
                    bam[byteIdx] = (byte)(bam[byteIdx] & ~mask);
                    bam[entry] = (byte)(bam[entry] - 1);
                    _disk!.WriteBlock(address, bam);
                    outSector = (byte)sec;
                    return true;
                }
            }

            return false;
        }

        private void FreeSectorD81(byte track, byte sector)
        {
            byte[] bam = new byte[_disk!.BlockSize];
            BlockAddress address = BamPlaceD81(track, out int entry);
            _disk!.ReadBlock(address, bam);
            int byteIdx = entry + 1 + (sector >> 3);
            int mask = 1 << (sector & 7);
            if ((bam[byteIdx] & mask) == 0)
            {
                bam[byteIdx] = (byte)(bam[byteIdx] | mask);
                bam[entry] = (byte)(bam[entry] + 1);
                _disk!.WriteBlock(address, bam);
            }
        }

        // The BAM sector that covers a track, and where the track's 6 bytes start in it.
        private BlockAddress BamPlaceD81(int track, out int entry)
        {
            entry = 0x10 + (track - 1) % 40 * 6;
            return BlockAddress.FromTrackSector((byte)_bamTrack, (byte)(track <= 40 ? 1 : 2));
        }

        // Validates and canonicalises a CBM file name (max 16 chars, no DOS-illegal characters).
        private static string NormalizeFileName(string path)
        {
            string name = path ?? string.Empty;
            if (name.StartsWith("/"))
            {
                name = name.Substring(1);
            }
            name = name.Trim();
            if (name.Length == 0)
            {
                throw new ArgumentException("Empty file name");
            }
            if (name.Length > 16)
            {
                throw new ArgumentException("CBM file names are at most 16 characters");
            }
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (c == ',' || c == '=' || c == '*' || c == '?' || c == ':' || c == '$' || c < ' ')
                {
                    throw new ArgumentException($"Illegal character in CBM file name: '{c}'");
                }
            }
            return name.ToUpperInvariant();
        }

        // Highest valid track on the mounted device (probes the block-device geometry).
        private int MaxTrack()
        {
            int max = 0;
            // Probe past D81's 80 tracks so 70-track D71 and 80-track D81 are detected correctly.
            for (int t = 1; t <= 84; t++)
            {
                try
                {
                    _disk!.GetBlocksPerTrack(t);
                    max = t;
                }
                catch
                {
                    break;
                }
            }
            return max;
        }

        // Finds and claims the first free sector in the D64 BAM (tracks 1-35, skipping track 18).
        private bool AllocateSectorD64(out byte outTrack, out byte outSector)
        {
            outTrack = 0;
            outSector = 0;

            byte[] bam = new byte[_disk!.BlockSize];
            _disk!.ReadBlock(BlockAddress.FromTrackSector((byte)_bamTrack, 0), bam);

            int maxTrack = MaxTrack();
            for (int track = 1; track <= maxTrack && track <= 35; track++)
            {
                if (track == _directoryTrack)
                {
                    continue; // keep the directory track for directory sectors
                }
                if (bam[4 * track] == 0)
                {
                    continue; // no free sectors on this track
                }

                int spt = _disk!.GetBlocksPerTrack(track);
                for (int sec = 0; sec < spt; sec++)
                {
                    int byteIdx = 4 * track + 1 + (sec >> 3);
                    int mask = 1 << (sec & 7);
                    if ((bam[byteIdx] & mask) != 0) // bit set = free
                    {
                        bam[byteIdx] = (byte)(bam[byteIdx] & ~mask);  // mark allocated
                        bam[4 * track] = (byte)(bam[4 * track] - 1);  // decrement free count
                        _disk!.WriteBlock(BlockAddress.FromTrackSector((byte)_bamTrack, 0), bam);
                        outTrack = (byte)track;
                        outSector = (byte)sec;
                        return true;
                    }
                }
            }
            return false;
        }

        // Releases a single sector back to the D64 BAM.
        private void FreeSectorD64(byte track, byte sector)
        {
            byte[] bam = new byte[_disk!.BlockSize];
            _disk!.ReadBlock(BlockAddress.FromTrackSector((byte)_bamTrack, 0), bam);

            int byteIdx = 4 * track + 1 + (sector >> 3);
            int mask = 1 << (sector & 7);
            if ((bam[byteIdx] & mask) == 0) // currently allocated
            {
                bam[byteIdx] = (byte)(bam[byteIdx] | mask);
                bam[4 * track] = (byte)(bam[4 * track] + 1);
                _disk!.WriteBlock(BlockAddress.FromTrackSector((byte)_bamTrack, 0), bam);
            }
        }

        // Frees a whole track/sector chain (the data blocks of a file).
        private void FreeChain(byte track, byte sector)
        {
            byte[] block = new byte[_disk!.BlockSize];
            int guard = 0;
            while (track != 0 && guard < 100000)
            {
                guard++;
                ReadLinkedBlock(track, sector, block);
                byte nextTrack = block[0];
                byte nextSector = block[1];
                FreeSector(track, sector);
                if (nextTrack == 0)
                {
                    break;
                }
                track = nextTrack;
                sector = nextSector;
            }
        }

        // Finds the first free or scratched directory slot. When there is none, track and sector are
        // the last directory sector.
        private bool FindFreeDirSlot(byte[] sec, out byte track, out byte sector, out int slot)
        {
            track = (byte)_directoryTrack;
            sector = FirstDirSector;
            while (true)
            {
                ReadLinkedBlock(track, sector, sec);
                for (slot = 0; slot < 8; slot++)
                {
                    if ((sec[slot * 32 + 2] & 0x80) == 0)
                    {
                        return true;
                    }
                }

                if (sec[0] == 0)
                {
                    return false;
                }

                track = sec[0];
                sector = sec[1];
            }
        }

        // Makes sure the directory has room for one more entry, adding a sector when it is full.
        private void EnsureFreeDirSlot()
        {
            byte[] sec = new byte[_disk!.BlockSize];
            if (FindFreeDirSlot(sec, out byte track, out byte sector, out _))
            {
                return;
            }

            // The new sector is ON the directory track (CBM convention; that track is excluded from the
            // data free count, so directory growth does not consume usable blocks, matching c1541).
            if (!AllocateDirSector(out byte newT, out byte newS))
            {
                throw new IOException("Directory full");
            }

            // The new sector is written before the link to it, so the chain never leads to old bytes.
            byte[] fresh = new byte[_disk!.BlockSize];
            fresh[1] = 0xFF;
            _disk!.WriteBlock(BlockAddress.FromTrackSector(newT, newS), fresh);
            sec[0] = newT;
            sec[1] = newS;
            _disk!.WriteBlock(BlockAddress.FromTrackSector(track, sector), sec);
            CountDirectoryBlock();
        }

        // Writes a directory entry into the first free slot. The caller has made sure there is one.
        private void WriteDirectoryEntry(byte[] entry)
        {
            byte[] sec = new byte[_disk!.BlockSize];
            if (!FindFreeDirSlot(sec, out byte track, out byte sector, out int slot))
            {
                throw new IOException("Directory full");
            }

            entry.CopyTo(sec, slot * 32 + 2); // bytes 0-1 of the first slot are the link of the sector
            _disk!.WriteBlock(BlockAddress.FromTrackSector(track, sector), sec);
        }

        // Allocates a free sector ON the directory track itself (track 18 for D64/D71, track 40 for
        // D81) for directory expansion. The directory track is excluded from the data free count, so
        // this does not reduce usable blocks — matching how c1541 grows the directory.
        private bool AllocateDirSector(out byte outTrack, out byte outSector)
        {
            if (IsNative)
            {
                return AllocateDirSectorNative(out outTrack, out outSector);
            }

            outTrack = (byte)_directoryTrack;
            outSector = 0;

            if (IsD81)
            {
                return AllocateOnTrackD81(outTrack, out outSector);
            }

            // D64/D71 dir track 18, standard 1541 BAM entry at 4*18.
            byte[] bam18 = new byte[_disk!.BlockSize];
            _disk!.ReadBlock(BlockAddress.FromTrackSector(18, 0), bam18);
            int t = _directoryTrack;
            if (bam18[4 * t] == 0)
            {
                return false;
            }
            int spt = _disk!.GetBlocksPerTrack(t);
            for (int sec = 0; sec < spt; sec++)
            {
                int byteIdx = 4 * t + 1 + (sec >> 3);
                int mask = 1 << (sec & 7);
                if ((bam18[byteIdx] & mask) != 0)
                {
                    bam18[byteIdx] = (byte)(bam18[byteIdx] & ~mask);
                    bam18[4 * t] = (byte)(bam18[4 * t] - 1);
                    _disk!.WriteBlock(BlockAddress.FromTrackSector(18, 0), bam18);
                    outSector = (byte)sec;
                    return true;
                }
            }
            return false;
        }

        // The 30 bytes of the directory entry of a PRG file, from the type byte.
        private static byte[] ProgramEntry(string name, byte startTrack, byte startSector, int blocks)
        {
            byte[] entry = new byte[GeosConvertFile.EntryLength]; // REL and GEOS fields stay 0
            entry[0] = 0x82; // closed + PRG
            entry[1] = startTrack;
            entry[2] = startSector;
            for (int i = 0; i < 16; i++)
            {
                entry[GeosConvertFile.EntryNameOffset + i] = i < name.Length ? AsciiToPetscii(name[i]) : (byte)0xA0;
            }

            entry[GeosConvertFile.EntryBlocksOffset] = (byte)blocks;
            entry[GeosConvertFile.EntryBlocksOffset + 1] = (byte)(blocks >> 8);
            return entry;
        }

        // Locates a live directory entry by name, returning its sector and slot.
        private bool LocateDirSlot(string name, out byte dirTrack, out byte dirSector, out int slot)
        {
            dirTrack = 0;
            dirSector = 0;
            slot = 0;

            byte track = (byte)_directoryTrack;
            byte sector = FirstDirSector;
            byte[] sec = new byte[_disk!.BlockSize];
            int guard = 0;

            while (track != 0 && guard < 4096)
            {
                guard++;
                ReadLinkedBlock(track, sector, sec);
                for (int i = 0; i < 8; i++)
                {
                    int off = i * 32;
                    if ((sec[off + 2] & 0x80) == 0)
                    {
                        continue;
                    }
                    string entryName = EntryName(sec.AsSpan(off + 2, GeosConvertFile.EntryLength));
                    if (string.Equals(entryName, name, StringComparison.OrdinalIgnoreCase))
                    {
                        dirTrack = track;
                        dirSector = sector;
                        slot = i;
                        return true;
                    }
                }
                track = sec[0];
                sector = sec[1];
            }
            return false;
        }

        // Converts a host filename character to its PETSCII byte for on-disk storage: the byte a C64
        // stores when the name is typed in its start-up character set. Letter keys typed without
        // Shift give 0x41-0x5A, shown there as capitals; 0xC1-0xDA are the shifted keys, shown there
        // as graphics (sta.c64.org/cbm64pettoscr.html). So host 'A'-'Z' and 'a'-'z' both go to
        // 0x41-0x5A, and PetsciiToAscii reads them back as 'A'-'Z'.
        //
        // Measured 2026-11-23: on the four real C64 .d64 disks in the test images, all 103 letter
        // bytes in 29 directory names are 0x41-0x5A, none 0xC1-0xDA. Until then this followed VICE
        // c1541, which stores its own command-line text 'A'-'Z' as 0xC1-0xDA (also measured: c1541
        // -write ... HELLO gives C8 C5 CC CC CF). That made names written here show as graphics on a
        // C64 and LOAD "HELLO" typed there miss them. c1541 finds these names when given in lower
        // case (`-read hello`), the same as for a disk a C64 wrote.
        private static byte AsciiToPetscii(char c)
            => TryAsciiToPetscii(c, out byte b) ? b : (byte)0x3F; // anything else is stored as '?'

        // The table behind AsciiToPetscii, for callers that must refuse a character the table does
        // not hold (CommodoreDiskDriver.EncodeText) instead of storing '?'.
        internal static bool TryAsciiToPetscii(char c, out byte b)
        {
            if (c >= 'A' && c <= 'Z')
            {
                b = (byte)c; // 'A' -> 0x41 .. 'Z' -> 0x5A
                return true;
            }
            if (c >= 'a' && c <= 'z')
            {
                b = (byte)(c - 'a' + 0x41); // 'a' -> 0x41 .. 'z' -> 0x5A
                return true;
            }
            if (c >= ' ' && c <= '?')
            {
                b = (byte)c; // space, digits and common symbols share ASCII/PETSCII codes
                return true;
            }
            b = 0;
            return false;
        }

        /// <summary>
        /// Gets metadata of a file from its directory entry.
        /// </summary>
        /// <remarks>
        /// The size is the block count times 254, so it is only close to the real length. The start track,
        /// start sector, block count and locked flag are also stored as extra properties.
        /// </remarks>
        /// <param name="path">
        /// File name, with or without a leading <c>/</c>.
        /// </param>
        /// <returns>
        /// The metadata, or <c>null</c> when no directory entry has that name.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the file system is not initialized.
        /// </exception>
        public FileMetadata? GetMetadata(string path)
        {
            EnsureInitialized();
            if (EnterDirectory(path, out CbmDosFileSystem? inside, out string rest))
            {
                return inside.GetMetadata(rest);
            }

            if (path.StartsWith("/"))
            {
                path = path.Substring(1);
            }

            CbmDirectoryEntry? entry = FindEntry(path);
            if (entry == null)
            {
                return null;
            }

            FileMetadata metadata = new FileMetadata
            {
                Name = entry.FileName,
                Path = _path + "/" + entry.FileName,
                IsDirectory = IsSubdirectory(entry.Raw),
                Size = entry.Blocks * 254, // Approximate size (each block has 2 overhead bytes)
                FileType = entry.FileType,
                Attributes = entry.Locked ? "L" : "",
                UrnIdentifier = UrnIdentifier.Encode(entry.FileName)
            };

            metadata.SetProperty("StartTrack", entry.StartTrack);
            metadata.SetProperty("StartSector", entry.StartSector);
            metadata.SetProperty("Blocks", entry.Blocks);
            metadata.SetProperty("Locked", entry.Locked);
            SetGeosProperties(metadata, entry.Raw);
            SetRecordLength(metadata, entry.Raw);
            SetDate(metadata, entry.Raw);

            return metadata;
        }

        /// <summary>
        /// Adds up the free-sector counts in the BAM, leaving out the directory track.
        /// </summary>
        /// <remarks>
        /// D64 counts tracks 1 to 35, plus tracks 36 to 70 when the BAM marks the disk double-sided (D71).
        /// D81 counts tracks 1 to 80 from BAM sectors 1 and 2 of track 40. Blocks are 256-byte sectors.
        /// </remarks>
        /// <returns>
        /// The number of free blocks, as the drive would report it.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the file system is not initialized.
        /// </exception>
        public int GetBlocksFree()
        {
            EnsureInitialized();

            // The "blocks free" the drive reports = sum of each track's BAM free-sector count,
            // EXCLUDING the directory/BAM track. Layouts (per VICE vdrive-bam.c / diskconstants.h):
            //   D64 : track 18 sector 0; per-track entry = 4 bytes at offset 4*track; byte0 = free.
            //   D71 : as D64 for tracks 1-35; side-2 (tracks 36-70) free counts packed at 0xDD.. in
            //         the same track-18 BAM sector (bitmaps live on track 53).
            //   D81 : track 40 sectors 1 & 2; per-track entry = 6 bytes from offset 0x10; byte0 = free.
            // NOTE: the D64 path is unit-validated against real images; the D71/D81 paths follow the
            // documented VICE layout but await real D71/D81 images for validation.
            if (IsNative)
            {
                return GetBlocksFreeNative();
            }

            if (IsD81)
            {
                return GetBlocksFreeD81();
            }
            return GetBlocksFreeD64OrD71();
        }

        // D64 (35 tracks) plus, when the disk is flagged double-sided, the D71 second side.
        /// <summary>
        /// Counts the blocks the BAM can hand out to files, free and used.
        /// </summary>
        /// <returns>
        /// The blocks for files: every sector except the directory track's (and on a 1571 disk the
        /// side-2 BAM track, 53).
        /// </returns>
        /// <remarks>
        /// Sectors per track (1541 User's Guide, the disk layout): tracks 1-17 hold 21, 18-24 hold 19,
        /// 25-30 hold 18, 31-35 hold 17, 683 in all, and the second side of a 1571 disk the same again.
        /// The directory track 18 is not for files, so a blank 1541 disk shows 664 BLOCKS FREE and a
        /// blank 1571 disk 1328. A 1581 disk has 80 tracks of 40 sectors with track 40 for the
        /// directory: 3160 BLOCKS FREE (1581 User's Guide).
        /// </remarks>
        public int GetBlocksTotal()
        {
            EnsureInitialized();
            if (IsNative)
            {
                return _lastTrack * SectorsPerTrackNative - FirstDataBlock;
            }

            if (IsD81)
            {
                return (_lastTrack - _firstTrack) * SectorsPerTrackD81; // one track less, for the directory
            }

            byte[] bam = new byte[_disk!.BlockSize];
            _disk!.ReadBlock(BlockAddress.FromTrackSector((byte)_bamTrack, 0), bam);
            bool doubleSided = (bam[3] & 0x80) != 0;
            int oneSide = 683 - SectorsOnTrack(_directoryTrack);
            return doubleSided ? oneSide + (683 - SectorsOnTrack(53 - 35)) : oneSide;
        }

        // Sectors on a track of one side (1541 zones).
        private static int SectorsOnTrack(int track)
        {
            if (track <= 17)
            {
                return 21;
            }

            if (track <= 24)
            {
                return 19;
            }

            return track <= 30 ? 18 : 17;
        }

        private int GetBlocksFreeD64OrD71()
        {
            byte[] bam = new byte[_disk!.BlockSize];
            _disk!.ReadBlock(BlockAddress.FromTrackSector((byte)_bamTrack, 0), bam);

            int free = 0;
            // Tracks 1..35: 4-byte entry per track, byte0 = free-sector count.
            for (int track = 1; track <= 35; track++)
            {
                if (track == _directoryTrack)
                {
                    continue; // directory/BAM track is reserved, not counted as free space
                }
                free += bam[4 * track];
            }

            // D71 second side: byte 3 bit 7 set marks a double-sided (1571) disk. Side-2 free counts
            // for tracks 36..70 are stored at offsets 0xDD..0xFF (one byte per track).
            bool doubleSided = (bam[3] & 0x80) != 0;
            if (doubleSided)
            {
                for (int track = 36; track <= 70; track++)
                {
                    if (track == _directoryTrack)
                    {
                        continue;
                    }
                    free += bam[0xDD + (track - 36)];
                }
            }

            return free;
        }

        // The free counts of the tracks that hold files. The directory track is reserved and not counted.
        private int GetBlocksFreeD81()
        {
            byte[][] bam = ReadBam();
            int free = 0;
            for (int track = _firstTrack; track <= _lastTrack; track++)
            {
                if (track != _directoryTrack)
                {
                    BamPlaceD81(track, out int entry);
                    free += bam[track <= 40 ? 0 : 1][entry];
                }
            }

            return free;
        }

        /// <summary>
        /// Renames a file by rewriting the name field of its directory entry, then flushes the device.
        /// </summary>
        /// <remarks>
        /// Names are trimmed and upper-cased. When the two names are equal (ignoring case), nothing is done.
        /// </remarks>
        /// <param name="oldPath">
        /// Current file name, with or without a leading <c>/</c>.
        /// </param>
        /// <param name="newPath">
        /// New file name, with or without a leading <c>/</c>; at most 16 characters.
        /// </param>
        /// <exception cref="ArgumentException">
        /// Thrown when a name is empty, longer than 16 characters or holds a character CBM DOS does not allow.
        /// </exception>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the file system is not initialized.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when the device is read-only, a file with the new name already exists, or one of the two
        /// paths is in a 1581 partition and the other is not in the same one.
        /// </exception>
        /// <exception cref="FileNotFoundException">
        /// Thrown when the file named by <paramref name="oldPath"/> does not exist.
        /// </exception>
        public void Rename(string oldPath, string newPath)
        {
            EnsureInitialized();
            if (_disk!.IsReadOnly)
            {
                throw new IOException("Filesystem is mounted read-only");
            }
            EnsureWritableFormat();

            bool oldInside = EnterDirectory(oldPath, out CbmDosFileSystem? source, out string oldRest);
            bool newInside = EnterDirectory(newPath, out CbmDosFileSystem? target, out string newRest);
            if (oldInside != newInside || (oldInside && source!._path != target!._path))
            {
                throw new IOException("A file cannot be renamed into another folder or 1581 partition; copy it");
            }

            if (oldInside)
            {
                source!.Rename(oldRest, newRest);
                return;
            }

            string oldName = NormalizeFileName(oldPath);
            string newName = NewFileName(newPath);
            if (string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase))
            {
                return; // no-op
            }
            if (FindEntry(newName) != null)
            {
                throw new IOException($"Target name already exists: {newName}");
            }
            if (!LocateDirSlot(oldName, out byte dirTrack, out byte dirSector, out int slot))
            {
                throw new FileNotFoundException($"File not found: {oldName}");
            }

            // Rewrite the 16-byte name field in place (data chain and file type are unchanged).
            byte[] sec = new byte[_disk!.BlockSize];
            _disk!.ReadBlock(BlockAddress.FromTrackSector(dirTrack, dirSector), sec);
            int off = slot * 32;
            for (int i = 0; i < 16; i++)
            {
                sec[off + 5 + i] = i < newName.Length ? AsciiToPetscii(newName[i]) : (byte)0xA0;
            }

            StampDate(sec.AsSpan(off + 2, GeosConvertFile.EntryLength));
            _disk!.WriteBlock(BlockAddress.FromTrackSector(dirTrack, dirSector), sec);
            _disk!.Flush();
        }

        /// <summary>
        /// Parses a directory entry from sector data.
        ///
        /// Directory Entry Structure (32 bytes per spec, but we skip 2-byte t/s link):
        /// Spec byte 00-01: T/S link (at sector start, we skip this)
        /// Spec byte 02:    File type        ← offset+0 in our code
        /// Spec byte 03-04: Start T/S        ← offset+1,2
        /// Spec byte 05-14: Filename         ← offset+3 to 18
        /// Spec byte 15-17: REL info         ← offset+13 to 15
        /// Spec byte 18-1D: Unused           ← offset+16 to 27
        /// Spec byte 1E-1F: File size blocks ← offset+28,29 (0x1E-2=28, 0x1F-2=29)
        ///
        /// Note: Offset points to file type byte (sector[2] for first entry).
        /// Spec file size is at entry byte 1E-1F (30-31 dec), but since offset skips
        /// the 2-byte t/s link, we read at offset+28-29 instead of offset+30-31.
        /// </summary>
        private DirectoryEntry ParseDirectoryEntry(byte[] sectorData, int offset, int directoryIndex)
        {
            byte typeFlags = sectorData[offset];
            byte startTrack = sectorData[offset + 1];
            byte startSector = sectorData[offset + 2];
            string fileName = EntryName(sectorData.AsSpan(offset, GeosConvertFile.EntryLength));
            ushort blocks = (ushort)(sectorData[offset + 28] | (sectorData[offset + 29] << 8));

            byte fileType = (byte)(typeFlags & 0x07);
            string fileTypeStr = TypeName(fileType);

            FileMetadata metadata = new FileMetadata
            {
                Name = fileName,
                Path = _path + "/" + fileName,
                IsDirectory = IsSubdirectory(sectorData.AsSpan(offset, GeosConvertFile.EntryLength)),
                Size = blocks * 254,
                FileType = fileTypeStr,
                Attributes = (typeFlags & 0x40) != 0 ? "L" : "",
                UrnIdentifier = UrnIdentifier.Encode(fileName)
            };

            metadata.SetProperty("StartTrack", startTrack);
            metadata.SetProperty("StartSector", startSector);
            metadata.SetProperty("Blocks", blocks);
            metadata.SetProperty("DirectoryIndex", directoryIndex);
            SetGeosProperties(metadata, sectorData.AsSpan(offset, GeosConvertFile.EntryLength));
            SetRecordLength(metadata, sectorData.AsSpan(offset, GeosConvertFile.EntryLength));
            SetDate(metadata, sectorData.AsSpan(offset, GeosConvertFile.EntryLength));

            return new DirectoryEntry { Name = fileName, Metadata = metadata };
        }

        /// <summary>
        /// Finds a directory entry by filename.
        /// </summary>
        private CbmDirectoryEntry? FindEntry(string fileName)
        {
            byte track = (byte)_directoryTrack;
            byte sector = FirstDirSector;

            byte[] sectorData = new byte[_disk!.BlockSize];

            while (track != 0)
            {
                ReadLinkedBlock(track, sector, sectorData);

                for (int i = 0; i < EntriesPerDirectorySectorValue; i++)
                {
                    int offset = 2 + (i * DirectoryEntrySizeValue);
                    byte typeFlags = sectorData[offset];

                    if ((typeFlags & 0x80) == 0)
                    {
                        continue;
                    }

                    string entryName = EntryName(sectorData.AsSpan(offset, GeosConvertFile.EntryLength));
                    if (string.Equals(entryName, fileName, StringComparison.OrdinalIgnoreCase))
                    {
                        return new CbmDirectoryEntry
                        {
                            Raw = sectorData.AsSpan(offset, GeosConvertFile.EntryLength).ToArray(),
                            StartTrack = sectorData[offset + 1],
                            StartSector = sectorData[offset + 2],
                            FileName = entryName,
                            Blocks = (ushort)(sectorData[offset + 28] | (sectorData[offset + 29] << 8)),
                            FileType = TypeName((byte)(typeFlags & 0x07)),
                            Locked = (typeFlags & 0x40) != 0
                        };
                    }
                }

                track = sectorData[0];
                sector = sectorData[1];
            }

            return null;
        }

        /// <summary>
        /// Reads file data by following track/sector chain.
        /// </summary>
        private byte[] ReadFileData(byte track, byte sector)
        {
            List<byte> fileData = new List<byte>();
            byte[] block = new byte[_disk!.BlockSize];

            while (track != 0)
            {
                ReadLinkedBlock(track, sector, block);

                byte nextTrack = block[0];
                byte nextSector = block[1];

                if (nextTrack == 0)
                {
                    // Last block: byte 1 (nextSector) is the INDEX of the last used data byte, so the
                    // data occupies indices 2..lastUsed inclusive (count = lastUsed - 1). The previous
                    // code read "2 + byteCount" bytes, which over-read and could index past the
                    // 256-byte sector (IndexOutOfRange). Bound-check defends against malformed images.
                    int lastUsed = nextSector;
                    for (int i = 2; i <= lastUsed && i < block.Length; i++)
                    {
                        fileData.Add(block[i]);
                    }
                    break;
                }
                else
                {
                    // Full block - all 254 data bytes
                    for (int i = 2; i < _disk!.BlockSize; i++)
                    {
                        fileData.Add(block[i]);
                    }
                }

                track = nextTrack;
                sector = nextSector;
            }

            return fileData.ToArray();
        }

        /// <summary>
        /// Parses disk header to extract volume label.
        /// </summary>
        private void ParseHeader()
        {
            if (IsNative)
            {
                ParseHeaderNative();
                return;
            }

            byte[] headerSector = new byte[_disk!.BlockSize];
            _disk!.ReadBlock(BlockAddress.FromTrackSector((byte)_bamTrack, 0), headerSector);

            // Disk name location depends on format:
            // - D64/D71: 0x90-0x9F
            // - D81: 0x04-0x13
            int nameOffset = DiskNameOffset;
            _volumeLabel = PetsciiToAscii(headerSector, nameOffset, 16);

            // On a 1541-layout BAM (track 18), byte 3 bit 7 marks a double-sided 1571 disk.
            _isD71 = (_bamTrack == 18) && (headerSector[3] & 0x80) != 0;
        }

        /// <summary>
        /// Converts PETSCII string to ASCII.
        /// </summary>
        protected internal static string PetsciiToAscii(byte[] data, int offset, int length)
        {
            StringBuilder sb = new StringBuilder(length);

            for (int i = 0; i < length; i++)
            {
                byte b = data[offset + i];

                if (b == 0xA0)
                {
                    break; // Shifted space padding
                }

                if (b >= 0x41 && b <= 0x5A)
                {
                    sb.Append((char)b); // A-Z
                }
                else if (b >= 0xC1 && b <= 0xDA)
                {
                    sb.Append((char)(b - 0x80)); // Shifted lowercase -> uppercase
                }
                else if (b >= 0x20 && b <= 0x3F)
                {
                    sb.Append((char)b); // Numbers and symbols
                }
                else
                {
                    sb.Append('?'); // Unknown character
                }
            }

            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// Reads a sector whose track and sector came from a link on the disk itself.
        /// </summary>
        /// <remarks>
        /// A directory or file chain gives the next sector in the first two bytes of each sector. On a
        /// damaged disk, or a disk that is not CBM DOS at all (a C128 CP/M disk keeps its own data on the
        /// directory track), that link can point outside the disk. A real drive answers that with
        /// "66, ILLEGAL TRACK OR SECTOR" (one of the drive error messages in the Commodore 1541 user's
        /// guide), so the same is
        /// reported here, naming the link, instead of an argument error from the geometry code.
        /// </remarks>
        /// <param name="track">
        /// Track read from the link.
        /// </param>
        /// <param name="sector">
        /// Sector read from the link.
        /// </param>
        /// <param name="buffer">
        /// Receives the sector.
        /// </param>
        /// <exception cref="InvalidDataException">
        /// Thrown when <paramref name="track"/> and <paramref name="sector"/> name a sector that is not on
        /// this disk.
        /// </exception>
        private void ReadLinkedBlock(byte track, byte sector, Span<byte> buffer)
        {
            // The files of a partition stay inside it: the drive checks every link against its first and last track.
            int first = _isPartition ? _firstTrack : 1;
            int last = _isPartition ? _lastTrack : _disk!.GetBlockDeviceInfo().TrackCount;
            if (track < first || track > last || sector >= _disk!.GetBlocksPerTrack(track))
            {
                throw new InvalidDataException(
                    "66, ILLEGAL TRACK OR SECTOR: a link on the disk points to track " + track + " sector " + sector
                    + (_isPartition ? ", which is not in this partition" : ", which is not on this disk") + ". The disk is damaged or is not a CBM DOS disk.");
            }

            _disk.ReadBlock(BlockAddress.FromTrackSector(track, sector), buffer);
        }

        /// <summary>
        /// Gets file type string from type flags.
        /// </summary>
        protected static string GetFileTypeString(byte fileType)
        {
            return fileType switch
            {
                1 => "SEQ",
                2 => "PRG",
                3 => "USR",
                4 => "REL",
                5 => "CBM", // D81-specific subdirectory type
                _ => "DEL"
            };
        }

        private void EnsureInitialized()
        {
            if (_disk == null)
            {
                throw new InvalidOperationException("DOS filesystem not initialized");
            }
        }

        /// <summary>
        /// Internal directory entry structure.
        /// </summary>
        private sealed class CbmDirectoryEntry
        {
            public byte[] Raw { get; set; } = Array.Empty<byte>(); // the 30 bytes from the type byte
            public byte StartTrack { get; set; }
            public byte StartSector { get; set; }
            public string FileName { get; set; } = string.Empty;
            public ushort Blocks { get; set; }
            public string FileType { get; set; } = string.Empty;
            public bool Locked { get; set; }
        }
    }
}
