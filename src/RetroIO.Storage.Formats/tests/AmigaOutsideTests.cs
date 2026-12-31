//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Drivers;
using static RetroIO.Storage.Formats.Tests.PartitionPlans;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Amiga disks that are made here, used by Hst Imager and by an emulated Amiga that starts from them.
    /// </summary>
    [TestFixture]
    [Category("Amiga")]
    public sealed class AmigaOutsideTests
    {
        // What the Amiga does when it starts. Only commands inside its Shell are used: the disk has no others.
        // The second file says that the first one is finished.
        private const string Startup = "echo \"text\" >SYS:started\necho \"text\" >SYS:ended\n";

        // How long the emulated Amiga may take. Measured: 11 seconds for a hard disk.
        private const int StartLimit = 40_000;

        private string _folder = string.Empty;

        // Why the last look at the disk gave nothing, for the message of a test that fails.
        private string _reason = string.Empty;

        [SetUp]
        public void MakeFolder() => _folder = Directory.CreateTempSubdirectory("retroio-amiga").FullName;

        [TearDown]
        public void RemoveFolder() => Directory.Delete(_folder, recursive: true);

        /// <summary>
        /// Files go both ways between Hst Imager and disks that are made here.
        /// </summary>
        [Test]
        public void HstImager_ReadsAndWritesOurPartitions()
        {
            string hst = OutsideProgram.FromVariable("HST_IMAGER");
            string image = HardDiskWithThreePartitions();
            byte[] small = AmigaHardDiskTests.Content(5, 3);
            byte[] large = AmigaHardDiskTests.Content(6, 1_500_000);
            string[] partitions = { "SYSTEM", "WORK", "LAST" };
            using (AmigaHardDiskDriver driver = Open(image))
            {
                for (int i = 0; i < partitions.Length; i++)
                {
                    driver.CreateDirectory("/" + partitions[i] + "/Folder");
                    driver.WriteFile("/" + partitions[i] + "/Folder/small", small);
                    driver.WriteFile("/" + partitions[i] + "/large", large);
                }
            }

            File.WriteAllBytes(Path.Combine(_folder, "theirs"), AmigaHardDiskTests.Content(7, 700_000));
            for (int i = 0; i < partitions.Length; i++)
            {
                string disk = "disk.hdf/rdb/" + partitions[i].ToLowerInvariant();
                Hst(hst, "fs", "copy", disk + "/large", "large" + i);
                Hst(hst, "fs", "copy", disk + "/Folder/small", "small" + i);
                Hst(hst, "fs", "copy", "theirs", disk + "/Folder");
                Assert.That(File.ReadAllBytes(Path.Combine(_folder, "large" + i)), Is.EqualTo(large));
                Assert.That(File.ReadAllBytes(Path.Combine(_folder, "small" + i)), Is.EqualTo(small));
            }

            using AmigaHardDiskDriver after = Open(image);
            for (int i = 0; i < partitions.Length; i++)
            {
                Assert.That(after.ReadFile("/" + partitions[i] + "/Folder/theirs"), Is.EqualTo(AmigaHardDiskTests.Content(7, 700_000)));
                Assert.That(after.ReadFile("/" + partitions[i] + "/large"), Is.EqualTo(large), "still there");
            }
        }

        /// <summary>
        /// An emulated Amiga 500 starts from a floppy that is made here, and writes a file on it.
        /// </summary>
        /// <param name="fileSystem">
        /// The file system: 0 is OFS, 1 is FFS.
        /// </param>
        [TestCase("0")]
        [TestCase("1")]
        public void Amiga_StartsFromOurFloppy(string fileSystem)
        {
            string emulator = Emulator();
            AmigaFloppyDriverProvider provider = new AmigaFloppyDriverProvider();
            string image = Path.Combine(_folder, "disk.adf");
            File.WriteAllBytes(image, provider.CreateBlank("amiga-880k", new Dictionary<string, string> { { "bootable", "true" }, { "fileSystem", fileSystem } }));
            using (AmigaFloppyDriver driver = new AmigaFloppyDriver())
            {
                driver.Mount(new FileStream(image, FileMode.Open, FileAccess.ReadWrite), readOnly: false);
                driver.CreateDirectory("/S");
                driver.WriteFile("/S/startup-sequence", Encoding.ASCII.GetBytes(Startup));
            }

            StartAmiga(emulator, image, "/", () => new AmigaFloppyDriver(), "amiga_model = A500", "floppy_drive_0 = " + image, "writable_floppy_images = 1");
        }

        /// <summary>
        /// An emulated Amiga 1200 starts from a hard disk that is made here, and writes a file on it.
        /// </summary>
        /// <param name="changed">
        /// Whether the partition table was changed after the disk was made, so that the Amiga has to start from the second one.
        /// </param>
        [TestCase(false)]
        [TestCase(true)]
        public void Amiga_StartsFromOurHardDisk(bool changed)
        {
            string emulator = Emulator();
            string image = changed ? HardDiskWithThreePartitions() : NewHardDisk();
            string partition = changed ? "/WORK" : "/DH0";
            using (AmigaHardDiskDriver driver = Open(image))
            {
                driver.CreateDirectory(partition + "/S");
                driver.WriteFile(partition + "/S/startup-sequence", Encoding.ASCII.GetBytes(Startup));
            }

            StartAmiga(emulator, image, partition + "/", () => new AmigaHardDiskDriver(), "amiga_model = A1200", "hard_drive_0 = " + image, "hard_drive_0_type = rdb");
        }

        // ------------------------------------------------------------------ disks

        private string NewHardDisk()
        {
            string image = Path.Combine(_folder, "disk.hdf");
            using FileStream file = new FileStream(image, FileMode.CreateNew);
            new AmigaHardDiskDriverProvider().CreateBlank("amiga-hd-rdb-20m", new Dictionary<string, string>(), file);
            return image;
        }

        // SYSTEM, WORK (the one to start from) and LAST, made with the partition editor on a new disk.
        private string HardDiskWithThreePartitions()
        {
            string image = NewHardDisk();
            using AmigaHardDiskDriver driver = Open(image);
            driver.WritePartitions(Plan(driver.ReadPartitionTable()!));
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            PartitionPiece all = table.Pieces[0];
            long part = all.Size / 3 / table.Step * table.Step;
            driver.WritePartitions(Plan(
                table,
                New(all.Start, part, "deviceName", "SYSTEM", "fileSystem", "DOS\\1"),
                New(all.Start + part, part, "deviceName", "WORK", "fileSystem", "DOS\\3", "bootable", "true", "bootPriority", "5"),
                New(all.Start + 2 * part, part, "deviceName", "LAST", "fileSystem", "DOS\\0")));
            for (int i = 1; i <= 3; i++)
            {
                driver.FormatPartition(i, new Dictionary<string, string>());
            }

            return image;
        }

        private static AmigaHardDiskDriver Open(string image) => AmigaHardDiskTests.Mount(new FileStream(image, FileMode.Open, FileAccess.ReadWrite));

        // ------------------------------------------------------------------ programs

        private void Hst(string program, params string[] arguments)
        {
            OutsideProgram.Result result = OutsideProgram.Run(program, _folder, arguments);
            Assert.That(result.ExitCode, Is.Zero, string.Join(' ', arguments) + ": " + result.Output + result.Error);
        }

        // The emulator needs a screen. xvfb-run gives it one that nobody sees; it is there on Linux only.
        private static string Emulator()
        {
            string emulator = OutsideProgram.FromVariable("FS_UAE");
            if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/xvfb-run"))
            {
                Assert.Ignore("This test needs Linux with xvfb-run");
            }

            return emulator;
        }

        // Starts the emulator with the free AROS ROM that it has inside, waits until the file is on the disk, and ends it.
        private void StartAmiga(string emulator, string image, string folder, Func<IFileSystemDriver> create, params string[] settings)
        {
            string text = "[fs-uae]\nkickstart_file = internal\nbase_dir = " + _folder + "\nwarp_mode = 1\naudio_driver = null\n" + string.Join('\n', settings) + "\n";
            File.WriteAllText(Path.Combine(_folder, "amiga.fs-uae"), text);

            // The emulator does not end by itself. The small script ends it when it gets a line, so that nothing has to be killed
            // and xvfb-run can put its screen away.
            ProcessStartInfo start = new ProcessStartInfo("/usr/bin/xvfb-run") { WorkingDirectory = _folder, UseShellExecute = false, RedirectStandardInput = true };
            string[] arguments = { "-a", "/bin/sh", "-c", "exec 3<&0; \"$0\" amiga.fs-uae >log.txt 2>&1 </dev/null & read line <&3; kill $!; wait $!", emulator };
            for (int i = 0; i < arguments.Length; i++)
            {
                start.ArgumentList.Add(arguments[i]);
            }

            bool found = false;
            using (Process process = Process.Start(start)!)
            {
                long begin = Environment.TickCount64;
                while (!found && !process.HasExited && Environment.TickCount64 - begin < StartLimit)
                {
                    Thread.Sleep(500);
                    found = TryRead(image, folder + "ended", create) != null;
                }

                // The Amiga writes the last blocks of its disk a moment later.
                Thread.Sleep(2000);
                if (!process.HasExited)
                {
                    process.StandardInput.WriteLine();
                    process.StandardInput.Close();
                    if (!process.WaitForExit(20_000))
                    {
                        // The test's own child, stopped by its handle and never by name.
                        process.Kill(true);
                    }
                }
            }

            // The emulator keeps what it wrote last in memory until it ends: before that, the file can have no contents yet.
            string log = "; last look: " + _reason + "; log: " + File.ReadAllText(Path.Combine(_folder, "log.txt"));
            Assert.That(found, Is.True, "the Amiga has started and written its files" + log);
            Assert.That(TryRead(image, folder + "started", create), Is.EqualTo(Encoding.ASCII.GetBytes("text\n")), "the contents");
        }

        // Gives the contents, or null when the file is not there. The disk can be in use, so a look in the middle of a change can
        // fail; that counts as not there yet.
        private byte[]? TryRead(string image, string file, Func<IFileSystemDriver> create)
        {
            try
            {
                using FileStream stream = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using IFileSystemDriver driver = create();
                driver.Mount(stream, readOnly: true);
                FileMetadata? metadata = driver.GetMetadata(file);
                _reason = metadata == null ? "the file is not there" : "its size is " + metadata.Size;
                return metadata == null ? null : driver.ReadFile(file);
            }
            catch (Exception e) when (e is IOException or InvalidDataException)
            {
                _reason = e.Message;
                return null;
            }
        }
    }
}
