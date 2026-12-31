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
using RetroIO.Storage.Formats.Drivers;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// The disk image source and kind: formats listed from the drivers, a format found or named,
    /// and the reasons a setting is refused.
    /// </summary>
    [TestFixture]
    public class DiskImageFileSourceTests
    {
        private string _image = null!;

        [SetUp]
        public void MakeImage()
        {
            _image = Path.Combine(Path.GetTempPath(), "retroio-diskimage-" + Guid.NewGuid().ToString("N") + ".img");
            File.WriteAllBytes(_image, new CpmDriverProvider().CreateBlank("kaypro2", new Dictionary<string, string>()));
        }

        [TearDown]
        public void RemoveImage()
        {
            File.Delete(_image);
        }

        [Test]
        public void TheFormatChoice_ListsTheDriversFormats_WithEmptyMeaningFindIt()
        {
            DiskImageFileSourceKind kind = new DiskImageFileSourceKind(Factory());
            OptionDescription? format = null;
            for (int i = 0; i < kind.ConnectionOptions.Count; i++)
            {
                if (kind.ConnectionOptions[i].Id == DiskImageFileSourceKind.FileSystemId)
                {
                    format = kind.ConnectionOptions[i];
                }
            }

            Assert.That(format, Is.Not.Null);
            Assert.That(format!.Choices[0], Is.Empty);
            Assert.That(format.Choices, Does.Contain(new CpmDriverProvider().FileSystemType));
        }

        [Test]
        public void ANamedFormat_Opens_AndChangesReachTheFile()
        {
            DriverFactory factory = Factory();
            using (IFileSource disk = DiskImageFileSource.Open(factory, _image, false, new CpmDriverProvider().FileSystemType))
            {
                disk.WriteAsync("/HELLO.TXT", new MemoryStream(new byte[] { 72, 73 })).GetAwaiter().GetResult();
            }

            using IFileSource again = DiskImageFileSource.Open(factory, _image, true, new CpmDriverProvider().FileSystemType);
            Assert.That(again.GetEntryAsync("/HELLO.TXT").GetAwaiter().GetResult(), Is.Not.Null, "closing the source wrote the image");
            Assert.That(again.Describe().IsReadOnly, Is.True);
        }

        [Test]
        public void BadSettings_AreRefusedWithTheirReason()
        {
            DriverFactory factory = Factory();
            Assert.That(Assert.Throws<FileSourceException>(() => DiskImageFileSource.Open(factory, _image + ".none", true))!.Error, Is.EqualTo(FileSourceError.NotFound));
            Assert.That(Assert.Throws<FileSourceException>(() => DiskImageFileSource.Open(factory, _image, true, "NOSUCH"))!.Error, Is.EqualTo(FileSourceError.InvalidValue));
            Assert.That(Assert.Throws<FileSourceException>(() => DiskImageFileSource.Open(factory, _image, true, null, "z9"))!.Error, Is.EqualTo(FileSourceError.InvalidValue), "a partition that is none of the three forms");
            Assert.That(Assert.Throws<FileSourceException>(() => DiskImageFileSource.Open(factory, _image, true, new CpmDriverProvider().FileSystemType, "a"))!.Error, Is.EqualTo(FileSourceError.InvalidValue), "CP/M has no lettered partitions");
            Assert.That(Assert.Throws<FileSourceException>(() => DiskImageFileSource.Open(factory, _image, true, null, "2"))!.Error, Is.EqualTo(FileSourceError.NotFound), "a blank floppy has no MBR");
        }

        private static DriverFactory Factory()
        {
            DriverFactory factory = new DriverFactory();
            factory.Register(new CpmDriverProvider());
            return factory;
        }
    }
}
