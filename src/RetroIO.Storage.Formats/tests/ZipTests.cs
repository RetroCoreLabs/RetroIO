//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Drivers;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Reading .zip archives.
    /// </summary>
    [TestFixture]
    public sealed class ZipTests
    {
        private static readonly DateTime s_time = new DateTime(1993, 5, 7, 12, 34, 56);

        [Test]
        public void Archive_IsRecognised_ByItsMarkAndName()
        {
            ZipDriverProvider provider = new ZipDriverProvider();
            Assert.That(Confidence(provider, Archive(("a", "text")), ".zip"), Is.GreaterThan(0.9f));
            Assert.That(Confidence(provider, Archive(), ".ZIP"), Is.GreaterThan(0.9f), "an empty archive");
            Assert.That(Confidence(provider, Archive(("a", "text")), ".docx"), Is.InRange(0.5f, 0.79f), "not opened without asking");
            Assert.That(Confidence(provider, new byte[1000], ".zip"), Is.Zero);
            Assert.That(Confidence(provider, new byte[3], ".zip"), Is.Zero);
        }

        [Test]
        public void Files_AndFolders_AreRead()
        {
            string large = new StringBuilder().Insert(0, "The same line again and again.\n", 10_000).ToString();
            using ZipDriver driver = Mount(Archive(("Games/Elite/elite.txt", "right on"), ("Games/large", large), ("Empty/", ""), ("back\\slash.txt", "x"), ("none", "")));
            Assert.That(Names(driver, "/"), Is.EqualTo("Games Empty back none"));
            Assert.That(Names(driver, "/Games"), Is.EqualTo("Elite large"), "a folder that the archive does not list itself");
            Assert.That(driver.GetMetadata("/Empty")!.IsDirectory, Is.True);
            Assert.That(Text(driver, "/Games/Elite/elite.txt"), Is.EqualTo("right on"));
            Assert.That(Text(driver, "/Games/large"), Is.EqualTo(large));
            Assert.That(Text(driver, "/back/slash.txt"), Is.EqualTo("x"));
            Assert.That(driver.ReadFile("/none"), Is.Empty);
            FileMetadata file = driver.GetMetadata("/Games/large")!;
            Assert.That(file.Size, Is.EqualTo(large.Length));
            Assert.That(file.ModifiedTime, Is.EqualTo(s_time), "the time as it is in the archive");
            Assert.That(driver.CanWrite, Is.False);
            Assert.Throws<UnauthorizedAccessException>(() => driver.WriteFile("/new", new byte[1]));
        }

        [Test]
        public void APathOutOfTheArchive_StaysInside()
        {
            using ZipDriver driver = Mount(Archive(("../../up", "a"), ("/root", "b")));
            Assert.That(Names(driver, "/"), Is.EqualTo("up root"));
        }

        [Test]
        public void ANameOfDos_AndOneInUtf8WithoutItsMark_AreRead()
        {
            // The letters of the names are put in by hand: this makes archives as old programs do, without the mark for UTF-8.
            byte[] archive = Archive(("BL#B#R.TXT", "dos"), ("bl##b##r.txt", "utf-8"));
            Replace(archive, "BL#B#R.TXT", [.. "BL"u8, 0x8F, (byte)'B', 0x91, .. "R.TXT"u8]);
            Replace(archive, "bl##b##r.txt", "bl\u00E5b\u00E6r.txt"u8.ToArray());
            using ZipDriver driver = Mount(archive);
            Assert.That(Names(driver, "/"), Is.EqualTo("BL\u00C5B\u00E6R.TXT bl\u00E5b\u00E6r.txt"));
            Assert.That(Text(driver, "/bl\u00E5b\u00E6r.txt"), Is.EqualTo("utf-8"));
        }

        [Test]
        public void Damage_IsSaid_AndTheOtherFilesAreRead()
        {
            byte[] archive = Archive(CompressionLevel.NoCompression, ("bad", "broken text"), ("good", "text"));
            Replace(archive, "broken text", "brokem text"u8.ToArray());
            using (ZipDriver driver = Mount(archive))
            {
                Assert.That(Assert.Throws<InvalidDataException>(() => driver.ReadFile("/bad"))!.Message, Does.StartWith("/bad: ").And.Contain("checksum"));
                Assert.That(Text(driver, "/good"), Is.EqualTo("text"));
            }

            byte[] whole = Archive(("a", "text"));
            Assert.That(Assert.Throws<InvalidDataException>(() => Mount(whole.AsSpan(0, whole.Length - 30).ToArray()))!.Message, Does.Contain("end of the .zip archive"));
            Assert.Throws<InvalidDataException>(() => Mount(new byte[100]));
        }

        // Byte 8 of the entry in the list at the end holds the flags, and bit 0 says that there is a password; byte 10 holds the method.
        // The entry of the file itself has them at 6 and 8 (APPNOTE.TXT 4.3.7 and 4.3.12). Method 2 is Reduce, of the first PKZIP, and 95 is xz.
        [TestCase(6, 8, 1, "password")]
        [TestCase(8, 10, 2, "unsupported compression method")]
        [TestCase(8, 10, 95, "unsupported compression method")]
        public void AFileThatCannotBeUnpacked_IsListed_AndSaysWhyNot(int inFile, int inList, int value, string said)
        {
            byte[] archive = Archive(("old", "some text"));
            archive[inFile] = (byte)value;
            archive[archive.AsSpan().IndexOf("PK\u0001\u0002"u8) + inList] = (byte)value;
            using ZipDriver driver = Mount(archive);
            Assert.That(driver.GetMetadata("/old")!.Size, Is.EqualTo(9));
            Assert.That(Assert.Throws<InvalidDataException>(() => driver.ReadFile("/old"))!.Message, Does.Contain(said));
        }

        [Test]
        public void VolumeInfo_HasTheNumberOfFiles_AndTheComment()
        {
            using MemoryStream file = new MemoryStream();
            using (ZipArchive zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
            {
                zip.Comment = "From a cover disk";
                zip.CreateEntry("a");
            }

            using ZipDriver driver = Mount(file.ToArray());
            VolumeInfoSection section = driver.GetVolumeInfo()!.Sections[0];
            Assert.That(section.Fields[0].Value, Is.EqualTo("1"));
            Assert.That(section.Fields[1].Value, Is.EqualTo("From a cover disk"));
        }

        /// <summary>
        /// Real archives, which are not in the repository. Every file is read, and reading it checks its size and checksum.
        /// </summary>
        [Test]
        public void RealArchives_AreReadWhole()
        {
            string folder = Environment.GetEnvironmentVariable("ZIP_ARCHIVES") ?? string.Empty;
            if (!Directory.Exists(folder))
            {
                Assert.Ignore("Set ZIP_ARCHIVES to a folder with .zip files to run this test");
            }

            string[] files = Directory.GetFiles(folder, "*.zip", SearchOption.AllDirectories);
            Assert.That(files, Is.Not.Empty);
            int read = 0;
            List<string> problems = new List<string>();
            for (int f = 0; f < files.Length; f++)
            {
                try
                {
                    using ZipDriver driver = new ZipDriver();
                    driver.Mount(File.OpenRead(files[f]), readOnly: true);
                    Queue<string> folders = new Queue<string>(new[] { "/" });
                    while (folders.Count > 0)
                    {
                        DirectoryEntry[] entries = driver.ListDirectory(folders.Dequeue());
                        for (int i = 0; i < entries.Length; i++)
                        {
                            FileMetadata file = entries[i].Metadata!;
                            if (file.IsDirectory)
                            {
                                folders.Enqueue(file.Path);
                                continue;
                            }

                            try
                            {
                                Assert.That(driver.ReadFile(file.Path), Has.Length.EqualTo(file.Size));
                                read++;
                            }
                            catch (InvalidDataException problem)
                            {
                                problems.Add(files[f] + " " + problem.Message);
                            }
                        }
                    }
                }
                catch (InvalidDataException problem)
                {
                    problems.Add(files[f] + ": " + problem.Message);
                }
            }

            TestContext.Out.WriteLine(files.Length + " archives, " + read + " files read");
            Assert.That(problems, Is.Empty);
        }

        /// <summary>
        /// Makes an archive.
        /// </summary>
        internal static byte[] Archive(params (string Name, string Text)[] files) => Archive(CompressionLevel.Optimal, files);

        private static byte[] Archive(CompressionLevel level, params (string Name, string Text)[] files)
        {
            using MemoryStream file = new MemoryStream();
            using (ZipArchive zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
            {
                for (int i = 0; i < files.Length; i++)
                {
                    ZipArchiveEntry entry = zip.CreateEntry(files[i].Name, level);
                    entry.LastWriteTime = new DateTimeOffset(s_time);
                    using Stream content = entry.Open();
                    content.Write(Encoding.UTF8.GetBytes(files[i].Text));
                }
            }

            return file.ToArray();
        }

        // Puts other bytes in every place where a text is. The length stays the same.
        private static void Replace(byte[] archive, string text, byte[] with)
        {
            byte[] old = Encoding.ASCII.GetBytes(text);
            Assert.That(with, Has.Length.EqualTo(old.Length));
            int places = 0;
            int at;
            while ((at = archive.AsSpan().IndexOf(old)) >= 0)
            {
                with.CopyTo(archive, at);
                places++;
            }

            Assert.That(places, Is.GreaterThan(0));
        }

        private static ZipDriver Mount(byte[] archive)
        {
            ZipDriver driver = new ZipDriver();
            driver.Mount(new MemoryStream(archive), readOnly: true);
            return driver;
        }

        private static float Confidence(ZipDriverProvider provider, byte[] file, string extension)
            => provider.DetectConfidence(new DetectionHints { FileSize = file.Length, FileExtension = extension, HeaderBytes = file.AsSpan(0, Math.Min(file.Length, provider.RequiredHeaderBytes)).ToArray() });

        private static string Text(ZipDriver driver, string path) => Encoding.UTF8.GetString(driver.ReadFile(path));

        private static string Names(ZipDriver driver, string path)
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
