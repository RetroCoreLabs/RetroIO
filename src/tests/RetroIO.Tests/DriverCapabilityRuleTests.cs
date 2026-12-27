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
using RetroIO.Storage.Local.Drivers;
using RetroIO.Storage.Ndfs.Drivers;

namespace RetroIO.Tests
{
    /// <summary>
    /// What a driver reports is what it does, checked on the blank disks of every provider that writes: a change with its flag works,
    /// and a change without it is refused. Programs show and hide their functions by these flags and know nothing else about the disk.
    /// </summary>
    [TestFixture]
    public class DriverCapabilityRuleTests
    {
        private const long LargestTried = 25 * 1024 * 1024; // the larger blank disks have the same drivers and only take longer

        private static IEnumerable<TestCaseData> Layouts()
        {
            IFileSystemDriverProvider[] providers = BlankImageRuleTests.AllProviders();
            for (int p = 0; p < providers.Length; p++)
            {
                if (providers[p] is IBlankImageProvider blank)
                {
                    for (int i = 0; i < blank.BlankLayouts.Count; i++)
                    {
                        if (blank.BlankLayouts[i].SizeBytes <= LargestTried)
                        {
                            yield return new TestCaseData(blank, blank.BlankLayouts[i].Id).SetName("Capabilities " + blank.BlankLayouts[i].Id);
                        }
                    }
                }
            }
        }

        [TestCaseSource(nameof(Layouts))]
        public void WhatIsReported_Works_AndTheRestIsRefused(IBlankImageProvider provider, string layout)
        {
            byte[] image = provider.CreateBlank(layout, new Dictionary<string, string>());
            using (IFileSystemDriver driver = provider.Mount(ToStream(image), false, layout))
            {
                Assert.That(driver.Capabilities.HasFlag(DriverCapabilities.Write), Is.EqualTo(driver.CanWrite));
                Assert.That(driver.Capabilities.HasFlag(DriverCapabilities.BlockRead), Is.EqualTo(driver.HasBlockAccess));
                bool properties = driver is IExtendedAttributeSupport support && support.GetCapabilities().SupportsExtendedAttributes;
                Assert.That(driver.Capabilities.HasFlag(DriverCapabilities.ExtendedAttributes), Is.EqualTo(properties), "file properties");
                TryFolders(driver);
                TryFiles(driver);
                TryBlocks(driver);
            }

            using (IFileSystemDriver driver = provider.Mount(ToStream(image), true, layout))
            {
                Assert.That(driver.CanWrite, Is.False);
                Assert.That(driver.Capabilities & DriverCapabilities.AllChanges, Is.EqualTo(DriverCapabilities.None), "read-only");
                Assert.That(driver.CapabilitiesAt("/") & DriverCapabilities.AllChanges, Is.EqualTo(DriverCapabilities.None), "read-only");
                string folder = FolderForFiles(driver);
                Assert.Catch(() => driver.WriteFile(folder + Name(driver, "A"), new byte[1]));
                Assert.Catch(() => driver.CreateDirectory(PlaceForFolders(driver) + "NEWDIR"));
            }
        }

        private static void TryFolders(IFileSystemDriver driver)
        {
            string place = PlaceForFolders(driver);
            string made = place + "NEWDIR";
            string other = place + "OTHER";
            DriverCapabilities can = driver.CapabilitiesAt(place);
            Assert.That(can & ~driver.Capabilities, Is.EqualTo(DriverCapabilities.None), "a folder can do no more than the disk");
            Check(can, DriverCapabilities.CreateDirectory, () => driver.CreateDirectory(made));
            if (!can.HasFlag(DriverCapabilities.CreateDirectory))
            {
                Check(can, DriverCapabilities.DeleteDirectory, () => driver.DeleteDirectory(made));
                return;
            }

            Assert.That(driver.Capabilities.HasFlag(DriverCapabilities.Subdirectories), Is.True);
            Assert.That(driver.GetMetadata(made)!.IsDirectory, Is.True);
            string name = made;
            Check(can, DriverCapabilities.RenameDirectory, () => driver.RenameFile(made, other));
            if (can.HasFlag(DriverCapabilities.RenameDirectory))
            {
                name = other;
                Assert.That(driver.GetMetadata(made), Is.Null);
            }

            string file = name + "/" + Name(driver, "IN");
            driver.WriteFile(file, new byte[] { 1 });
            Assert.Catch(() => driver.DeleteDirectory(name), "not empty");
            Assert.That(driver.GetMetadata(file), Is.Not.Null, "a refused delete keeps the file");
            driver.DeleteFile(file);
            Check(can, DriverCapabilities.DeleteDirectory, () => driver.DeleteDirectory(name));
            Assert.That(driver.GetMetadata(name), Is.Null);
        }

