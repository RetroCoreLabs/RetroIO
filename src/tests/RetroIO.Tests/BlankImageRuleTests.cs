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
using RetroIO.Storage.Formats;
using RetroIO.Storage.Formats.Drivers;
using RetroIO.Storage.Ndfs.Drivers;

namespace RetroIO.Tests
{
    /// <summary>
    /// The blank-image rule, checked over every file-system provider: a provider that writes offers
    /// blank images, and every blank image it offers is detected, mounts and takes a file.
    /// </summary>
    [TestFixture]
    public class BlankImageRuleTests
    {
        internal static IFileSystemDriverProvider[] AllProviders()
        {
            return new IFileSystemDriverProvider[]
            {
                new V7DriverProvider(),
                new CommodoreDiskDriverProvider(),
                new AmigaFloppyDriverProvider(),
                new AtariFloppyDriverProvider(),
                new AtariMsaDriverProvider(),
                new AtariStxDriverProvider(),
                new G64DriverProvider(),
                new AtariHardDiskDriverProvider(),
                new AmigaHardDiskDriverProvider(),
                new CmdHdDriverProvider(),
                new CpmDriverProvider(),
                new AmigaUnixBootDriverProvider(),
                new AmigaUnixTapeDriverProvider(),
                new CpioDriverProvider(),
                new LhaDriverProvider(),
                new LzxDriverProvider(),
                new DmsDriverProvider(),
                new ZipDriverProvider(),
                new CrtDriverProvider(),
                new DragonDmkDriverProvider(),
                new DragonDskDriverProvider(),
                new DragonVdkDriverProvider(),
                new FfsDriverProvider(),
                new P00DriverProvider(),
                new PcFloppyDriverProvider(),
                new PrgDriverProvider(),
                new S5DriverProvider(),
                new T64DriverProvider(),
                new TapDriverProvider(),
                new NdfsDriverProvider(),
            };
        }

        private static IEnumerable<TestCaseData> Layouts()
        {
            IFileSystemDriverProvider[] providers = AllProviders();
            for (int p = 0; p < providers.Length; p++)
            {
                if (providers[p] is IBlankImageProvider blank)
                {
                    IReadOnlyList<BlankImageLayout> layouts = blank.BlankLayouts;
                    for (int i = 0; i < layouts.Count; i++)
                    {
                        yield return new TestCaseData(providers[p].FileSystemType, layouts[i].Id).SetName("Blank " + layouts[i].Id);
                    }
                }
            }
        }

        [Test]
        public void EveryProviderThatWrites_OffersBlankImages()
        {
            IFileSystemDriverProvider[] providers = AllProviders();
            string missing = string.Empty;
            for (int p = 0; p < providers.Length; p++)
            {
                bool offers = providers[p] is IBlankImageProvider blank && blank.BlankLayouts.Count > 0;
                if (providers[p].SupportsWrite != offers)
                {
                    missing += " " + providers[p].FileSystemType + (offers ? " (offers blanks but says it cannot write)" : " (writes, no blank images)");
                }
            }

            Assert.That(missing, Is.Empty);
        }

        [Test]
        public void LayoutIds_AreUnique_AndSameBytesAsNamesRealLayouts()
        {
            HashSet<string> ids = new HashSet<string>();
            List<BlankImageLayout> all = new List<BlankImageLayout>();
            IFileSystemDriverProvider[] providers = AllProviders();
            for (int p = 0; p < providers.Length; p++)
            {
                if (providers[p] is IBlankImageProvider blank)
                {
                    for (int i = 0; i < blank.BlankLayouts.Count; i++)
                    {
                        Assert.That(ids.Add(blank.BlankLayouts[i].Id), Is.True, "duplicate layout id " + blank.BlankLayouts[i].Id);
                        all.Add(blank.BlankLayouts[i]);
                    }
                }
            }

            for (int i = 0; i < all.Count; i++)
            {
                for (int s = 0; s < all[i].SameBytesAs.Count; s++)
                {
                    Assert.That(ids.Contains(all[i].SameBytesAs[s]), Is.True, all[i].Id + " names " + all[i].SameBytesAs[s]);
                }
            }
        }

