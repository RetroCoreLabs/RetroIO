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
using RetroIO.Storage.Formats.Drivers;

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

        // A real 2.11BSD root: every file's mode comes back as ls -l shows it, the type letter and nine
        // permission letters, matching the numbers the inode holds.
        [Test]
        public void ARealBsdDisk_ShowsModesAsLetters()
        {
            string path = TestData.FromVariable(TestData.TestImagesVariable, "bsd/211bsd-rl02-boot.img");
            if (!File.Exists(path))
            {
                Assert.Ignore("Test image not found: " + path);
            }

            RetroIO.Storage.Formats.DriverFactory factory = new RetroIO.Storage.Formats.DriverFactory();
            factory.Register(new V7DriverProvider());
            using IFileSource source = RetroIO.Storage.Formats.DiskImageFileSource.Open(factory, path, true, "V7");
            IReadOnlyList<FileMetadata> top = source.ListAsync("/").GetAwaiter().GetResult();
            int checkedFiles = 0;
            for (int i = 0; i < top.Count; i++)
            {
                IReadOnlyDictionary<string, string> shown = source.GetPropertiesAsync(top[i].Path).GetAwaiter().GetResult();
                object raw = source.GetEntryAsync(top[i].Path).GetAwaiter().GetResult()!.Properties[UnixFileProperties.ModeKey];
                object type = source.GetEntryAsync(top[i].Path).GetAwaiter().GetResult()!.Properties[UnixFileProperties.TypeKey];
                Assert.That(shown[UnixFileProperties.ModeKey], Is.EqualTo(UnixFileProperties.TypeLetter(System.Convert.ToInt32(type)) + UnixFileProperties.ModeText(System.Convert.ToInt64(raw))), top[i].Path);
                Assert.That(shown[UnixFileProperties.ModeKey], Does.Match("^[-dcblsp][-r][-w][-xsS][-r][-w][-xsS][-r][-w][-xtT]$"), top[i].Path);
                checkedFiles++;
            }

            Assert.That(checkedFiles, Is.GreaterThan(5));
        }

        [TestCase(0x1, 'p')]
        [TestCase(0x2, 'c')]
        [TestCase(0x4, 'd')]
        [TestCase(0x6, 'b')]
        [TestCase(0x8, '-')]
        [TestCase(0xA, 'l')]
        [TestCase(0xC, 's')]
        [TestCase(0x3, '?')] // V7's multiplexed character file; not a type in the 2.11BSD layout
        [TestCase(0x0, '?')]
        public void TypeLetter_IsTheLsLetter(int type, char expected)
        {
            Assert.That(UnixFileProperties.TypeLetter(type), Is.EqualTo(expected));
        }

        [TestCase(0x0102, "1, 2")]
        [TestCase(0x0302, "3, 2")]
        [TestCase(0xFF00, "255, 0")]
        public void DeviceText_IsMajorCommaMinor(int device, string expected)
        {
            Assert.That(UnixFileProperties.DeviceText(device), Is.EqualTo(expected));
        }

        // The device numbers come from each disk's own /dev/MAKEDEV: 2.11BSD "mknod null c 1 2; chmod 666
        // null" and "mknod console c 0 0"; SunOS 3.2 "mknod null c 3 2 ; chmod 666 null" and "mknod console
        // c 0 0 ; chmod 622 console". Read from the scripts on these two disks, 2026-12-22.
        [TestCase("bsd/211bsd-rl02-boot.img", "V7", "/dev/null", "crw-rw-rw-", "1, 2")]
        [TestCase("bsd/211bsd-rl02-boot.img", "V7", "/dev/console", null, "0, 0")]
        [TestCase("showcase/SunOS 3.2 disk.img", "FFS", "/dev/null", "crw-rw-rw-", "3, 2")]
        [TestCase("showcase/SunOS 3.2 disk.img", "FFS", "/dev/console", null, "0, 0")]
        public void ADevice_ShowsItsTypeAndMajorAndMinor(string image, string kind, string file, string? mode, string device)
        {
            using IFileSource source = OpenUnix(image, kind);
            FileMetadata entry = Find(source, "/dev", file);
            IReadOnlyDictionary<string, string> shown = source.GetPropertiesAsync(file).GetAwaiter().GetResult();
            Assert.That(shown[UnixFileProperties.TypeKey], Is.EqualTo("c character device"), file);
            Assert.That(shown[UnixFileProperties.DeviceKey], Is.EqualTo(device), file);
            if (mode != null)
            {
                Assert.That(shown[UnixFileProperties.ModeKey], Is.EqualTo(mode), file);
            }

            // The listing carries the same properties, so a file list needs no second question.
            Assert.That(UnixFileProperties.PropertyText(UnixFileProperties.DeviceKey, entry.Properties), Is.EqualTo(device), file + " in the listing");
        }

        // 2.11BSD's root holds symbolic links (sys, and usr/include): the type is l and the target is read
        // from the link's data.
        [Test]
        public void ASymbolicLink_ShowsTypeLAndItsTarget()
        {
            using IFileSource source = OpenUnix("bsd/211bsd-rl02-boot.img", "V7");
            FileMetadata entry = Find(source, "/", "/sys");
            IReadOnlyDictionary<string, string> shown = source.GetPropertiesAsync("/sys").GetAwaiter().GetResult();
            Assert.That(shown[UnixFileProperties.ModeKey], Does.StartWith("l"));
            Assert.That(shown[UnixFileProperties.TargetKey], Is.Not.Empty);
            Assert.That(entry.Properties[UnixFileProperties.TargetKey], Is.EqualTo(shown[UnixFileProperties.TargetKey]));
            TestContext.Out.WriteLine("/sys -> " + shown[UnixFileProperties.TargetKey]);
        }

        private static IFileSource OpenUnix(string image, string kind)
        {
            string path = TestData.FromVariable(TestData.TestImagesVariable, image);
            if (!File.Exists(path))
            {
                Assert.Ignore("Test image not found: " + path);
            }

            RetroIO.Storage.Formats.DriverFactory factory = new RetroIO.Storage.Formats.DriverFactory();
            factory.Register(new V7DriverProvider());
            factory.Register(new FfsDriverProvider());
            return RetroIO.Storage.Formats.DiskImageFileSource.Open(factory, path, true, kind);
        }

        private static FileMetadata Find(IFileSource source, string folder, string path)
        {
            IReadOnlyList<FileMetadata> list = source.ListAsync(folder).GetAwaiter().GetResult();
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Path == path)
                {
                    return list[i];
                }
            }

            Assert.Fail(path + " is not in the listing of " + folder);
            return null!;
        }
    }
}
