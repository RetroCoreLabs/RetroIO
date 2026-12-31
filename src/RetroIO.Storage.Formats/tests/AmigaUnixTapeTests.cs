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
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Formats.Drivers;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Reading a copy of the install tape of Amiga Unix.
    /// </summary>
    [TestFixture]
    [Category("Unix")]
    public sealed class AmigaUnixTapeTests
    {
        private string _folder = string.Empty;

        [SetUp]
        public void MakeFolder() => _folder = Directory.CreateTempSubdirectory("retroio-tape").FullName;

        [TearDown]
        public void RemoveFolder() => Directory.Delete(_folder, recursive: true);

        [Test]
        public void TapeFiles_AreFolders_InTheOrderOfTheTape()
        {
            Write("zeta", Archive("first", "1"));
            Write("alpha", CpioTests.Pack(Archive("etc/second", "2"), 16, true));
            string index = Write("index.tape", Encoding.ASCII.GetBytes("zeta\r\n\r\nalpha\r\nmissing\r\n"));
            DriverFactory factory = new DriverFactory();
            factory.Register(new CpioDriverProvider());
            factory.Register(new AmigaUnixTapeDriverProvider());
            using IFileSource source = DiskImageFileSource.Open(factory, index, readOnly: false);
            Assert.That(Names(source, "/"), Is.EqualTo("zeta alpha missing"));
            Assert.That(Names(source, "/zeta"), Is.EqualTo("first"));
            Assert.That(Names(source, "/alpha/etc"), Is.EqualTo("second"));
            Assert.That(source.GetEntryAsync("/alpha/etc/second").GetAwaiter().GetResult()!.Size, Is.EqualTo(1));
        }

        [Test]
        public void TapeFile_IsReadWhenItsFolderIsOpened()
        {
            Write("one", Archive("a", "text"));
            using AmigaUnixTapeDriver driver = Mount("one\nbad\nmissing\n../one\n");
            Assert.That(driver.ListDirectory("/"), Has.Length.EqualTo(4));
            Assert.That(State(driver, 0), Is.EqualTo("not opened yet"));
            Assert.That(driver.VolumeLabel, Is.Empty);

            // Made only now: the driver has not looked for it before.
            Write("bad", CpioTests.Entry("b", 0x81A4, "cut"));
            Assert.That(Encoding.ASCII.GetString(driver.ReadFile("/one/a")), Is.EqualTo("text"));
            Assert.That(State(driver, 0), Is.EqualTo("1 files and folders"));
            Assert.That(driver.VolumeLabel, Is.Empty);
            Assert.That(driver.ListDirectory("/bad"), Has.Length.EqualTo(1));
            Assert.That(driver.VolumeLabel, Does.Contain("DAMAGED"));
            Assert.That(State(driver, 1), Does.Contain("ends after b"));
            Assert.That(Assert.Throws<InvalidDataException>(() => driver.ListDirectory("/missing"))!.Message, Does.Contain("not beside"));
            Assert.Throws<UnauthorizedAccessException>(() => driver.DeleteFile("/one/a"));
        }

        [Test]
        public void List_NeverLeavesItsFolder()
        {
            string inner = Directory.CreateDirectory(Path.Combine(_folder, "inner")).FullName;
            Write("secret", Archive("a", "text"));
            using AmigaUnixTapeDriver driver = new AmigaUnixTapeDriver();
            driver.SetImagePath(Path.Combine(inner, "index.tape"));
            driver.Mount(new MemoryStream(Encoding.ASCII.GetBytes("../secret\n" + Path.Combine(_folder, "secret"))), true);
            DirectoryEntry[] entries = driver.ListDirectory("/");
            Assert.That(entries, Has.Length.EqualTo(2));
            Assert.That(driver.GetMetadata("/../secret/a"), Is.Null);
            Assert.That(State(driver, 0), Is.EqualTo("not opened yet"), "a name with a slash cannot be reached at all");
        }

        [Test]
        public void OnlyAListWithTheRightName_IsATape()
        {
            AmigaUnixTapeDriverProvider provider = new AmigaUnixTapeDriverProvider();
            byte[] list = Encoding.ASCII.GetBytes("00\n01\n");
            Assert.That(provider.DetectConfidence(new DetectionHints { FileName = "index.tape", HeaderBytes = list }), Is.GreaterThan(0.9f));
            Assert.That(provider.DetectConfidence(new DetectionHints { FileName = "INDEX.TAPE", HeaderBytes = list }), Is.GreaterThan(0.9f));
            Assert.That(provider.DetectConfidence(new DetectionHints { FileName = "other.tape", HeaderBytes = list }), Is.Zero);
            Assert.That(provider.DetectConfidence(new DetectionHints { FileName = "index.tape", HeaderBytes = new byte[512] }), Is.Zero);
            Assert.Throws<InvalidOperationException>(() => new AmigaUnixTapeDriver().Mount(new MemoryStream(list), true), "without the place of the file");
        }

        /// <summary>
        /// Copies of the install tapes. They are licensed and not in the repository.
        /// </summary>
        /// <param name="version">
        /// The version.
        /// </param>
        /// <param name="count">
        /// How many tape files it has.
        /// </param>
        /// <param name="damaged">
        /// How many of them are known to be damaged.
        /// </param>
        [TestCase("2.01", 23, 0)]
        [TestCase("2.03", 27, 1)]
        [TestCase("2.1", 29, 0)]
        public void AmigaUnixTape_IsReadWhole(string version, int count, int damaged)
        {
            string index = Path.Combine(Environment.GetEnvironmentVariable("AMIGA_UNIX") ?? string.Empty, version, "tape", "index.tape");
            if (!File.Exists(index))
            {
                Assert.Ignore("Set AMIGA_UNIX to the folder with the Amiga Unix disks to run this test");
            }

            using AmigaUnixTapeDriver driver = new AmigaUnixTapeDriver();
            driver.SetImagePath(index);
            driver.Mount(new MemoryStream(File.ReadAllBytes(index)), true);
            DirectoryEntry[] parts = driver.ListDirectory("/");
            Assert.That(parts, Has.Length.EqualTo(count));
            int bad = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                Assert.That(driver.ListDirectory("/" + parts[i].Name), Is.Not.Empty);
                bad += State(driver, i).EndsWith("files and folders", StringComparison.Ordinal) ? 0 : 1;
            }

            Assert.That(bad, Is.EqualTo(damaged));
        }

        private static byte[] Archive(string name, string text) => CpioTests.Join(CpioTests.Entry(name, 0x81A4, text), CpioTests.Entry(CpioTests.Trailer, 0, string.Empty));

        private static string State(AmigaUnixTapeDriver driver, int part) => driver.GetVolumeInfo()!.Sections[0].Fields[part].Value;

        private string Write(string name, byte[] data)
        {
            string path = Path.Combine(_folder, name);
            File.WriteAllBytes(path, data);
            return path;
        }

        private AmigaUnixTapeDriver Mount(string list)
        {
            AmigaUnixTapeDriver driver = new AmigaUnixTapeDriver();
            driver.SetImagePath(Path.Combine(_folder, "index.tape"));
            driver.Mount(new MemoryStream(Encoding.ASCII.GetBytes(list)), readOnly: true);
            return driver;
        }

        private static string Names(IFileSource source, string path)
        {
            IReadOnlyList<FileMetadata> entries = source.ListAsync(path).GetAwaiter().GetResult();
            string[] names = new string[entries.Count];
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = entries[i].Name;
            }

            return string.Join(' ', names);
        }
    }
}
