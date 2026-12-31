//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.BlockDevices;
using RetroIO.Storage.Formats.Drivers;
using RetroIO.Storage.Formats.FileSystems;
using RetroIO.Storage.Formats.Partitions;

namespace RetroIO.Storage.Formats.Cmd.Partitions
{
    /// <summary>
    /// Changes the partition table of a CMD hard disk, and makes a new one.
    /// </summary>
    /// <remarks>
    /// Partitions lie one after another. CMD's HD-TOOLS moves the later ones down when it deletes one ("in order to avoid the
    /// fragmentation of disk space", CMD HD user's manual, appendix A). Whether it can work with a gap is not known, so none is
    /// left here either.
    /// <para>
    /// The table of the devices is at 500h in the system area: four rows of 56 bytes, FFh when not used. The first entry is 0 and
    /// the second is the size of the disk in sectors, high byte in the second row, low byte in the last. After it come the device
    /// number at 5E1h and 5E4h, the partition that is selected at power-on at 5E2h and 5E3h, and the place of the partition table.
    /// Read in the BASIC program CREATE SYS V1.12 on CMD's utilities disk, and compared with a disk it made.
    /// </para>
    /// </remarks>
    internal sealed class CmdHdTableEditor
    {
        private const string NameId = "name";
        private const string TypeId = "type";
        private const int SectorSize = CmdHdPartitionTable.SectorSize;
        private const int DevicesOffset = 0x500;
        private const int DevicesInTable = 56;
        private const int DeviceNumberOffset = 0x5E1;
        private const int FirstPartitionOffset = 0x5E2;
        private const int MostPartitions = 254;
        private const int CopySize = 1024 * 1024;

        // What CREATE SYS takes when nothing else is chosen.
        private const uint NewSystemSector = 384;
        private const uint SystemSectors = 144;
        private const int TableInSystemArea = 0x10000;
        private const byte NewDeviceNumber = 12;

        /// <summary>
        /// The first sector after the system partition of a new disk.
        /// </summary>
        internal const uint FirstFreeSector = NewSystemSector + SystemSectors;

        // The kinds that hold files a C64 can use, and their sizes in sectors (CMD HD user's manual, chapter 4).
        private static readonly CmdHdPartitionType[] s_types = { CmdHdPartitionType.Native, CmdHdPartitionType.Emulation1541, CmdHdPartitionType.Emulation1571, CmdHdPartitionType.Emulation1581 };
        private static readonly uint[] s_smallest = { CmdHdDriver.NativeTrackSectors, 342, 683, 1600 };
        private static readonly uint[] s_largest = { 255 * CmdHdDriver.NativeTrackSectors, 342, 683, 1600 };

        private readonly Stream _image;
        private readonly CmdHdPartitionTable.Blocks _blocks;
        private readonly List<CmdHdPartition> _partitions;
        private readonly byte[] _devices = new byte[CmdHdPartitionTable.BlockSize];
        private readonly uint _sectors;
        private readonly string _problem;

        private CmdHdTableEditor(Stream image, CmdHdPartitionTable.Blocks blocks)
        {
            _image = image;
            _blocks = blocks;
            _partitions = CmdHdPartitionTable.EntriesOf(blocks);
            CmdHdPartitionTable.ReadAt(image, blocks.SystemArea + DevicesOffset, _devices);

            // The file can be longer than the disk it was made for, or shorter when more disks were joined to one.
            uint inFile = (uint)Math.Min(image.Length / SectorSize, 0xFFFFFF);
            uint listed = (uint)(_devices[DevicesInTable + 1] << 16 | _devices[2 * DevicesInTable + 1] << 8 | _devices[3 * DevicesInTable + 1]);
            _sectors = listed == 0 ? inFile : Math.Min(listed, inFile);
            _problem = FindProblem();
        }

        /// <summary>
        /// Reads the table of a disk.
        /// </summary>
        /// <param name="image">
        /// The whole disk.
        /// </param>
        /// <returns>
        /// The editor, or null when the disk has no system area.
        /// </returns>
        internal static CmdHdTableEditor? Read(Stream image)
        {
            CmdHdPartitionTable.Blocks? blocks = CmdHdPartitionTable.ReadBlocks(image);
            return blocks == null ? null : new CmdHdTableEditor(image, blocks);
        }

