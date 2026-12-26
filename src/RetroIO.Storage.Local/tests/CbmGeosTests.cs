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
using static RetroIO.Storage.Local.Tests.CbmTestDisk;

namespace RetroIO.Storage.Local.Tests
{
    /// <summary>
    /// GEOS files on CBM DOS disks, copied out and in as .CVT files. The files are made here, byte by
    /// byte from the layout measured on real ones, because GEOS software may not be in this repository.
    /// </summary>
    [TestFixture]
    [Category("CBM")]
    public class CbmGeosTests
    {
        private const string Name = "my Notes";

        // The bytes of the entry that say where the file lies: they differ on every disk.
        private static readonly int[] PlaceBytes = { 1, 2, 19, 20 };

        // Blocks and last byte in use of each record: several blocks, one byte, an empty record (0, FFh)
        // between others, a full block. The records after these do not exist (0, 0).
        private static readonly (int Blocks, byte Last)[] Records = { (3, 100), (1, 2), (0, 255), (2, 255), (1, 60) };

        // The same without the empty record. c1541 of VICE 3.9 loses its way after an empty record that
        // has others behind it: on a disk with records of 3, 0 and 2 blocks it gave the last one 1 block.
        private static readonly (int Blocks, byte Last)[] RecordsC1541CanRead = { (3, 100), (1, 2), (2, 255), (1, 60) };

        private static byte[] ConvertFile(bool vlir) => ConvertFile(vlir, Records);

        private static byte[] ConvertFile(bool vlir, (int Blocks, byte Last)[] records)
        {
            MemoryStream file = new MemoryStream();
            byte[] head = new byte[DataPerBlock];
            head[0] = 0x83; // closed USR
            head[1] = 9;    // the place on the disk it came from
            head[2] = 8;
            head.AsSpan(3, 16).Fill(0xA0);
            Encoding.ASCII.GetBytes(Name).CopyTo(head, 3);
            head[19] = 9;
            head[20] = 7;
            head[21] = vlir ? (byte)1 : (byte)0;
            head[22] = 7; // GEOS type
            new byte[] { 91, 12, 26, 18, 30 }.CopyTo(head, 23); // date and time
            head[28] = (byte)TotalBlocks(vlir);
            Encoding.ASCII.GetBytes("PRG formatted GEOS file V1.0").CopyTo(head, 30);
            file.Write(head);

            byte[] info = Content(50, DataPerBlock);
            info[0] = 3;
            info[1] = 21;
            info[2] = 0xBF;
            file.Write(info);
            if (!vlir)
            {
                file.Write(Content(51, 1000));
                return file.ToArray();
            }

            byte[] index = new byte[DataPerBlock];
            for (int i = 0; i < records.Length; i++)
            {
                index[i * 2] = (byte)records[i].Blocks;
                index[i * 2 + 1] = records[i].Last;
            }

            file.Write(index);
            for (int i = 0; i < records.Length; i++)
            {
                bool last = i == records.Length - 1;
                int length = records[i].Blocks * DataPerBlock;
                file.Write(Content(60 + i, last ? length - DataPerBlock + records[i].Last - 1 : length));
            }

            return file.ToArray();
        }

        // Info block and data, and the index block of a VLIR file.
        private static int TotalBlocks(bool vlir) => vlir ? 2 + 7 : 1 + 4;

        private static byte[] WithoutPlace(byte[] file)
        {
            byte[] copy = (byte[])file.Clone();
            for (int i = 0; i < PlaceBytes.Length; i++)
            {
                copy[PlaceBytes[i]] = 0;
            }

            return copy;
        }

        private static CommodoreDiskDriver Remount(MemoryStream stream) => Mount(ToStream(stream.ToArray()));

        [Test]
        public void CopyInOutAndDelete(
            [Values(CbmDiskType.D64, CbmDiskType.D71, CbmDiskType.D81)] CbmDiskType type,
            [Values] bool vlir)
        {
            byte[] file = ConvertFile(vlir);
            using MemoryStream stream = Blank(type);
            CommodoreDiskDriver driver = Mount(stream);
            int free = FreeBlocks(driver);
            driver.WriteFile("/" + Name, file);
            driver.Dispose();

            using CommodoreDiskDriver again = Remount(stream);
            DirectoryEntry[] entries = again.ListDirectory("/");
            Assert.That(entries, Has.Length.EqualTo(1));
            Assert.That(entries[0].Name, Is.EqualTo(Name), "GEOS names are ASCII and keep small letters");
            FileMetadata metadata = again.GetMetadata("/" + Name)!;
            Assert.That(metadata.FileType, Is.EqualTo("USR"));
            Assert.That(metadata.GetProperty<bool>("Geos"), Is.True);
            Assert.That(metadata.GetProperty<string>("GeosStructure"), Is.EqualTo(vlir ? "VLIR" : "sequential"));
            Assert.That(FreeBlocks(again), Is.EqualTo(free - TotalBlocks(vlir)));
            Assert.That(WithoutPlace(again.ReadFile("/" + Name)), Is.EqualTo(WithoutPlace(file)));

            again.DeleteFile("/" + Name);
            Assert.That(FreeBlocks(again), Is.EqualTo(free), "every block came back");
        }

