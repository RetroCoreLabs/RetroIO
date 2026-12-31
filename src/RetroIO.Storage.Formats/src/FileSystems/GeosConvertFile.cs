//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace RetroIO.Storage.Formats.FileSystems
{
    /// <summary>
    /// A GEOS file in the one-file form the GEOS program CONVERT makes (.CVT), so it can be kept on a
    /// host or any other disk without loss.
    /// </summary>
    /// <remarks>
    /// <para><b>Why</b></para>
    /// A GEOS file is more than one chain of blocks. Its directory entry names an info block (icon,
    /// class, author), and a VLIR file (variable length indexed records) has an index block that
    /// names up to 127 records, each a chain of its own.
    /// <para><b>The file</b></para>
    /// Cut in pieces of 254 bytes, the data bytes of a disk block:
    ///  - piece 0: the 30 bytes of the directory entry (from the type byte), then the text
    ///    "PRG formatted GEOS file V1.0"; the rest has no meaning;
    ///  - piece 1: the info block;
    ///  - sequential file: the data;
    ///  - VLIR file: piece 2 is the index block with, in place of each record's track and sector, its
    ///    number of blocks and its last link byte; then the records in order. Every block is whole,
    ///    except that the file ends at the last byte in use of the last block.
    /// <para><b>Where this was read</b></para>
    /// Measured on four files from cbmfiles.com (two VLIR, two sequential), whose lengths come out to
    /// the byte. c1541 of VICE 3.9 writes the same from the same disk, but for "SEQ" instead of "PRG"
    /// on a sequential file; the measured sequential files say "PRG", so that is written here and both
    /// are read. The entry offsets are the OFF_ names in the GEOS source (inc/const.inc).
    /// </remarks>
    internal sealed class GeosConvertFile
    {
        internal const int BlockData = BlockChain.DataPerBlock;
        internal const int EntryLength = 30;
        internal const int RecordCount = 127;

        // In the directory entry, counted from the type byte.
        internal const int EntryNameOffset = 3;
        internal const int EntryInfoOffset = 19;
        internal const int EntryStructureOffset = 21;
        internal const int EntryGeosTypeOffset = 22;
        internal const int EntryBlocksOffset = 28;

        internal const byte VlirStructure = 1;

        private const string Signature = "PRG formatted GEOS file V1.0";
        private const int SignatureVersionLength = 25; // up to and with "V1."; the last digit is free

        internal GeosConvertFile(byte[] entry, byte[] info, BlockChain[] chains)
        {
            Entry = entry;
            Info = info;
            Chains = chains;
        }

        /// <summary>
        /// Gets the 30 bytes of the directory entry, from the type byte.
        /// </summary>
        internal byte[] Entry { get; }

        /// <summary>
        /// Gets the 254 data bytes of the info block.
        /// </summary>
        internal byte[] Info { get; }

        /// <summary>
        /// Gets the one chain of a sequential file, or the 127 records of a VLIR file.
        /// </summary>
        internal BlockChain[] Chains { get; }

        internal bool IsVlir => Entry[EntryStructureOffset] == VlirStructure;

        /// <summary>
        /// Gets the blocks the file takes on a disk: info block, index block and data.
        /// </summary>
        internal int TotalBlocks
        {
            get
            {
                int blocks = IsVlir ? 2 : 1;
                for (int i = 0; i < Chains.Length; i++)
                {
                    blocks += Chains[i].Blocks;
                }

                return blocks;
            }
        }

        /// <summary>
        /// Says whether an info block is one: every GEOS icon is 3 bytes wide and 21 lines high, stored
        /// as a bitmap (BFh).
        /// </summary>
        internal static bool IsInfoBlock(ReadOnlySpan<byte> data)
        {
            return data[0] == 3 && data[1] == 21 && data[2] == 0xBF;
        }

        internal byte[] ToBytes()
        {
            int head = IsVlir ? 3 : 2;
            int lastChain = -1;
            int blocks = 0;
            for (int i = 0; i < Chains.Length; i++)
            {
                if (Chains[i].Blocks > 0)
                {
                    lastChain = i;
                    blocks += Chains[i].Blocks;
                }
            }

            int length = (head + blocks) * BlockData;
            if (lastChain >= 0)
            {
                length -= BlockData - UsedInLastBlock(Chains[lastChain].Last);
            }

            byte[] file = new byte[length];
            Entry.CopyTo(file, 0);
            Encoding.ASCII.GetBytes(Signature).CopyTo(file, EntryLength);
            Info.CopyTo(file, BlockData);
            int at = head * BlockData;
            for (int i = 0; i < Chains.Length; i++)
            {
                if (IsVlir)
                {
                    file[2 * BlockData + i * 2] = (byte)Chains[i].Blocks;
                    file[2 * BlockData + i * 2 + 1] = Chains[i].Last;
                }

                int count = Math.Min(Chains[i].Data.Length, length - at);
                Array.Copy(Chains[i].Data, 0, file, at, count);
                at += count;
            }

            return file;
        }

        /// <summary>
        /// Reads a .CVT file. Anything that is not a whole, sound one gives false, so the caller can
        /// store it as the plain bytes it is.
        /// </summary>
        internal static bool TryParse(byte[] file, [NotNullWhen(true)] out GeosConvertFile? geos)
        {
            geos = null;
            if (file.Length < 2 * BlockData || !HasSignature(file))
            {
                return false;
            }

            byte[] entry = file.AsSpan(0, EntryLength).ToArray();
            byte[] info = file.AsSpan(BlockData, BlockData).ToArray();
            int type = entry[0] & 0x0F;
            byte structure = entry[EntryStructureOffset];
            if (type > 3 || entry[EntryGeosTypeOffset] == 0 || structure > VlirStructure || !IsInfoBlock(info))
            {
                return false;
            }

            BlockChain[]? chains = structure == VlirStructure ? ReadRecords(file) : new[] { BlockChain.FromBytes(file.AsSpan(2 * BlockData)) };
            if (chains == null)
            {
                return false;
            }

            geos = new GeosConvertFile(entry, info, chains);
            return true;
        }

        private static bool HasSignature(byte[] file)
        {
            string text = Encoding.ASCII.GetString(file, EntryLength, SignatureVersionLength + 2);
            string rest = Signature.Substring(3, SignatureVersionLength - 1);
            return (text.StartsWith("PRG", StringComparison.Ordinal) || text.StartsWith("SEQ", StringComparison.Ordinal))
                && string.CompareOrdinal(text, 3, rest, 0, rest.Length) == 0;
        }

        private static BlockChain[]? ReadRecords(byte[] file)
        {
            int at = 3 * BlockData;
            if (file.Length < at)
            {
                return null;
            }

            BlockChain[] records = new BlockChain[RecordCount];
            int end = at;
            for (int i = 0; i < RecordCount; i++)
            {
                int blocks = file[2 * BlockData + i * 2];
                byte last = file[2 * BlockData + i * 2 + 1];
                byte[] data = new byte[blocks * BlockData];
                if (blocks > 0)
                {
                    // Only the last record may stop short of a whole block, at its last byte in use.
                    end = at + (blocks - 1) * BlockData + UsedInLastBlock(last);
                    if (file.Length < end)
                    {
                        return null;
                    }

                    Array.Copy(file, at, data, 0, Math.Min(data.Length, file.Length - at));
                    at += data.Length;
                }

                records[i] = new BlockChain(data, blocks, last);
            }

            // A transfer program may have filled up the last block. More than that is not this format.
            return file.Length - end < BlockData ? records : null;
        }

        private static int UsedInLastBlock(byte last) => Math.Max(0, last - 1);
    }
}
