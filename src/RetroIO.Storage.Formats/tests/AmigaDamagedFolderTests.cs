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
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Drivers;

namespace RetroIO.Storage.Formats.Tests
{
    // Disks with a fault in a directory or a file header, as they were found in collections of real floppies. Each is made here from a
    // good disk by changing a few longs.
    public sealed partial class AmigaFloppyTests
    {
        private const int HashChain = 496;

        private static int Slot(int number) => 24 + 4 * number;

        // A disk with the files /0 to /(files - 1) and the directory /A/B with the file deep.
        private static byte[] Filled(byte variant, int files)
        {
            MemoryStream stream = ToStream(Blank(variant));
            using AmigaFloppyDriver driver = Mount(stream);
            for (int i = 0; i < files; i++)
            {
                driver.WriteFile("/" + i, Content(i, 600));
            }

            driver.CreateDirectory("/A");
            driver.CreateDirectory("/A/B");
            driver.WriteFile("/A/B/deep", Content(99, 600));
            return stream.ToArray();
        }

        private static string[] PathsIn(IFileSystemDriver driver, string folder)
        {
            DirectoryEntry[] entries = driver.ListDirectory(folder);
            string[] paths = new string[entries.Length];
            for (int i = 0; i < paths.Length; i++)
            {
                paths[i] = entries[i].Metadata.Path;
            }

            return paths;
        }

        private static int EmptySlot(byte[] disk, int directory)
        {
            int slot = 0;
            while (Long(disk, directory, Slot(slot)) != 0)
            {
                slot++;
            }

            return slot;
        }

        private static void Point(byte[] disk, int block, int at, uint to)
        {
            SetLong(disk, block, at, to);
            FixSum(disk, block);
        }

        /// <summary>
        /// What a chain of a directory leads to in place of a file or directory.
        /// </summary>
        public enum BadBlock
        {
            /// <summary>
            /// The data of a file.
            /// </summary>
            Data,

            /// <summary>
            /// A block with only zeros.
            /// </summary>
            Zeros,

            /// <summary>
            /// A number the disk does not have.
            /// </summary>
            OffTheDisk,
        }

        [Test]
        public void OneBadEntry_DoesNotHideTheOthers([Values] BadBlock bad, [Values(0, 3, 5)] int variant, [Values] bool afterAFile)
        {
            byte[] disk = Filled((byte)variant, 40);
            uint target = bad == BadBlock.OffTheDisk ? 5000 : bad == BadBlock.Zeros ? 1700 : Long(disk, Find(disk, "7"), 16);
            if (afterAFile)
            {
                int last = Find(disk, "3");
                while (Long(disk, last, HashChain) != 0)
                {
                    last = (int)Long(disk, last, HashChain);
                }

                Point(disk, last, HashChain, target);
            }
            else
            {
                Point(disk, Root, Slot(EmptySlot(disk, Root)), target);
            }

            using AmigaFloppyDriver driver = Mount(ToStream(disk));
            string[] paths = PathsIn(driver, "/");
            Assert.That(paths, Has.Length.EqualTo(41));
            Assert.That(paths, Has.Member("/3").And.Member("/39").And.Member("/A"));
            for (int i = 0; i < 40; i++)
            {
                Assert.That(driver.ReadFile("/" + i), Is.EqualTo(Content(i, 600)));
            }

            string[] damage = driver.GetDirectoryDamage("/");
            Assert.That(damage, Has.Length.EqualTo(1));
            Assert.That(damage[0], Does.Contain("Block " + target + " should hold a file or directory"));
            Assert.That(driver.GetDirectoryDamage("/A"), Is.Empty);
        }

        // Only the entry with the wrong checksum cannot be read, not the ones after it.
        [Test]
        public void WrongChecksumOfOneEntry_LeavesTheNextReadable()
        {
            byte[] disk = Filled(1, 0);
            MemoryStream stream = ToStream(disk);
            using (AmigaFloppyDriver driver = Mount(stream))
            {
                string[] sameSlot = SameSlot();
                driver.WriteFile("/" + sameSlot[0], Content(1, 600));
                driver.WriteFile("/" + sameSlot[1], Content(2, 600));
                disk = stream.ToArray();
                int first = Math.Min(Find(disk, sameSlot[0]), Find(disk, sameSlot[1]));
                disk[first * 512 + 200] ^= 1;
                string broken = Encoding.Latin1.GetString(disk, first * 512 + 433, disk[first * 512 + 432]);
                string good = broken == sameSlot[0] ? sameSlot[1] : sameSlot[0];
                using AmigaFloppyDriver damaged = Mount(ToStream(disk));
                Assert.That(PathsIn(damaged, "/"), Has.Member("/" + good).And.Member("/" + broken));
                Assert.That(damaged.ReadFile("/" + good), Is.EqualTo(Content(good == sameSlot[0] ? 1 : 2, 600)));
                Assert.Throws<InvalidDataException>(() => damaged.ReadFile("/" + broken));
            }
        }

