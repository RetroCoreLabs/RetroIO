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
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Local.Drivers;
using RetroIO.Storage.Local.Images;

namespace RetroIO.Storage.Local.Tests
{
    /// <summary>
    /// Floppies of the Atari ST, plain (.st) and packed (.msa). The emulator Hatari starts from them with EmuTOS, its program hmsa
    /// packs and unpacks, and fsck.fat looks at the tables.
    /// </summary>
    [TestFixture]
    [Category("Atari")]
    public sealed class AtariFloppyTests
    {
        private static readonly Dictionary<string, string> NoOptions = new Dictionary<string, string>();
        private string _folder = string.Empty;

        /// <summary>
        /// Makes a folder for the disks.
        /// </summary>
        [SetUp]
        public void SetUp() => _folder = Directory.CreateTempSubdirectory("retroio-atari").FullName;

        /// <summary>
        /// Removes it.
        /// </summary>
        [TearDown]
        public void TearDown() => Directory.Delete(_folder, recursive: true);

        // The numbers of Protobt in EmuTOS, bios/floppy.c.
        [TestCase("atari-360k", 720, 0xF9, 9, 1, 112)]
        [TestCase("atari-720k", 1440, 0xF9, 9, 2, 112)]
        [TestCase("atari-800k", 1600, 0xF9, 10, 2, 112)]
        [TestCase("atari-1440k", 2880, 0xF0, 18, 2, 224)]
        public void NewDisk_HasTheBootSectorOfTos(string layout, int sectors, int media, int perTrack, int sides, int entries)
        {
            byte[] disk = Blank(layout);
            Assert.That(disk, Has.Length.EqualTo(sectors * 512));
            Assert.That(disk[13], Is.EqualTo(2), "sectors per cluster");
            Assert.That(disk[17] | disk[18] << 8, Is.EqualTo(entries));
            Assert.That(disk[19] | disk[20] << 8, Is.EqualTo(sectors));
            Assert.That(disk[21], Is.EqualTo(media));
            Assert.That(disk[512], Is.EqualTo(media), "in the table");
            Assert.That(disk[22] | disk[23] << 8, Is.EqualTo(5), "sectors per table");
            Assert.That(disk[24] | disk[25] << 8, Is.EqualTo(perTrack));
            Assert.That(disk[26] | disk[27] << 8, Is.EqualTo(sides));

            int sum = 0;
            for (int i = 0; i < 512; i += 2)
            {
                sum += disk[i] << 8 | disk[i + 1];
            }

            Assert.That(sum & 0xFFFF, Is.EqualTo(0x1235), "with 1234h the Atari would run the boot sector");
            Assert.That(disk.AsSpan(8, 3).SequenceEqual(Blank(layout).AsSpan(8, 3)), Is.False, "TOS sees by the serial number that the disk was changed");
        }

        [TestCaseSource(nameof(AllLayouts))]
        public void FilesAndFolders_AreKept(string layout)
        {
            string path = NewFile(layout);
            byte[] data = AmigaHardDiskTests.Content(3, 70000);
            using (IFileSystemDriver driver = Open(path, readOnly: false))
            {
                Assert.That(driver.VolumeLabel, Is.EqualTo("GAMES"));
                driver.CreateDirectory("/AUTO");
                driver.WriteFile("/AUTO/BIG.DAT", data);
                driver.WriteFile("/GONE.TXT", data);
                driver.RenameFile("/AUTO/BIG.DAT", "/AUTO/NEW.DAT");
                driver.DeleteFile("/GONE.TXT");
            }

            using IFileSystemDriver again = Open(path, readOnly: true);
            Assert.That(again.CanWrite, Is.False);
            Assert.That(again.ListDirectory("/"), Has.Length.EqualTo(1));
            Assert.That(again.ReadFile("/AUTO/NEW.DAT"), Is.EqualTo(data));
        }

        [Test]
        public void StFile_IsRecognisedByNameAndContents()
        {
            byte[] disk = Blank("atari-720k");
            Assert.That(Kind("disk.st", disk), Is.EqualTo("Atari-ST"));
            Assert.That(Kind("DISK.ST", disk), Is.EqualTo("Atari-ST"));
            Assert.That(Kind("dos.st", new PcFloppyDriverProvider().CreateBlank("pc-720k", NoOptions)), Is.EqualTo("Atari-ST"), "made on a PC, for an Atari");
            Assert.That(Kind("text.st", new byte[737280]), Is.Null, "a game with its own format, or a file of another program");
            Assert.That(Kind("short.st", disk.AsSpan(0, 100000).ToArray()), Is.Null, "cut off");
            Assert.That(Kind("disk.img", new PcFloppyDriverProvider().CreateBlank("pc-720k", NoOptions)), Is.EqualTo("PC-Floppy"));

            // 800 KB is the size of a Commodore 1581 disk too.
            byte[] large = Blank("atari-800k");
            Assert.That(Kind("disk.img", large), Is.EqualTo("Atari-ST"));
            Assert.That(Kind("disk.d81", new CommodoreDiskDriverProvider().CreateBlank("cbm-d81", NoOptions)), Is.EqualTo(new CommodoreDiskDriverProvider().FileSystemType));
        }

