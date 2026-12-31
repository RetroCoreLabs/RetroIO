//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.FileSystems
{
    /// <summary>
    /// Partitions of a 1581 disk. A partition is a range of blocks with a directory entry of type CBM. When it
    /// is formatted it is a small 1581 disk of its own: header, BAM and directory on its first track, laid out
    /// as on track 40 of the whole disk.
    /// </summary>
    /// <remarks>
    /// So the same class reads and writes it, given the partition's tracks. A path such as <c>/PART/FILE</c>
    /// is passed on to the partition; partitions inside a partition work the same way.
    /// <para><b>Which partitions are directories</b></para>
    ///  - it starts at sector 0, takes whole tracks and at least three of them;
    ///  - it does not hold the directory track of the disk around it;
    ///  - its first sector is a 1581 header that points to its own track. The directory entry does not say
    ///    whether a partition was ever formatted.
    ///
    /// Any other partition is only a protected area. It is listed as a file of type CBM and cannot be opened.
    /// <para><b>Where this was read</b></para>
    /// VICE manual, 17.8.4; 1581 DOS source, part.src (select), verdir.src (calcpar) and newdsk.src (format).
    /// c1541 of VICE 3.9 formats a partition with the same bytes.
    /// </remarks>
    public partial class CbmDosFileSystem
    {
        private const int PartitionType = 5;
        private const int SectorsPerTrackD81 = 40;
        private const int SmallestSubdirectory = 3; // tracks

        // The path of the directory this instance reads, such as "/PART"; empty for the first one of the disk.
        private readonly string _path = string.Empty;

        private readonly bool _isPartition;

        private CbmDosFileSystem(IBlockDevice disk, int firstTrack, int lastTrack, string path, bool dated)
        {
            _disk = disk;
            _directoryTrack = firstTrack;
            _bamTrack = firstTrack;
            _firstTrack = firstTrack;
            _lastTrack = lastTrack;
            _path = path;
            _isPartition = true;
            IsD81 = true;
            _dated = dated;
            ParseHeader();
        }

        // Finds the 1581 partition or native folder a path goes into; rest is the path inside it, with a leading
        // slash. False when the path is in this directory. A slash is allowed in a CBM name, so only the name
        // of a directory before a slash counts.
        private bool EnterDirectory(string? path, [NotNullWhen(true)] out CbmDosFileSystem? directory, out string rest)
        {
            directory = null;
            rest = string.Empty;
            if ((!IsD81 && !IsNative) || path == null)
            {
                return false;
            }

            string name = path.TrimStart('/');
            for (int slash = name.IndexOf('/'); slash > 0; slash = name.IndexOf('/', slash + 1))
            {
                CbmDirectoryEntry? entry = FindEntry(name.Substring(0, slash));
                if (entry == null || (entry.FileType != "CBM" && entry.FileType != "DIR"))
                {
                    continue;
                }

                if (IsNative)
                {
                    directory = EnterNative(entry);
                    rest = name.Substring(slash);
                    return true;
                }

                if (!IsSubdirectory(entry.Raw))
                {
                    throw new IOException($"{entry.FileName} is a 1581 partition that is not formatted as a directory");
                }

                directory = new CbmDosFileSystem(_disk!, entry.StartTrack, LastTrack(entry.Raw), _path + "/" + entry.PathName, _dated);
                rest = name.Substring(slash);
                return true;
            }

            return false;
        }

        // Whether a directory entry, from its type byte, is a folder or a partition that can be opened.
        private bool IsSubdirectory(ReadOnlySpan<byte> entry)
        {
            if (IsNative)
            {
                return (entry[0] & 0x07) == NativeDirectoryType;
            }

            if (!CanHoldFiles(entry))
            {
                return false;
            }

            int track = entry[1];
            byte[] header = new byte[_disk!.BlockSize];
            _disk.ReadBlock(BlockAddress.FromTrackSector((byte)track, 0), header);
            return header[0] == track && header[1] == 3 && header[2] == 0x44; // 'D', the 1581 format
        }

        // Whether an entry is a 1581 partition that is a folder once it is formatted.
        private bool CanHoldFiles(ReadOnlySpan<byte> entry)
        {
            int track = entry[1];
            int blocks = BlocksOf(entry);
            if (!IsD81 || (entry[0] & 0x07) != PartitionType || entry[2] != 0
                || blocks % SectorsPerTrackD81 != 0 || blocks < SmallestSubdirectory * SectorsPerTrackD81)
            {
                return false;
            }

            int last = LastTrack(entry);
            return track >= _firstTrack && last <= _lastTrack && (track > _directoryTrack || last < _directoryTrack);
        }

        private static int BlocksOf(ReadOnlySpan<byte> entry) => entry[GeosConvertFile.EntryBlocksOffset] | entry[GeosConvertFile.EntryBlocksOffset + 1] << 8;

        private static int LastTrack(ReadOnlySpan<byte> entry) => entry[1] + BlocksOf(entry) / SectorsPerTrackD81 - 1;
    }
}
