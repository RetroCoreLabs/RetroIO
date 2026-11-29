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
using RetroIO.Storage.Local.Drivers;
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

        private static IFileSource CpmDisk()
        {
            CpmDriverProvider provider = new CpmDriverProvider();
            MemoryStream stream = new MemoryStream();
            stream.Write(provider.CreateBlank("kaypro2", new Dictionary<string, string>()));
            return new DriverFileSource(provider.Mount(stream, false, "kaypro2"), "blank", string.Empty, false);
        }
    }
}