        private static void TryFiles(IFileSystemDriver driver)
        {
            string folder = FolderForFiles(driver);
            DriverCapabilities can = driver.CapabilitiesAt(folder);
            byte[] data = { 1, 2, 3, 4, 5 };
            string first = folder + Name(driver, "A");
            string second = folder + Name(driver, "B");
            string third = folder + Name(driver, "C");
            Check(can, DriverCapabilities.Write, () => driver.WriteFile(first, data));
            Check(can, DriverCapabilities.Rename, () => driver.RenameFile(first, second));
            if (can.HasFlag(DriverCapabilities.Rename))
            {
                Assert.That(driver.GetMetadata(first), Is.Null);
                Assert.That(driver.ReadFile(second).AsSpan(0, data.Length).ToArray(), Is.EqualTo(data));
                driver.WriteFile(third, data);
                Assert.Catch(() => driver.RenameFile(second, third), "the name is in use");
                Assert.That(driver.GetMetadata(second), Is.Not.Null);
                first = second;
            }

            Check(can, DriverCapabilities.Delete, () => driver.DeleteFile(first));
            Assert.That(driver.GetMetadata(first) == null, Is.EqualTo(can.HasFlag(DriverCapabilities.Delete)));
        }

        // The block is written back as it was read.
        private static void TryBlocks(IFileSystemDriver driver)
        {
            BlockDeviceInfo? info = driver.GetBlockDeviceInfo();
            byte[] block = new byte[info?.BlockSize ?? 512];
            BlockAddress address = info != null && info.AddressMode == BlockAddressMode.TrackSector ? BlockAddress.FromTrackSector(1, 0) : BlockAddress.FromLBA(0);
            Check(driver.Capabilities, DriverCapabilities.BlockRead, () => driver.ReadBlock(address, block));
            Check(driver.Capabilities, DriverCapabilities.BlockWrite, () => driver.WriteBlock(address, block));
        }

        private static void Check(DriverCapabilities can, DriverCapabilities flag, TestDelegate change)
        {
            if (can.HasFlag(flag))
            {
                Assert.DoesNotThrow(change, flag + " is reported");
            }
            else
            {
                Assert.Catch(change, flag + " is not reported");
            }
        }

        // On a Norsk Data disk the first level holds the users, and the files are in the users.
        private static string FolderForFiles(IFileSystemDriver driver) => driver is NdfsDriver ? FirstFolder(driver) : PlaceForFolders(driver);

        // On a disk with a partition table the first level holds the partitions.
        private static string PlaceForFolders(IFileSystemDriver driver) => driver is CmdHdDriver || (driver is AmigaHardDiskDriver && driver.VolumeLabel.Length == 0) ? FirstFolder(driver) : "/";

        private static string FirstFolder(IFileSystemDriver driver) => "/" + driver.ListDirectory("/")[0].Name + "/";

        private static string Name(IFileSystemDriver driver, string name) => name + (driver is NdfsDriver ? ":TXT" : ".TXT");

        // A file is known by its name and its type together, so the rename looks at both.
        [Test]
        public void Ndfs_Rename_LooksAtNameAndType()
        {
            NdfsDriverProvider provider = new NdfsDriverProvider();
            string layout = provider.BlankLayouts[0].Id;
            using IFileSystemDriver driver = provider.Mount(ToStream(provider.CreateBlank(layout, new Dictionary<string, string>())), false, layout);
            string user = FolderForFiles(driver);
            driver.WriteFile(user + "ONE:TEXT", new byte[] { 1 });
            driver.WriteFile(user + "TWO:SYMB", new byte[] { 2 });
            driver.RenameFile(user + "TWO:SYMB", user + "ONE:SYMB");
            Assert.That(driver.ReadFile(user + "ONE:TEXT"), Is.EqualTo(new byte[] { 1 }));
            Assert.That(driver.ReadFile(user + "ONE:SYMB"), Is.EqualTo(new byte[] { 2 }));
            Assert.Throws<IOException>(() => driver.RenameFile(user + "ONE:SYMB", user + "one:text"));
            Assert.Throws<FileNotFoundException>(() => driver.RenameFile(user + "ONE:DATA", user + "X:DATA"));
            Assert.Throws<ArgumentException>(() => driver.RenameFile(user + "ONE:TEXT", user + "SEVENTEEN-LETTERS:TEXT"));
            driver.CreateDirectory("/ALICE");
            Assert.Throws<NotSupportedException>(() => driver.RenameFile(user + "ONE:TEXT", "/ALICE/ONE:TEXT"));
            driver.DeleteDirectory("/ALICE");
        }

        private static MemoryStream ToStream(byte[] image)
        {
            MemoryStream stream = new MemoryStream();
            stream.Write(image);
            stream.Position = 0;
            return stream;
        }
    }
}
