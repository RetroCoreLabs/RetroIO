//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Drivers;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Files that are listed with the same name: their names have graphics characters, which are all shown as a question mark, or are
    /// really the same, or are empty. The path of each must lead to that file and to no other.
    /// </summary>
    [TestFixture]
    public sealed class CbmSameNameTests
    {
        private const int Files = 4; // the last one has a name of its own

        /// <summary>
        /// What the first three files are called.
        /// </summary>
        public enum Names
        {
            /// <summary>
            /// Different graphics characters.
            /// </summary>
            Graphics,

            /// <summary>
            /// The same letters.
            /// </summary>
            Same,

            /// <summary>
            /// Only the filling character.
            /// </summary>
            Empty,
        }

        [Test]
        public void EachPath_ReadsItsOwnFile([Values] Names names, [Values] CbmDiskType type)
        {
            using CommodoreDiskDriver driver = CbmTestDisk.Mount(Disk(names, type));
            DirectoryEntry[] entries = driver.ListDirectory("/");
            Assert.That(entries, Has.Length.EqualTo(Files));
            HashSet<string> paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Files; i++)
            {
                string path = entries[i].Metadata.Path;
                Assert.That(paths.Add(path), Is.True, path + " is there twice");
                Assert.That(driver.ReadFile(path), Is.EqualTo(Data(i)), path);
                FileMetadata metadata = driver.GetMetadata(path)!;
                Assert.That(metadata.Path, Is.EqualTo(path));
                Assert.That(metadata.Name, Is.EqualTo(entries[i].Name));
                Assert.That(metadata.GetProperty<ushort>("Blocks"), Is.EqualTo(entries[i].Metadata.GetProperty<ushort>("Blocks")));
            }

            Assert.That(entries[1].Name, Is.EqualTo(entries[0].Name), "the name shown is not changed");
            Assert.That(entries[3].Metadata.Path, Is.EqualTo("/OTHER"), "a name that is there once is the path");
        }

        // The paths come from one listing, as when a user marks some files and deletes them.
        [TestCase(0, 1)]
        [TestCase(0, 2)]
        [TestCase(1, 2)]
        [TestCase(2, 0)]
        public void DeletingTwoOfThree_LeavesTheRightOne(int first, int second)
        {
            MemoryStream stream = Disk(Names.Graphics, CbmDiskType.D64);
            using CommodoreDiskDriver driver = CbmTestDisk.Mount(stream);
            string[] paths = Paths(driver);
            int free = CbmTestDisk.FreeBlocks(driver);
            driver.DeleteFile(paths[first]);
            driver.DeleteFile(paths[second]);
            int left = 3 - first - second;
            Assert.That(driver.ReadFile(paths[left]), Is.EqualTo(Data(left)));
            Assert.That(driver.ReadFile("/OTHER"), Is.EqualTo(Data(3)));
            Assert.That(driver.ListDirectory("/"), Has.Length.EqualTo(2));
            Assert.That(CbmTestDisk.FreeBlocks(driver), Is.EqualTo(free + BlocksOf(first) + BlocksOf(second)));
            Assert.That(() => driver.ReadFile(paths[first]), Throws.TypeOf<FileNotFoundException>());
            Assert.That(() => driver.DeleteFile(paths[second]), Throws.TypeOf<FileNotFoundException>());
        }

        [Test]
        public void Rename_ChangesOnlyThatFile([Values] Names names, [Values(0, 1, 2)] int which)
        {
            using CommodoreDiskDriver driver = CbmTestDisk.Mount(Disk(names, CbmDiskType.D64));
            string[] paths = Paths(driver);
            Assert.That(() => driver.RenameFile(paths[which], "/OTHER"), Throws.TypeOf<IOException>());
            driver.RenameFile(paths[which], paths[which]);
            driver.RenameFile(paths[which], "/NEW");
            Assert.That(driver.ReadFile("/NEW"), Is.EqualTo(Data(which)));
            string[] after = Paths(driver);
            Assert.That(after[which], Is.EqualTo("/NEW"));
            for (int i = 0; i < Files; i++)
            {
                Assert.That(driver.ReadFile(after[i]), Is.EqualTo(Data(i)));
            }
        }

        [Test]
        public void Properties_AreThoseOfThatFile([Values(0, 1, 2)] int which)
        {
            using CommodoreDiskDriver driver = CbmTestDisk.Mount(Disk(Names.Same, CbmDiskType.D64));
            string[] paths = Paths(driver);
            driver.SetFileProperties(paths[which], new Dictionary<string, object> { { CommodoreDiskDriver.LockedKey, true }, { CommodoreDiskDriver.FileTypeKey, "SEQ" } });
            for (int i = 0; i < Files; i++)
            {
                IDictionary<string, object> properties = driver.GetFileProperties(paths[i])!;
                Assert.That(properties[CommodoreDiskDriver.LockedKey], Is.EqualTo(i == which));
                Assert.That(properties[CommodoreDiskDriver.FileTypeKey], Is.EqualTo(i == which ? "SEQ" : "PRG"));
            }
        }

        // The file keeps its place and the bytes of its name, so its path still leads to it.
        [Test]
        public void WritingToThePath_ReplacesThatFile([Values(0, 1, 2)] int which)
        {
            using CommodoreDiskDriver driver = CbmTestDisk.Mount(Disk(Names.Graphics, CbmDiskType.D64));
            string[] paths = Paths(driver);
            byte[] name = driver.ReadRawDirectory()[which].Name;
            byte[] data = CbmTestDisk.Content(9, 3000);
            driver.WriteFileWithProperties(paths[which], data, new Dictionary<string, object> { { CommodoreDiskDriver.FileTypeKey, "USR" } });
            Assert.That(Paths(driver), Is.EqualTo(paths));
            Assert.That(driver.ReadRawDirectory()[which].Name, Is.EqualTo(name));
            for (int i = 0; i < Files; i++)
            {
                Assert.That(driver.ReadFile(paths[i]), Is.EqualTo(i == which ? data : Data(i)));
                Assert.That(driver.GetMetadata(paths[i])!.FileType, Is.EqualTo(i == which ? "USR" : "PRG"));
            }
        }

        // As LOAD on the C64 does.
        [Test]
        public void TheNameAlone_IsTheFirstFile()
        {
            using CommodoreDiskDriver driver = CbmTestDisk.Mount(Disk(Names.Same, CbmDiskType.D64));
            Assert.That(driver.ReadFile("/SAME"), Is.EqualTo(Data(0)));
            Assert.That(() => driver.ReadFile("/SAME{99}"), Throws.TypeOf<FileNotFoundException>());
            Assert.That(() => driver.ReadFile("/OTHER{1}"), Throws.TypeOf<FileNotFoundException>(), "place 1 has another name");
        }

        // Some disks have a directory whose last sector leads back to an earlier one.
        [Test]
        [CancelAfter(20000)]
        public void DirectoryThatGoesInACircle_IsListedOnce()
        {
            MemoryStream stream = Disk(Names.Same, CbmDiskType.D64);
            stream.Position = (17 * 21 + 1) * 256; // track 18, sector 1
            stream.Write(new byte[] { 18, 1 });
            using CommodoreDiskDriver driver = CbmTestDisk.Mount(stream);
            Assert.That(driver.ListDirectory("/"), Has.Length.EqualTo(Files));
            Assert.That(driver.GetMetadata("/NOTHERE"), Is.Null);
        }

        private static MemoryStream Disk(Names names, CbmDiskType type)
        {
            MemoryStream stream = CbmTestDisk.Blank(type);
            using (CommodoreDiskDriver driver = CbmTestDisk.Mount(stream))
            {
                for (int i = 0; i < Files; i++)
                {
                    driver.WriteFile(i == Files - 1 ? "/OTHER" : "/FILE" + i, Data(i));
                }

                for (int i = 0; i < Files - 1; i++)
                {
                    byte[] name = new byte[16];
                    Array.Fill(name, names == Names.Graphics ? (byte)(0xA4 + i) : (byte)0xA0);
                    if (names == Names.Same)
                    {
                        "SAME"u8.CopyTo(name);
                    }

                    driver.WriteRawName(i, name);
                }
            }

            return CbmTestDisk.ToStream(stream.ToArray());
        }

        private static byte[] Data(int file) => CbmTestDisk.Content(file + 1, 300 + file * 600);

        private static int BlocksOf(int file) => (Data(file).Length + CbmTestDisk.DataPerBlock - 1) / CbmTestDisk.DataPerBlock;

        private static string[] Paths(CommodoreDiskDriver driver)
        {
            DirectoryEntry[] entries = driver.ListDirectory("/");
            string[] paths = new string[entries.Length];
            for (int i = 0; i < entries.Length; i++)
            {
                paths[i] = entries[i].Metadata.Path;
            }

            return paths;
        }
    }
}
