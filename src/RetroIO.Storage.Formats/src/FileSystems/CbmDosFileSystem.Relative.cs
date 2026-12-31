//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.FileSystems
{
    /// <summary>
    /// Relative (REL) files: a data chain like any other file, a record length in the directory entry, and
    /// side sectors that list where every data block is, so the drive can go straight to a record.
    /// </summary>
    /// <remarks>
    /// <para><b>Side sector</b></para>
    ///  - 0-1: link to the next side sector; in the last one 0 and the index of its last byte in use;
    ///  - 2: its number in the group, 0 to 5; 3: the record length;
    ///  - 4-15: track and sector of all (up to six) side sectors of the group;
    ///  - 16-255: track and sector of 120 data blocks.
    /// <para><b>Super side sector, 1581 and native partitions only</b></para>
    ///  - 0-1: the first side sector; 2: FEh; from 3: the first side sector of each group.
    ///
    /// The last side sector of a group links to the first of the next group, so all of them, the super side
    /// sector included, are one chain, and that is how the drive frees them (1581 DOS source, scrtch.src).
    /// <para><b>Where this was read</b></para>
    /// VICE manual, chapter 17 (D64 and D81 formats); 1581 DOS source, newss.src and equate.src. Files made
    /// by c1541 of VICE 3.9 on a D64, a D81 and a native partition have the same bytes.
    /// </remarks>
    public partial class CbmDosFileSystem
    {
        internal const int LongestRecord = 254;

        private const int RelativeType = 4;
        private const int EntrySideSectorOffset = 19; // in the directory entry, from the type byte
        private const int EntryRecordLengthOffset = 21;
        private const int PointersPerSideSector = 120;
        private const int SideSectorsPerGroup = 6;
        private const int FirstPointerOffset = 16;
        private const byte SuperSideSectorMark = 0xFE;

        private static bool IsRelative(CbmDirectoryEntry entry) => (entry.Raw[0] & 0x07) == RelativeType;

        private static void SetRecordLength(FileMetadata metadata, ReadOnlySpan<byte> entry)
        {
            if ((entry[0] & 0x07) == RelativeType)
            {
                metadata.SetProperty("RecordLength", (int)entry[EntryRecordLengthOffset]);
            }
        }

        private bool HasSuperSideSector => IsD81 || IsNative;

        // The number of side sectors, the super side sector included.
        private int SideSectorCount(int dataBlocks)
        {
            int count = (dataBlocks + PointersPerSideSector - 1) / PointersPerSideSector;
            if (HasSuperSideSector)
            {
                return count + 1;
            }

            if (count > SideSectorsPerGroup)
            {
                throw new IOException($"A REL file on this disk type holds at most {SideSectorsPerGroup * PointersPerSideSector} blocks, not {dataBlocks}");
            }

            return count;
        }

        // Writes the side sectors of a file whose data blocks are the first dataBlocks places given; the
        // side sectors get the places after them.
        private void WriteSideSectors(byte[] tracks, byte[] sectors, int dataBlocks, byte recordLength)
        {
            int first = dataBlocks;
            if (HasSuperSideSector)
            {
                first++;
                byte[] super = new byte[_disk!.BlockSize];
                super[0] = tracks[first];
                super[1] = sectors[first];
                super[2] = SuperSideSectorMark;
                for (int i = first, at = 3; i < tracks.Length; i += SideSectorsPerGroup, at += 2)
                {
                    super[at] = tracks[i];
                    super[at + 1] = sectors[i];
                }

                _disk.WriteBlock(BlockAddress.FromTrackSector(tracks[dataBlocks], sectors[dataBlocks]), super);
            }

            int count = tracks.Length - first;
            for (int i = 0; i < count; i++)
            {
                byte[] block = new byte[_disk!.BlockSize];
                int data = i * PointersPerSideSector;
                int pointers = Math.Min(PointersPerSideSector, dataBlocks - data);
                bool last = i == count - 1;
                block[0] = last ? (byte)0 : tracks[first + i + 1];
                block[1] = last ? (byte)(FirstPointerOffset + pointers * 2 - 1) : sectors[first + i + 1];
                block[2] = (byte)(i % SideSectorsPerGroup);
                block[3] = recordLength;
                int group = first + i - i % SideSectorsPerGroup;
                for (int j = 0; j < SideSectorsPerGroup && group + j < tracks.Length; j++)
                {
                    block[4 + j * 2] = tracks[group + j];
                    block[4 + j * 2 + 1] = sectors[group + j];
                }

                for (int j = 0; j < pointers; j++)
                {
                    block[FirstPointerOffset + j * 2] = tracks[data + j];
                    block[FirstPointerOffset + j * 2 + 1] = sectors[data + j];
                }

                _disk.WriteBlock(BlockAddress.FromTrackSector(tracks[first + i], sectors[first + i]), block);
            }
        }
    }
}