        [Test]
        public void OptionCheck_GivesTheRuleThatWasBroken()
        {
            OptionDescription id = FindOption("cbm-d64", "diskId");
            Assert.That(id.Check("A"), Is.EqualTo("Disk ID: must be exactly 2 characters"));
            Assert.That(id.Check("42"), Is.Null);

            OptionDescription name = FindOption("ndfs-floppy-360k", "directoryName");
            Assert.That(name.Check("PACK'ONE"), Is.EqualTo("Directory name: must not contain '"));
            Assert.That(name.Check("SIXTEEN-CHARS-XX"), Is.EqualTo("Directory name: at most 15 characters"));
            Assert.That(name.Check("PACK-ONE"), Is.Null);

            OptionDescription system = FindOption("ndfs-smd-75m", "systemNumber");
            Assert.That(system.Check("65536"), Is.EqualTo("System number (in the extended information): must be from 0 to 65535"));

            OptionDescription label = FindOption("pc-1440k", "volumeLabel");
            Assert.That(label.Check("TWELVE-CHARS"), Is.EqualTo("Volume label: at most 11 characters"));
        }

        [Test]
        public void CreateBlank_RefusesAValueCheckRefuses()
        {
            CommodoreDiskDriverProvider cbm = new CommodoreDiskDriverProvider();
            Dictionary<string, string> options = new Dictionary<string, string> { { "diskId", "A" } };
            Assert.Throws<ArgumentException>(() => cbm.CreateBlank("cbm-d64", options));
        }

        private static OptionDescription FindOption(string layoutId, string optionId)
        {
            IFileSystemDriverProvider[] providers = AllProviders();
            for (int p = 0; p < providers.Length; p++)
            {
                if (providers[p] is IBlankImageProvider blank)
                {
                    for (int i = 0; i < blank.BlankLayouts.Count; i++)
                    {
                        if (blank.BlankLayouts[i].Id != layoutId)
                        {
                            continue;
                        }

                        for (int k = 0; k < blank.BlankLayouts[i].Options.Count; k++)
                        {
                            if (blank.BlankLayouts[i].Options[k].Id == optionId)
                            {
                                return blank.BlankLayouts[i].Options[k];
                            }
                        }
                    }
                }
            }

            throw new AssertionException("no option " + optionId + " on " + layoutId);
        }

        // A window shows the size while the options are being chosen: each choice, flag and lowest number in turn.
        private static void SizeIsKnownBeforehand(IBlankImageProvider provider, BlankImageLayout layout)
        {
            if (layout.SizeBytes > 25 * 1024 * 1024 && layout.Id != "amiga-hd-custom" && layout.Id != "atari-hd-custom" && layout.Id != "amiga-hd-rdb-custom")
            {
                return; // the large disks have the same options as the small ones and only take longer
            }

            for (int i = 0; i < layout.Options.Count; i++)
            {
                OptionDescription option = layout.Options[i];
                List<string> values = new List<string>(option.Choices);
                if (option.Kind == OptionKind.Number && option.Minimum > 0)
                {
                    values.Add(option.Minimum.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }

                for (int j = 0; j < values.Count; j++)
                {
                    Dictionary<string, string> options = new Dictionary<string, string> { { option.Id, values[j] } };
                    using CountingStream made = new CountingStream();
                    provider.CreateBlank(layout.Id, options, made);
                    Assert.That(provider.SizeOf(layout.Id, options), Is.EqualTo(made.Length), option.Id + "=" + values[j]);
                }
            }
        }

        /// <summary>
        /// Keeps only how much was written.
        /// </summary>
        private sealed class CountingStream : Stream
        {
            private long _length;

            public override bool CanRead => false;

            public override bool CanSeek => false;

            public override bool CanWrite => true;

            public override long Length => _length;

            public override long Position { get => _length; set => throw new NotSupportedException(); }

            public override void Flush()
            {
            }

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count) => _length += count;
        }