        // Two names with the same hash, found by trying: after both are written one points to the other.
        private static string[] SameSlot()
        {
            MemoryStream stream = ToStream(Blank(1));
            using AmigaFloppyDriver driver = Mount(stream);
            Dictionary<int, string> slots = new Dictionary<int, string>();
            for (int i = 0; ; i++)
            {
                string name = "n" + i;
                driver.WriteFile("/" + name, Array.Empty<byte>());
                byte[] disk = stream.ToArray();
                for (int slot = 0; slot < 72; slot++)
                {
                    if (Long(disk, Root, Slot(slot)) != 0 && !slots.TryAdd(slot, name))
                    {
                        string other = slots[slot];
                        if (Long(disk, Find(disk, other), HashChain) == Find(disk, name) || Long(disk, Find(disk, name), HashChain) == Find(disk, other))
                        {
                            return new[] { other, name };
                        }
                    }
                }
            }
        }

        [Test]
        public void DamagedDirectory_IsNotMadeWorseByWriting()
        {
            byte[] disk = Filled(1, 10);
            int b = Find(disk, "B");
            Point(disk, b, Slot(24), 1700); // 24 is the place of "s"
            MemoryStream stream = ToStream(disk);
            using AmigaFloppyDriver driver = Mount(stream);
            Assert.Throws<InvalidDataException>(() => driver.WriteFile("/A/B/s", new byte[10]));
            Assert.Throws<InvalidDataException>(() => driver.CreateDirectory("/A/B/s"));
            Assert.Throws<InvalidDataException>(() => driver.RenameFile("/A/B/deep", "/A/B/s"));
            driver.DeleteFile("/3");
            byte[] before = stream.ToArray();
            driver.DeleteFile("/A/B/deep");
            Assert.That(driver.ListDirectory("/A/B"), Is.Empty);
            Assert.Throws<InvalidDataException>(() => driver.DeleteDirectory("/A/B"), "what is in it is not known");
            Assert.That(Long(stream.ToArray(), b, Slot(24)), Is.EqualTo(1700));
            Assert.That(before, Has.Length.EqualTo(disk.Length));
        }

        // Found on two disks: the header has the number of blocks of the whole file.
        [Test]
        public void BlockCountOfTheWholeFile_InTheHeader_IsNotAFault([Values(0, 1)] int variant, [Values(36865, 37768, 77188)] int length)
        {
            MemoryStream stream = ToStream(Blank((byte)variant));
            using (AmigaFloppyDriver driver = Mount(stream))
            {
                driver.WriteFile("/file", Content(5, length));
            }

            byte[] disk = stream.ToArray();
            int header = Find(disk, "file");
            int perBlock = variant == 0 ? 488 : 512;
            Point(disk, header, 8, (uint)((length + perBlock - 1) / perBlock));
            stream = ToStream(disk);
            using AmigaFloppyDriver damaged = Mount(stream);
            Assert.That(damaged.ReadFile("/file"), Is.EqualTo(Content(5, length)));
            damaged.WriteFile("/file", Content(6, 2000));
            Assert.That(damaged.ReadFile("/file"), Is.EqualTo(Content(6, 2000)));
            CheckBitmap(stream.ToArray());
        }

        [Test]
        public void PointerThatCannotBeData_IsReported_NotRead([Values(0u, 1u, 1760u)] uint pointer)
        {
            byte[] disk = Filled(1, 1);
            Point(disk, Find(disk, "0"), 308, pointer);
            using AmigaFloppyDriver driver = Mount(ToStream(disk));
            Assert.Throws<InvalidDataException>(() => driver.ReadFile("/0"));
        }

        [Test]
        public void DirectoryInItself_IsNotListedInside([Values(0, 3)] int variant)
        {
            byte[] disk = Filled((byte)variant, 5);
            int a = Find(disk, "A");
            int b = Find(disk, "B");
            Point(disk, Root, Slot(EmptySlot(disk, Root)), Root);
            Point(disk, b, Slot(EmptySlot(disk, b)), (uint)a);
            using AmigaFloppyDriver driver = Mount(ToStream(disk));
            List<string> problems = new List<string>();
            Assert.That(ReadAll(driver, "/", "disk", problems), Is.EqualTo(6));
            Assert.That(problems, Is.Empty);
            Assert.That(PathsIn(driver, "/A/B"), Is.EqualTo(new[] { "/A/B/deep" }));
            Assert.That(driver.GetDirectoryDamage("/")[0], Does.Contain("directory in itself"));
            Assert.That(driver.GetDirectoryDamage("/A/B")[0], Does.Contain("directory in itself"));
            Assert.That(driver.GetDirectoryDamage("/A"), Is.Empty);
        }