        private string FindProblem()
        {
            if (_partitions.Count == 0 || _partitions[0].Number != 0 || _partitions[0].StartSector * (long)SectorSize != _blocks.SystemArea || _partitions[0].SectorCount == 0)
            {
                return "The system partition is not where the partition table says, and the partitions are not changed";
            }

            List<CmdHdPartition> sorted = new List<CmdHdPartition>(_partitions);
            sorted.Sort((a, b) => a.StartSector.CompareTo(b.StartSector));
            for (int i = 0; i < sorted.Count; i++)
            {
                uint end = i + 1 < sorted.Count ? sorted[i + 1].StartSector : _sectors;
                if (sorted[i].SectorCount == 0 || sorted[i].StartSector + sorted[i].SectorCount > end)
                {
                    return $"Partition {sorted[i].Number} goes over another one or past the end of the disk, and the partitions are not changed";
                }
            }

            return string.Empty;
        }

        /// <summary>
        /// Describes the table. The system partition is not in it.
        /// </summary>
        /// <param name="hasFileSystem">
        /// Says whether the partition with a number can be opened.
        /// </param>
        /// <returns>
        /// The description.
        /// </returns>
        internal PartitionTableDescription Describe(Func<int, bool> hasFileSystem)
        {
            List<PartitionPiece> pieces = new List<PartitionPiece>();
            long first = 0;
            for (int i = 0; i < _partitions.Count; i++)
            {
                CmdHdPartition partition = _partitions[i];
                if (partition.Number == 0)
                {
                    first = (partition.StartSector + (long)partition.SectorCount) * SectorSize;
                    continue;
                }

                pieces.Add(new PartitionPiece
                {
                    Number = partition.Number,
                    Start = partition.StartSector * (long)SectorSize,
                    Size = partition.SectorCount * (long)SectorSize,
                    HasFileSystem = hasFileSystem(partition.Number),
                    CanFormat = WhyNotFormatted(partition).Length == 0,
                    Settings = new Dictionary<string, string> { { NameId, NameOf(partition) }, { TypeId, CmdHdDriver.TypeName(partition.Type) } },
                });
            }

            string[] types = new string[s_types.Length];
            PartitionSizeRule[] rules = new PartitionSizeRule[s_types.Length];
            for (int i = 0; i < types.Length; i++)
            {
                types[i] = CmdHdDriver.TypeName(s_types[i]);
                rules[i] = new PartitionSizeRule { Setting = TypeId, Value = types[i], Minimum = s_smallest[i] * (long)SectorSize, Maximum = s_largest[i] * (long)SectorSize, Step = s_smallest[i] * (long)SectorSize };
            }

            return new PartitionTableDescription
            {
                Name = "CMD hard disk",
                Version = VersionOf(),
                WhyNotChangeable = _problem,
                Pieces = PartitionPlanChecker.WithFreeRoom(pieces, first, _sectors * (long)SectorSize, SectorSize),
                MaximumPartitions = Math.Min(_blocks.Data.Count * CmdHdPartitionTable.EntriesInBlock - 1, MostPartitions),
                Step = SectorSize,
                MinimumSize = rules[0].Minimum,
                FirstByte = first,
                EndByte = _sectors * (long)SectorSize,
                Settings = new[]
                {
                    new OptionDescription { Id = NameId, Label = "Name", Kind = OptionKind.Text, Default = PartitionPlanChecker.FreeName("PART", 1, pieces, NameId, Array.Empty<string>()), MinLength = 1, MaxLength = CmdHdPartitionTable.NameLength, PrintableAsciiOnly = true, ForbiddenCharacters = CbmDosFileSystem.NotInPartitionNames },
                    new OptionDescription { Id = TypeId, Label = "Type", Kind = OptionKind.Choice, Default = types[0], Choices = types, ChoiceLabels = new[] { "Native, with folders - 64 KB to 16 MB", "As a 1541 disk - 171 KB", "As a 1571 disk - 342 KB", "As a 1581 disk - 800 KB" } },
                },
                NameSetting = NameId,
                SettingsThatLoseFiles = new[] { TypeId },
                FormatOptions = new[] { CommodoreDiskDriverProvider.DiskName, CommodoreDiskDriverProvider.DiskId },
                SizeRules = rules,
                NumbersStay = true,
                ClosesGaps = true,
            };
        }

