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
using RetroIO.Storage.Ndfs.Drivers;
using RetroIO.Storage.Ndfs.Elements;
using RetroIO.Storage.Ndfs.PropertyBags;
using RetroIO.Storage.Ndfs.Security;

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

        // A backslash is an ordinary letter in the names of AmigaDOS, Unix and CP/M, and a folder
        // sign elsewhere. Seen in a real archive: a file named #?+-\ was read, and then not found.
        [TestCase("/SUB/A\\", "/SUB/A\\")]
        [TestCase("SUB//A\\B/", "/SUB/A\\B")]
        public void Paths_KeepABackslash_WhereItIsALetter(string given, string expected)
        {
            Assert.That(FileSourceBase.NormalizePath(given, backslashIsLetter: true), Is.EqualTo(expected));
            Assert.Throws<FileSourceException>(() => FileSourceBase.NormalizePath("/../A\\", backslashIsLetter: true));
        }

        [Test]
        public void ANameWithABackslash_IsOneName_OnAnAmigaDisk()
        {
            AmigaFloppyDriverProvider provider = new AmigaFloppyDriverProvider();
            CheckBackslashName(provider, provider.BlankLayouts[0].Id, "#?+-\\");
        }

        [Test]
        public void ANameWithABackslash_IsOneName_OnACpmDisk()
        {
            CpmDriverProvider provider = new CpmDriverProvider();
            CheckBackslashName(provider, provider.BlankLayouts[0].Id, "A\\B.TXT");
        }

        [Test]
        public void EachDiskSays_WhetherABackslashIsALetter()
        {
            Assert.That(new V7Driver().GetCapabilities().BackslashInNames, Is.True, "V7");
            Assert.That(new FfsDriver().GetCapabilities().BackslashInNames, Is.True, "FFS");
            Assert.That(new S5Driver().GetCapabilities().BackslashInNames, Is.True, "System V");
            Assert.That(new LhaDriver().GetCapabilities().BackslashInNames, Is.True, "LhA");
            Assert.That(new LzxDriver().GetCapabilities().BackslashInNames, Is.True, "LZX");
            Assert.That(new AmigaHardDiskDriver().GetCapabilities().BackslashInNames, Is.True, "Amiga hard disk");
            Assert.That(new PcFloppyDriver().GetCapabilities().BackslashInNames, Is.False, "PC floppy");
            Assert.That(new NdfsDriver().GetCapabilities().BackslashInNames, Is.False, "SINTRAN");
        }

        [Test]
        public void ABackslash_IsAFolderSign_OnAPcFloppy()
        {
            PcFloppyDriverProvider provider = new PcFloppyDriverProvider();
            using MemoryStream stream = new MemoryStream(provider.CreateBlank("pc-1440k", new Dictionary<string, string>()));
            using DriverFileSource source = new DriverFileSource(provider.Mount(stream, false, "pc-1440k"), "blank", string.Empty, false);
            source.CreateFolderAsync("/SUB").GetAwaiter().GetResult();
            source.WriteAsync("\\SUB\\A.TXT", new MemoryStream(new byte[] { 1 })).GetAwaiter().GetResult();
            Assert.That(source.GetEntryAsync("/SUB/A.TXT").GetAwaiter().GetResult(), Is.Not.Null);
        }

        // Writes, lists, reads and describes a file, each time by the path the disk's own list gives.
        private static void CheckBackslashName(IBlankImageProvider blank, string layout, string name)
        {
            MemoryStream stream = new MemoryStream();
            stream.Write(blank.CreateBlank(layout, new Dictionary<string, string>()));
            stream.Position = 0;
            using DriverFileSource source = new DriverFileSource(blank.Mount(stream, false, layout), "blank", string.Empty, false);
            source.WriteAsync("/" + name, new MemoryStream(new byte[] { 7 })).GetAwaiter().GetResult();
            IReadOnlyList<FileMetadata> list = source.ListAsync("/").GetAwaiter().GetResult();
            Assert.That(list, Has.Count.EqualTo(1));
            Assert.That(list[0].Name, Is.EqualTo(name));
            Assert.That(source.GetPropertiesAsync(list[0].Path).GetAwaiter().GetResult(), Is.Not.Empty);
            using Stream read = source.OpenReadAsync(list[0].Path).GetAwaiter().GetResult();
            Assert.That(read.ReadByte(), Is.EqualTo(7));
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

        [Test]
        public void DeleteFolder_OnlyWhereTheDiskCan_AndOnlyWhenEmpty()
        {
            PcFloppyDriverProvider provider = new PcFloppyDriverProvider();
            using MemoryStream stream = new MemoryStream(provider.CreateBlank("pc-1440k", new Dictionary<string, string>()));
            using DriverFileSource source = new DriverFileSource(provider.Mount(stream, false, "pc-1440k"), "blank", string.Empty, false);
            source.CreateFolderAsync("/SUB").GetAwaiter().GetResult();
            source.WriteAsync("/SUB/A.TXT", new MemoryStream(new byte[] { 1 })).GetAwaiter().GetResult();
            Assert.ThrowsAsync<FileSourceException>(() => source.DeleteFolderAsync("/SUB"), "not empty");
            source.DeleteAsync("/SUB/A.TXT").GetAwaiter().GetResult();
            source.DeleteFolderAsync("/SUB").GetAwaiter().GetResult();
            Assert.That(source.GetEntryAsync("/SUB").GetAwaiter().GetResult(), Is.Null);

            using DriverFileSource cpm = Open(readOnly: false);
            FileSourceException? error = Assert.ThrowsAsync<FileSourceException>(() => cpm.DeleteFolderAsync("/SUB"));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.NotSupported), "CP/M has no folders");
        }

        [Test]
        public void Ndfs_FilesWithTheSameNameAndAnotherType_AreLeftAlone()
        {
            NdfsDriverProvider provider = new NdfsDriverProvider();
            string layout = provider.BlankLayouts[0].Id;
            MemoryStream stream = new MemoryStream();
            stream.Write(provider.CreateBlank(layout, new Dictionary<string, string>()));
            stream.Position = 0;
            using IFileSystemDriver driver = provider.Mount(stream, false, layout);
            string user = "/" + driver.ListDirectory("/")[0].Name + "/";

            driver.WriteFile(user + "A:TEXT", new byte[] { 1 });
            driver.WriteFile(user + "A:SYMB", new byte[] { 2 });
            driver.WriteFile(user + "A", new byte[] { 3 });
            driver.WriteFile(user + "A:SYMB", new byte[] { 4 });
            Assert.That(driver.ListDirectory(user), Has.Length.EqualTo(3));
            Assert.That(driver.ReadFile(user + "A:TEXT"), Is.EqualTo(new byte[] { 1 }));
            Assert.That(driver.ReadFile(user + "A:SYMB"), Is.EqualTo(new byte[] { 4 }));
            Assert.That(driver.ReadFile(user + "A"), Is.EqualTo(new byte[] { 3 }));

            driver.DeleteFile(user + "A:SYMB");
            driver.DeleteFile(user + "A");
            Assert.Throws<FileNotFoundException>(() => driver.DeleteFile(user + "A"), "A:TEXT is another file");
            Assert.Throws<FileNotFoundException>(() => driver.DeleteFile(user + "A:PROG"));
            Assert.That(driver.ListDirectory(user), Has.Length.EqualTo(1));
            Assert.That(driver.ReadFile(user + "A:TEXT"), Is.EqualTo(new byte[] { 1 }));
        }

        [Test]
        public void Ndfs_ShowsDatesAsDates_AndChangesAccessInSintranLetters()
        {
            NdfsDriverProvider provider = new NdfsDriverProvider();
            string layout = provider.BlankLayouts[0].Id;
            byte[] image = provider.CreateBlank(layout, new Dictionary<string, string>());
            MemoryStream stream = new MemoryStream();
            stream.Write(image, 0, image.Length);
            stream.Position = 0;
            IFileSystemDriver driver = provider.Mount(stream, false, layout);
            using DriverFileSource source = new DriverFileSource(driver, "blank", string.Empty, false);
            string folder = "/" + source.ListAsync("/").GetAwaiter().GetResult()[0].Name + "/";
            string path = folder + "TEST:DATA";
            source.WriteAsync(path, new MemoryStream(new byte[] { 1, 2, 3 })).GetAwaiter().GetResult();

            // The shown date is the stored ND date word decoded, never the bare number.
            IDictionary<string, object> stored = ((IExtendedAttributeSupport)driver).GetFileProperties(path)!;
            IReadOnlyDictionary<string, string> shown = source.GetPropertiesAsync(path).GetAwaiter().GetResult();
            DateTime? created = NdDateTime.FromNdDate(Convert.ToUInt32(stored[NdfsPropertyBagKeys.DateCreated], System.Globalization.CultureInfo.InvariantCulture));
            Assert.That(shown[NdfsPropertyBagKeys.DateCreated], Is.EqualTo(created == null ? string.Empty : OptionDescription.ToText(created.Value)));

            // Access in SINTRAN's PUBLIC,FRIEND,OWN letters: owner all five rights, others none.
            source.SetPropertiesAsync(path, new Dictionary<string, string> { { NdfsPropertyBagKeys.AccessPermissionString, "N,N,RWACD" } }).GetAwaiter().GetResult();
            shown = source.GetPropertiesAsync(path).GetAwaiter().GetResult();
            Assert.That(shown[NdfsPropertyBagKeys.AccessBits], Is.EqualTo("31"), "OWN is bits 0-4, all set; FRIEND and PUBLIC clear");
            Assert.That(shown[NdfsPropertyBagKeys.AccessPermissionString], Is.EqualTo(SintranAccessForm.FormatAccessTriple(31)));

            // An empty field keeps that group: only PUBLIC changes.
            source.SetPropertiesAsync(path, new Dictionary<string, string> { { NdfsPropertyBagKeys.AccessPermissionString, "R,," } }).GetAwaiter().GetResult();
            Assert.That(source.GetPropertiesAsync(path).GetAwaiter().GetResult()[NdfsPropertyBagKeys.AccessBits], Is.EqualTo((31 | (1 << 10)).ToString(System.Globalization.CultureInfo.InvariantCulture)));

            // Letters SINTRAN does not take are refused, and the word stays.
            FileSourceException? error = Assert.ThrowsAsync<FileSourceException>(() => source.SetPropertiesAsync(path, new Dictionary<string, string> { { NdfsPropertyBagKeys.AccessPermissionString, "RX,," } }));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.InvalidValue));
            Assert.That(source.GetPropertiesAsync(path).GetAwaiter().GetResult()[NdfsPropertyBagKeys.AccessBits], Is.EqualTo("1055"));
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
