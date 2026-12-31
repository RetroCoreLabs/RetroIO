//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.Globalization;
using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Formats.Drivers;

namespace RetroIO.Tests
{
    /// <summary>
    /// The OS-9 attribute byte shown as letters beside its number, on a real NitrOS-9 disk.
    /// </summary>
    [TestFixture]
    [Category("Unit")]
    public sealed class Os9AccessTextTests
    {
        [Test]
        public void ARealOs9Disk_ShowsEachFilesAttributesAsLetters_MatchingTheNumber()
        {
            string path = TestData.FromVariable(TestData.TestImagesVariable, "os9/NOS9_6809_L1_v030300_d64_40s_1.dsk");
            if (!File.Exists(path))
            {
                Assert.Ignore("Test image not found: " + path);
            }

            DragonDskDriver driver = new DragonDskDriver();
            using FileStream stream = File.OpenRead(path);
            driver.Mount(stream, true);
            using DriverFileSource source = new DriverFileSource(driver, "nos9", path, true);

            // The letters are read only and are the readable form of the number.
            OptionDescription? access = source.Describe().Properties.Describe(DragonFileProperties.Os9AccessKey);
            Assert.That(access, Is.Not.Null);
            Assert.That(access!.CanChange, Is.False);
            Assert.That(access.ReadableFormOf, Is.EqualTo(DragonFileProperties.Os9AttributesKey));

            IReadOnlyList<FileMetadata> top = source.ListAsync("/").GetAwaiter().GetResult();
            int files = 0;
            for (int i = 0; i < top.Count; i++)
            {
                if (top[i].IsDirectory)
                {
                    continue;
                }

                IReadOnlyDictionary<string, string> p = source.GetPropertiesAsync(top[i].Path).GetAwaiter().GetResult();
                int bits = int.Parse(p[DragonFileProperties.Os9AttributesKey], CultureInfo.InvariantCulture);
                string letters = p[DragonFileProperties.Os9AccessKey];
                Assert.That(letters.Length, Is.EqualTo(8), top[i].Path);
                Assert.That(letters[0], Is.EqualTo('-'), top[i].Path + ": a file is not a directory");

                // Bit 6 down to bit 0: s, then e w r for everyone, e w r for the owner.
                const string Names = "sewrewr";
                for (int b = 0; b < 7; b++)
                {
                    bool set = (bits & (0x40 >> b)) != 0;
                    Assert.That(letters[b + 1], Is.EqualTo(set ? Names[b] : '-'), top[i].Path + " bit " + (6 - b));
                }

                files++;
            }

            Assert.That(files, Is.GreaterThan(0));
        }
    }
}
