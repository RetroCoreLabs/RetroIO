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
using RetroIO.Tests;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Choosing a CP/M layout when opening: the list of layouts that fit, opening with one, and a
    /// layout typed in by hand reading the same files as the machine's own.
    /// </summary>
    [TestFixture]
    public class CpmLayoutChoiceTests
    {
        private static string Image(string machine, string name) => TestData.FromVariable(TestData.TestImagesVariable, Path.Combine("cpm", machine, name));

        [Test]
        public void ABlank200KImage_ListsEveryMachineOfThatSize_AsPossible()
        {
            CpmDriverProvider provider = new CpmDriverProvider();
            byte[] blank = provider.CreateBlank("kaypro2", new Dictionary<string, string>());
            IReadOnlyList<LayoutCandidate> found = provider.FindLayouts(new MemoryStream(blank));
            string ids = string.Empty;
            for (int i = 0; i < found.Count; i++)
            {
                ids += found[i].Id + " ";
                Assert.That(found[i].Certainty, Is.EqualTo(LayoutCertainty.Possible), found[i].Id + ": an empty directory proves nothing");
                Assert.That(found[i].Machine, Is.Not.Empty);
                Assert.That(found[i].Name, Is.Not.Empty);
            }

            Assert.That(ids, Is.EqualTo("kaypro2 osborne1 tiki100-200k "));
            for (int i = 0; i < found.Count; i++)
            {
                using IFileSystemDriver driver = provider.MountWithLayout(new MemoryStream(blank), true, found[i].Id);
                Assert.That(driver.ListDirectory("/").Length, Is.EqualTo(0), found[i].Id);
            }
        }

        [Test]
        public void ARealKayproDisk_ListsKayproFirst_AndOpensWithIt()
        {
            byte[] image = Load("kaypro", "cpm22-rom149.img");
            CpmDriverProvider provider = new CpmDriverProvider();
            IReadOnlyList<LayoutCandidate> found = provider.FindLayouts(new MemoryStream(image));
            Assert.That(found[0].Id, Is.EqualTo("kaypro2"));
            Assert.That(found[0].Certainty, Is.Not.EqualTo(LayoutCertainty.Possible));
            Assert.That(found[0].Reason, Does.Contain("file entries"));
            using IFileSystemDriver driver = provider.MountWithLayout(new MemoryStream(image), true, "kaypro2");
            Assert.That(driver.GetMetadata("/PIP.COM"), Is.Not.Null);
            Assert.Throws<ArgumentException>(() => provider.MountWithLayout(new MemoryStream(image), true, "c128-1581"), "a layout that does not fit is refused");
        }

        [Test]
        public void AMarkedDisk_HasOneSureLayout()
        {
            CpmDriverProvider provider = new CpmDriverProvider();
            byte[] blank = provider.CreateBlank("amstrad-cpc-data", new Dictionary<string, string>());
            IReadOnlyList<LayoutCandidate> found = provider.FindLayouts(new MemoryStream(blank));
            Assert.That(found.Count, Is.EqualTo(1));
            Assert.That(found[0].Id, Is.EqualTo("amstrad-cpc-data"));
            Assert.That(found[0].Certainty, Is.EqualTo(LayoutCertainty.Sure));
            using IFileSystemDriver driver = provider.MountWithLayout(new MemoryStream(blank), true, "amstrad-cpc-data");
        }

        [Test]
        public void TheKayproIiLayoutTypedIn_ReadsTheSameFilesAsTheBuiltInOne()
        {
            byte[] image = Load("kaypro", "cpm22-rom149.img");
            CpmDriverProvider provider = new CpmDriverProvider();
            Dictionary<string, string> kaypro = new Dictionary<string, string>
            {
                { "sector_size", "512" }, { "sectors_per_track", "10" }, { "tracks", "40" }, { "reserved_tracks", "1" },
                { "block_size", "1024" }, { "directory_entries", "64" }, { "skew", "1" },
            };
            SameFiles(provider.MountWithLayout(new MemoryStream(image), true, "kaypro2"), provider.MountWithCustomLayout(new MemoryStream(image), true, kaypro));

            kaypro["reserved_tracks"] = "3";
            Assert.Throws<ArgumentException>(() => provider.MountWithCustomLayout(new MemoryStream(image), true, kaypro), "no directory where the values put it");
            kaypro["reserved_tracks"] = "1";
            kaypro["directory_entries"] = "63";
            Assert.Throws<ArgumentException>(() => provider.MountWithCustomLayout(new MemoryStream(image), true, kaypro), "not a multiple of 4");
            kaypro["directory_entries"] = "64";
            kaypro["colour"] = "red";
            Assert.Throws<ArgumentException>(() => provider.MountWithCustomLayout(new MemoryStream(image), true, kaypro), "an unknown setting");
        }

        [Test]
        public void TheIbm3740LayoutTypedIn_WithSkewSix_ReadsTheSameFilesAsTheBuiltInOne()
        {
            string[] files = Directory.Exists(Path.GetDirectoryName(Image("ibm3740", "x"))!) ? Directory.GetFiles(Path.GetDirectoryName(Image("ibm3740", "x"))!) : Array.Empty<string>();
            byte[]? image = null;
            for (int i = 0; i < files.Length && image == null; i++)
            {
                if (new FileInfo(files[i]).Length == 77 * 26 * 128)
                {
                    image = File.ReadAllBytes(files[i]);
                }
            }

            if (image == null)
            {
                Assert.Ignore("No 256256-byte IBM 3740 image under cpm/ibm3740 in the test images.");
            }

            CpmDriverProvider provider = new CpmDriverProvider();
            Dictionary<string, string> ibm = new Dictionary<string, string>
            {
                { "sector_size", "128" }, { "sectors_per_track", "26" }, { "tracks", "77" }, { "reserved_tracks", "2" },
                { "block_size", "1024" }, { "directory_entries", "64" }, { "skew", "6" },
            };
            SameFiles(provider.MountWithLayout(new MemoryStream(image!), true, "ibm3740"), provider.MountWithCustomLayout(new MemoryStream(image!), true, ibm));
        }

        [Test]
        public void AnImageDiskFile_OpenedWithAChosenLayout_StaysAnImageDiskFileWhenSaved()
        {
            byte[] file = Load("osborne", "OCC1-001.IMD");
            CpmDriverProvider provider = new CpmDriverProvider();
            IReadOnlyList<LayoutCandidate> found = provider.FindLayouts(new MemoryStream(file));
            Assert.That(found[0].Id, Is.EqualTo("osborne1"));

            MemoryStream stream = new MemoryStream();
            stream.Write(file);
            using (IFileSystemDriver driver = provider.MountWithLayout(stream, false, "osborne1"))
            {
                Assert.That(driver.GetMetadata("/ASM.COM"), Is.Not.Null, "read through the ImageDisk sectors");
                driver.WriteFile("/NEW.TXT", new byte[] { 65, 66, 67 });
            }

            byte[] saved = stream.ToArray();
            Assert.That(System.Text.Encoding.ASCII.GetString(saved, 0, 3), Is.EqualTo("IMD"), "saved in ImageDisk form, not as flat sectors");
            using IFileSystemDriver again = provider.MountWithLayout(new MemoryStream(saved), true, "osborne1");
            Assert.That(again.GetMetadata("/NEW.TXT"), Is.Not.Null);
            Assert.That(again.GetMetadata("/ASM.COM"), Is.Not.Null);
        }

        private static void SameFiles(IFileSystemDriver a, IFileSystemDriver b)
        {
            using (a)
            using (b)
            {
                DirectoryEntry[] x = a.ListDirectory("/");
                DirectoryEntry[] y = b.ListDirectory("/");
                Assert.That(y.Length, Is.EqualTo(x.Length));
                Assert.That(x.Length, Is.GreaterThan(0));
                for (int i = 0; i < x.Length; i++)
                {
                    if (!x[i].Metadata!.IsDirectory)
                    {
                        Assert.That(b.ReadFile("/" + x[i].Name), Is.EqualTo(a.ReadFile("/" + x[i].Name)), x[i].Name);
                    }
                }
            }
        }

        private static byte[] Load(string machine, string name)
        {
            string path = Image(machine, name);
            if (!File.Exists(path))
            {
                Assert.Ignore("CP/M test image not found: " + path);
            }

            return File.ReadAllBytes(path);
        }
    }
}