        // Two names that differ in capitals, where the second is in the chain of another name.
        private static byte[] TwoOfOneName(byte variant)
        {
            MemoryStream stream = ToStream(Blank(variant));
            using (AmigaFloppyDriver driver = Mount(stream))
            {
                driver.WriteFile("/Notes", Content(1, 508));
                driver.WriteFile("/other", Content(2, 536));
                driver.WriteFile("/third", Content(3, 700));
            }

            byte[] disk = stream.ToArray();
            int block = Find(disk, "other");
            "notes"u8.CopyTo(disk.AsSpan(block * 512 + 433));
            FixSum(disk, block);
            return disk;
        }

        [Test]
        public void TwoFilesOfOneName_AreBothRead([Values(0, 3)] int variant)
        {
            using AmigaFloppyDriver driver = Mount(ToStream(TwoOfOneName((byte)variant)));
            string[] paths = PathsIn(driver, "/");
            Assert.That(paths, Has.Length.EqualTo(3).And.Member("/Notes"));
            string second = Array.Find(paths, path => path.StartsWith("/notes{", StringComparison.Ordinal))!;
            Assert.That(driver.ReadFile("/Notes"), Is.EqualTo(Content(1, 508)));
            Assert.That(driver.ReadFile(second), Is.EqualTo(Content(2, 536)));
            FileMetadata metadata = driver.GetMetadata(second)!;
            Assert.That(metadata.Name, Is.EqualTo("notes"));
            Assert.That(metadata.Path, Is.EqualTo(second));
            Assert.That(metadata.Size, Is.EqualTo(536));
            Assert.That(driver.GetDirectoryDamage("/"), Is.Empty);
            Assert.That(driver.GetMetadata("/Notes{3}"), Is.Null);
        }

        [Test]
        public void TheSecondFileOfAName_CanBeChangedRenamedAndDeleted([Values(0, 3, 5)] int variant)
        {
            byte[] disk = TwoOfOneName((byte)variant);
            MemoryStream stream = ToStream(disk);
            using AmigaFloppyDriver driver = Mount(stream);
            string second = "/notes{" + Find(disk, "notes") + "}";
            driver.WriteFile(second, Content(4, 900));
            Assert.That(driver.ReadFile(second), Is.EqualTo(Content(4, 900)));
            Assert.That(driver.ReadFile("/Notes"), Is.EqualTo(Content(1, 508)));
            Assert.Throws<IOException>(() => driver.RenameFile(second, "/NOTES"));
            driver.RenameFile(second, "/mine");
            Assert.That(PathsIn(driver, "/"), Is.EquivalentTo(new[] { "/Notes", "/mine", "/third" }));
            Assert.That(driver.ReadFile("/mine"), Is.EqualTo(Content(4, 900)));
            CheckBitmap(stream.ToArray());

            stream = ToStream(disk);
            using AmigaFloppyDriver other = Mount(stream);
            other.DeleteFile(second);
            Assert.That(PathsIn(other, "/"), Is.EquivalentTo(new[] { "/Notes", "/third" }));
            Assert.That(other.ReadFile("/Notes"), Is.EqualTo(Content(1, 508)));
            CheckBitmap(stream.ToArray());
        }

        [Test]
        public void FileInTheChainOfAnotherName_IsRead_AndRenamingPutsItRight()
        {
            byte[] disk = TwoOfOneName(1);
            using (MemoryStream stream = ToStream(disk))
            using (AmigaFloppyDriver driver = Mount(stream))
            {
                driver.DeleteFile("/Notes");
                disk = stream.ToArray();
            }

            string path = "/notes{" + Find(disk, "notes") + "}";
            using AmigaFloppyDriver alone = Mount(ToStream(disk));
            Assert.That(PathsIn(alone, "/"), Is.EquivalentTo(new[] { path, "/third" }));
            Assert.That(alone.ReadFile(path), Is.EqualTo(Content(2, 536)));
            Assert.That(alone.GetMetadata("/notes"), Is.Null, "AmigaDOS does not find it either");
            alone.RenameFile(path, "/notes");
            Assert.That(alone.ReadFile("/notes"), Is.EqualTo(Content(2, 536)));
            Assert.That(PathsIn(alone, "/"), Is.EquivalentTo(new[] { "/notes", "/third" }));
        }