        private static string NameOf(CmdHdPartition partition) => CbmDosFileSystem.PetsciiToAscii(partition.Name, 0, partition.Name.Length);

        private string VersionOf()
        {
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(_devices);
            for (int i = 0; i < _blocks.Data.Count; i++)
            {
                hash.AppendData(_blocks.Data[i]);
            }

            return Convert.ToHexString(hash.GetHashAndReset());
        }

        /// <summary>
        /// Finds a partition by its number.
        /// </summary>
        /// <param name="number">
        /// The number, from 1.
        /// </param>
        /// <returns>
        /// The partition, or null.
        /// </returns>
        internal CmdHdPartition? Find(int number) => number < 1 ? null : _partitions.Find(partition => partition.Number == number);

        /// <summary>
        /// Says why a partition cannot be formatted here.
        /// </summary>
        /// <param name="partition">
        /// The partition.
        /// </param>
        /// <returns>
        /// The reason, or an empty string when it can.
        /// </returns>
        internal string WhyNotFormatted(CmdHdPartition partition)
        {
            if (_problem.Length != 0)
            {
                return _problem;
            }

            // A CP/M partition would lose its CP/M directory, and what HD-TOOLS puts there is not known.
            return partition.Type != CmdHdPartitionType.Emulation1581Cpm && CmdHdDriver.LayoutOf(partition) != null
                ? string.Empty
                : $"{NameOf(partition)} is a {CmdHdDriver.TypeName(partition.Type)} partition, and that kind cannot be formatted here";
        }

        /// <summary>
        /// Writes a plan that was checked.
        /// </summary>
        /// <param name="plan">
        /// The plan.
        /// </param>
        /// <param name="table">
        /// The description it was checked against.
        /// </param>
        /// <param name="check">
        /// What the plan costs.
        /// </param>
        /// <param name="progress">
        /// Gets the part of the moving that is done.
        /// </param>
        internal void Write(PartitionPlan plan, PartitionTableDescription table, PartitionCheck check, IProgress<double>? progress)
        {
            for (int i = 0; i < check.MustBeFormatted.Count; i++)
            {
                RequireType(plan.Partitions[check.MustBeFormatted[i]], table);
            }

            long[] places = PartitionPlanChecker.PlacesAfter(table, plan);
            HashSet<int> empty = new HashSet<int>(check.MustBeFormatted);

            // First the partitions that lose their files go out of the table. From here on it never leads to files that were
            // overwritten, whenever writing stops.
            for (int i = 0; i < check.LosesFiles.Count; i++)
            {
                _blocks.Entry(check.LosesFiles[i]).Slice(CmdHdPartitionTable.TypeAt).Clear();
            }

            for (int i = 0; i < places.Length; i++)
            {
                if (!empty.Contains(i))
                {
                    PartitionPiece now = PartitionPlanChecker.Find(table, check.Numbers[i])!;
                    string name = PartitionPlanChecker.ValueOf(table.Settings[0], plan.Partitions[i], now);
                    if (name != now.Settings[NameId])
                    {
                        CbmDosFileSystem.WriteDiskName(_blocks.Entry(check.Numbers[i]).Slice(CmdHdPartitionTable.NameAt), name);
                    }
                }
            }

            WriteTable();
            MoveFiles(plan, places, check, empty, progress);

            // The new partitions are last. What was at their place before must not be taken for their files.
            for (int i = 0; i < check.MustBeFormatted.Count; i++)
            {
                int at = check.MustBeFormatted[i];
                WriteEntry(plan.Partitions[at], table, check.Numbers[at], places[at]);
            }

            PartitionStream.FlushToDisk(_image);
            WriteTable();
            ChooseFirstPartition(check);
        }

