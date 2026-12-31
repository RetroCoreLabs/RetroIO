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

namespace RetroIO.Storage.Formats.FileSystems
{
    /// <summary>
    /// GEOS files on a CBM DOS disk. They are read and written as one .CVT file, see
    /// <see cref="GeosConvertFile"/>, because the plain chain of the directory entry is only part of one.
    /// </summary>
    public partial class CbmDosFileSystem
    {
        // Longer than any chain on the disk (3200 blocks on a 1581): the chain is a loop.
        private int LongestChain => IsNative ? _lastTrack * SectorsPerTrackNative : 3200;

        // What the directory entry alone says: a GEOS file type and a pointer to an info block. The same
        // bytes mean other things in a REL entry (side sectors, record length).
        private static bool HasGeosFields(ReadOnlySpan<byte> entry)
        {
            int type = entry[0] & 0x07;
            return type < 4 && entry[GeosConvertFile.EntryGeosTypeOffset] != 0 && entry[GeosConvertFile.EntryInfoOffset] != 0;
        }

        private static bool IsVlir(ReadOnlySpan<byte> entry) => entry[GeosConvertFile.EntryStructureOffset] == GeosConvertFile.VlirStructure;

        // The info block is looked at as well as the entry, because other programs may leave anything in
        // those entry bytes.
        private bool HasInfoBlock(ReadOnlySpan<byte> entry)
        {
            if (!HasGeosFields(entry))
            {
                return false;
            }

            byte track = entry[GeosConvertFile.EntryInfoOffset];
            byte sector = entry[GeosConvertFile.EntryInfoOffset + 1];
            if (track > _disk!.GetBlockDeviceInfo().TrackCount || sector >= _disk.GetBlocksPerTrack(track))
            {
                return false;
            }

            byte[] block = new byte[_disk.BlockSize];
            _disk.ReadBlock(BlockAddress.FromTrackSector(track, sector), block);
            return GeosConvertFile.IsInfoBlock(block.AsSpan(2));
        }

        // Before a file is read or freed. An entry that says VLIR without an info block is refused:
        // following its chain as a plain file would lose the records without a word.
        private bool IsGeos(CbmDirectoryEntry entry)
        {
            bool geos = HasInfoBlock(entry.Raw);
            if (!geos && HasGeosFields(entry.Raw) && IsVlir(entry.Raw))
            {
                throw new InvalidDataException($"{entry.FileName} is marked as a GEOS VLIR file, but its info block is not one");
            }

            return geos;
        }

        private void SetGeosProperties(FileMetadata metadata, ReadOnlySpan<byte> entry)
        {
            bool geos = HasInfoBlock(entry);
            metadata.SetProperty("Geos", geos);
            if (geos)
            {
                metadata.SetProperty("GeosStructure", IsVlir(entry) ? "VLIR" : "sequential");
            }
        }

        private GeosConvertFile ReadGeosFile(CbmDirectoryEntry entry)
        {
            byte[] block = new byte[_disk!.BlockSize];
            ReadLinkedBlock(entry.Raw[GeosConvertFile.EntryInfoOffset], entry.Raw[GeosConvertFile.EntryInfoOffset + 1], block);
            byte[] info = block.AsSpan(2).ToArray();
            if (!IsVlir(entry.Raw))
            {
                return new GeosConvertFile(entry.Raw, info, new[] { ReadChain(entry.StartTrack, entry.StartSector) });
            }

            ReadLinkedBlock(entry.StartTrack, entry.StartSector, block);
            BlockChain[] records = new BlockChain[GeosConvertFile.RecordCount];
            for (int i = 0; i < records.Length; i++)
            {
                byte track = block[2 + i * 2];
                byte sector = block[2 + i * 2 + 1];
                records[i] = track == 0 ? new BlockChain(Array.Empty<byte>(), 0, sector) : ReadChain(track, sector);
                if (records[i].Blocks > 255)
                {
                    throw new IOException($"{entry.FileName}: record {i} has {records[i].Blocks} blocks; a .CVT file holds at most 255 in a record");
                }
            }

            return new GeosConvertFile(entry.Raw, info, records);
        }

        // Reads a chain with every block whole, so the bytes after the end of the data are kept as well.
        private BlockChain ReadChain(byte track, byte sector)
        {
            List<byte> data = new List<byte>();
            byte[] block = new byte[_disk!.BlockSize];
            int blocks = 0;
            while (track != 0)
            {
                if (blocks == LongestChain)
                {
                    throw new InvalidDataException("A chain of blocks leads back into itself");
                }

                ReadLinkedBlock(track, sector, block);
                data.AddRange(block.AsSpan(2).ToArray());
                blocks++;
                track = block[0];
                sector = block[1];
            }

            return new BlockChain(data.ToArray(), blocks, sector);
        }

