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
    /// <summary>
    /// Reading cpio archives, plain and packed.
    /// </summary>
    [TestFixture]
    [Category("Unix")]
    public sealed class CpioTests
    {
        internal const string Trailer = "TRAILER!!!";

        [Test]
        public void Archive_IsRecognised_ByItsContents()
        {
            byte[] archive = Archive();
            CpioDriverProvider provider = new CpioDriverProvider();
            Assert.That(Confidence(provider, archive), Is.GreaterThan(0.9f));
            Assert.That(Confidence(provider, Pack(archive, 16, true)), Is.GreaterThan(0.9f), "packed");
            Assert.That(Confidence(provider, AfterScript(archive)), Is.GreaterThan(0.9f), "after a script");
            Assert.That(Confidence(provider, Pack(new byte[5000], 16, true)), Is.Zero, "something else, packed");
            Assert.That(Confidence(provider, Encoding.ASCII.GetBytes("#!/bin/sh\n")), Is.Zero, "only a script");
            Assert.That(Confidence(provider, new byte[2000]), Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Files_FoldersAndLinks_AreRead(bool script)
        {
            using CpioDriver driver = Mount(script ? AfterScript(Archive()) : Archive());
            Assert.That(Names(driver, "/"), Is.EqualTo("usr dev"));
            Assert.That(Names(driver, "/usr"), Is.EqualTo("one two sh deep"));
            Assert.That(Encoding.ASCII.GetString(driver.ReadFile("/usr/two")), Is.EqualTo("hello"));
            Assert.That(Encoding.ASCII.GetString(driver.ReadFile("/usr/one")), Is.EqualTo("hello"), "its data is with the other name");
            Assert.That(driver.GetMetadata("/usr/one")!.Size, Is.EqualTo(5));
            Assert.That(driver.GetMetadata("/usr/sh")!.Properties[UnixFileProperties.TargetKey], Is.EqualTo("/bin/sh"));
            Assert.That(driver.GetMetadata("/dev/null")!.Properties[UnixFileProperties.DeviceKey], Is.EqualTo(3 << 8 | 2));
            Assert.That(driver.GetMetadata("/dev/big")!.Properties.ContainsKey(UnixFileProperties.DeviceKey), Is.False, "more than 8 bits");
            Assert.That(driver.GetMetadata("/usr/deep")!.IsDirectory, Is.True, "a folder the archive does not list");
            Assert.That(driver.ReadFile("/usr/deep/file"), Has.Length.EqualTo(3));
            Assert.That(driver.GetMetadata("/usr")!.Properties[UnixFileProperties.ModeKey], Is.EqualTo(0x1ED));
            Assert.That(driver.VolumeLabel, Is.Empty);
            Assert.Throws<UnauthorizedAccessException>(() => driver.WriteFile("/new", new byte[1]));
        }

        [Test]
        public void PathsNeverLeaveTheArchive()
        {
            using CpioDriver driver = Mount(Join(Entry("../../a/../b", 0x81A4, "x"), Entry("./c", 0x81A4, "y"), Entry("/d", 0x81A4, "z"), Entry(Trailer, 0, string.Empty)));
            Assert.That(Names(driver, "/"), Is.EqualTo("a b c d"));
        }

        // With 10 and 12 bits the table gets full. The program clears it then, or goes on with the full table.
        [TestCase(10, false)]
        [TestCase(10, true)]
        [TestCase(12, false)]
        [TestCase(12, true)]
        [TestCase(16, false)]
        [TestCase(16, true)]
        public void PackedArchive_IsTheSame(int longest, bool clear)
        {
            StringBuilder text = new StringBuilder();
            for (int i = 0; i < 9000; i++)
            {
                text.Append(i % 7 == 0 ? "aaaaaaaa" : (i * i % 1000).ToString("D3", System.Globalization.CultureInfo.InvariantCulture));
            }

            using CpioDriver driver = Mount(Pack(Join(Entry("text", 0x81A4, text.ToString()), Entry(Trailer, 0, string.Empty)), longest, clear));
            Assert.That(Encoding.ASCII.GetString(driver.ReadFile("/text")), Is.EqualTo(text.ToString()));
            Assert.That(driver.GetVolumeInfo()!.Sections[0].Fields[1].Value, Is.EqualTo("compress"));
        }

        [Test]
        public void DamagedArchive_GivesTheFilesBeforeTheDamage_AndSaysSo()
        {
            byte[] archive = Join(Entry("first", 0x81A4, "all of it"), Entry("second", 0x81A4, new string('x', 100)), Entry(Trailer, 0, string.Empty));
            using CpioDriver cut = Mount(archive.AsSpan(0, 300).ToArray());
            Assert.That(cut.ReadFile("/first"), Has.Length.EqualTo(9));
            Assert.That(Assert.Throws<InvalidDataException>(() => cut.ReadFile("/second"))!.Message, Does.Contain("second"));
            Assert.That(cut.VolumeLabel, Does.Contain("DAMAGED"));
            Assert.That(cut.GetVolumeInfo()!.Sections[0].Fields[2].Value, Is.EqualTo("the archive ends in second"));

            archive[Entry("first", 0x81A4, "all of it").Length + 3] = (byte)'x';
            using CpioDriver broken = Mount(archive);
            Assert.That(broken.GetVolumeInfo()!.Sections[0].Fields[2].Value, Is.EqualTo("the archive is damaged after first"));
            Assert.Throws<InvalidDataException>(() => Mount(new byte[200]));
        }

        // "070702": the header has the sum of all bytes of the file.
        [Test]
        public void Checksum_IsChecked()
        {
            byte[] good = Entry("a", 0x81A4, "ab", sum: 'a' + 'b');
            byte[] bad = Entry("b", 0x81A4, "ab", sum: 1);
            good[5] = bad[5] = (byte)'2';
            using CpioDriver driver = Mount(Join(good, bad, Entry(Trailer, 0, string.Empty)));
            Assert.That(driver.ReadFile("/a"), Has.Length.EqualTo(2));
            Assert.Throws<InvalidDataException>(() => driver.ReadFile("/b"));
        }

        /// <summary>
        /// Files of the install tapes of Amiga Unix. They are licensed and not in the repository.
        /// </summary>
        /// <param name="file">
        /// The file.
        /// </param>
        /// <param name="count">
        /// How many entries a separate reader counted.
        /// </param>
        /// <param name="damaged">
        /// Whether the file is known to be damaged.
        /// </param>
        [TestCase("2.1/tape/02", 2016, false)]
        [TestCase("2.1/tape/09", 2159, false)]
        [TestCase("2.01/tape/amigasrc.cpio.gz", 214, false)]
        [TestCase("2.03/tape/i_25.cpio", 566, true)]
        public void AmigaUnixTapeFile_IsRead(string file, int count, bool damaged)
        {
            string path = Path.Combine(Environment.GetEnvironmentVariable("AMIGA_UNIX") ?? string.Empty, file);
            if (!File.Exists(path))
            {
                Assert.Ignore("Set AMIGA_UNIX to the folder with the Amiga Unix disks to run this test");
            }

            using CpioDriver driver = Mount(File.ReadAllBytes(path));
            Assert.That(driver.GetVolumeInfo()!.Sections[0].Fields[0].Value, Is.EqualTo(count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Assert.That(driver.VolumeLabel.Length != 0, Is.EqualTo(damaged));
        }

        // ------------------------------------------------------------------ archives made by hand

        internal static byte[] Archive()
        {
            return Join(
                Entry("usr", 0x41ED, string.Empty, links: 3),
                Entry("usr/one", 0x81ED, string.Empty, links: 2, inode: 7),
                Entry("usr/two", 0x81ED, "hello", links: 2, inode: 7),
                Entry("usr/sh", 0xA1FF, "/bin/sh"),
                Entry("usr/deep/file", 0x81A4, "abc"),
                Entry("dev/null", 0x21B6, string.Empty, major: 3, minor: 2),
                Entry("dev/big", 0x21B6, string.Empty, major: 3, minor: 256),
                Entry(Trailer, 0, string.Empty));
        }

        internal static byte[] Entry(string name, int mode, string data, int links = 1, int inode = 1, int major = 0, int minor = 0, int sum = 0)
        {
            int[] fields = { inode, mode, 3, 4, links, 701328819, data.Length, 0, 0, major, minor, name.Length + 1, sum };
            StringBuilder text = new StringBuilder("070701");
            for (int i = 0; i < fields.Length; i++)
            {
                text.Append(fields[i].ToString("x8", System.Globalization.CultureInfo.InvariantCulture));
            }

            text.Append(name).Append('\0');
            text.Append('\0', -text.Length & 3).Append(data);
            text.Append('\0', -text.Length & 3);
            return Encoding.ASCII.GetBytes(text.ToString());
        }

        internal static byte[] Join(params byte[][] parts)
        {
            using MemoryStream all = new MemoryStream();
            for (int i = 0; i < parts.Length; i++)
            {
                all.Write(parts[i]);
            }

            return all.ToArray();
        }

        private static byte[] AfterScript(byte[] archive)
        {
            byte[] script = new byte[1024];
            Encoding.ASCII.GetBytes("#!/bin/sh\nexit\n").CopyTo(script, 0);
            return Join(script, archive);
        }

        // What compress does: the longest text that is in the table becomes one code. A full table is cleared when that is allowed.
        internal static byte[] Pack(byte[] data, int longest, bool clear)
        {
            using MemoryStream output = new MemoryStream();
            output.Write(new byte[] { 0x1F, 0x9D, (byte)(longest | (clear ? 0x80 : 0)) });
            Dictionary<(int, byte), int> table = new Dictionary<(int, byte), int>();
            List<int> group = new List<int>();
            int first = clear ? 257 : 256;
            int free = first;
            int bits = 9;
            int code = data[0];
            for (int i = 1; i < data.Length; i++)
            {
                if (table.TryGetValue((code, data[i]), out int longer))
                {
                    code = longer;
                    continue;
                }

                Put(output, group, code, bits);
                if (free > (1 << bits) - 1 && bits < longest)
                {
                    Flush(output, group, bits, true);
                    bits++;
                }

                if (free < 1 << longest)
                {
                    table.Add((code, data[i]), free++);
                }
                else if (clear)
                {
                    Put(output, group, 256, bits);
                    Flush(output, group, bits, true);
                    table.Clear();
                    free = first;
                    bits = 9;
                }

                code = data[i];
            }

            Put(output, group, code, bits);
            Flush(output, group, bits, false);
            return output.ToArray();
        }

        private static void Put(MemoryStream output, List<int> group, int code, int bits)
        {
            group.Add(code);
            if (group.Count == 8)
            {
                Flush(output, group, bits, true);
            }
        }

        // Eight codes fill as many bytes as a code has bits. Only the last group of the file may be shorter.
        private static void Flush(MemoryStream output, List<int> group, int bits, bool whole)
        {
            if (group.Count == 0)
            {
                return;
            }

            byte[] bytes = new byte[whole ? bits : (group.Count * bits + 7) / 8];
            for (int i = 0; i < group.Count * bits; i++)
            {
                bytes[i / 8] |= (byte)(((group[i / bits] >> (i % bits)) & 1) << (i % 8));
            }

            output.Write(bytes);
            group.Clear();
        }

        private static float Confidence(CpioDriverProvider provider, byte[] file)
        {
            byte[] start = file.AsSpan(0, Math.Min(file.Length, provider.RequiredHeaderBytes)).ToArray();
            return provider.DetectConfidence(new DetectionHints { HeaderBytes = start, FileSize = file.Length });
        }

        private static CpioDriver Mount(byte[] file)
        {
            CpioDriver driver = new CpioDriver();
            driver.Mount(new MemoryStream(file), readOnly: true);
            return driver;
        }

        private static string Names(CpioDriver driver, string path)
        {
            DirectoryEntry[] entries = driver.ListDirectory(path);
            string[] names = new string[entries.Length];
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = entries[i].Name;
            }

            return string.Join(' ', names);
        }
    }
}
