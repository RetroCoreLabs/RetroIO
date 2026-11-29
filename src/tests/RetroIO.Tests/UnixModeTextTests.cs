//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Local.Drivers;

namespace RetroIO.Tests
{
    /// <summary>
    /// The Unix mode shown as ls -l shows it (POSIX ls, long format).
    /// </summary>
    [TestFixture]
    [Category("Unit")]
    public sealed class UnixModeTextTests
    {
        [TestCase(0x1ED, "rwxr-xr-x")] // 0755
        [TestCase(0x1A4, "rw-r--r--")] // 0644
        [TestCase(0x000, "---------")]
        [TestCase(0x9ED, "rwsr-xr-x")] // 04755, set-user-id with x
        [TestCase(0x9A4, "rwSr--r--")] // 04644, set-user-id without x
        [TestCase(0x5ED, "rwxr-sr-x")] // 02755
        [TestCase(0x5A4, "rw-r-Sr--")] // 02644
        [TestCase(0x3FF, "rwxrwxrwt")] // 01777, the /tmp mode
        [TestCase(0x3FE, "rwxrwxrwT")] // 01776
        public void ModeText_IsTheLsLetters(int mode, string expected)
        {
            Assert.That(UnixFileProperties.ModeText(mode), Is.EqualTo(expected));
        }

        // A real 2.11BSD root: every file's mode comes back as nine letters, matching the number
        // the inode holds.
        [Test]
        public void ARealBsdDisk_ShowsModesAsLetters()
        {
            string path = TestData.FromVariable(TestData.TestImagesVariable, "bsd/211bsd-rl02-boot.img");
            if (!File.Exists(path))
            {
                Assert.Ignore("Test image not found: " + path);
            }

            RetroIO.Storage.Local.DriverFactory factory = new RetroIO.Storage.Local.DriverFactory();
            factory.Register(new V7DriverProvider());
            using IFileSource source = RetroIO.Storage.Local.DiskImageFileSource.Open(factory, path, true, "V7");
            IReadOnlyList<FileMetadata> top = source.ListAsync("/").GetAwaiter().GetResult();
            int checkedFiles = 0;
            for (int i = 0; i < top.Count; i++)
            {
                IReadOnlyDictionary<string, string> shown = source.GetPropertiesAsync(top[i].Path).GetAwaiter().GetResult();
                object raw = source.GetEntryAsync(top[i].Path).GetAwaiter().GetResult()!.Properties[UnixFileProperties.ModeKey];
                Assert.That(shown[UnixFileProperties.ModeKey], Is.EqualTo(UnixFileProperties.ModeText(System.Convert.ToInt64(raw))), top[i].Path);
                Assert.That(shown[UnixFileProperties.ModeKey], Does.Match("^[-r][-w][-xsS][-r][-w][-xsS][-r][-w][-xtT]$"), top[i].Path);
                checkedFiles++;
            }

            Assert.That(checkedFiles, Is.GreaterThan(5));
        }
    }
}