        private void MoveFiles(PartitionPlan plan, long[] places, PartitionCheck check, HashSet<int> empty, IProgress<double>? progress)
        {
            int[] order = new int[places.Length];
            long total = 0;
            for (int i = 0; i < order.Length; i++)
            {
                order[i] = i;
                total += !empty.Contains(i) && places[i] != plan.Partitions[i].Start ? plan.Partitions[i].Size : 0;
            }

            // From the lowest to the highest, each to a lower place, so nothing is overwritten that still has to move.
            Array.Sort(order, (a, b) => places[a].CompareTo(places[b]));
            byte[] buffer = new byte[CopySize];
            long done = 0;
            for (int i = 0; i < order.Length; i++)
            {
                PlannedPartition partition = plan.Partitions[order[i]];
                long to = places[order[i]];
                if (empty.Contains(order[i]) || to == partition.Start)
                {
                    continue;
                }

                for (long moved = 0; moved < partition.Size;)
                {
                    int count = (int)Math.Min(partition.Size - moved, buffer.Length);
                    _image.Position = partition.Start + moved;
                    _image.ReadExactly(buffer, 0, count);
                    _image.Position = to + moved;
                    _image.Write(buffer, 0, count);
                    moved += count;
                    done += count;
                    progress?.Report(done / (double)total);
                }

                PartitionStream.FlushToDisk(_image);
                CmdHdPartitionTable.WriteThree(_blocks.Entry(check.Numbers[order[i]]).Slice(CmdHdPartitionTable.StartAt), (uint)(to / SectorSize));
                WriteTable();
            }
        }

        private void WriteEntry(PlannedPartition wanted, PartitionTableDescription table, int number, long start)
        {
            PartitionPiece? now = PartitionPlanChecker.Find(table, wanted.Number);
            Span<byte> entry = _blocks.Entry(number);
            entry[CmdHdPartitionTable.TypeAt] = (byte)RequireType(wanted, table);
            CbmDosFileSystem.WriteDiskName(entry.Slice(CmdHdPartitionTable.NameAt), PartitionPlanChecker.ValueOf(table.Settings[0], wanted, now));
            CmdHdPartitionTable.WriteThree(entry.Slice(CmdHdPartitionTable.StartAt), (uint)(start / SectorSize));
            CmdHdPartitionTable.WriteThree(entry.Slice(CmdHdPartitionTable.SizeAt), (uint)(wanted.Size / SectorSize));
            CmdHdPartition partition = CmdHdPartitionTable.EntriesOf(_blocks).Find(made => made.Number == number)!;
            long header = CmdHdDriver.HeaderPlace(partition);
            if (header >= 0)
            {
                _image.Position = header;
                _image.Write(new byte[CmdHdPartitionTable.BlockSize], 0, CmdHdPartitionTable.BlockSize);
            }
        }

        // Also the kinds that are not offered: one that is on the disk can be made smaller. A kind that is not known cannot.
        private static CmdHdPartitionType RequireType(PlannedPartition wanted, PartitionTableDescription table)
        {
            string name = PartitionPlanChecker.ValueOf(table.Settings[1], wanted, PartitionPlanChecker.Find(table, wanted.Number));
            for (int i = (int)CmdHdPartitionType.Native; i <= (int)CmdHdPartitionType.Foreign; i++)
            {
                if (CmdHdDriver.TypeName((CmdHdPartitionType)i) == name)
                {
                    return (CmdHdPartitionType)i;
                }
            }

            throw new ArgumentException("A partition of this kind cannot be changed: " + name, nameof(wanted));
        }

        // The drive answers 74,DRIVE NOT READY when the partition it selects at power-on does not exist (measured with HD DOS
        // V1.92). When that one is deleted, the first of the others takes its place.
        private void ChooseFirstPartition(PartitionCheck check)
        {
            int lowest = MostPartitions + 1;
            for (int i = 0; i < check.Numbers.Count; i++)
            {
                if (check.Numbers[i] == _devices[FirstPartitionOffset - DevicesOffset])
                {
                    return;
                }

                lowest = Math.Min(lowest, check.Numbers[i]);
            }

            if (lowest <= MostPartitions)
            {
                byte[] both = { (byte)lowest, (byte)lowest };
                _image.Position = _blocks.SystemArea + FirstPartitionOffset;
                _image.Write(both, 0, both.Length);
                PartitionStream.FlushToDisk(_image);
            }
        }

