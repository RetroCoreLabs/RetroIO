//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using RetroIO.Storage.Core;
using static RetroIO.Storage.Local.Amiga.Partitions.AmigaPartitionTable;

namespace RetroIO.Storage.Local.Amiga.Partitions
{
    /// <summary>
    /// Changes the partition table of an Amiga hard disk that has one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only the partitions are changed. The other lists of the table (bad blocks, file systems, the start-up program of the drive)
    /// stay where they are, and so does every field that is not known here. All of the table is read first: when a list cannot
    /// be followed to its end, it is not known which blocks are in use, and the table is not changed.
    /// </para>
    /// <para>
    /// The new partition blocks go into blocks of the reserved area that nothing uses, and the Rigid Disk Block, which points at
    /// them, is written last. So the disk has either the old table or the new one, also when writing stops halfway.
    /// </para>
    /// <para>
    /// Layout: <c>rigid-disk-block.md</c> of the Amiga Internals documents.
    /// </para>
    /// </remarks>
    internal sealed class AmigaTableEditor
    {
        internal const string DeviceName = "deviceName";
        internal const string FileSystem = "fileSystem";
        internal const string Bootable = "bootable";
        internal const string BootPriority = "bootPriority";

        private const uint BadBlockId = 0x42414442;     // BADB
        private const uint FileSystemId = 0x46534844;   // FSHD
        private const uint LoadSegmentId = 0x4C534547;  // LSEG
        private const uint DosType = 0x444F5300;        // DOS\0
        private const int MostTableBlocks = 65536;      // the sizes in a faulty table must not decide how long this takes
        private const int NextAt = 16;
        private const int DefaultLongs = 16;            // a DOS environment vector up to and with the file system type

        private readonly Stream _image;
        private readonly uint _rigidDiskAt;
        private readonly byte[] _rigidDisk;
        private readonly List<byte[]> _partitionBlocks = new List<byte[]>();
        private readonly IReadOnlyList<AmigaPartition> _partitions;
        private readonly List<uint> _fileSystemTypes = new List<uint>();
        private readonly HashSet<uint> _otherBlocks = new HashSet<uint>();
        private readonly List<uint> _freeBlocks = new List<uint>();
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly string _problem;
        private uint _highestBlock;                     // the last block the table uses now

        private AmigaTableEditor(Stream image, uint rigidDiskAt, byte[] rigidDisk)
        {
            _image = image;
            _rigidDiskAt = rigidDiskAt;
            _rigidDisk = rigidDisk;
            _partitions = AmigaPartitionTable.Read(image)!.Partitions;
            _hash.AppendData(rigidDisk);
            _problem = ReadLists();
            Version = Convert.ToHexString(_hash.GetHashAndReset());
        }

        private string Version { get; }

        /// <summary>
        /// Reads the table of a disk.
        /// </summary>
        /// <param name="image">
        /// The whole disk.
        /// </param>
        /// <returns>
        /// The table, or null when the disk has none.
        /// </returns>
        internal static AmigaTableEditor? Read(Stream image)
        {
            byte[] block = new byte[SectorSize];
            for (uint i = 0; i < LocationLimit; i++)
            {
                if (ReadAt(image, (long)i * SectorSize, block) && IsRigidDiskBlock(block))
                {
                    return new AmigaTableEditor(image, i, block);
                }
            }

            return null;
        }

        private uint Heads => Long(_rigidDisk, 72);

        private uint Sectors => Long(_rigidDisk, 68);

        private long CylinderBytes => checked((long)Heads * Sectors * SectorSize);

        // Fills the lists, and gives why the table cannot be changed, or an empty string.
        private string ReadLists()
        {
            if (Long(_rigidDisk, 16) != SectorSize)
            {
                return "The partition table uses blocks of another size than 512 bytes, and is not changed here";
            }

            HashSet<uint> partitionBlocks = new HashSet<uint>();
            List<byte[]> fileSystems = new List<byte[]>();
            bool good = Follow(Long(_rigidDisk, 28), PartitionId, partitionBlocks, _partitionBlocks)
                && Follow(Long(_rigidDisk, 24), BadBlockId, _otherBlocks, null)
                && Follow(Long(_rigidDisk, 32), FileSystemId, _otherBlocks, fileSystems)
                && Follow(Long(_rigidDisk, 36), LoadSegmentId, _otherBlocks, null);
            for (int i = 0; good && i < fileSystems.Count; i++)
            {
                _fileSystemTypes.Add(Long(fileSystems[i], 32));
                good = Follow(Long(fileSystems[i], 72), LoadSegmentId, _otherBlocks, null);
            }

            _highestBlock = HighestOf(_otherBlocks, HighestOf(partitionBlocks, _rigidDiskAt));
            if (!good || _otherBlocks.Overlaps(partitionBlocks))
            {
                return "A part of the partition table is damaged, so it is not known which blocks are in use; it is not changed";
            }

            if (!HasGeometry)
            {
                return "The partition table gives a disk size that is not possible, and is not changed";
            }

            long firstUsed = FirstCylinder * CylinderBytes / SectorSize;
            for (int i = 0; i < _partitions.Count; i++)
            {
                firstUsed = Math.Min(firstUsed, _partitions[i].Start / SectorSize);
            }

            long last = Math.Min(Long(_rigidDisk, 132), firstUsed - 1);
            for (long i = Long(_rigidDisk, 128); i <= last && _freeBlocks.Count < MostTableBlocks; i++)
            {
                if (i != _rigidDiskAt && !_otherBlocks.Contains((uint)i) && !partitionBlocks.Contains((uint)i))
                {
                    _freeBlocks.Add((uint)i);
                }
            }

            return _freeBlocks.Count == 0 ? "There is no free block in the area of the partition table, so it cannot be changed" : string.Empty;
        }

