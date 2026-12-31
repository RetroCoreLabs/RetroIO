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
using System.Threading.Tasks;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Formats.Drivers;
using RetroIO.Storage.Ndfs.Elements;
using RetroIO.Storage.Ndfs.PropertyBags;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Tests.FileSources
{
    /// <summary>
    /// Copying with properties: off a disk into a folder (a side file beside the copy), back onto a
    /// disk (the properties set again), and between two disks.
    /// </summary>
    [TestFixture]
    public class FileCopyTests
    {
        private string _folder = null!;

        [SetUp]
        public void MakeFolder()
        {
            _folder = Path.Combine(Path.GetTempPath(), "retroio-filecopy-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
        }

        [TearDown]
        public void RemoveFolder()
        {
            Directory.Delete(_folder, recursive: true);
        }

        [Test]
        public async Task OffADiskAndBackOn_ThePropertiesTravelInTheSideFile()
        {
            using IFileSource disk = CpmDisk();
            await disk.WriteAsync("/HELLO.TXT", new MemoryStream(Encoding.ASCII.GetBytes("hello")));
            await disk.SetPropertiesAsync("/HELLO.TXT", new Dictionary<string, string> { { CpmDriver.ReadOnlyKey, "true" }, { CpmDriver.SystemKey, "true" } });

            using IFileSource folder = new LocalFolderFileSource(_folder, false);
            FileCopyResult outward = await FileCopy.CopyWithPropertiesAsync(disk, "/HELLO.TXT", folder, "/HELLO.TXT");
            Assert.That(outward.SideFilePath, Is.EqualTo("/HELLO.TXT.xat"));
            Assert.That(File.ReadAllText(Path.Combine(_folder, "HELLO.TXT")), Is.EqualTo("hello").Or.StartsWith("hello"));
            string json = File.ReadAllText(Path.Combine(_folder, "HELLO.TXT.xat"));
            Assert.That(json, Does.Contain("\"" + CpmDriver.ReadOnlyKey + "\": true"), "a yes/no is written as JSON true, as the side files always held it");
            Assert.That(json, Does.Contain("\"" + CpmDriver.UserKey + "\": 0"), "a number is written as a JSON number");

            using IFileSource other = CpmDisk();
            FileCopyResult inward = await FileCopy.CopyWithPropertiesAsync(folder, "/HELLO.TXT", other, "/HELLO.TXT");
            IReadOnlyDictionary<string, string> back = await other.GetPropertiesAsync("/HELLO.TXT");
            Assert.That(back[CpmDriver.ReadOnlyKey], Is.EqualTo("true"));
            Assert.That(back[CpmDriver.SystemKey], Is.EqualTo("true"));
            Assert.That(inward.NotCarried, Does.Contain(CpmDriver.UserKey), "the user area is part of the path, not a property the copy can set");
        }

        [Test]
        public async Task DiskToDisk_SetsThePropertiesOnTheCopy()
        {
            using IFileSource a = CpmDisk();
            using IFileSource b = CpmDisk();
            await a.WriteAsync("/X.COM", new MemoryStream(new byte[128]));
            await a.SetPropertiesAsync("/X.COM", new Dictionary<string, string> { { CpmDriver.ArchiveKey, "true" } });
            FileCopyResult result = await FileCopy.CopyWithPropertiesAsync(a, "/X.COM", b, "/X.COM");
            Assert.That(result.SideFilePath, Is.Empty);
            Assert.That((await b.GetPropertiesAsync("/X.COM"))[CpmDriver.ArchiveKey], Is.EqualTo("true"));
        }

        [Test]
        public async Task TheOlderSideFileName_IsStillRead_AndADamagedOneFailsTheCopy()
        {
            File.WriteAllText(Path.Combine(_folder, "OLD.TXT"), "x");
            File.WriteAllText(Path.Combine(_folder, "OLD.xat"), "{ \"" + CpmDriver.ReadOnlyKey + "\": true }");
            using IFileSource folder = new LocalFolderFileSource(_folder, false);
            using IFileSource disk = CpmDisk();
            await FileCopy.CopyWithPropertiesAsync(folder, "/OLD.TXT", disk, "/OLD.TXT");
            Assert.That((await disk.GetPropertiesAsync("/OLD.TXT"))[CpmDriver.ReadOnlyKey], Is.EqualTo("true"));

            File.WriteAllText(Path.Combine(_folder, "BAD.TXT"), "x");
            File.WriteAllText(Path.Combine(_folder, "BAD.TXT.xat"), "not json");
            FileSourceException? error = Assert.ThrowsAsync<FileSourceException>(() => FileCopy.CopyWithPropertiesAsync(folder, "/BAD.TXT", disk, "/BAD.TXT"));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.InvalidValue));
            Assert.That(error.Path, Is.EqualTo("/BAD.TXT.xat"));
        }

        /// <summary>
        /// A side file copied between two host folders keeps every value as it was written: a number
        /// stays a JSON number, so ndmonlib can read the host times and the dates of the copy.
        /// </summary>
        [Test]
        public async Task FolderToFolder_TheSideFileKeepsItsNumbers()
        {
            File.WriteAllText(Path.Combine(_folder, "A.TXT"), "x");
            string text = "{\n\t\"ndfs.host_created\":\t1796209893,\n\t\"ndfs.date_created\":\t3137651425,\n\t\"own\":\t\"text\"\n}";
            File.WriteAllText(Path.Combine(_folder, "A.TXT.xat"), text);
            using IFileSource folder = new LocalFolderFileSource(_folder, false);
            FileCopyResult result = await FileCopy.CopyWithPropertiesAsync(folder, "/A.TXT", folder, "/B.TXT");
            Assert.That(result.SideFilePath, Is.EqualTo("/B.TXT.xat"));
            Assert.That(result.Carried, Is.EquivalentTo(new[] { NdfsPropertyBagKeys.HostCreated, NdfsPropertyBagKeys.DateCreated, "own" }));
            using System.Text.Json.JsonDocument json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(_folder, "B.TXT.xat")));
            Assert.That(json.RootElement.GetProperty(NdfsPropertyBagKeys.HostCreated).GetRawText(), Is.EqualTo("1796209893"));
            Assert.That(json.RootElement.GetProperty(NdfsPropertyBagKeys.DateCreated).GetRawText(), Is.EqualTo("3137651425"));
            Assert.That(json.RootElement.GetProperty("own").GetRawText(), Is.EqualTo("\"text\""));
        }

        [Test]
        public async Task CarryProperties_AfterTheCallerWroteTheFileItself()
        {
            using IFileSource a = CpmDisk();
            await a.WriteAsync("/X.COM", new MemoryStream(new byte[128]));
            await a.SetPropertiesAsync("/X.COM", new Dictionary<string, string> { { CpmDriver.SystemKey, "true" } });
            using IFileSource folder = new LocalFolderFileSource(_folder, false);
            await folder.WriteAsync("/x.com", new MemoryStream(new byte[128]));
            FileCopyResult result = await FileCopy.CarryPropertiesAsync(a, "/X.COM", folder, "/x.com");
            Assert.That(result.SideFilePath, Is.EqualTo("/x.com.xat"));
            Assert.That(File.Exists(Path.Combine(_folder, "x.com.xat")), Is.True);
        }

        [Test]
        public void TheNameRule_IsTheSameEverywhere()
        {
            Assert.That(SideFile.NameFor("HELLO.TXT"), Is.EqualTo("HELLO.TXT.xat"));
            Assert.That(SideFile.OldNameFor("HELLO.TXT"), Is.EqualTo("HELLO.xat"));
            Assert.That(SideFile.FileNameOf("HELLO.TXT.xat"), Is.EqualTo("HELLO.TXT"));
            Assert.That(SideFile.IsSideFile("a.XAT"), Is.True);
            Assert.That(SideFile.IsSideFile("a.xat.bad"), Is.True);
            Assert.That(SideFile.IsDamaged("a.xat.bad"), Is.True);
            Assert.That(SideFile.IsSideFile("a.txt"), Is.False);
            Assert.That(NdfsXatSerializer.GetXatFileName("HELLO.TXT"), Is.EqualTo(SideFile.NameFor("HELLO.TXT")));
            Assert.That(NdfsXatSerializer.GetOldXatFileName("HELLO.TXT"), Is.EqualTo(SideFile.OldNameFor("HELLO.TXT")));
            Assert.That(RetroIO.Server.Core.FileSystem.XatSidecar.GetXatPath("/d/HELLO"), Is.EqualTo("/d/" + SideFile.NameFor("HELLO")));
        }

        [Test]
        public void ASideFileTheNdfsSerializerWrote_ReadsBackAsText()
        {
            string json = NdfsXatSerializer.SerializeToJson(new Dictionary<string, object> { { "n", 42 }, { "f", true }, { "s", "text" } });
            Dictionary<string, string> text = SideFile.FromJson(json);
            Assert.That(text["n"], Is.EqualTo("42"));
            Assert.That(text["f"], Is.EqualTo("true"));
            Assert.That(text["s"], Is.EqualTo("text"));
            Assert.Throws<FormatException>(() => SideFile.FromJson("[1,2]"));
        }

        // Ronny, 2026-11-29: a file copied onto a disk, from another disk or from a side file, gets
        // back its access word and its created, last read and last written dates.
        [Test]
        public async Task DiskToDisk_TheAccessWordAndTheThreeDatesComeBack_AsStored()
        {
            using NdfsDisk a = new NdfsDisk();
            using NdfsDisk b = new NdfsDisk();
            a.WriteWithStoredProperties("TEST:DATA", Stored);
            await FileCopy.CopyWithPropertiesAsync(a.Source, a.Path("TEST:DATA"), b.Source, b.Path("TEST:DATA"));
            AssertStored(b, "TEST:DATA");
        }

        [Test]
        public async Task OffAnNdfsDiskAndBackOn_TheAccessWordAndTheDatesComeBack()
        {
            using NdfsDisk a = new NdfsDisk();
            using NdfsDisk b = new NdfsDisk();
            a.WriteWithStoredProperties("TEST:DATA", Stored);
            using IFileSource folder = new LocalFolderFileSource(_folder, false);
            await FileCopy.CopyWithPropertiesAsync(a.Source, a.Path("TEST:DATA"), folder, "/TEST.DATA");
            await FileCopy.CopyWithPropertiesAsync(folder, "/TEST.DATA", b.Source, b.Path("TEST:DATA"));
            AssertStored(b, "TEST:DATA");
        }

        [Test]
        public async Task CarryProperties_OntoAnNdfsFileTheCallerWrote_RestoresTheAccessWordAndTheDates()
        {
            using NdfsDisk a = new NdfsDisk();
            using NdfsDisk b = new NdfsDisk();
            a.WriteWithStoredProperties("TEST:DATA", Stored);
            await b.Source.WriteAsync(b.Path("TEST:DATA"), new MemoryStream(new byte[] { 1, 2, 3 }));
            FileCopyResult result = await FileCopy.CarryPropertiesAsync(a.Source, a.Path("TEST:DATA"), b.Source, b.Path("TEST:DATA"));
            AssertStored(b, "TEST:DATA");
            Assert.That(result.Carried, Does.Contain(NdfsPropertyBagKeys.DateCreated));
            Assert.That(result.NotCarried, Does.Contain(NdfsPropertyBagKeys.PagesInFile), "the size is the disk's own");
            Assert.That(b.Read("TEST:DATA"), Is.EqualTo(new byte[] { 1, 2, 3 }), "the content the caller wrote is kept");
        }

        [Test]
        public async Task ASideFile_HoldsOnlyTheKeysTheSourceNames()
        {
            using IFileSource disk = new ExtraKeySource(CpmDisk());
            await disk.WriteAsync("/A.TXT", new MemoryStream(new byte[] { 65 }));
            using IFileSource folder = new LocalFolderFileSource(_folder, false);
            await FileCopy.CopyWithPropertiesAsync(disk, "/A.TXT", folder, "/A.TXT");
            string json = File.ReadAllText(Path.Combine(_folder, "A.TXT.xat"));
            Assert.That(json, Does.Contain(CpmDriver.ReadOnlyKey));
            Assert.That(json, Does.Not.Contain(ExtraKeySource.Key));
        }

        // RetroCommander, 2026-11-29: the side file holds the access word and its letters; a word
        // edited there must win over the letters left as they were exported.
        [Test]
        public async Task AnEditedAccessWordInTheSideFile_WinsOverTheOldLetters()
        {
            using NdfsDisk a = new NdfsDisk();
            using NdfsDisk b = new NdfsDisk();
            a.WriteWithStoredProperties("TEST:DATA", Stored);
            using IFileSource folder = new LocalFolderFileSource(_folder, false);
            await FileCopy.CopyWithPropertiesAsync(a.Source, a.Path("TEST:DATA"), folder, "/TEST.DATA");
            string xat = Path.Combine(_folder, "TEST.DATA.xat");
            string json = File.ReadAllText(xat);
            Assert.That(json, Does.Contain("\"" + NdfsPropertyBagKeys.AccessPermissionString + "\""), "the letters are in the side file");
            string before = "\"" + NdfsPropertyBagKeys.AccessBits + "\": 1055";
            Assert.That(json, Does.Contain(before));
            File.WriteAllText(xat, json.Replace(before, "\"" + NdfsPropertyBagKeys.AccessBits + "\": 31"));

            await FileCopy.CopyWithPropertiesAsync(folder, "/TEST.DATA", b.Source, b.Path("TEST:DATA"));
            Assert.That(Convert.ToUInt32(b.StoredProperties("TEST:DATA")[NdfsPropertyBagKeys.AccessBits], System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(31u));
        }

        // A date word with hour 24 has no exact date form, so it must travel as its number.
        private static readonly uint OddDate = (NdDateTime.ToNdDate(new DateTime(1990, 1, 2, 0, 0, 0)) & ~(0x1Fu << 12)) | (24u << 12);

        private static readonly Dictionary<string, object> Stored = new Dictionary<string, object>
        {
            { NdfsPropertyBagKeys.AccessBits, 1055u },
            { NdfsPropertyBagKeys.DateCreated, NdDateTime.ToNdDate(new DateTime(1987, 3, 14, 10, 20, 30)) },
            { NdfsPropertyBagKeys.LastDateOpenedForRead, OddDate },
            { NdfsPropertyBagKeys.LastDateOpenedForWrite, NdDateTime.ToNdDate(new DateTime(1988, 12, 31, 23, 59, 59)) },
        };

        private static void AssertStored(NdfsDisk disk, string name)
        {
            IDictionary<string, object> back = disk.StoredProperties(name);
            using IEnumerator<KeyValuePair<string, object>> e = Stored.GetEnumerator();
            while (e.MoveNext())
            {
                Assert.That(Convert.ToUInt32(back[e.Current.Key], System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo((uint)e.Current.Value), e.Current.Key);
            }
        }

        private static IFileSource CpmDisk()
        {
            CpmDriverProvider provider = new CpmDriverProvider();
            MemoryStream stream = new MemoryStream();
            stream.Write(provider.CreateBlank("kaypro2", new Dictionary<string, string>()));
            return new DriverFileSource(provider.Mount(stream, false, "kaypro2"), "blank", string.Empty, false);
        }
    }

    /// <summary>
    /// A blank NDFS floppy as a file source, with the driver kept for reading the stored words.
    /// </summary>
    internal sealed class NdfsDisk : IDisposable
    {
        private readonly IFileSystemDriver _driver;
        private readonly string _folder;

        public NdfsDisk()
        {
            RetroIO.Storage.Ndfs.Drivers.NdfsDriverProvider provider = new RetroIO.Storage.Ndfs.Drivers.NdfsDriverProvider();
            string layout = provider.BlankLayouts[0].Id;
            byte[] image = provider.CreateBlank(layout, new Dictionary<string, string>());
            MemoryStream stream = new MemoryStream();
            stream.Write(image, 0, image.Length);
            stream.Position = 0;
            _driver = provider.Mount(stream, false, layout);
            Source = new DriverFileSource(_driver, "blank", string.Empty, false);
            _folder = "/" + Source.ListAsync("/").GetAwaiter().GetResult()[0].Name + "/";
        }

        public DriverFileSource Source { get; }

        public string Path(string name) => _folder + name;

        public void WriteWithStoredProperties(string name, Dictionary<string, object> stored)
        {
            ((IExtendedAttributeSupport)_driver).WriteFileWithProperties(Path(name), new byte[] { 9, 8, 7 }, new Dictionary<string, object>(stored));
        }

        public IDictionary<string, object> StoredProperties(string name) => ((IExtendedAttributeSupport)_driver).GetFileProperties(Path(name))!;

        public byte[] Read(string name) => _driver.ReadFile(Path(name));

        public void Dispose() => Source.Dispose();
    }

    /// <summary>
    /// Passes every call on, but adds a property the source does not name, as a careless source could.
    /// </summary>
    internal sealed class ExtraKeySource : IFileSource
    {
        public const string Key = "not_named_by_the_source";

        private readonly IFileSource _inner;

        public ExtraKeySource(IFileSource inner)
        {
            _inner = inner;
        }

        public FileSourceDescription Describe() => _inner.Describe();

        public async Task<IReadOnlyDictionary<string, string>> GetPropertiesAsync(string path, System.Threading.CancellationToken cancellationToken = default)
        {
            Dictionary<string, string> all = new Dictionary<string, string>(await _inner.GetPropertiesAsync(path, cancellationToken), StringComparer.Ordinal);
            all[Key] = "x";
            return all;
        }

        public Task<IReadOnlyList<FileMetadata>> ListAsync(string path, System.Threading.CancellationToken cancellationToken = default) => _inner.ListAsync(path, cancellationToken);

        public Task<FileMetadata?> GetEntryAsync(string path, System.Threading.CancellationToken cancellationToken = default) => _inner.GetEntryAsync(path, cancellationToken);

        public Task<Stream> OpenReadAsync(string path, System.Threading.CancellationToken cancellationToken = default) => _inner.OpenReadAsync(path, cancellationToken);

        public Task WriteAsync(string path, Stream content, IReadOnlyDictionary<string, string>? properties = null, System.Threading.CancellationToken cancellationToken = default) => _inner.WriteAsync(path, content, properties, cancellationToken);

        public Task DeleteAsync(string path, System.Threading.CancellationToken cancellationToken = default) => _inner.DeleteAsync(path, cancellationToken);

        public Task RenameAsync(string fromPath, string toPath, System.Threading.CancellationToken cancellationToken = default) => _inner.RenameAsync(fromPath, toPath, cancellationToken);

        public Task CreateFolderAsync(string path, System.Threading.CancellationToken cancellationToken = default) => _inner.CreateFolderAsync(path, cancellationToken);

        public Task DeleteFolderAsync(string path, System.Threading.CancellationToken cancellationToken = default) => _inner.DeleteFolderAsync(path, cancellationToken);

        public Task SetPropertiesAsync(string path, IReadOnlyDictionary<string, string> changes, System.Threading.CancellationToken cancellationToken = default) => _inner.SetPropertiesAsync(path, changes, cancellationToken);

        public void Dispose() => _inner.Dispose();
    }
}