        [TestCaseSource(nameof(Layouts))]
        public void BlankImage_IsDetectedMountsAndTakesAFile(string fileSystemType, string layoutId)
        {
            IFileSystemDriverProvider[] providers = AllProviders();
            IBlankImageProvider? blank = null;
            BlankImageLayout? layout = null;
            DriverFactory factory = new DriverFactory();
            for (int p = 0; p < providers.Length; p++)
            {
                factory.Register(providers[p]);
                if (providers[p].FileSystemType == fileSystemType)
                {
                    blank = (IBlankImageProvider)providers[p];
                }
            }

            for (int i = 0; i < blank!.BlankLayouts.Count; i++)
            {
                if (blank.BlankLayouts[i].Id == layoutId)
                {
                    layout = blank.BlankLayouts[i];
                }
            }

            BlankImageStream image = BlankImageStream.Create(blank, layoutId);
            Assert.That(image.Length, Is.EqualTo(layout!.SizeBytes), "size");
            Assert.That(blank.SizeOf(layoutId, new Dictionary<string, string>()), Is.EqualTo(layout.SizeBytes), "size with the default options");
            SizeIsKnownBeforehand(blank, layout);

            byte[] data = new byte[3000];
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = (byte)(i * 7 + 1);
            }

            // Mounted as the named layout: empty, takes a file, reads it back on a fresh mount.
            BlankImageStream namedStream = image.Copy();
            BlankImageStream named = WriteOneFile(blank.Mount(namedStream, false, layoutId), data, namedStream);
            IFileSystemDriver reread = blank.Mount(named.Reopen(writable: false), true, layoutId);
            Assert.That(reread.ReadFile(FindTestFile(reread)).AsSpan(0, data.Length).SequenceEqual(data), Is.True, "file read back");