        private static uint HighestOf(HashSet<uint> blocks, uint highest)
        {
            uint[] numbers = new uint[blocks.Count];
            blocks.CopyTo(numbers);
            for (int i = 0; i < numbers.Length; i++)
            {
                highest = Math.Max(highest, numbers[i]);
            }

            return highest;
        }

        // A list ends at "none". A block that is not what it should be, or that comes twice, makes the list bad.
        private bool Follow(uint next, uint id, HashSet<uint> used, List<byte[]>? blocks)
        {
            while (next != None)
            {
                byte[] block = new byte[SectorSize];
                if (used.Count == MostTableBlocks || !ReadAt(_image, (long)next * SectorSize, block) || !IsBlock(block, id) || !used.Add(next))
                {
                    return false;
                }

                _hash.AppendData(block);
                blocks?.Add(block);
                next = Long(block, NextAt);
            }

            return true;
        }

        // Whether the size of the disk in the table is possible: a cylinder of less than 2 GB, and room for partitions.
        private bool HasGeometry
        {
            get
            {
                ulong cylinder = (ulong)Heads * Sectors;
                return cylinder != 0 && cylinder <= int.MaxValue / SectorSize && Long(_rigidDisk, 16) == SectorSize && EndCylinder > FirstCylinder;
            }
        }

        private long FirstCylinder => Long(_rigidDisk, 136);

        // The file can be shorter than the disk it stands for; then only what is there is used.
        private long EndCylinder => Math.Min((long)Long(_rigidDisk, 140) + 1, _image.Length / CylinderBytes);

        /// <summary>
        /// Describes the table.
        /// </summary>
        /// <param name="hasFileSystem">
        /// Says whether the partition with a number can be opened.
        /// </param>
        /// <returns>
        /// The description.
        /// </returns>
        internal PartitionTableDescription Describe(Func<int, bool> hasFileSystem)
        {
            List<PartitionPiece> partitions = new List<PartitionPiece>();
            for (int i = 0; i < _partitions.Count; i++)
            {
                AmigaPartition partition = _partitions[i];
                partitions.Add(new PartitionPiece
                {
                    Number = partition.Number,
                    Start = partition.Start,
                    Size = partition.Size,
                    HasFileSystem = hasFileSystem(partition.Number),
                    CanFormat = WhyNotFormatted(partition).Length == 0,
                    Settings = new Dictionary<string, string>
                    {
                        { DeviceName, partition.Name },
                        { FileSystem, partition.TypeName },
                        { Bootable, partition.IsBootable ? "true" : "false" },
                        { BootPriority, partition.BootPriority.ToString(CultureInfo.InvariantCulture) },
                    },
                });
            }

            bool possible = HasGeometry;
            long step = possible ? CylinderBytes : SectorSize;
            long first = possible ? FirstCylinder * step : 0;
            long end = possible ? EndCylinder * step : 0; // no free room is shown when it is not known where it is
            return new PartitionTableDescription
            {
                Name = "Amiga (Rigid Disk Block)",
                Version = Version,
                WhyNotChangeable = _problem,
                Pieces = PartitionPlanChecker.WithFreeRoom(partitions, first, end, step),
                MaximumPartitions = _freeBlocks.Count,
                Step = step,
                MinimumSize = (SmallestBlocks * SectorSize + step - 1) / step * step,
                FirstByte = first,
                EndByte = end,
                Settings = DescribeSettings(),
                NameSetting = DeviceName,
                SettingsThatLoseFiles = new[] { FileSystem },
                FormatOptions = new[] { Drivers.AmigaFloppyDriverProvider.DiskName },
            };
        }

