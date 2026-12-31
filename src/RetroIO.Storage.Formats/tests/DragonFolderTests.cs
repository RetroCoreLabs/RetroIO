//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Drivers;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Folders and renaming through the three Dragon and Color Computer drivers, on OS-9 disks and on the disks that have one
    /// level of files.
    /// </summary>
    [TestFixture]
    public sealed class DragonFolderTests
    {
        private const DriverCapabilities FolderChanges = DriverCapabilities.CreateDirectory | DriverCapabilities.DeleteDirectory | DriverCapabilities.RenameDirectory;
        private const DriverCapabilities FileChanges = DriverCapabilities.Write | DriverCapabilities.Delete | DriverCapabilities.Rename | DriverCapabilities.BlockWrite;

        [Test]
        public void Os9_FoldersAreMadeRenamedAndDeleted([Values("dsk", "vdk", "dmk")] string kind, [Values] bool dragon)
        {
            byte[] sectors = Os9StressRun.BuildEmptyImage(40, 1, dragon);
            using MemoryStream stream = ToStream(Wrap(kind, sectors));
            IFileSystemDriver driver = Make(kind);
            driver.Mount(stream, false);
            Assert.That(driver.FileSystemType, Does.Contain("OS-9").IgnoreCase.Or.Contain("RBF").IgnoreCase);
            Assert.That(driver.Capabilities & DriverCapabilities.AllChanges, Is.EqualTo(FileChanges | FolderChanges));
            Assert.That(driver.CapabilitiesAt("/"), Is.EqualTo(driver.Capabilities));

            byte[] data = DragonDosTestDisk.Pattern(3000, 1);
            driver.CreateDirectory("/WORK");
            driver.CreateDirectory("/WORK/SUB");
            driver.WriteFile("/WORK/SUB/one", data);
            Assert.Throws<IOException>(() => driver.DeleteDirectory("/WORK/SUB"), "not empty");
            Assert.Throws<IOException>(() => driver.CreateDirectory("/WORK"), "in use");
            driver.RenameFile("/WORK/SUB", "/WORK/OTHER");
            driver.RenameFile("/WORK/OTHER/one", "/WORK/OTHER/two");
            driver.RenameFile("/WORK/OTHER/two", "/three");

            IFileSystemDriver again = Make(kind);
            again.Mount(ToStream(stream.ToArray()), true);
            Assert.That(again.GetMetadata("/WORK/OTHER")!.IsDirectory, Is.True);
            Assert.That(again.ListDirectory("/WORK/OTHER"), Is.Empty);
            Assert.That(again.ReadFile("/three"), Is.EqualTo(data));
            Assert.That(again.Capabilities & DriverCapabilities.AllChanges, Is.EqualTo(DriverCapabilities.None), "read-only");
            Assert.Catch(() => again.CreateDirectory("/NO"));
            Assert.Catch(() => again.DeleteDirectory("/WORK/OTHER"));

            driver.DeleteDirectory("/WORK/OTHER");
            driver.DeleteDirectory("/WORK");
            driver.DeleteFile("/three");
            Assert.That(driver.ListDirectory("/"), Is.Empty);
        }

        // A DECB disk has 35 tracks, which a VDK image cannot have.
        [TestCase("dsk", false)]
        [TestCase("vdk", false)]
        [TestCase("dmk", false)]
        [TestCase("dsk", true)]
        [TestCase("dmk", true)]
        public void DragonDosAndDecb_HaveOneLevel(string kind, bool decb)
        {
            byte[] sectors = decb ? DragonDriverWriteTests.BlankDecb() : new DragonDskDriverProvider().CreateBlank("dragon-dsk-40ss", new System.Collections.Generic.Dictionary<string, string>());
            if (!decb)
            {
                sectors = sectors.AsSpan(sectors.Length - 40 * 18 * 256).ToArray(); // without the header of the file, if it has one
            }

            IFileSystemDriver driver = Make(kind);
            driver.Mount(ToStream(Wrap(kind, sectors)), false);
            Assert.That(driver.Capabilities & DriverCapabilities.AllChanges, Is.EqualTo(FileChanges));
            Assert.That(driver.Capabilities & DriverCapabilities.Subdirectories, Is.EqualTo(DriverCapabilities.None));
            NotSupportedException? refused = Assert.Throws<NotSupportedException>(() => driver.CreateDirectory("/WORK"));
            Assert.That(refused!.Message, Does.Contain("one level"));
            Assert.Throws<NotSupportedException>(() => driver.DeleteDirectory("/WORK"));
            driver.WriteFile("A.BIN", new byte[] { 1, 2, 3 });
            driver.RenameFile("/A.BIN", "/B.BIN");
            Assert.That(driver.GetMetadata("B.BIN"), Is.Not.Null);
            Assert.That(driver.GetMetadata("A.BIN"), Is.Null);
        }

        private static IFileSystemDriver Make(string kind) => kind switch
        {
            "dsk" => new DragonDskDriver(),
            "vdk" => new DragonVdkDriver(),
            _ => new DragonDmkDriver(),
        };

        private static byte[] Wrap(string kind, byte[] sectors) => kind switch
        {
            "dsk" => sectors,
            "vdk" => DragonContainerTests.Vdk(sectors, sectors.Length / (18 * 256), 1),
            _ => DragonStressTests.BuildDmk(sectors, sectors.Length / (18 * 256), 1, 18),
        };

        // It can grow, and is still readable after the driver closed it.
        private static MemoryStream ToStream(byte[] image)
        {
            MemoryStream stream = new MemoryStream();
            stream.Write(image);
            stream.Position = 0;
            return stream;
        }
    }
}