        [Test]
        public void MsaFile_IsRecognisedByItsContents()
        {
            byte[] disk = Blank("atari-msa-720k");
            Assert.That(Kind("disk.msa", disk), Is.EqualTo("Atari-MSA"));
            Assert.That(Kind("disk.bin", disk), Is.EqualTo("Atari-MSA"));
            disk[7] = 40; // the second half of a disk that was cut in two
            Assert.That(Kind("part.msa", disk), Is.Null);
            using AtariMsaDriver driver = new AtariMsaDriver();
            Assert.That(() => driver.Mount(new MemoryStream(disk), true), Throws.TypeOf<InvalidDataException>().With.Message.Contains("track 40"));
        }

        [Test]
        public void MsaFile_BecomesSmallerAndLarger_WithItsFiles()
        {
            string path = NewFile("atari-msa-720k");
            long unpacked = new FileInfo(path).Length;
            byte[] noise = new byte[200000];
            new Random(5).NextBytes(noise);
            using (IFileSystemDriver driver = Open(path, readOnly: false))
            {
                driver.WriteFile("/NOISE", noise);
            }

            long withNoise = new FileInfo(path).Length;
            Assert.That(withNoise, Is.InRange(200000, 230000));
            using (IFileSystemDriver driver = Open(path, readOnly: false))
            {
                driver.WriteFile("/NOISE", new byte[10]);
            }

            Assert.That(withNoise, Is.LessThan(unpacked));
            using IFileSystemDriver again = Open(path, readOnly: true);
            Assert.That(again.ReadFile("/NOISE"), Is.EqualTo(new byte[10]));
        }

        // Runs of 3 and 4, a single E5h, a run over the whole track, a track that cannot be packed.
        [Test]
        public void Packing_GivesTheSameSectorsBack()
        {
            MsaImage image = MsaImage.Of(80, 2, 9);
            byte[] sectors = new byte[80 * 2 * 9 * 512];
            Random random = new Random(1);
            random.NextBytes(sectors.AsSpan(0, 4608));
            sectors.AsSpan(4608, 4608).Fill(0xE5);
            for (int i = 9216; i < 400000;)
            {
                int run = random.Next(1, 9);
                sectors.AsSpan(i, run).Fill((byte)(random.Next(4) == 0 ? 0xE5 : random.Next(256)));
                i += run;
            }

            byte[] file = image.ToFile(sectors, pack: true);
            Assert.That(file, Has.Length.LessThan(sectors.Length));
            Assert.That(file[10] << 8 | file[11], Is.EqualTo(4608), "stored as it is");
            Assert.That(file.AsSpan(12 + 4608, 6).ToArray(), Is.EqualTo(new byte[] { 0, 4, 0xE5, 0xE5, 0x12, 0x00 }), "one run");
            Assert.That(MsaImage.ReadHeader(file)!.Unpack(file), Is.EqualTo(sectors));
        }

        [Test]
        public void DamagedMsaFile_IsRefused()
        {
            byte[] disk = MsaImage.Of(80, 1, 9).ToFile(new byte[80 * 9 * 512], pack: true);
            MsaImage image = MsaImage.ReadHeader(disk)!;
            Assert.That(() => image.Unpack(disk.AsSpan(0, disk.Length - 1)), Throws.TypeOf<InvalidDataException>().With.Message.Contains("cut off in track 79"));
            disk[14] = 0x7F; // the run is longer than the track
            Assert.That(() => image.Unpack(disk), Throws.TypeOf<InvalidDataException>().With.Message.Contains("damaged in track 0"));
            Assert.That(MsaImage.ReadHeader(new byte[] { 0x0E, 0x0F, 0, 0, 0, 1, 0, 0, 0, 79 }), Is.Null, "no sectors");
            Assert.That(MsaImage.ReadHeader(new byte[] { 0x0E, 0x0F, 0, 9, 0, 2, 0, 0, 0, 79 }), Is.Null, "three sides");
            Assert.That(MsaImage.ReadHeader(new byte[] { 0x0E, 0x0F, 0, 9, 0, 1, 0, 0, 0, 87 }), Is.Null, "too many tracks");
        }

