//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Drivers;
using RetroIO.Storage.Formats.FileSystems.Cpm;
using RetroIO.Tests;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// CP/M 3 date and time stamps, read from and written to disks that CP/M 3 itself stamped.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The disks were made on 28 November 2026 with Digital Research's CP/M 3 running in the z80pack
    /// simulator, on a blank 8-inch disk: INITDIR (which puts a stamp entry, first byte 21h, in every
    /// fourth directory entry), SET to name the disk and switch stamps on, PIP to copy files, and
    /// DIR [FULL] to show the stamps CP/M 3 wrote:
    ///  - stamped-create-update.dsk: label STAMPED.DSK, create and update stamps; DUMP.COM and
    ///    TYPE.COM, both created and updated 28/11/26 23:29; the label 23:27.
    ///  - stamped-after-era-ren-pip.dsk: that disk after ERA DUMP.COM, REN T.COM=TYPE.COM and PIP of
    ///    HELP.HLP (four extents): HELP.HLP 23:33, T.COM still 23:29.
    ///  - stamped-access-update.dsk: label ACCESS, access and update stamps; DUMP.COM, accessed and
    ///    updated 28/11/26 23:38.
    /// </para>
    /// <para>
    /// What the bytes show: the label's mode byte (byte 12) is 31h for create and update and 61h for
    /// access and update; a stamp entry holds three 10-byte slots for the three entries before it (a
    /// 4-byte create or access stamp, a 4-byte update stamp, the password mode, a spare byte); a
    /// stamp is a day number (1 January 1978 is day 1, low byte first), then hours and minutes in
    /// BCD; only the entry of a file's first extent gets stamps; a rename keeps them and a delete
    /// leaves the slot as it is.
    /// </para>
    /// </remarks>
    [TestFixture]
    public class Cpm3StampTests
    {
        private static readonly DateTime At2329 = new DateTime(2026, 11, 28, 23, 29, 0);

        private static string Image(string name) => TestData.FromVariable(TestData.TestImagesVariable, Path.Combine("cpm", "cpm3stamps", name));

        [Test]
        public void CreateAndUpdateStamps_AreReadAsCpm3ShowsThem()
        {
            CpmFileSystem fs = Open("stamped-create-update.dsk");
            Assert.That(fs.Label, Is.EqualTo("STAMPED.DSK"));
            Assert.That(fs.StampMode, Is.EqualTo(CpmStampMode.Create | CpmStampMode.Update));
            CpmFile dump = fs.Find(0, "DUMP.COM")!;
            Assert.That(dump.Created, Is.EqualTo(At2329));
            Assert.That(dump.Updated, Is.EqualTo(At2329));
            Assert.That(dump.Accessed, Is.Null);
            Assert.That(fs.Find(0, "TYPE.COM")!.Created, Is.EqualTo(At2329));
        }

        [Test]
        public void AfterEraRenAndPip_TheStampsAreThoseCpm3Shows()
        {
            CpmFileSystem fs = Open("stamped-after-era-ren-pip.dsk");
            CpmFile help = fs.Find(0, "HELP.HLP")!;
            Assert.That(help.Created, Is.EqualTo(new DateTime(2026, 11, 28, 23, 33, 0)));
            Assert.That(help.Updated, Is.EqualTo(new DateTime(2026, 11, 28, 23, 33, 0)));
            Assert.That(fs.Find(0, "T.COM")!.Created, Is.EqualTo(At2329), "a rename keeps the stamps");
        }

        [Test]
        public void AccessAndUpdateStamps_AreReadAsCpm3ShowsThem()
        {
            CpmFileSystem fs = Open("stamped-access-update.dsk");
            Assert.That(fs.StampMode, Is.EqualTo(CpmStampMode.Access | CpmStampMode.Update));
            CpmFile dump = fs.Find(0, "DUMP.COM")!;
            Assert.That(dump.Accessed, Is.EqualTo(new DateTime(2026, 11, 28, 23, 38, 0)));
            Assert.That(dump.Updated, Is.EqualTo(new DateTime(2026, 11, 28, 23, 38, 0)));
            Assert.That(dump.Created, Is.Null);
        }

        [Test]
        public void TheDriver_GivesTheStampsAsFileTimes()
        {
            CpmDriver driver = new CpmDriver();
            using FileStream stream = File.OpenRead(RequireImage(Image("stamped-create-update.dsk")));
            driver.Mount(stream, readOnly: true);
            FileMetadata dump = driver.GetMetadata("/DUMP.COM")!;
            Assert.That(dump.CreatedTime, Is.EqualTo(At2329));
            Assert.That(dump.ModifiedTime, Is.EqualTo(At2329));
            Assert.That(dump.AccessedTime, Is.Null);
        }

        [Test]
        public void AWrittenFile_IsStampedInItsFirstExtentsSlot_AsCpm3StampsIt()
        {
            // HELP.HLP's four extents on the real disk: stamps only in the slot of extent 0's entry.
            CpmFileSystem fs = Open("stamped-create-update.dsk");
            DateTime now = new DateTime(1985, 5, 17, 10, 42, 0);
            fs.Clock = () => now;
            byte[] data = new byte[40000];
            fs.Write(3, "BIG.DAT", data);

            CpmFile big = fs.Find(3, "BIG.DAT")!;
            Assert.That(big.Created, Is.EqualTo(now));
            Assert.That(big.Updated, Is.EqualTo(now));
            Assert.That(big.Accessed, Is.Null);

            // The bytes: day 2694 (17 May 1985, counting 1 January 1978 as day 1) is 0A86h, then 10
            // and 42 in BCD, in the create and the update half of the slot.
            byte[] directory = Directory(fs);
            int first = -1;
            int stamped = 0;
            for (int e = 0; e < 64; e++)
            {
                if (directory[e * 32] != 3)
                {
                    continue;
                }

                int slot = ((e | 3) * 32) + 1 + ((e & 3) * 10);
                bool hasStamp = directory[slot] != 0 || directory[slot + 4] != 0;
                if (directory[(e * 32) + 12] == 0)
                {
                    first = e;
                    Assert.That(directory.AsSpan(slot, 10).ToArray(), Is.EqualTo(new byte[] { 0x86, 0x0A, 0x10, 0x42, 0x86, 0x0A, 0x10, 0x42, 0, 0 }));
                }

                stamped += hasStamp ? 1 : 0;
            }

            Assert.That(first, Is.GreaterThanOrEqualTo(0), "the first extent is there");
            Assert.That(stamped, Is.EqualTo(1), "only the first extent's entry is stamped");
            Assert.That(Open(fs.Image).Find(3, "BIG.DAT")!.Created, Is.EqualTo(now), "read back from the image");
        }

        [Test]
        public void AWrittenFile_OnAnAccessStampedDisk_GetsAccessAndUpdate()
        {
            CpmFileSystem fs = Open("stamped-access-update.dsk");
            DateTime now = new DateTime(2001, 1, 2, 3, 4, 0);
            fs.Clock = () => now;
            fs.Write(0, "NEW.TXT", new byte[100]);
            CpmFile file = fs.Find(0, "NEW.TXT")!;
            Assert.That(file.Accessed, Is.EqualTo(now));
            Assert.That(file.Updated, Is.EqualTo(now));
            Assert.That(file.Created, Is.Null);
        }

        [Test]
        public void RenameAndDelete_LeaveTheSlots_AsCpm3Does()
        {
            CpmFileSystem fs = Open("stamped-create-update.dsk");
            byte[] before = Directory(fs).AsSpan(3 * 32, 32).ToArray();
            fs.Rename(0, "TYPE.COM", "T.COM");
            fs.Delete(0, "DUMP.COM");
            Assert.That(Directory(fs).AsSpan(3 * 32, 32).ToArray(), Is.EqualTo(before), "the stamp entry is unchanged");
            Assert.That(fs.Find(0, "T.COM")!.Created, Is.EqualTo(At2329));
        }

        [Test]
        public void ADiskWithoutStamps_GetsNoneWritten()
        {
            // The z80pack CP/M 3 system disk has no stamp entries: a write changes no 21h entry.
            byte[] image = File.ReadAllBytes(RequireImage(TestData.FromVariable(TestData.TestImagesVariable, Path.Combine("cpm", "ibm3740", "cpm22-2.dsk"))));
            CpmDriver.TryIbm3740(image.Length, out CpmDiskParameters? p, out ICpmRecordMap? map);
            CpmFileSystem fs = new CpmFileSystem(image, p!, map!);
            Assert.That(fs.StampMode, Is.EqualTo(CpmStampMode.None));
            fs.Write(0, "X.DAT", new byte[10]);
            Assert.That(fs.Find(0, "X.DAT")!.Created, Is.Null);
            byte[] directory = Directory(fs);
            for (int e = 0; e < 64; e++)
            {
                Assert.That(directory[e * 32], Is.Not.EqualTo(0x21), "no stamp entry made");
            }
        }

        private static byte[] Directory(CpmFileSystem fs)
        {
            CpmDriver.TryIbm3740(fs.Image.Length, out CpmDiskParameters? p, out ICpmRecordMap? map);
            return CpmFileSystem.DirectoryBytes(fs.Image, p!, map!);
        }

        private static CpmFileSystem Open(string name) => Open(File.ReadAllBytes(RequireImage(Image(name))));

        private static CpmFileSystem Open(byte[] image)
        {
            CpmDriver.TryIbm3740(image.Length, out CpmDiskParameters? p, out ICpmRecordMap? map);
            return new CpmFileSystem(image, p!, map!);
        }

        private static string RequireImage(string path)
        {
            if (!File.Exists(path))
            {
                Assert.Ignore("CP/M 3 stamp test image not found: " + path + " (see the README, CP/M test images)");
            }

            return path;
        }
    }
}
