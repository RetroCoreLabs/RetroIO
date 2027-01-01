//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.BlockDevices;
using RetroIO.Storage.Formats.Drivers;
using RetroIO.Storage.Formats.FileSystems;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Amiga floppies: made here, made by xdftool (environment variable XDFTOOL), and real ones (folder AMIGA_DISKS,
    /// only read).
    /// </summary>
    [TestFixture]
    [Category("Amiga")]
    public sealed partial class AmigaFloppyTests
    {
        private const int Root = 880;
        private static readonly DateTime SampleDate = new DateTime(1994, 6, 6, 12, 30, 30);

        // The blank disk worked out in the Amiga Internals documents: ofs.md and ffs.md, "A worked example".
        [Test]
        public void BlankDisk_IsTheOneInTheDocuments()
        {
            byte[] disk = Blank(0);
            Assert.That(disk.AsSpan(0, 1024).IndexOfAnyExcept((byte)0), Is.Zero);
            Assert.That(Long(disk, 0, 0), Is.EqualTo(0x444F5300u));
            Assert.That(Long(disk, Root, 20), Is.EqualTo(0x86412E27u), "checksum of the root block");
            Assert.That(Long(disk, Root + 1, 0), Is.EqualTo(0xC000C037u), "checksum of the bitmap");
            Assert.That(Long(disk, Root + 1, 112), Is.EqualTo(0xFFFF3FFFu));

            byte[] cached = Blank(5);
            Assert.That(Long(cached, Root, 504), Is.EqualTo(882u));
            Assert.That(Long(cached, 882, 20), Is.EqualTo(0xFFFFF8FDu), "checksum of the empty directory cache");
        }

        // The hash values of the same documents: a name must be at its place in the table of the root block.
        [TestCase(0, "s", 24)]
        [TestCase(0, "c", 8)]
        [TestCase(0, "Devs", 22)]
        [TestCase(0, "Startup-Sequence", 49)]
        [TestCase(0, "file_1a", 56)]
        [TestCase(1, "\u00E9", 30)]
        [TestCase(3, "\u00E9", 70)]
        [TestCase(1, "\u00C9", 70)]
        public void Name_IsAtItsHash(int variant, string name, int place)
        {
            MemoryStream stream = ToStream(Blank((byte)variant));
            using AmigaFloppyDriver driver = Mount(stream);
            driver.WriteFile("/" + name, new byte[1]);
            Assert.That(Long(stream.ToArray(), Root, 24 + 4 * place), Is.Not.Zero);
        }

        [Test]
        public void EveryType_KeepsFilesOfEverySize([Range(0, 7)] int variant)
        {
            int data = (variant & 1) != 0 ? 512 : 488;
            int[] sizes = { 0, 1, data - 1, data, data + 1, 72 * data, 72 * data + 1, 144 * data, 145 * data + 7 };
            MemoryStream stream = ToStream(Blank((byte)variant));
            AmigaFloppyDriver driver = Mount(stream);
            driver.TryGetSpace(out long before, out _);
            driver.CreateDirectory("/Tools");
            driver.CreateDirectory("/Tools/Deep");
            for (int i = 0; i < sizes.Length; i++)
            {
                driver.WriteFile("/Tools/Deep/file" + i, Content(i, sizes[i]));
            }

            driver.Dispose();
            CheckBitmap(stream.ToArray());

            stream = ToStream(stream.ToArray());
            driver = Mount(stream);
            Assert.That(driver.ListDirectory("/tools/DEEP"), Has.Length.EqualTo(sizes.Length));
            for (int i = 0; i < sizes.Length; i++)
            {
                Assert.That(driver.ReadFile("/Tools/Deep/FILE" + i), Is.EqualTo(Content(i, sizes[i])), "size " + sizes[i]);
                Assert.That(driver.GetMetadata("/Tools/Deep/file" + i)!.Size, Is.EqualTo(sizes[i]));
                driver.WriteFile("/Tools/Deep/file" + i, Content(i + 50, 1000)); // shorter or longer than it was
            }

            CheckBitmap(stream.ToArray());
            for (int i = 0; i < sizes.Length; i++)
            {
                Assert.That(driver.ReadFile("/Tools/Deep/file" + i), Is.EqualTo(Content(i + 50, 1000)));
                driver.DeleteFile("/Tools/Deep/file" + i);
            }

            driver.DeleteDirectory("/Tools/Deep");
            driver.DeleteDirectory("/Tools");
            driver.TryGetSpace(out long after, out _);
            Assert.That(after, Is.EqualTo(before));
            Assert.That(driver.ListDirectory("/"), Is.Empty);
            CheckBitmap(stream.ToArray());
        }

        // 200 names in 72 places give long chains; the cache of one directory then takes many blocks.
        [Test]
        public void ManyFiles_AreFoundRenamedAndDeleted([Values(0, 3, 4, 5, 7)] int variant)
        {
            MemoryStream stream = ToStream(Blank((byte)variant));
            using AmigaFloppyDriver driver = Mount(stream);
            driver.CreateDirectory("/a");
            driver.CreateDirectory("/b");
            for (int i = 0; i < 200; i++)
            {
                driver.WriteFile("/a/entry" + i, new byte[] { (byte)i });
            }

            for (int i = 0; i < 200; i += 2)
            {
                driver.RenameFile("/a/entry" + i, "/b/moved" + i);
                driver.DeleteFile("/a/entry" + (i + 1));
            }

            Assert.That(driver.ListDirectory("/a"), Is.Empty);
            Assert.That(driver.ListDirectory("/b"), Has.Length.EqualTo(100));
            for (int i = 0; i < 200; i += 2)
            {
                Assert.That(driver.ReadFile("/b/moved" + i), Is.EqualTo(new[] { (byte)i }));
            }

            Assert.Throws<IOException>(() => driver.RenameFile("/b", "/b/inside"));
            Assert.Throws<IOException>(() => driver.RenameFile("/b/moved0", "/b/MOVED2"));
            driver.RenameFile("/b/moved0", "/b/MOVED0");
            Assert.That(driver.GetMetadata("/b/moved0")!.Name, Is.EqualTo("MOVED0"));
            CheckBitmap(stream.ToArray());
        }

        [Test]
        public void FullDisk_AndRefusedNames_LeaveTheImageAsItWas([Values(0, 1, 5)] int variant)
        {
            MemoryStream stream = ToStream(Blank((byte)variant));
            using AmigaFloppyDriver driver = Mount(stream);
            driver.WriteFile("/keep", Content(1, 400000));
            byte[] before = stream.ToArray();

            Assert.Throws<IOException>(() => driver.WriteFile("/more", new byte[600000]));
            Assert.Throws<IOException>(() => driver.WriteFile("/keep", new byte[900000]));
            Assert.Throws<ArgumentException>(() => driver.WriteFile("/" + new string('x', 31), new byte[1]));
            Assert.Throws<ArgumentException>(() => driver.WriteFile("/a:b", new byte[1]));
            Assert.Throws<ArgumentException>(() => driver.WriteFile("/\u20AC", new byte[1]));
            Assert.Throws<DirectoryNotFoundException>(() => driver.WriteFile("/none/x", new byte[1]));
            Assert.Throws<IOException>(() => driver.CreateDirectory("/KEEP"));
            Assert.That(stream.ToArray(), Is.EqualTo(before));
            Assert.That(driver.ReadFile("/keep"), Is.EqualTo(Content(1, 400000)));
        }

        // Every free block can be used: the file fills the disk to the last one.
        [Test]
        public void Disk_CanBeFilledToTheLastBlock([Values(901120, 1802240)] int size)
        {
            MemoryStream stream = ToStream(Blank(1, size));
            using AmigaFloppyDriver driver = Mount(stream);
            driver.TryGetSpace(out long free, out _);
            int blocks = (int)(free / 512) - 1;                    // the header
            int data = blocks - (blocks - 72 + 72) / 73;           // one pointer block for every 72 data blocks after the first 72
            driver.WriteFile("/all", Content(3, data * 512));
            driver.TryGetSpace(out free, out _);
            Assert.That(free, Is.Zero);
            Assert.That(driver.ReadFile("/all"), Is.EqualTo(Content(3, data * 512)));
            Assert.Throws<IOException>(() => driver.WriteFile("/x", Array.Empty<byte>()));
            CheckBitmap(stream.ToArray());
        }

        [Test]
        public void Properties_AreKept_AndSurviveANewWrite([Range(0, 7)] int variant)
        {
            string comment = new string('c', 79);
            string name = variant >= 6 ? new string('n', 107) : new string('n', 30);
            MemoryStream stream = ToStream(Blank((byte)variant));
            using AmigaFloppyDriver driver = Mount(stream);
            driver.WriteFile("/" + name, new byte[5]);
            driver.SetFileProperties("/" + name, new Dictionary<string, object>
            {
                { AmigaFloppyDriver.CommentKey, comment },
                { AmigaFloppyDriver.DateKey, SampleDate },
                { AmigaFloppyDriver.ScriptKey, true },
                { AmigaFloppyDriver.DeleteKey, false },
                { AmigaFloppyDriver.ArchiveKey, true },
                { AmigaFloppyDriver.UserKey, 7 },
                { AmigaFloppyDriver.OtherProtectionKey, 0x800001 },
            });
            CheckBitmap(stream.ToArray());
            FileMetadata metadata = driver.GetMetadata("/" + name)!;
            Assert.That(metadata.Name, Is.EqualTo(name));
            Assert.That(metadata.ModifiedTime, Is.EqualTo(SampleDate));
            Assert.That(metadata.Attributes, Is.EqualTo("-s-arwe-"));
            Assert.That(metadata.GetProperty<uint>("Protection"), Is.EqualTo(0x80000151u));

            driver.WriteFile("/" + name, new byte[6]);
            IDictionary<string, object> after = driver.GetFileProperties("/" + name)!;
            Assert.That(after[AmigaFloppyDriver.CommentKey], Is.EqualTo(comment));
            Assert.That(after[AmigaFloppyDriver.DeleteKey], Is.False);
            Assert.That(after[AmigaFloppyDriver.ArchiveKey], Is.False, "it was changed after the backup");
            Assert.That(after[AmigaFloppyDriver.UserKey], Is.EqualTo(7));
            driver.SetFileProperties("/" + name, new Dictionary<string, object> { { AmigaFloppyDriver.CommentKey, string.Empty } });
            Assert.That(driver.GetFileProperties("/" + name)![AmigaFloppyDriver.CommentKey], Is.EqualTo(string.Empty));
            CheckBitmap(stream.ToArray());
        }

        // The links are put on the disk by hand, as ofs.md "Links" gives them; nothing here makes them.
        [Test]
        public void Links_AreFollowed_AndLeaveTheirChainWhenDeleted()
        {
            MemoryStream stream = ToStream(Blank(3));
            AmigaFloppyDriver driver = Mount(stream);
            driver.CreateDirectory("/dir");
            driver.WriteFile("/dir/real", Content(1, 700));
            driver.WriteFile("/hard", new byte[0]);
            driver.WriteFile("/up", new byte[0]);
            driver.WriteFile("/soft", new byte[0]);
            driver.Dispose();
            byte[] disk = stream.ToArray();
            int dir = Find(disk, "dir");
            int real = Find(disk, "real");
            MakeLink(disk, Find(disk, "hard"), -4, real);
            SetLong(disk, real, 472, (uint)Find(disk, "hard"));
            int up = Find(disk, "up");
            MakeLink(disk, up, 4, Root);                       // to the directory it is in
            int soft = Find(disk, "soft");
            MakeLink(disk, soft, 3, 0);
            "dir/real"u8.CopyTo(disk.AsSpan(soft * 512 + 24));
            FixSum(disk, soft);
            FixSum(disk, real);

            stream = ToStream(disk);
            driver = Mount(stream);
            Assert.That(driver.GetMetadata("/hard")!.Size, Is.EqualTo(700));
            Assert.That(driver.ReadFile("/hard"), Is.EqualTo(Content(1, 700)));
            Assert.That(driver.GetMetadata("/up")!.IsDirectory, Is.False, "a program walking the tree would never come to an end");
            Assert.That(driver.GetMetadata("/soft")!.GetProperty<string>("LinkTarget"), Is.EqualTo("dir/real"));
            Assert.Throws<IOException>(() => driver.ReadFile("/soft"));
            driver.WriteFile("/hard", Content(2, 900));
            Assert.That(driver.ReadFile("/dir/real"), Is.EqualTo(Content(2, 900)));
            Assert.Throws<IOException>(() => driver.DeleteFile("/dir/real"));
            driver.DeleteFile("/hard");
            driver.DeleteFile("/dir/real");
            driver.DeleteFile("/soft");
            driver.DeleteDirectory("/dir");
            Assert.That(dir, Is.Positive);
            Assert.That(driver.ListDirectory("/"), Has.Length.EqualTo(1));
        }

        [Test]
        public void MissingFiles_AreNull_AndSayWhatIsMissing()
        {
            using AmigaFloppyDriver driver = Mount(ToStream(Blank(1)));
            driver.WriteFile("/file", new byte[1]);
            Assert.That(driver.GetMetadata("/none"), Is.Null);
            Assert.That(driver.GetMetadata("/none/deeper/x"), Is.Null);
            Assert.That(driver.GetMetadata("/file/x"), Is.Null);
            Assert.That(driver.GetFileProperties("/none/x"), Is.Null);
            Assert.That(driver.GetMetadata("/")!.IsDirectory, Is.True);
            Assert.Throws<FileNotFoundException>(() => driver.ReadFile("/none/x"));
            Assert.Throws<FileNotFoundException>(() => driver.DeleteFile("/none"));
            Assert.Throws<DirectoryNotFoundException>(() => driver.ListDirectory("/none"));
            Assert.Throws<DirectoryNotFoundException>(() => driver.ListDirectory("/file"));
            Assert.Throws<IOException>(() => driver.DeleteDirectory("/"));
        }

        // The bitmap flag is cleared, as when an Amiga was switched off while writing.
        [Test]
        public void BitmapThatIsNotValid_IsMadeAgainBeforeWriting()
        {
            MemoryStream stream = ToStream(Blank(1));
            AmigaFloppyDriver driver = Mount(stream);
            driver.WriteFile("/a", Content(1, 60000));
            driver.TryGetSpace(out long free, out _);
            driver.Dispose();
            byte[] disk = stream.ToArray();
            SetLong(disk, Root, 312, 0);
            FixSum(disk, Root);
            disk.AsSpan((Root + 1) * 512 + 4, 508).Fill(0xFF);

            stream = ToStream(disk);
            driver = Mount(stream);
            driver.TryGetSpace(out long counted, out _);
            Assert.That(counted, Is.EqualTo(free));
            driver.WriteFile("/b", Content(2, 60000));
            Assert.That(driver.ReadFile("/a"), Is.EqualTo(Content(1, 60000)));
            Assert.That(Long(stream.ToArray(), Root, 312), Is.EqualTo(uint.MaxValue));
            CheckBitmap(stream.ToArray());
        }

        [Test]
        public void Damage_IsReported_NotReadAsData()
        {
            MemoryStream stream = ToStream(Blank(0));
            AmigaFloppyDriver driver = Mount(stream);
            driver.WriteFile("/a", Content(1, 1000));
            driver.WriteFile("/b", Content(2, 1000));
            driver.Dispose();
            byte[] disk = stream.ToArray();
            int header = Find(disk, "a");
            disk[(int)Long(disk, header, 16) * 512 + 100] ^= 1;
            driver = Mount(ToStream(disk));
            Assert.Throws<InvalidDataException>(() => driver.ReadFile("/a"));
            Assert.That(driver.ReadFile("/b"), Is.EqualTo(Content(2, 1000)));

            SetLong(disk, header, 496, (uint)header); // a chain that runs in a circle
            FixSum(disk, header);
            driver = Mount(ToStream(disk));
            Assert.That(driver.ListDirectory("/"), Has.Length.EqualTo(2));
            Assert.That(driver.GetDirectoryDamage("/")[0], Does.Contain("listed twice"));
        }

        [Test]
        public void OnlyAmigaDosDisks_AreRecognised()
        {
            DriverFactory factory = new DriverFactory();
            factory.Register(new CommodoreDiskDriverProvider());
            factory.Register(new PcFloppyDriverProvider());
            factory.Register(new AmigaFloppyDriverProvider());
            Assert.That(factory.Detect(ToStream(Blank(0))), Is.InstanceOf<AmigaFloppyDriver>());

            // The boot floppy of Amiga Unix: DOS and 0, so that the ROM starts it, and no root block.
            byte[] unix = Blank(0);
            unix.AsSpan(Root * 512, 512).Clear();
            Assert.That(factory.Detect(ToStream(unix)), Is.Not.InstanceOf<AmigaFloppyDriver>());
            Assert.Throws<InvalidDataException>(() => Mount(ToStream(unix)));

            byte[] kickstart = Blank(0);
            "KICK"u8.CopyTo(kickstart);
            Assert.Throws<InvalidDataException>(() => Mount(ToStream(kickstart)));

            // 82 cylinders, and stray bytes at the end: the file system is that of 80 cylinders.
            int[] sizes = { 923648, 901120 + 100 };
            for (int i = 0; i < sizes.Length; i++)
            {
                byte[] larger = new byte[sizes[i]];
                Blank(1).CopyTo(larger, 0);
                larger[^1] = 0x5A;
                MemoryStream stream = ToStream(larger);
                Assert.That(factory.Detect(stream), Is.InstanceOf<AmigaFloppyDriver>());
                using AmigaFloppyDriver driver = Mount(stream);
                driver.WriteFile("/x", new byte[] { 1 });
                Assert.That(stream.ToArray(), Has.Length.EqualTo(sizes[i]));
                Assert.That(stream.ToArray()[^1], Is.EqualTo(0x5A));
            }
        }

        // ===================================================================
        // OTHER PROGRAMS AND REAL DISKS
        // ===================================================================

        // xdftool and xdfscan of amitools, both ways.
        [Test]
        public void Xdftool_ReadsAndWritesTheSameDisk([Values("ofs", "ffs", "ofs+intl", "ffs+intl", "ofs+dc", "ffs+dc", "ofs+ln", "ffs+ln")] string format)
        {
            string tool = Environment.GetEnvironmentVariable("XDFTOOL") ?? string.Empty;
            if (tool.Length == 0)
            {
                Assert.Ignore("XDFTOOL is not set");
            }

            string folder = Path.Combine(Path.GetTempPath(), "retroio-adf-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                byte[] small = Content(1, 300);
                byte[] large = Content(2, 90000);
                File.WriteAllBytes(Path.Combine(folder, "small"), small);
                File.WriteAllBytes(Path.Combine(folder, "large"), large);
                Run(tool, folder, "theirs.adf", "create", "+", "format", "Theirs", format, "+", "makedir", "sub", "+", "write", "small", "sub/small",
                    "+", "write", "large", "+", "comment", "large", "a note", "+", "protect", "large", "rwp");
                string image = Path.Combine(folder, "theirs.adf");
                using (AmigaFloppyDriver driver = new AmigaFloppyDriver())
                {
                    driver.Mount(new FileStream(image, FileMode.Open, FileAccess.ReadWrite), false);
                    Assert.That(driver.VolumeLabel, Is.EqualTo("Theirs"));
                    Assert.That(driver.ReadFile("/sub/small"), Is.EqualTo(small));
                    Assert.That(driver.ReadFile("/large"), Is.EqualTo(large));
                    Assert.That(driver.GetMetadata("/large")!.Attributes, Is.EqualTo("--p-rw--"));
                    Assert.That(driver.GetFileProperties("/large")![AmigaFloppyDriver.CommentKey], Is.EqualTo("a note"));

                    driver.CreateDirectory("/ours");
                    driver.WriteFile("/ours/large", large);
                    driver.WriteFile("/sub/small", large); // longer than it was
                    Assert.Throws<IOException>(() => driver.DeleteFile("/large"), "xdftool took the delete right away");
                    driver.SetFileProperties("/large", new Dictionary<string, object> { { AmigaFloppyDriver.DeleteKey, true } });
                    driver.DeleteFile("/large");
                    driver.RenameFile("/sub/small", "/ours/moved");
                    driver.SetFileProperties("/ours/moved", new Dictionary<string, object> { { AmigaFloppyDriver.CommentKey, "our note" } });
                    for (int i = 0; i < 60; i++)
                    {
                        driver.WriteFile("/ours/entry" + i, new byte[] { (byte)i });
                    }
                }

                string listing = Run(tool, folder, "theirs.adf", "list", "+", "read", "ours/moved", "back1", "+", "read", "ours/large", "back2", "+", "read", "ours/entry59", "back3");
                Assert.That(listing, Does.Contain("our note"));
                Assert.That(File.ReadAllBytes(Path.Combine(folder, "back1")), Is.EqualTo(large), listing);
                Assert.That(File.ReadAllBytes(Path.Combine(folder, "back2")), Is.EqualTo(large));
                Assert.That(File.ReadAllBytes(Path.Combine(folder, "back3")), Is.EqualTo(new byte[] { 59 }));
                string scan = Run(Path.Combine(Path.GetDirectoryName(tool)!, "xdfscan"), folder, "-v", "theirs.adf");
                TestContext.Out.WriteLine(scan);
                Assert.That(scan.ToUpperInvariant(), Does.Not.Contain("ERROR").And.Not.Contain("WARN").And.Not.Contain("NOK"));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        // Files whose data blocks are not data blocks on the disk itself; xdfscan reports the same three.
        private static readonly string[] DamagedOnTheDisk =
        {
            "workbench-1.3-r34.20-a500-a2000-dk-disk2of2-extras.adf/BasicDemos/ConvertFD",
            "workbench-1.3.3-r34.34-disk1of2-workbench-m.adf/fonts/emerald/20",
            "workbench-1.3.3-r34.34-disk1of2-workbench-m.adf/fonts/topaz/11",
        };

        [Test]
        public void RealDisks_AreReadToTheLastFile_AndCanBeWritten()
        {
            string source = Environment.GetEnvironmentVariable("AMIGA_DISKS") ?? string.Empty;
            if (source.Length == 0)
            {
                Assert.Ignore("AMIGA_DISKS is not set");
            }

            string[] images = Directory.GetFiles(source, "*.adf");
            List<string> problems = new List<string>();
            int files = 0;
            for (int i = 0; i < images.Length; i++)
            {
                byte[] disk = File.ReadAllBytes(images[i]);
                string name = Path.GetFileName(images[i]);
                MemoryStream stream = ToStream(disk);
                using AmigaFloppyDriver driver = Mount(stream);
                files += ReadAll(driver, "/", name, problems);
                try
                {
                    driver.TryGetSpace(out long before, out _);
                    if (before >= 4096)
                    {
                        driver.WriteFile("/retroio-test", Content(1, 1500));
                        Assert.That(driver.ReadFile("/retroio-test"), Is.EqualTo(Content(1, 1500)));
                        driver.DeleteFile("/retroio-test");
                        driver.TryGetSpace(out long after, out _);
                        Assert.That(after, Is.EqualTo(before), name);
                        CheckBitmap(stream.ToArray());
                    }
                }
                catch (Exception e) when (e is IOException or InvalidDataException)
                {
                    problems.Add(name + " writing: " + e.Message);
                }
            }

            TestContext.Out.WriteLine($"{images.Length} disks, {files} files");
            Assert.That(problems, Is.Empty, string.Join('\n', problems));
            Assert.That(files, Is.Positive);
        }

        private static int ReadAll(AmigaFloppyDriver driver, string folder, string disk, List<string> problems)
        {
            int files = 0;
            DirectoryEntry[] entries = driver.ListDirectory(folder);
            for (int i = 0; i < entries.Length; i++)
            {
                FileMetadata metadata = entries[i].Metadata;
                if (metadata.IsDirectory)
                {
                    files += ReadAll(driver, metadata.Path, disk, problems);
                    continue;
                }

                try
                {
                    Assert.That(driver.ReadFile(metadata.Path), Has.Length.EqualTo(metadata.Size));
                    files++;
                }
                catch (Exception e) when (e is IOException or InvalidDataException)
                {
                    if (Array.IndexOf(DamagedOnTheDisk, disk + metadata.Path) < 0)
                    {
                        problems.Add(disk + metadata.Path + ": " + e.Message);
                    }
                }
            }

            return files;
        }

        // ===================================================================
        // HELPERS
        // ===================================================================

        // AmigaOS manual, "AmigaDOS Error Messages", 222 and 223.
        [Test]
        public void ProtectedFiles_AreNotDeletedOrOverwritten()
        {
            using MemoryStream stream = ToStream(Blank(0));
            using AmigaFloppyDriver driver = Mount(stream);
            byte[] data = Content(1, 1000);
            driver.WriteFile("/file", data);
            driver.CreateDirectory("/folder");
            driver.SetFileProperties("/file", new Dictionary<string, object> { { AmigaFloppyDriver.DeleteKey, false } });
            driver.SetFileProperties("/folder", new Dictionary<string, object> { { AmigaFloppyDriver.DeleteKey, false } });
            byte[] before = stream.ToArray();
            Assert.That(Assert.Throws<IOException>(() => driver.DeleteFile("/file"))!.Message, Does.Contain("protected against deletion"));
            Assert.That(Assert.Throws<IOException>(() => driver.DeleteDirectory("/folder"))!.Message, Does.Contain("protected against deletion"));
            Assert.That(stream.ToArray(), Is.EqualTo(before), "nothing was changed");

            driver.WriteFile("/file", Content(2, 500)); // the delete flag does not stop writing
            driver.SetFileProperties("/file", new Dictionary<string, object> { { AmigaFloppyDriver.DeleteKey, true }, { AmigaFloppyDriver.WriteKey, false } });
            Assert.That(Assert.Throws<IOException>(() => driver.WriteFile("/file", data))!.Message, Does.Contain("protected against writing"));
            Assert.That(driver.ReadFile("/file"), Is.EqualTo(Content(2, 500)));
            driver.DeleteFile("/file");
            driver.SetFileProperties("/folder", new Dictionary<string, object> { { AmigaFloppyDriver.DeleteKey, true } });
            driver.DeleteDirectory("/folder");
            Assert.That(driver.ListDirectory("/"), Is.Empty);
        }

        [Test]
        public void BootableFloppies_HaveARightChecksum_AndTheOthersDoNot()
        {
            AmigaFloppyDriverProvider provider = new AmigaFloppyDriverProvider();
            Assert.That(provider.BlankLayouts[0].Options, Has.Count.EqualTo(1), "the ready-made one asks only for the name");
            byte[] ready = provider.CreateBlank(provider.BlankLayouts[0].Id, new Dictionary<string, string> { { "diskName", "Mine" } });
            Assert.That(BootSum(ready), Is.EqualTo(uint.MaxValue));
            Assert.That(ready[3], Is.Zero, "OFS");
            using (AmigaFloppyDriver driver = Mount(ToStream(ready)))
            {
                Assert.That(driver.VolumeLabel, Is.EqualTo("Mine"));
            }

            string[] ids = { "amiga-880k", "amiga-1760k" };
            for (int i = 0; i < ids.Length; i++)
            {
                byte[] plain = provider.CreateBlank(ids[i], new Dictionary<string, string>());
                byte[] boot = provider.CreateBlank(ids[i], new Dictionary<string, string> { { "bootable", "true" }, { "fileSystem", "3" } });
                Assert.That(BootSum(plain), Is.Not.EqualTo(uint.MaxValue));
                Assert.That(BootSum(boot), Is.EqualTo(uint.MaxValue));
                Assert.That(boot[3], Is.EqualTo(3));
                Assert.That(boot.AsSpan(8, 1016).SequenceEqual(ready.AsSpan(8, 1016)), Is.True, "the same program");
            }
        }

        // The program and the way of adding up, held against disks made by the Amiga itself.
        [Test]
        public void BootProgram_IsTheOneOnRealDisks()
        {
            string source = Environment.GetEnvironmentVariable("AMIGA_DISKS") ?? string.Empty;
            if (source.Length == 0)
            {
                Assert.Ignore("AMIGA_DISKS is not set");
            }

            AmigaFloppyDriverProvider provider = new AmigaFloppyDriverProvider();
            byte[] ours = provider.CreateBlank(provider.BlankLayouts[0].Id, new Dictionary<string, string>());
            string[] images = Directory.GetFiles(source, "*.adf");
            int bootable = 0;
            int same = 0;
            for (int i = 0; i < images.Length; i++)
            {
                byte[] disk = File.ReadAllBytes(images[i]);
                if (disk[12] != 0 && BootSum(disk) == uint.MaxValue)
                {
                    bootable++;
                    same += disk.AsSpan(12, 1012).SequenceEqual(ours.AsSpan(12, 1012)) ? 1 : 0;
                }
            }

            TestContext.Out.WriteLine($"{images.Length} disks, {bootable} bootable, {same} with the same 1,012 bytes");
            Assert.That(same, Is.GreaterThan(0));
        }

        private static uint BootSum(byte[] disk)
        {
            ulong sum = 0;
            for (int at = 0; at < 1024; at += 4)
            {
                sum += BinaryPrimitives.ReadUInt32BigEndian(disk.AsSpan(at));
            }

            while (sum > uint.MaxValue)
            {
                sum = (sum >> 32) + (sum & uint.MaxValue);
            }

            return (uint)sum;
        }

        /// <summary>
        /// A file is written with a date that is a whole second, in that same second. It gets that date, not the time of writing.
        /// </summary>
        [Test]
        public void WriteWithProperties_ADateInTheSecondOfTheWrite_IsStored()
        {
            using MemoryStream image = new MemoryStream(Blank(1));
            using AmigaFloppyDriver driver = new AmigaFloppyDriver();
            driver.Mount(image, readOnly: false);

            // The write must not come in the first fiftieth of a second, where both times are the same, nor in the next second.
            SpinWait.SpinUntil(() => DateTime.Now.Millisecond is > 100 and < 700);
            DateTime now = DateTime.Now;
            DateTime date = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second);
            driver.WriteFileWithProperties("/a", new byte[] { 1 }, new Dictionary<string, object> { { AmigaFloppyDriver.DateKey, date } });

            Assert.That(driver.GetFileProperties("/a")![AmigaFloppyDriver.DateKey], Is.EqualTo(date));
        }

        internal static byte[] Blank(byte variant, int size = 901120)
        {
            using MemoryStream image = new MemoryStream();
            image.SetLength(size);
            using (GenericBlockDevice device = new GenericBlockDevice(AmigaFloppyDriver.LayoutOf(size)!))
            {
                device.Mount(image, false);
                new AmigaDosFileSystem().Format(device, variant, "Empty", SampleDate);
            }

            return image.ToArray();
        }

        // The bitmap must be what the files say: with the flag cleared the free blocks are counted from the files.
        private static void CheckBitmap(byte[] disk)
        {
            using AmigaFloppyDriver driver = Mount(ToStream(disk));
            driver.TryGetSpace(out long fromBitmap, out _);
            byte[] copy = (byte[])disk.Clone();
            int root = (disk.Length / 512 + 1) / 2;
            SetLong(copy, root, 312, 0);
            FixSum(copy, root);
            using AmigaFloppyDriver counted = Mount(ToStream(copy));
            counted.TryGetSpace(out long fromFiles, out _);
            Assert.That(fromBitmap, Is.EqualTo(fromFiles), "free space by the bitmap and by the files");
        }

        private static AmigaFloppyDriver Mount(Stream stream)
        {
            AmigaFloppyDriver driver = new AmigaFloppyDriver();
            driver.Mount(stream, false);
            return driver;
        }

        private static MemoryStream ToStream(byte[] image)
        {
            MemoryStream stream = new MemoryStream();
            stream.Write(image);
            stream.Position = 0;
            return stream;
        }

        private static byte[] Content(int seed, int length)
        {
            byte[] data = new byte[length];
            new Random(seed).NextBytes(data);
            return data;
        }

        private static uint Long(byte[] disk, int block, int at) => BinaryPrimitives.ReadUInt32BigEndian(disk.AsSpan(block * 512 + at));

        private static void SetLong(byte[] disk, int block, int at, uint value) => BinaryPrimitives.WriteUInt32BigEndian(disk.AsSpan(block * 512 + at), value);

        private static void FixSum(byte[] disk, int block)
        {
            SetLong(disk, block, 20, 0);
            uint sum = 0;
            for (int i = 0; i < 512; i += 4)
            {
                sum = unchecked(sum + Long(disk, block, i));
            }

            SetLong(disk, block, 20, unchecked(0u - sum));
        }

        private static void MakeLink(byte[] disk, int block, int kind, int target)
        {
            SetLong(disk, block, 508, unchecked((uint)kind));
            SetLong(disk, block, 468, (uint)target);
            FixSum(disk, block);
        }

        // The header block with a name, on a disk with short names.
        private static int Find(byte[] disk, string name)
        {
            for (int block = 2; block < disk.Length / 512; block++)
            {
                if (Long(disk, block, 0) == 2 && disk[block * 512 + 432] == name.Length
                    && System.Text.Encoding.Latin1.GetString(disk, block * 512 + 433, name.Length) == name)
                {
                    return block;
                }
            }

            throw new AssertionException("no header block for " + name);
        }

        private static string Run(string program, string folder, params string[] arguments)
        {
            OutsideProgram.Result result = OutsideProgram.Run(program, folder, arguments);
            string text = result.Output + result.Error;
            Assert.That(result.ExitCode, Is.Zero, string.Join(' ', arguments) + "\n" + text);
            return text;
        }
    }
}