            // Detected the way a program opens a file: by its path and extension.
            string folder = Path.Combine(Path.GetTempPath(), "retroio-blank-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string path = Path.Combine(folder, "blank" + layout.Extension);
                using (FileStream file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                {
                    image.CopyTo(file);
                }

                IFileSystemDriver? detected = factory.Detect(path);
                Assert.That(detected, Is.Not.Null, "detected");
                Assert.That(detected!.FileSystemType, Is.EqualTo(((IFileSystemDriverProvider)blank).CreateDriver().FileSystemType), "detected as its own file system");

                // The same image handed over as a stream, with no file name: found the same way.
                IFileSystemDriver? fromStream = factory.Detect(image.Reopen(writable: false));
                Assert.That(fromStream?.FileSystemType, Is.EqualTo(detected.FileSystemType), "detected from a stream as from the file");
                if (layout.SameBytesAs.Count == 0)
                {
                    // Plain detection must pick this exact layout: a file written through it reads
                    // back through the named mount.
                    BlankImageStream detectedStream = image.Copy();

                    // A partitioned disk is opened the way a program opens one: its first partition.
                    if (detected is IPartitionProvider partitioned && HasPartitionTable(path))
                    {
                        Assert.That(partitioned.SelectPartition("0"), Is.True, "partition 0 selected");
                    }

                    detected.Mount(detectedStream, false);
                    BlankImageStream viaDetect = WriteOneFile(detected, data, detectedStream);

                    // Compared by reading, not byte for byte: a file system may stamp the time.
                    IFileSystemDriver check = blank.Mount(viaDetect.Reopen(writable: false), true, layoutId);
                    Assert.That(check.ReadFile(FindTestFile(check)).AsSpan(0, data.Length).SequenceEqual(data), Is.True, "detection mounts the same layout");
                }
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        [TestCaseSource(nameof(Layouts))]
        public void DisposingTheDriver_ClosesTheImageFile(string fileSystemType, string layoutId)
        {
            IFileSystemDriverProvider[] providers = AllProviders();
            IBlankImageProvider? blank = null;
            DriverFactory factory = new DriverFactory();
            for (int p = 0; p < providers.Length; p++)
            {
                factory.Register(providers[p]);
                if (providers[p].FileSystemType == fileSystemType)
                {
                    blank = (IBlankImageProvider)providers[p];
                }
            }

            string extension = ".img";
            for (int i = 0; i < blank!.BlankLayouts.Count; i++)
            {
                if (blank.BlankLayouts[i].Id == layoutId)
                {
                    extension = blank.BlankLayouts[i].Extension;
                }
            }

            string folder = Path.Combine(Path.GetTempPath(), "retroio-release-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string path = Path.Combine(folder, "blank" + extension);
                using (FileStream file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                {
                    blank.CreateBlank(layoutId, new Dictionary<string, string>(), file);
                }


                // Mounted as the named layout, written to, disposed: the file must be free.
                IFileSystemDriver named = blank.Mount(new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read), false, layoutId);
                named.WriteFile(FindFolder(named) + TestFile(named), new byte[] { 1, 2, 3 });
                named.Dispose();
                AssertFileIsFree(path, "named mount");

                // Mounted by detection, disposed: the file must be free.
                IFileSystemDriver? detected = factory.Detect(path);
                Assert.That(detected, Is.Not.Null, "detected");
                if (detected is IPartitionProvider partitioned && HasPartitionTable(path))
                {
                    partitioned.SelectPartition("0");
                }

                detected!.Mount(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read), true);
                detected.ListDirectory("/");
                detected.Dispose();
                AssertFileIsFree(path, "detected mount");
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        // Checks that NO handle of this process is left on the image after Dispose.
        //
        // The open asks for write access but shares read, write and delete with everyone. So it fails
        // when any handle denies others writing, which every handle the drivers open does (the mounts
        // above open with FileShare.Read), and it does not fail when a virus scanner reads the new file
        // at the same moment: a scanner opens it sharing everything. Measured 2026-12-07 on this
        // machine: the old check (FileShare.None) failed 1 to 3 cases in every run of these 85, the
        // Windows Restart Manager named Microsoft Defender Antivirus Service as the holder, never this
        // test process. On Windows the Restart Manager is asked as well, and the test fails if this
        // process is one of the holders.
        private static void AssertFileIsFree(string path, string what)
        {
            try
            {
                using FileStream alone = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            }
            catch (IOException e)
            {
                Assert.Fail(what + ": the image file is still open after Dispose: " + e.Message + " " + FileHolders.Describe(path));
            }

            Assert.That(FileHolders.HeldByThisProcess(path), Is.False, what + ": this process still holds the image file after Dispose: " + FileHolders.Describe(path));
        }

        private static string FindFolder(IFileSystemDriver driver)
        {
            string folder = "/";
            CountFiles(driver, "/", ref folder);
            return folder;
        }

        private static bool HasPartitionTable(string path)
        {
            List<PartitionMetadata>? partitions = RetroIO.Storage.Formats.Partitions.PartitionDetectionService.DetectPartitions(path);
            return partitions != null && partitions.Count > 0;
        }

        private static BlankImageStream WriteOneFile(IFileSystemDriver driver, byte[] data, BlankImageStream stream)
        {
            // A blank disk holds no files. Folders the format always has (for example the SYSTEM
            // user of an NDFS disk) are allowed, but they must be empty too.
            string folder = "/";
            Assert.That(CountFiles(driver, "/", ref folder), Is.EqualTo(0), "a blank disk holds no files");
            driver.WriteFile(folder + TestFile(driver), data);
            if (driver is IDisposable disposable)
            {
                disposable.Dispose();
            }

            return stream.Reopen(writable: false);
        }

        private static string TestFile(IFileSystemDriver driver) => "TEST" + driver.ExtensionSeparator + "DAT";

        private static string FindTestFile(IFileSystemDriver driver)
        {
            string folder = "/";
            CountFiles(driver, "/", ref folder);
            return folder + TestFile(driver);
        }

        private static int CountFiles(IFileSystemDriver driver, string path, ref string firstFolder)
        {
            DirectoryEntry[] entries = driver.ListDirectory(path);
            int files = 0;
            for (int i = 0; i < entries.Length; i++)
            {
                if (entries[i].Metadata.IsDirectory)
                {
                    string sub = path + entries[i].Name + "/";
                    if (firstFolder == "/")
                    {
                        firstFolder = sub;
                    }

                    files += CountFiles(driver, sub, ref firstFolder);
                }
                else
                {
                    files++;
                }
            }

            return files;
        }
    }
}