        [TestCase("atari-360k")]
        [TestCase("atari-720k")]
        [TestCase("atari-800k")]
        [TestCase("atari-1440k")]
        public void FsckFat_FindsNothingWrong(string layout)
        {
            string fsck = OutsideProgram.FromVariable("FSCK_FAT");
            string path = NewFile(layout);
            using (IFileSystemDriver driver = Open(path, readOnly: false))
            {
                driver.CreateDirectory("/SUB");
                for (int i = 0; i < 30; i++)
                {
                    driver.WriteFile("/SUB/F" + i, AmigaHardDiskTests.Content(i, i * 300));
                }

                driver.DeleteFile("/SUB/F7");
            }

            // TOS has no place for the disk's name in the boot sector, and fsck.fat reports that, also for a disk of mkfs.fat -A. With
            // the name there, as DOS has it, nothing else may be left to report.
            byte[] disk = File.ReadAllBytes(path);
            disk[38] = 0x29;
            Encoding.ASCII.GetBytes("GAMES      ").CopyTo(disk, 43);
            File.WriteAllBytes(path, disk);
            OutsideProgram.Result result = OutsideProgram.Run(fsck, _folder, "-n", "-v", path);
            Assert.That(result.ExitCode, Is.Zero, result.Output);
            Assert.That(result.Output, Does.Contain("31 files"), result.Output); // 29 files, the folder and the name
        }

        [Test]
        public void Hmsa_UnpacksOurFile_AndWeUnpackItsFile()
        {
            string hmsa = OutsideProgram.FromVariable("HMSA");
            string ours = NewFile("atari-msa-800k");
            byte[] data = AmigaHardDiskTests.Content(8, 123456);
            using (IFileSystemDriver driver = Open(ours, readOnly: false))
            {
                driver.WriteFile("/OURS.DAT", data);
            }

            string plain = Path.ChangeExtension(ours, ".st");
            OutsideProgram.Run(hmsa, _folder, ours);
            Assert.That(File.Exists(plain), Is.True, "unpacked by hmsa");
            byte[] file = File.ReadAllBytes(ours);
            Assert.That(File.ReadAllBytes(plain), Is.EqualTo(MsaImage.ReadHeader(file)!.Unpack(file)));

            File.Delete(ours);
            OutsideProgram.Run(hmsa, _folder, plain);
            Assert.That(File.Exists(ours), Is.True, "packed by hmsa");
            using IFileSystemDriver again = Open(ours, readOnly: true);
            Assert.That(again.ReadFile("/OURS.DAT"), Is.EqualTo(data));
        }

        // An Atari starts from the disk, runs the program in its AUTO folder, and that copies a file.
        [TestCase("atari-360k")]
        [TestCase("atari-720k")]
        [TestCase("atari-800k")]
        [TestCase("atari-msa-720k")]
        public void Atari_StartsFromTheDisk_ReadsAFile_AndWritesOne(string layout)
        {
            string hatari = OutsideProgram.FromVariable("HATARI");
            string tos = OutsideProgram.FromVariable("EMUTOS");
            string path = NewFile(layout);
            byte[] data = AmigaHardDiskTests.Content(4, 20000);
            using (IFileSystemDriver driver = Open(path, readOnly: false))
            {
                driver.CreateDirectory("/AUTO");
                driver.WriteFile("/AUTO/COPY.PRG", CopyProgram(data.Length));
                driver.WriteFile("/IN.DAT", data);
            }

            // Hatari writes a changed floppy into its file only when it ends by itself. Its debugger ends it after 1200 pictures: 24
            // seconds for the Atari, about 5 here.
            File.WriteAllText(Path.Combine(_folder, "end.ini"), "q\n");
            File.WriteAllText(Path.Combine(_folder, "start.ini"), "b VBL > 1200 :once :file " + Path.Combine(_folder, "end.ini") + "\n");
            ProcessStartInfo start = new ProcessStartInfo(hatari) { WorkingDirectory = _folder };
            start.Environment["HOME"] = _folder; // not the settings of the user
            start.Environment["SDL_VIDEODRIVER"] = "dummy";
            start.Environment["SDL_AUDIODRIVER"] = "dummy";
            string[] arguments =
            {
                "--machine", "ste", "--tos", tos, "--disk-a", path, "--protect-floppy", "off", "--sound", "off", "--fast-forward", "on",
                "--confirm-quit", "off", "--parse", Path.Combine(_folder, "start.ini"),
            };
            for (int i = 0; i < arguments.Length; i++)
            {
                start.ArgumentList.Add(arguments[i]);
            }

            OutsideProgram.Result result = OutsideProgram.Run(start, 60_000);
            using IFileSystemDriver after = Open(path, readOnly: true);
            Assert.That(after.GetMetadata("/OUT.DAT"), Is.Not.Null, "written by the Atari; " + result.Output);
            Assert.That(after.ReadFile("/OUT.DAT"), Is.EqualTo(data));
            Assert.That(after.ReadFile("/IN.DAT"), Is.EqualTo(data));
        }

