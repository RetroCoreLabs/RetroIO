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
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Local.Drivers;

namespace RetroIO.Tests
{
    /// <summary>
    /// The rules every file source shares (paths, read-only, one exception type keeping the cause),
    /// checked through a disk driver behind <see cref="DriverFileSource"/>.
    /// </summary>
    [TestFixture]
    public class DriverFileSourceTests
    {
        [TestCase(null, "/")]
        [TestCase("", "/")]
        [TestCase("/", "/")]
        [TestCase("A.TXT", "/A.TXT")]
        [TestCase("//USER3//A.TXT/", "/USER3/A.TXT")]
        [TestCase("\\USER3\\A.TXT", "/USER3/A.TXT")]
        public void Paths_HaveOneForm(string? given, string expected)
        {
            Assert.That(FileSourceBase.NormalizePath(given), Is.EqualTo(expected));
        }

        [TestCase("/../A.TXT")]
        [TestCase("/USER3/./A.TXT")]
        public void DotParts_AreRefused(string given)
        {
            FileSourceException? error = Assert.Throws<FileSourceException>(() => FileSourceBase.NormalizePath(given));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.InvalidValue));
        }

        [Test]
        public void ReadOnlySource_RefusesChanges_AndSaysSo()
        {
            using DriverFileSource source = Open(readOnly: true);
            FileSourceDescription description = source.Describe();
            Assert.That(description.IsReadOnly, Is.True);
            Assert.That(description.Abilities & DriverCapabilities.Write, Is.EqualTo(DriverCapabilities.None), "no write ability shown");
            FileSourceException? error = Assert.ThrowsAsync<FileSourceException>(() => source.WriteAsync("/A.TXT", new MemoryStream(new byte[] { 1 })));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.ReadOnly));
            error = Assert.ThrowsAsync<FileSourceException>(() => source.SetPropertiesAsync("/A.TXT", new Dictionary<string, string> { { CpmDriver.SystemKey, "true" } }));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.ReadOnly));
        }

        [Test]
        public void MissingFile_IsNotFound_WithTheCauseKept()
        {
            using DriverFileSource source = Open(readOnly: false);
            FileSourceException? error = Assert.ThrowsAsync<FileSourceException>(() => source.OpenReadAsync("/NOFILE.TXT"));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.NotFound));
            Assert.That(error.Path, Is.EqualTo("/NOFILE.TXT"));
            Assert.That(error.InnerException, Is.Not.Null, "the driver's own exception is kept");
        }

        [Test]
        public void WriteListReadDelete_GoThroughToTheDisk()
        {
            using DriverFileSource source = Open(readOnly: false);
            byte[] data = { 1, 2, 3, 4, 5 };
            source.WriteAsync("A.TXT", new MemoryStream(data)).GetAwaiter().GetResult();
            IReadOnlyList<FileMetadata> list = source.ListAsync("/").GetAwaiter().GetResult();
            bool found = false;
            for (int i = 0; i < list.Count; i++)
            {
                found |= list[i].Name == "A.TXT";
            }

            Assert.That(found, Is.True, "listed");
            using Stream read = source.OpenReadAsync("/A.TXT").GetAwaiter().GetResult();
            byte[] back = new byte[data.Length];
            read.ReadExactly(back);
            Assert.That(back, Is.EqualTo(data));
            source.DeleteAsync("/A.TXT").GetAwaiter().GetResult();
            Assert.That(source.GetEntryAsync("/A.TXT").GetAwaiter().GetResult(), Is.Null, "deleted");
        }

        private static DriverFileSource Open(bool readOnly)
        {
            CpmDriverProvider provider = new CpmDriverProvider();
            string layout = provider.BlankLayouts[0].Id;
            byte[] image = provider.CreateBlank(layout, new Dictionary<string, string>());
            MemoryStream stream = new MemoryStream();
            stream.Write(image, 0, image.Length);
            stream.Position = 0;
            return new DriverFileSource(provider.Mount(stream, readOnly, layout), "blank", string.Empty, readOnly);
        }
    }
}