        [Test]
        public void Replace_FreesTheWholeOldFile_AndKeepsItWhenTheNewOneDoesNotFit([Values] bool vlir)
        {
            using MemoryStream stream = Blank(CbmDiskType.D64);
            using CommodoreDiskDriver driver = Mount(stream);
            int free = FreeBlocks(driver);
            driver.WriteFile("/" + Name, ConvertFile(vlir));
            byte[] stored = driver.ReadFile("/" + Name);

            Assert.Throws<IOException>(() => driver.WriteFile("/" + Name, Content(1, (free + 1) * DataPerBlock)));
            Assert.That(driver.ReadFile("/" + Name), Is.EqualTo(stored));
            Assert.That(FreeBlocks(driver), Is.EqualTo(free - TotalBlocks(vlir)));

            byte[] plain = Content(2, 300);
            driver.WriteFile("/" + Name, plain);
            Assert.That(driver.ReadFile("/" + Name), Is.EqualTo(plain));
            Assert.That(FreeBlocks(driver), Is.EqualTo(free - 2));
            Assert.That(driver.GetMetadata("/" + Name)!.GetProperty<bool>("Geos"), Is.False);
        }

        [Test]
        public void AnotherName_IsKeptAsGiven()
        {
            using MemoryStream stream = Blank(CbmDiskType.D64);
            using CommodoreDiskDriver driver = Mount(stream);
            driver.WriteFile("/Other name", ConvertFile(vlir: true));
            Assert.That(driver.ListDirectory("/")[0].Name, Is.EqualTo("Other name"));
        }

        [Test]
        public void Properties_KeepWhatIsNotAskedFor_AndCanKeepAConvertFilePlain()
        {
            byte[] file = ConvertFile(vlir: true);
            using MemoryStream stream = Blank(CbmDiskType.D64);
            using CommodoreDiskDriver driver = Mount(stream);

            driver.WriteFileWithProperties("/A", file, new Dictionary<string, object> { { CommodoreDiskDriver.LockedKey, true } });
            IDictionary<string, object> geos = driver.GetFileProperties("/A")!;
            Assert.That(geos[CommodoreDiskDriver.GeosKey], Is.True);
            Assert.That(geos[CommodoreDiskDriver.FileTypeKey], Is.EqualTo("USR"), "the type in the .CVT file");
            Assert.That(geos[CommodoreDiskDriver.LockedKey], Is.True);

            // The text form, as a .xat file has it.
            driver.WriteFileWithProperties("/B", file, new Dictionary<string, object> { { CommodoreDiskDriver.GeosKey, "false" } });
            Assert.That(driver.GetFileProperties("/B")![CommodoreDiskDriver.GeosKey], Is.False);
            Assert.That(driver.ReadFile("/B"), Is.EqualTo(file), "the exact bytes");
        }

        [Test]
        public void ADamagedConvertFile_IsStoredAsPlainBytes()
        {
            byte[] file = ConvertFile(vlir: true);
            byte[] cut = file.AsSpan(0, file.Length - 300).ToArray();
            using MemoryStream stream = Blank(CbmDiskType.D64);
            using CommodoreDiskDriver driver = Mount(stream);
            driver.WriteFile("/CUT", cut);
            Assert.That(driver.ReadFile("/CUT"), Is.EqualTo(cut));
        }

        [Test]
        public void VlirWithoutAnInfoBlock_IsRefused_NotReadAsOneBlock()
        {
            using MemoryStream stream = Blank(CbmDiskType.D64);
            CommodoreDiskDriver driver = Mount(stream);
            driver.WriteFile("/" + Name, ConvertFile(vlir: true));
            int free = FreeBlocks(driver);
            driver.Dispose();

            // The info block goes in the first free block, track 1 sector 0: spoil its icon width.
            byte[] image = stream.ToArray();
            Assert.That(image[2], Is.EqualTo(3));
            image[2] = 99;
            using CommodoreDiskDriver damaged = Mount(ToStream(image));
            Assert.Throws<InvalidDataException>(() => damaged.ReadFile("/" + Name));
            Assert.Throws<InvalidDataException>(() => damaged.DeleteFile("/" + Name));
            Assert.That(damaged.ListDirectory("/"), Has.Length.EqualTo(1));
            Assert.That(FreeBlocks(damaged), Is.EqualTo(free));
        }

        /// <summary>
        /// A second program reads the file off the disk: everything after the first 254 bytes, which hold
        /// the place on the disk and bytes without meaning, must be the same.
        /// </summary>
        [Test]
        public void C1541_ReadsTheSameConvertFile([Values] bool vlir)
        {
            string? c1541 = Environment.GetEnvironmentVariable("C1541");
            if (string.IsNullOrEmpty(c1541) || !File.Exists(c1541))
            {
                Assert.Ignore("Set C1541 to the VICE c1541 program to run this test");
                return;
            }

            string folder = Directory.CreateTempSubdirectory("retroio_geos_").FullName;
            try
            {
                byte[] file = ConvertFile(vlir, RecordsC1541CanRead);
                string image = Path.Combine(folder, "geos.d64");
                string output = Path.Combine(folder, "out.cvt");
                using (FileStream stream = new FileStream(image, FileMode.CreateNew, FileAccess.ReadWrite))
                {
                    stream.Write(CbmImageFactory.CreateBlank(CbmDiskType.D64, "TESTDISK", "01"));
                    stream.Position = 0;
                    using CommodoreDiskDriver driver = Mount(stream);
                    driver.WriteFile("/NOTES", file); // c1541 takes no small letters in a GEOS name
                }

                ProcessStartInfo start = new ProcessStartInfo(c1541) { RedirectStandardOutput = true, UseShellExecute = false };
                string[] arguments = { "-attach", image, "-geosread", "NOTES", output };
                for (int i = 0; i < arguments.Length; i++)
                {
                    start.ArgumentList.Add(arguments[i]);
                }

                using Process process = Process.Start(start)!;
                string text = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                Assert.That(File.Exists(output), Is.True, text);
                Assert.That(File.ReadAllBytes(output).AsSpan(DataPerBlock).ToArray(), Is.EqualTo(file.AsSpan(DataPerBlock).ToArray()));
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }
}
