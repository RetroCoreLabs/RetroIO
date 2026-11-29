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
using System.Threading.Tasks;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Tests.FileSources
{
    /// <summary>
    /// A ZIP file as a read-only source: folders with and without their own entries, reading, and
    /// every change refused.
    /// </summary>
    [TestFixture]
    public class ZipFileSourceTests
    {
        private string _zip = null!;

        [SetUp]
        public void MakeZip()
        {
            _zip = Path.Combine(Path.GetTempPath(), "retroio-zip-" + Guid.NewGuid().ToString("N") + ".zip");
            using FileStream file = new FileStream(_zip, FileMode.CreateNew);
            using ZipArchive archive = new ZipArchive(file, ZipArchiveMode.Create);
            Add(archive, "readme.txt", "top");
            Add(archive, "games/elite/ELITE", "elite");
            Add(archive, "games/README", "games");
            archive.CreateEntry("empty/");
            Add(archive, "win\\path.txt", "windows");
        }

        [TearDown]
        public void RemoveZip()
        {
            File.Delete(_zip);
        }

        [Test]
        public async Task Folders_AreThereWithOrWithoutTheirOwnEntry()
        {
            using IFileSource zip = await new ZipFileSourceKind().OpenAsync(new Dictionary<string, string> { { ConnectionSettings.PathId, _zip } });
            Assert.That(Names(await zip.ListAsync("/")), Is.EqualTo("readme.txt: games/ empty/ win/ "));
            Assert.That(Names(await zip.ListAsync("/games")), Is.EqualTo("elite/ README: "));
            Assert.That(Names(await zip.ListAsync("/games/elite")), Is.EqualTo("ELITE: "));
            Assert.That(Names(await zip.ListAsync("/empty")), Is.Empty);
            Assert.That((await zip.GetEntryAsync("/games"))!.IsDirectory, Is.True, "a folder with no entry of its own");
            Assert.That((await zip.GetEntryAsync("/games/README"))!.Size, Is.EqualTo(5));
            Assert.That(await zip.GetEntryAsync("/Games"), Is.Null, "names keep their case");
            FileSourceException? missing = Assert.ThrowsAsync<FileSourceException>(() => zip.ListAsync("/nowhere"));
            Assert.That(missing!.Error, Is.EqualTo(FileSourceError.NotFound));
        }

        [Test]
        public async Task Files_ReadBack_AndEveryChangeIsRefused()
        {
            using IFileSource zip = new ZipFileSource(_zip);
            Assert.That(await Text(zip, "/games/elite/ELITE"), Is.EqualTo("elite"));
            Assert.That(await Text(zip, "/win/path.txt"), Is.EqualTo("windows"), "a backslash in a name is a folder");
            Assert.That(zip.Describe().IsReadOnly, Is.True);
            FileSourceException? write = Assert.ThrowsAsync<FileSourceException>(() => zip.WriteAsync("/new.txt", new MemoryStream(new byte[1])));
            Assert.That(write!.Error, Is.EqualTo(FileSourceError.ReadOnly));
            Assert.That(Assert.ThrowsAsync<FileSourceException>(() => zip.DeleteAsync("/readme.txt"))!.Error, Is.EqualTo(FileSourceError.ReadOnly));
            Assert.That(Assert.ThrowsAsync<FileSourceException>(() => zip.OpenReadAsync("/games"))!.Error, Is.EqualTo(FileSourceError.NotFound), "a folder is not a file");
        }

        [Test]
        public void ANonZipFile_IsRefusedWithItsReason()
        {
            File.WriteAllText(_zip, "not a zip");
            FileSourceException? e = Assert.Throws<FileSourceException>(() => new ZipFileSource(_zip));
            Assert.That(e!.Error, Is.EqualTo(FileSourceError.InvalidValue));
        }

        private static void Add(ZipArchive archive, string name, string text)
        {
            using Stream s = archive.CreateEntry(name).Open();
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            s.Write(bytes, 0, bytes.Length);
        }

        private static string Names(IReadOnlyList<FileMetadata> list)
        {
            string names = string.Empty;
            for (int i = 0; i < list.Count; i++)
            {
                names += list[i].Name + (list[i].IsDirectory ? "/ " : ": ");
            }

            return names;
        }

        private static async Task<string> Text(IFileSource source, string path)
        {
            using Stream s = await source.OpenReadAsync(path);
            using StreamReader reader = new StreamReader(s, Encoding.ASCII);
            return await reader.ReadToEndAsync();
        }
    }
}