        // The paths come from one list, as when a user marks both files and deletes them.
        [Test]
        public void BothFilesOfOneName_CanBeDeletedOneAfterTheOther([Values] bool sameChain, [Values] bool firstOneFirst)
        {
            byte[] disk = TwoOfOneName(1);
            if (sameChain)
            {
                int notes = Find(disk, "Notes");
                int other = Find(disk, "notes");
                int slot = 0;
                while (Long(disk, Root, Slot(slot)) != other)
                {
                    slot++;
                }

                Point(disk, Root, Slot(slot), 0);
                Point(disk, notes, HashChain, (uint)other);
            }

            MemoryStream stream = ToStream(disk);
            using AmigaFloppyDriver driver = Mount(stream);
            string second = "/notes{" + Find(disk, "notes") + "}";
            driver.DeleteFile(firstOneFirst ? "/Notes" : second);
            Assert.That(driver.ReadFile(firstOneFirst ? second : "/Notes"), Is.EqualTo(firstOneFirst ? Content(2, 536) : Content(1, 508)));
            driver.DeleteFile(firstOneFirst ? second : "/Notes");
            Assert.That(PathsIn(driver, "/"), Is.EqualTo(new[] { "/third" }));
            CheckBitmap(stream.ToArray());
        }

        // Such a name is allowed on an Amiga and is not taken for a number.
        [Test]
        public void NameThatEndsLikeANumber_StaysThatName()
        {
            byte[] disk = TwoOfOneName(1);
            int block = Find(disk, "notes");
            using AmigaFloppyDriver driver = Mount(ToStream(disk));
            driver.WriteFile("/third{882}", Content(7, 10));
            Assert.That(driver.ReadFile("/third{882}"), Is.EqualTo(Content(7, 10)));
            Assert.That(driver.ReadFile("/third"), Is.EqualTo(Content(3, 700)));
            Assert.That(PathsIn(driver, "/"), Has.Length.EqualTo(4).And.Member("/third{882}").And.Member("/notes{" + block + "}"));
        }

        // A file whose blocks were given to another file, or stand in the wrong order. Its contents are still wanted.
        [Test]
        public void BlocksOfAnotherFile_AreGiven_AndReported()
        {
            byte[] disk = Filled(0, 2);
            int first = Find(disk, "0");
            int second = Find(disk, "1");
            uint own = Long(disk, first, 308);
            Point(disk, first, 308, Long(disk, second, 308)); // the first data block; both files have two
            using (AmigaFloppyDriver driver = Mount(ToStream(disk)))
            {
                byte[] expected = Content(0, 600);
                Content(1, 600).AsSpan(0, 488).CopyTo(expected);
                Assert.That(driver.ReadFile("/0"), Is.EqualTo(expected));
                Assert.That(driver.GetFileDamage("/0"), Is.EqualTo("1 of its 2 blocks belong to another file"));
                Assert.That(driver.GetFileDamage("/1"), Is.Empty);
                Assert.Throws<FileNotFoundException>(() => driver.GetFileDamage("/none"));
                Assert.Throws<IOException>(() => driver.GetFileDamage("/A"));
            }

            Point(disk, first, 308, Long(disk, first, 304));
            Point(disk, first, 304, own);
            using AmigaHardDiskDriver swapped = new AmigaHardDiskDriver();
            swapped.Mount(ToStream(disk), true);
            Assert.That(swapped.GetFileDamage("/0"), Is.EqualTo("2 of its 2 blocks are not in their place"));
            Assert.That(swapped.GetFileDamage("/A/B/deep"), Is.Empty);
        }

        // The blocks of the Fast File System hold nothing but contents.
        [Test]
        public void FastFileSystem_FindsNothingToReport()
        {
            byte[] disk = Filled(1, 2);
            Point(disk, Find(disk, "0"), 308, Long(disk, Find(disk, "1"), 308));
            using AmigaFloppyDriver driver = Mount(ToStream(disk));
            Assert.That(driver.GetFileDamage("/0"), Is.Empty);
            Assert.Throws<FileNotFoundException>(() => driver.GetFileDamage("/none"));
        }

        [Test]
        public void HardDiskWithoutATable_ReportsTheSame()
        {
            byte[] disk = Filled(1, 5);
            Point(disk, Root, Slot(EmptySlot(disk, Root)), 1700);
            using AmigaHardDiskDriver driver = new AmigaHardDiskDriver();
            driver.Mount(ToStream(disk), true);
            Assert.That(driver.ListDirectory("/"), Has.Length.EqualTo(6));
            Assert.That(driver.GetDirectoryDamage("/"), Has.Length.EqualTo(1));
            Assert.That(driver.GetDirectoryDamage("/A"), Is.Empty);
        }
    }
}