        // A program for the Atari: Fopen, Fread, Fcreate, Fwrite, Fclose, Pterm0. The numbers are those of GEMDOS (trap #1).
        private static byte[] CopyProgram(int length)
        {
            const int Input = -1;
            const int Output = -2;
            const int Buffer = -3;
            int[] words =
            {
                0x3F3C, 0, 0x487A, Input, 0x3F3C, 0x3D, 0x4E41, 0x508F, 0x3C00,                      // d6 = Fopen(input, read)
                0x487A, Buffer, 0x2F3C, length >> 16, length & 0xFFFF, 0x3F06, 0x3F3C, 0x3F, 0x4E41, // Fread(d6, length, buffer)
                0x4FEF, 12, 0x2A00,                                                                  // d5 = what it read
                0x3F3C, 0, 0x487A, Output, 0x3F3C, 0x3C, 0x4E41, 0x508F, 0x3E00,                     // d7 = Fcreate(output, 0)
                0x487A, Buffer, 0x2F05, 0x3F07, 0x3F3C, 0x40, 0x4E41, 0x4FEF, 12,                    // Fwrite(d7, d5, buffer)
                0x3F07, 0x3F3C, 0x3E, 0x4E41, 0x588F, 0x4267, 0x4E41,                                // Fclose(d7), Pterm0
            };
            byte[] names = Encoding.ASCII.GetBytes("\\IN.DAT\0\\OUT.DAT\0\0"); // on the drive it started from
            int code = words.Length * 2;
            byte[] program = new byte[28 + code + names.Length];
            Word(program, 0, 0x601A);
            Word(program, 4, code + names.Length);
            Word(program, 12, length); // memory for the buffer, behind the program
            Word(program, 26, 1);      // no addresses to change
            for (int i = 0; i < words.Length; i++)
            {
                // An address in these instructions counts from the word it stands in.
                int target = words[i] == Input ? code : words[i] == Output ? code + 8 : code + names.Length;
                Word(program, 28 + i * 2, words[i] < 0 ? target - i * 2 : words[i]);
            }

            names.CopyTo(program, 28 + code);
            return program;
        }

        private static void Word(byte[] data, int at, int value)
        {
            data[at] = (byte)(value >> 8);
            data[at + 1] = (byte)value;
        }

        private static IEnumerable<string> AllLayouts()
        {
            IBlankImageProvider[] providers = { new AtariFloppyDriverProvider(), new AtariMsaDriverProvider() };
            for (int p = 0; p < providers.Length; p++)
            {
                for (int i = 0; i < providers[p].BlankLayouts.Count; i++)
                {
                    yield return providers[p].BlankLayouts[i].Id;
                }
            }
        }

        private static IBlankImageProvider ProviderOf(string layout) => layout.StartsWith("atari-msa-", StringComparison.Ordinal) ? new AtariMsaDriverProvider() : new AtariFloppyDriverProvider();

        private static byte[] Blank(string layout) => ProviderOf(layout).CreateBlank(layout, NoOptions);

        private string NewFile(string layout)
        {
            string path = Path.Combine(_folder, layout.StartsWith("atari-msa-", StringComparison.Ordinal) ? "disk.msa" : "disk.st");
            File.WriteAllBytes(path, ProviderOf(layout).CreateBlank(layout, new Dictionary<string, string> { { "volumeLabel", "Games" } }));
            return path;
        }

        private static DriverFactory Factory()
        {
            DriverFactory factory = new DriverFactory();
            factory.Register(new CommodoreDiskDriverProvider());
            factory.Register(new PcFloppyDriverProvider());
            factory.Register(new AtariFloppyDriverProvider());
            factory.Register(new AtariMsaDriverProvider());
            return factory;
        }

        private static IFileSystemDriver Open(string path, bool readOnly)
        {
            IFileSystemDriver driver = path.EndsWith(".msa", StringComparison.Ordinal) ? new AtariMsaDriver() : new PcFloppyDriver();
            driver.Mount(new FileStream(path, FileMode.Open, readOnly ? FileAccess.Read : FileAccess.ReadWrite), readOnly);
            return driver;
        }

        // The provider that takes the file, chosen as the factory chooses: the highest score of 0.5 or more.
        private string? Kind(string name, byte[] file)
        {
            string path = Path.Combine(_folder, name);
            File.WriteAllBytes(path, file);
            string? kind = null;
            float best = 0.5f;
            foreach (KeyValuePair<string, float> score in Factory().GetDetectionConfidences(path))
            {
                if (score.Value >= best)
                {
                    best = score.Value;
                    kind = score.Key;
                }
            }

            return kind;
        }
    }
}