        // Boot blocks, root block, bitmap block, and room for one small file.
        private const long SmallestBlocks = 8;

        private OptionDescription[] DescribeSettings()
        {
            // The types that can be formatted here, then those the disk brings itself: in a partition, or as a program in the table.
            List<string> types = new List<string> { "DOS\\0", "DOS\\1", "DOS\\2", "DOS\\3", "DOS\\4", "DOS\\5" };
            List<string> labels = new List<string>(Drivers.AmigaFloppyDriverProvider.FileSystemOption("1").ChoiceLabels);
            for (int i = 0; i < _fileSystemTypes.Count + _partitions.Count; i++)
            {
                string type = AmigaPartition.NameOfType(i < _fileSystemTypes.Count ? _fileSystemTypes[i] : _partitions[i - _fileSystemTypes.Count].FileSystemType);
                if (!types.Contains(type))
                {
                    types.Add(type);
                    labels.Add(type);
                }
            }

            return new[]
            {
                // 32 bytes in the block, the first of which is the length; a colon ends a device name, and a slash is part of a path.
                new OptionDescription { Id = DeviceName, Label = "Device name", Kind = OptionKind.Text, Default = FreeName(), MinLength = 1, MaxLength = 30, PrintableAsciiOnly = true, ForbiddenCharacters = ":/ ", Hint = "DH0" },
                new OptionDescription { Id = FileSystem, Label = "File system", Kind = OptionKind.Choice, Default = "DOS\\1", Choices = types, ChoiceLabels = labels },
                new OptionDescription { Id = Bootable, Label = "The machine can start from it", Kind = OptionKind.Flag, Default = "false" },
                new OptionDescription { Id = BootPriority, Label = "Boot priority", Kind = OptionKind.Number, Default = "0", Minimum = -128, Maximum = 127, Description = "The bootable partition with the highest number is tried first." },
            };
        }

        // The first of DH0, DH1 and so on that is not in use.
        private string FreeName()
        {
            for (int i = 0; ; i++)
            {
                string name = "DH" + i.ToString(CultureInfo.InvariantCulture);
                bool used = false;
                for (int j = 0; j < _partitions.Count; j++)
                {
                    used |= string.Equals(_partitions[j].Name, name, StringComparison.OrdinalIgnoreCase);
                }

                if (!used)
                {
                    return name;
                }
            }
        }

        /// <summary>
        /// Finds a partition by its number.
        /// </summary>
        /// <param name="number">
        /// The place in the table, from 1.
        /// </param>
        /// <returns>
        /// The partition, or null.
        /// </returns>
        internal AmigaPartition? Find(int number) => number >= 1 && number <= _partitions.Count ? _partitions[number - 1] : null;