        private void WriteTable()
        {
            for (int i = 0; i < _blocks.Data.Count; i++)
            {
                _image.Position = _blocks.Places[i];
                _image.Write(_blocks.Data[i], 0, _blocks.Data[i].Length);
            }

            PartitionStream.FlushToDisk(_image);
        }

        /// <summary>
        /// Writes the system area of a new disk, with one native partition after it.
        /// </summary>
        /// <remarks>
        /// As CREATE SYS leaves it, but without HD DOS, which belongs to CMD: the program REWRITE DOS puts it there.
        /// </remarks>
        /// <param name="disk">
        /// The empty disk.
        /// </param>
        /// <param name="name">
        /// The name of the partition.
        /// </param>
        /// <param name="sectors">
        /// Its size in sectors.
        /// </param>
        internal static void WriteNew(BlankBlockDevice disk, string name, uint sectors)
        {
            byte[] area = new byte[SystemSectors * SectorSize];
            Span<byte> devices = area.AsSpan(DevicesOffset, CmdHdPartitionTable.BlockSize);
            devices.Slice(0, 4 * DevicesInTable).Fill(0xFF);
            for (int row = 0; row < 4; row++)
            {
                devices[row * DevicesInTable] = 0;
            }

            devices[DevicesInTable + 1] = (byte)(disk.TotalBlocks >> 16);
            devices[2 * DevicesInTable + 1] = (byte)(disk.TotalBlocks >> 8);
            devices[3 * DevicesInTable + 1] = (byte)disk.TotalBlocks;
            byte[] settings = { NewDeviceNumber, 1, 1, NewDeviceNumber, 0x80, TableInSystemArea >> 16, (TableInSystemArea >> 8) & 0xFF };
            settings.CopyTo(area, DeviceNumberOffset);
            CmdHdPartitionTable.s_signature.CopyTo(area, CmdHdPartitionTable.SignatureOffset);

            CmdHdPartitionTable.Blocks blocks = new CmdHdPartitionTable.Blocks { SystemArea = NewSystemSector * SectorSize };
            for (int i = 0; i < CmdHdPartitionTable.MostBlocks; i++)
            {
                bool last = i == CmdHdPartitionTable.MostBlocks - 1;
                byte[] block = new byte[CmdHdPartitionTable.BlockSize];
                block[0] = last ? (byte)0 : (byte)1;
                block[1] = last ? (byte)0xFF : (byte)(i + 1);
                blocks.Data.Add(block);
            }

            NewEntry(blocks, 0, CmdHdPartitionType.System, "SYSTEM", NewSystemSector, SystemSectors);
            NewEntry(blocks, 1, CmdHdPartitionType.Native, name, FirstFreeSector, sectors);
            for (int i = 0; i < blocks.Data.Count; i++)
            {
                blocks.Data[i].CopyTo(area, TableInSystemArea + i * CmdHdPartitionTable.BlockSize);
            }

            for (uint i = 0; i < SystemSectors; i++)
            {
                disk.WriteBlock(BlockAddress.FromLBA(NewSystemSector + i), area.AsSpan((int)i * SectorSize, SectorSize));
            }
        }

        private static void NewEntry(CmdHdPartitionTable.Blocks blocks, int number, CmdHdPartitionType type, string name, uint start, uint sectors)
        {
            Span<byte> entry = blocks.Entry(number);
            entry[CmdHdPartitionTable.TypeAt] = (byte)type;
            CbmDosFileSystem.WriteDiskName(entry.Slice(CmdHdPartitionTable.NameAt), name);
            CmdHdPartitionTable.WriteThree(entry.Slice(CmdHdPartitionTable.StartAt), start);
            CmdHdPartitionTable.WriteThree(entry.Slice(CmdHdPartitionTable.SizeAt), sectors);
        }
    }
}