        // Frees every block of a GEOS file: info block, index block and all records, or the one chain.
        private void FreeGeosFile(CbmDirectoryEntry entry)
        {
            if (IsVlir(entry.Raw))
            {
                byte[] index = new byte[_disk!.BlockSize];
                ReadLinkedBlock(entry.StartTrack, entry.StartSector, index);
                for (int i = 0; i < GeosConvertFile.RecordCount; i++)
                {
                    FreeChain(index[2 + i * 2], index[2 + i * 2 + 1]);
                }

                FreeSector(entry.StartTrack, entry.StartSector);
            }
            else
            {
                FreeChain(entry.StartTrack, entry.StartSector);
            }

            FreeSector(entry.Raw[GeosConvertFile.EntryInfoOffset], entry.Raw[GeosConvertFile.EntryInfoOffset + 1]);
        }

        // Writes a GEOS file into the blocks given (info, then index for VLIR, then the data in order)
        // and returns its directory entry.
        private byte[] WriteGeosBlocks(GeosConvertFile file, byte[] nameField, byte[] tracks, byte[] sectors)
        {
            byte[] block = new byte[_disk!.BlockSize];
            block[1] = 0xFF;
            file.Info.CopyTo(block, 2);
            _disk!.WriteBlock(BlockAddress.FromTrackSector(tracks[0], sectors[0]), block);

            int next = file.IsVlir ? 2 : 1;
            byte[] index = new byte[_disk!.BlockSize];
            index[1] = 0xFF;
            for (int c = 0; c < file.Chains.Length; c++)
            {
                BlockChain chain = file.Chains[c];
                if (file.IsVlir)
                {
                    index[2 + c * 2] = chain.Blocks > 0 ? tracks[next] : (byte)0;
                    index[2 + c * 2 + 1] = chain.Blocks > 0 ? sectors[next] : chain.Last;
                }

                WriteChain(chain, tracks, sectors, next);
                next += chain.Blocks;
            }

            if (file.IsVlir)
            {
                _disk!.WriteBlock(BlockAddress.FromTrackSector(tracks[1], sectors[1]), index);
            }

            byte[] entry = (byte[])file.Entry.Clone();
            entry[0] |= 0x80; // closed
            entry[1] = tracks[1]; // the index block, or the first data block
            entry[2] = sectors[1];
            nameField.CopyTo(entry, GeosConvertFile.EntryNameOffset);
            entry[GeosConvertFile.EntryInfoOffset] = tracks[0];
            entry[GeosConvertFile.EntryInfoOffset + 1] = sectors[0];
            entry[GeosConvertFile.EntryBlocksOffset] = (byte)file.TotalBlocks;
            entry[GeosConvertFile.EntryBlocksOffset + 1] = (byte)(file.TotalBlocks >> 8);
            return entry;
        }

        // Writes the blocks of one chain, linked, into the places from index first on.
        private void WriteChain(BlockChain chain, byte[] tracks, byte[] sectors, int first)
        {
            byte[] block = new byte[_disk!.BlockSize];
            for (int i = 0; i < chain.Blocks; i++)
            {
                bool last = i == chain.Blocks - 1;
                block[0] = last ? (byte)0 : tracks[first + i + 1];
                block[1] = last ? chain.Last : sectors[first + i + 1];
                Array.Copy(chain.Data, i * GeosConvertFile.BlockData, block, 2, GeosConvertFile.BlockData);
                _disk!.WriteBlock(BlockAddress.FromTrackSector(tracks[first + i], sectors[first + i]), block);
            }
        }

        // The 16 name bytes for a GEOS file. GEOS keeps names in ASCII with small letters, so the bytes in
        // the .CVT file are used when they are the name asked for, whatever its capitals.
        private static byte[] GeosNameField(GeosConvertFile file, string path)
        {
            byte[] field = file.Entry.AsSpan(GeosConvertFile.EntryNameOffset, 16).ToArray();
            string name = path.TrimStart('/').Trim();
            if (string.Equals(EntryName(file.Entry), name, StringComparison.OrdinalIgnoreCase))
            {
                return field;
            }

            Array.Fill(field, (byte)0xA0);
            for (int i = 0; i < name.Length; i++)
            {
                if (name[i] < ' ' || name[i] > '~')
                {
                    throw new ArgumentException($"Illegal character in GEOS file name: '{name[i]}'");
                }

                field[i] = (byte)name[i];
            }

            return field;
        }

        // The name in a directory entry (from its type byte): PETSCII, or ASCII for a GEOS file.
        private static string EntryName(ReadOnlySpan<byte> entry)
        {
            byte[] field = entry.Slice(GeosConvertFile.EntryNameOffset, 16).ToArray();
            if (!HasGeosFields(entry))
            {
                return PetsciiToAscii(field, 0, field.Length);
            }

            StringBuilder name = new StringBuilder(field.Length);
            for (int i = 0; i < field.Length && field[i] != 0xA0; i++)
            {
                name.Append(field[i] >= 0x20 && field[i] <= 0x7E ? ((char)field[i]).ToString() : PetsciiToAscii(field, i, 1));
            }

            return name.ToString().TrimEnd();
        }
    }
}
