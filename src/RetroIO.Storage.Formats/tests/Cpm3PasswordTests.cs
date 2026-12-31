//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Formats.Drivers;
using RetroIO.Storage.Formats.FileSystems.Cpm;
using RetroIO.Tests;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// CP/M 3 passwords, on two real Amstrad disks that were protected when they were made.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The disks (archive.org, PCWGotekUSB, PCWGotekCollection1.2.zip):
    ///  - living-daylights.dsk: Domark's game, on a PCW disk, The Living Daylights (1987). The label DISK.17A has
    ///    passwords switched on and the password CHARLIE; BOND.EMS (user 0) has the password CHARLIE,
    ///    read mode.
    ///  - control-dentista-a.dsk: a Spanish dental practice program on a CPC data-format disk (sector
    ///    IDs C1h to C9h; SAMdisk's copy lists 42 tracks, the last two unformatted). The label NOVUS has passwords
    ///    switched on and the password SUVON; DENTISTA.BAS and LISTADO.BAS have 100564, NOVUS.COM has
    ///    COM, all read mode.
    /// </para>
    /// <para>
    /// The rules are from Digital Research's CP/M 3 source (BDOS30.ASM, released by Caldera): a
    /// password entry is user + 10h, the file's name, the mode in byte 12 (80h read, 40h write, 20h
    /// delete), a key in byte 13 and the password in bytes 16 to 23, stored backwards and each byte
    /// XORed with the key, which is the sum of the 8 password bytes padded with spaces (set$pw,
    /// cmp$pw). The label's byte 12 bit 80h switches passwords on for the disk, and its password is
    /// stored the same way. A copy of the mode sits in byte 8 of the file's date stamp slot. Delete
    /// frees the password entry with the file and zeroes that copy (delete, delete13); rename renames
    /// it (rename1). Every byte asserted here is read from the two disks.
    /// </para>
    /// </remarks>
    [TestFixture]
    public class Cpm3PasswordTests
    {
        private static string Image(string name) => TestData.FromVariable(TestData.TestImagesVariable, Path.Combine("cpm", "passwords", name));

        [Test]
        public void ThePasswords_AreReadAndDecoded()
        {
            CpmFileSystem fs = Open("living-daylights.dsk");
            Assert.That(fs.PasswordsEnabled, Is.True);
            Assert.That(fs.LabelPassword, Is.EqualTo("CHARLIE"));
            CpmFile bond = fs.Find(0, "BOND.EMS")!;
            Assert.That(bond.PasswordMode, Is.EqualTo(CpmPasswordMode.Read));
            Assert.That(bond.Password, Is.EqualTo("CHARLIE"));

            CpmFileSystem dentista = Open("control-dentista-a.dsk");
            Assert.That(dentista.PasswordsEnabled, Is.True);
            Assert.That(dentista.LabelPassword, Is.EqualTo("SUVON"));
            Assert.That(dentista.Find(0, "DENTISTA.BAS")!.Password, Is.EqualTo("100564"));
            Assert.That(dentista.Find(0, "LISTADO.BAS")!.Password, Is.EqualTo("100564"));
            Assert.That(dentista.Find(0, "NOVUS.COM")!.Password, Is.EqualTo("COM"));
            CpmFile pip = dentista.Find(0, "PIP.COM")!;
            Assert.That(pip.PasswordMode, Is.EqualTo(CpmPasswordMode.None));
            Assert.That(pip.Password, Is.Null);
        }

        [Test]
        public void UnformattedTracksAtTheEnd_AreNotPartOfTheDisk()
        {
            // The header says 42 tracks; the track size table gives 0 for the last two.
            byte[] image = File.ReadAllBytes(RequireImage(Image("control-dentista-a.dsk")));
            Assert.That(image[0x30], Is.EqualTo(42));
            Assert.That(image[0x34 + 40], Is.EqualTo(0));
            AmstradCpmRecordMap map = AmstradCpmRecordMap.TryRead(image, out byte first, out int tracks)!;
            Assert.That(map, Is.Not.Null);
            Assert.That(first, Is.EqualTo(0xC1), "CPC data format");
            Assert.That(tracks, Is.EqualTo(40));
        }

        [Test]
        public void ThePasswordEntry_IsNotAFile()
        {
            CpmFileSystem fs = Open("living-daylights.dsk");
            Assert.That(fs.Files.Count, Is.EqualTo(1), "BOND.EMS only");
            Assert.That(fs.Find(0, "BOND.EMS")!.Size, Is.EqualTo(3 * 128 * 128), "three full extents of 128 records");
        }

        [Test]
        public void TheDriver_ShowsTheProtection()
        {
            CpmDriver driver = new CpmDriver();
            using FileStream stream = File.OpenRead(RequireImage(Image("control-dentista-a.dsk")));
            driver.Mount(stream, readOnly: true);
            System.Collections.Generic.IDictionary<string, object> p = driver.GetFileProperties("/DENTISTA.BAS")!;
            Assert.That(p[CpmDriver.PasswordModeKey], Is.EqualTo("read"));
            Assert.That(p[CpmDriver.PasswordKey], Is.EqualTo("100564"));
            Assert.That(driver.GetFileProperties("/PIP.COM")![CpmDriver.PasswordModeKey], Is.EqualTo("none"));
        }

        [Test]
        public void Delete_FreesThePasswordEntry_AndTheModeInTheStampSlot()
        {
            CpmFileSystem fs = Open("living-daylights.dsk");
            int passwordEntry = EntryOf(Directory(fs), 0x10, "BOND    EMS");
            Assert.That(passwordEntry, Is.GreaterThanOrEqualTo(0), "the disk has the entry");
            Assert.That(StampMode(Directory(fs), 1), Is.EqualTo(0x80), "the mode copy in BOND.EMS's stamp slot");

            fs.Delete(0, "BOND.EMS");

            byte[] directory = Directory(fs);
            Assert.That(directory[passwordEntry * 32], Is.EqualTo(0xE5), "the password entry is freed");
            Assert.That(StampMode(directory, 1), Is.EqualTo(0), "the mode copy is zeroed");
            Assert.That(directory.AsSpan(0, 32).ToArray(), Is.EqualTo(Directory(Open("living-daylights.dsk")).AsSpan(0, 32).ToArray()), "the label is untouched");
        }

        [Test]
        public void Rename_RenamesThePasswordEntry()
        {
            CpmFileSystem fs = Open("living-daylights.dsk");
            fs.Rename(0, "BOND.EMS", "JAMES.EMS");
            byte[] directory = Directory(fs);
            Assert.That(EntryOf(directory, 0x10, "BOND    EMS"), Is.EqualTo(-1));
            Assert.That(EntryOf(directory, 0x10, "JAMES   EMS"), Is.GreaterThanOrEqualTo(0));
            CpmFile james = fs.Find(0, "JAMES.EMS")!;
            Assert.That(james.Password, Is.EqualTo("CHARLIE"));
            Assert.That(james.PasswordMode, Is.EqualTo(CpmPasswordMode.Read));
        }

        [Test]
        public void SettingThePassword_WritesTheBytesTheDiskHolds()
        {
            // Remove BOND.EMS's password, set it again: the entry must be the one on the real disk.
            byte[] original = Directory(Open("living-daylights.dsk"));
            int at = EntryOf(original, 0x10, "BOND    EMS") * 32;
            CpmFileSystem fs = Open("living-daylights.dsk");
            fs.SetPassword(0, "BOND.EMS", null, CpmPasswordMode.None);
            Assert.That(fs.Find(0, "BOND.EMS")!.Password, Is.Null);
            Assert.That(EntryOf(Directory(fs), 0x10, "BOND    EMS"), Is.EqualTo(-1), "removed");
            Assert.That(StampMode(Directory(fs), 1), Is.EqualTo(0));

            fs.SetPassword(0, "BOND.EMS", "charlie", CpmPasswordMode.Read);

            byte[] directory = Directory(fs);
            int now = EntryOf(directory, 0x10, "BOND    EMS") * 32;
            Assert.That(directory.AsSpan(now, 32).ToArray(), Is.EqualTo(original.AsSpan(at, 32).ToArray()));
            Assert.That(StampMode(directory, 1), Is.EqualTo(0x80));
        }

        [Test]
        public void SettingTheLabelPassword_WritesTheBytesTheDiskHolds()
        {
            byte[] original = Directory(Open("control-dentista-a.dsk"));
            CpmFileSystem fs = Open("control-dentista-a.dsk");
            fs.SetLabelPassword(null);
            Assert.That(fs.LabelPassword, Is.Null);
            Assert.That(fs.PasswordsEnabled, Is.True, "the switch is separate");
            fs.SetLabelPassword("SUVON");
            Assert.That(Directory(fs).AsSpan(0, 32).ToArray(), Is.EqualTo(original.AsSpan(0, 32).ToArray()));
        }

        [Test]
        public void ChangingAPassword_AndTheMode()
        {
            CpmFileSystem fs = Open("control-dentista-a.dsk");
            fs.SetPassword(0, "NOVUS.COM", "SECRET", CpmPasswordMode.Write);
            CpmFile novus = fs.Find(0, "NOVUS.COM")!;
            Assert.That(novus.Password, Is.EqualTo("SECRET"));
            Assert.That(novus.PasswordMode, Is.EqualTo(CpmPasswordMode.Write));
            Assert.That(CountEntries(Directory(fs), 0x10, "NOVUS   COM"), Is.EqualTo(1), "changed in place");

            fs.SetPassword(0, "PIP.COM", "X", CpmPasswordMode.Delete);
            Assert.That(fs.Find(0, "PIP.COM")!.PasswordMode, Is.EqualTo(CpmPasswordMode.Delete));
            Assert.That(Open(fs.Image).Find(0, "PIP.COM")!.Password, Is.EqualTo("X"), "read back from the image");
        }

        [Test]
        public void TheProtectionSwitch_IsTheLabelsBit80()
        {
            CpmFileSystem fs = Open("living-daylights.dsk");
            fs.SetPasswordsEnabled(false);
            byte[] directory = Directory(fs);
            Assert.That(directory[12], Is.EqualTo(0x61), "E1h without 80h");
            Assert.That(Open(fs.Image).PasswordsEnabled, Is.False);
            Assert.That(fs.Find(0, "BOND.EMS")!.Password, Is.EqualTo("CHARLIE"), "the file keeps its password");
            fs.SetPasswordsEnabled(true);
            Assert.That(Directory(fs)[12], Is.EqualTo(0xE1));
        }

        [Test]
        public void APasswordLongerThanEight_IsRefused()
        {
            CpmFileSystem fs = Open("living-daylights.dsk");
            Assert.Throws<ArgumentException>(() => fs.SetPassword(0, "BOND.EMS", "NINECHARS", CpmPasswordMode.Read));
        }

        // The entry number of the first entry with this first byte and these 11 name bytes, or -1.
        private static int EntryOf(byte[] directory, int first, string name11)
        {
            for (int e = 0; e < directory.Length / 32; e++)
            {
                if (Matches(directory, e * 32, first, name11))
                {
                    return e;
                }
            }

            return -1;
        }

        private static int CountEntries(byte[] directory, int first, string name11)
        {
            int n = 0;
            for (int e = 0; e < directory.Length / 32; e++)
            {
                n += Matches(directory, e * 32, first, name11) ? 1 : 0;
            }

            return n;
        }

        private static bool Matches(byte[] directory, int at, int first, string name11)
        {
            if (directory[at] != first)
            {
                return false;
            }

            for (int i = 0; i < 11; i++)
            {
                if ((directory[at + 1 + i] & 0x7F) != name11[i])
                {
                    return false;
                }
            }

            return true;
        }

        // Byte 8 of the stamp slot of a directory entry (the stamp entry is the next multiple of 4, less 1).
        private static int StampMode(byte[] directory, int entry) => directory[((entry | 3) * 32) + 1 + ((entry & 3) * 10) + 8];

        private static byte[] Directory(CpmFileSystem fs)
        {
            Layout(fs.Image, out CpmDiskParameters p, out AmstradCpmRecordMap map);
            return CpmFileSystem.DirectoryBytes(fs.Image, p, map);
        }

        private static CpmFileSystem Open(string name) => Open(File.ReadAllBytes(RequireImage(Image(name))));

        private static CpmFileSystem Open(byte[] image)
        {
            Layout(image, out CpmDiskParameters p, out AmstradCpmRecordMap map);
            return new CpmFileSystem(image, p, map);
        }

        private static void Layout(byte[] image, out CpmDiskParameters parameters, out AmstradCpmRecordMap map)
        {
            map = AmstradCpmRecordMap.TryRead(image, out byte first, out _)!;
            parameters = CpmDriver.AmstradParameters(map.RecordCount, first);
        }

        private static string RequireImage(string path)
        {
            if (!File.Exists(path))
            {
                Assert.Ignore("CP/M 3 password test image not found: " + path + " (see the README, CP/M test images)");
            }

            return path;
        }
    }
}