        /// <summary>
        /// Says why a partition cannot be formatted here.
        /// </summary>
        /// <param name="partition">
        /// The partition.
        /// </param>
        /// <returns>
        /// The reason, or an empty string when it can.
        /// </returns>
        internal string WhyNotFormatted(AmigaPartition partition)
        {
            if ((partition.FileSystemType & 0xFFFFFF00) != DosType || (partition.FileSystemType & 0xFF) > 7)
            {
                return $"{partition.Name} is a {partition.TypeName} partition, and only AmigaDOS partitions can be formatted here";
            }

            if (partition.Start + partition.Size > _image.Length)
            {
                return $"{partition.Name} goes past the end of the disk image";
            }

            if (partition.Start / SectorSize <= _highestBlock)
            {
                return $"{partition.Name} starts inside the partition table, which formatting would destroy";
            }

            return partition.ReservedBlocks < 1 || partition.Size / partition.BlockSize > uint.MaxValue ? $"The settings of {partition.Name} are not possible" : string.Empty;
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
        /// <param name="mustBeFormatted">
        /// The places in the plan of the partitions that get no files.
        /// </param>
        internal void Write(PartitionPlan plan, PartitionTableDescription table, IReadOnlyList<int> mustBeFormatted)
        {
            uint highest = HighestOf(_otherBlocks, _rigidDiskAt);

            for (int i = 0; i < plan.Partitions.Count; i++)
            {
                byte[] block = BlockOf(plan.Partitions[i], table);
                SetLong(block, NextAt, i + 1 < plan.Partitions.Count ? _freeBlocks[i + 1] : None);
                SetSum(block);
                WriteBlock(_freeBlocks[i], block);
                highest = Math.Max(highest, _freeBlocks[i]);
            }

            Flush();
            byte[] rigidDisk = (byte[])_rigidDisk.Clone();
            SetLong(rigidDisk, 28, plan.Partitions.Count > 0 ? _freeBlocks[0] : None);
            SetLong(rigidDisk, 152, highest);
            SetSum(rigidDisk);
            WriteBlock(_rigidDiskAt, rigidDisk);
            Flush();

            // What an older partition left at the same place must not be taken for the files of the new one. Without the type in its
            // first bytes the partition counts as not formatted.
            for (int i = 0; i < mustBeFormatted.Count; i++)
            {
                _image.Position = plan.Partitions[mustBeFormatted[i]].Start;
                _image.Write(new byte[4], 0, 4);
            }

            Flush();
        }

        private void WriteBlock(uint number, byte[] block)
        {
            _image.Position = (long)number * SectorSize;
            _image.Write(block, 0, block.Length);
        }

        // The partition blocks must be on the disk before the block that points at them.
        private void Flush()
        {
            if (_image is FileStream file)
            {
                file.Flush(true);
            }
            else
            {
                _image.Flush();
            }
        }

        private byte[] BlockOf(PlannedPartition wanted, PartitionTableDescription table)
        {
            PartitionPiece? now = PartitionPlanChecker.Find(table, wanted.Number);
            string[] values = new string[table.Settings.Count];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = PartitionPlanChecker.ValueOf(table.Settings[i], wanted, now);
            }

            string name = values[0];
            bool bootable = values[2] == "true";
            uint first = (uint)(wanted.Start / CylinderBytes);
            uint last = (uint)((wanted.Start + wanted.Size) / CylinderBytes - 1);
            if (now == null)
            {
                AmigaPartition partition = new AmigaPartition
                {
                    Number = 0,
                    Name = name,
                    Start = wanted.Start,
                    Size = wanted.Size,
                    BlockSize = SectorSize,
                    ReservedBlocks = FileSystems.AmigaDosFileSystem.FloppyReservedBlocks,
                    FileSystemType = TypeOf(values[1]),
                    IsBootable = bootable,
                    BootPriority = int.Parse(values[3], CultureInfo.InvariantCulture),
                    FirstCylinder = first,
                    LastCylinder = last,
                };
                return DescribePartition(partition, Heads, Sectors, None);
            }

            // Only what is changed is written, so that everything else in the block stays.
            byte[] block = (byte[])_partitionBlocks[wanted.Number - 1].Clone();
            if (name != now.Settings[DeviceName])
            {
                block.AsSpan(36, 32).Clear();
                block[36] = (byte)name.Length;
                Encoding.Latin1.GetBytes(name).CopyTo(block, 37);
            }

            SetLong(block, 20, (Long(block, 20) & ~1u) | (bootable ? 1u : 0u));
            bool newType = values[1] != now.Settings[FileSystem];
            bool newPriority = values[3] != now.Settings[BootPriority];
            if (newType || newPriority)
            {
                LengthenEnvironment(block);
            }

            if (newType)
            {
                SetEnvironment(block, 16, TypeOf(values[1]));
            }

            if (newPriority)
            {
                SetEnvironment(block, 15, unchecked((uint)int.Parse(values[3], CultureInfo.InvariantCulture)));
            }

            if (wanted.Start != now.Start || wanted.Size != now.Size)
            {
                // A partition can count in other cylinders than the disk does. In a new place it uses those of the disk.
                SetEnvironment(block, 1, SectorSize / 4);
                SetEnvironment(block, 3, Heads);
                SetEnvironment(block, 5, Sectors);
                SetEnvironment(block, 9, first);
                SetEnvironment(block, 10, last);
            }

            return block;
        }

        private static void SetEnvironment(byte[] block, int index, uint value) => SetLong(block, EnvironmentAt + 4 * index, value);

        // A short vector ends before the boot priority or the type. What is added is what a new partition gets.
        private void LengthenEnvironment(byte[] block)
        {
            uint longs = Long(block, EnvironmentAt);
            if (longs >= DefaultLongs)
            {
                return;
            }

            byte[] normal = DescribePartition(ReadPartition(block, 1), Heads, Sectors, None);
            for (int i = (int)longs + 1; i <= DefaultLongs; i++)
            {
                SetEnvironment(block, i, Long(normal, EnvironmentAt + 4 * i));
            }

            SetEnvironment(block, 0, DefaultLongs);
        }

        private uint TypeOf(string name)
        {
            for (uint i = 0; i < 6; i++)
            {
                if (AmigaPartition.NameOfType(DosType | i) == name)
                {
                    return DosType | i;
                }
            }

            for (int i = 0; i < _fileSystemTypes.Count + _partitions.Count; i++)
            {
                uint type = i < _fileSystemTypes.Count ? _fileSystemTypes[i] : _partitions[i - _fileSystemTypes.Count].FileSystemType;
                if (AmigaPartition.NameOfType(type) == name)
                {
                    return type;
                }
            }

            throw new ArgumentException("Not a file system type of this disk: " + name, nameof(name));
        }
    }
}
