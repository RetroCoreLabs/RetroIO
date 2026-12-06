//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Ndfs.Elements;
using RetroIO.Storage.Ndfs.PropertyBags;
using RetroIO.Storage.Providers.FileSources;
using RetroIO.Tests.FileSources;

namespace RetroIO.Tests
{
    /// <summary>
    /// Owner's decisions of 2026-12-01 for .xat files from SINTRAN packs: users are named by name,
    /// with the pack's numbers kept beside them, and old exports (numbers only) still import; and
    /// the <c>ndfs.parity</c> key for text copied out with its even-parity bit 7 taken off.
    /// </summary>
    [TestFixture]
    public class NdfsXatNamesAndParityTests
    {
        private string _folder = null!;

        [SetUp]
        public void MakeFolder()
        {
            _folder = Path.Combine(Path.GetTempPath(), "retroio-xatnames-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
        }

        [TearDown]
        public void RemoveFolder()
        {
            Directory.Delete(_folder, recursive: true);
        }

        // The exporting pack: GUEST is user 5, OPER user 7.
        private static readonly UserEntry[] FromPack =
        {
            new UserEntry { UserIndex = 0, UserName = "SYSTEM" },
            new UserEntry { UserIndex = 5, UserName = "GUEST" },
            new UserEntry { UserIndex = 7, UserName = "OPER" },
        };

        // The importing pack: the same users, created in another order.
        private static readonly UserEntry[] ToPack =
        {
            new UserEntry { UserIndex = 0, UserName = "SYSTEM" },
            new UserEntry { UserIndex = 2, UserName = "OPER" },
            new UserEntry { UserIndex = 9, UserName = "GUEST" },
        };

        // ---------------------------------------------------------------- friends

        [Test]
        public void Friends_AreWrittenByName_WithTheNumbersKeptBeside()
        {
            UserEntry user = new UserEntry { UserIndex = 0, UserName = "SYSTEM" };
            user.AddFriend(5, 0x07); // GUEST RWA
            user.AddFriend(7, 0x01); // OPER R

            Dictionary<string, object> bag = new Dictionary<string, object>();
            NdfsPropertyBagSerializer.SerializeUserEntry(user, bag, FromPack);

            Assert.That(bag[NdfsPropertyBagKeys.Friends], Is.EqualTo("GUEST=RWA,OPER=R"));
            // Slot word: bit 15 in use, bits 12-8 rights, bits 7-0 the index.
            int guest = 0x8000 | (0x07 << 8) | 5;
            int oper = 0x8000 | (0x01 << 8) | 7;
            Assert.That(bag[NdfsPropertyBagKeys.FriendsOriginal], Is.EqualTo("5:" + guest + ",7:" + oper));
        }

        [Test]
        public void Friends_ByName_LandOnTheIndexesOfTheTargetPack()
        {
            UserEntry user = new UserEntry { UserIndex = 0, UserName = "SYSTEM" };
            user.AddFriend(5, 0x07);
            user.AddFriend(7, 0x01);
            Dictionary<string, object> bag = new Dictionary<string, object>();
            NdfsPropertyBagSerializer.SerializeUserEntry(user, bag, FromPack);

            UserEntry back = new UserEntry();
            NdfsPropertyBagSerializer.DeserializeUserEntry(bag, back, ToPack);

            Assert.That(back.GetFriend(9), Is.Not.Null, "GUEST is user 9 on the target pack");
            Assert.That(back.GetFriend(9)!.Bits & 0x1F00, Is.EqualTo(0x07 << 8), "GUEST keeps RWA");
            Assert.That(back.GetFriend(2), Is.Not.Null, "OPER is user 2 on the target pack");
            Assert.That(back.GetFriend(2)!.Bits & 0x1F00, Is.EqualTo(0x01 << 8), "OPER keeps R");
            Assert.That(back.GetFriend(5), Is.Null, "the exporting pack's number is not used");
            Assert.That(back.GetFriend(7), Is.Null, "the exporting pack's number is not used");
        }

        [Test]
        public void Friends_InAnOldExport_AreStillReadByNumber()
        {
            int guest = 0x8000 | (0x07 << 8) | 5;
            Dictionary<string, object> bag = new Dictionary<string, object>
            {
                { NdfsPropertyBagKeys.Friends, "5:" + guest },
            };

            UserEntry back = new UserEntry();
            NdfsPropertyBagSerializer.DeserializeUserEntry(bag, back, ToPack);

            Assert.That(back.GetFriend(5), Is.Not.Null);
            Assert.That(back.GetFriend(5)!.Bits, Is.EqualTo((ushort)guest));
        }

        [Test]
        public void Friends_ByAName_ThatIsNotAUserOnTheTargetPack_FailByName()
        {
            Dictionary<string, object> bag = new Dictionary<string, object>
            {
                { NdfsPropertyBagKeys.Friends, "NOBODY=RWA" },
            };

            InvalidDataException? error = Assert.Throws<InvalidDataException>(() => NdfsPropertyBagSerializer.DeserializeUserEntry(bag, new UserEntry(), ToPack));
            Assert.That(error!.Message, Does.Contain("NOBODY"));
        }

        // ---------------------------------------------------------------- owner and reserving user

        [Test]
        public void ReservingUser_IsWrittenByName_AndTheNameWinsOnImport()
        {
            ObjectEntry entry = new ObjectEntry { UserName = "GUEST", UserIndex = 5, UserIndexOfReservingUser = 7 };
            Dictionary<string, object> bag = new Dictionary<string, object>();
            NdfsPropertyBagSerializer.SerializeObjectEntry(entry, bag, FromPack);

            Assert.That(bag[NdfsPropertyBagKeys.ReservingUserName], Is.EqualTo("OPER"));
            Assert.That(bag[NdfsPropertyBagKeys.UserIndexOfReservingUser], Is.EqualTo(7u), "the pack's number is kept");
            Assert.That(bag[NdfsPropertyBagKeys.UserName], Is.EqualTo("GUEST"));
            Assert.That(bag[NdfsPropertyBagKeys.UserIndex], Is.EqualTo(5), "the pack's number is kept");

            ObjectEntry back = new ObjectEntry();
            NdfsPropertyBagSerializer.DeserializeObjectEntry(bag, back, ToPack);
            Assert.That(back.UserIndexOfReservingUser, Is.EqualTo(2u), "OPER is user 2 on the target pack");
            Assert.That(back.UserIndex, Is.EqualTo(9), "GUEST is user 9 on the target pack");
        }

        [Test]
        public void ReservingUser_AndOwner_InAnOldExport_AreReadByNumber()
        {
            Dictionary<string, object> bag = new Dictionary<string, object>
            {
                { NdfsPropertyBagKeys.UserIndex, 5 },
                { NdfsPropertyBagKeys.UserIndexOfReservingUser, 7u },
            };

            ObjectEntry back = new ObjectEntry();
            NdfsPropertyBagSerializer.DeserializeObjectEntry(bag, back, ToPack);
            Assert.That(back.UserIndexOfReservingUser, Is.EqualTo(7u));
            Assert.That(back.UserIndex, Is.EqualTo(5));
        }

        [Test]
        public void AFileReadOffAPack_CarriesTheReservingUserName()
        {
            using NdfsDisk disk = new NdfsDisk();
            disk.WriteWithStoredProperties("NAMED:DATA", new Dictionary<string, object>());
            IDictionary<string, object> stored = disk.StoredProperties("NAMED:DATA");
            Assert.That(stored.ContainsKey(NdfsPropertyBagKeys.ReservingUserName), Is.True, "the file system passes its user list to the export");
        }

        // ---------------------------------------------------------------- parity

        // "HELLO" and CR with even parity in bit 7, as SINTRAN stores them.
        private static readonly byte[] Plain = { (byte)'H', (byte)'E', (byte)'L', (byte)'L', (byte)'O', 13 };

        private static byte[] WithParity(byte[] plain)
        {
            byte[] bytes = (byte[])plain.Clone();
            TextParity.Add(bytes);
            return bytes;
        }

        [Test]
        public void TheParityRule_IsEvenParityInBit7()
        {
            byte[] bytes = WithParity(Plain);
            // 'H' = 0x48 has two ones: no bit 7. 'E' = 0x45 has three: bit 7. CR = 0x0D has three: bit 7.
            Assert.That(bytes[0], Is.EqualTo(0x48));
            Assert.That(bytes[1], Is.EqualTo(0xC5));
            Assert.That(bytes[5], Is.EqualTo(0x8D));
            Assert.That(TextParity.IsEvenThroughout(bytes), Is.True);
            Assert.That(TextParity.IsEvenThroughout(Plain), Is.False);
        }

        [Test]
        public async Task CopyOut_WithStrip_TakesTheParityOff_AndCopyIn_PutsItBack()
        {
            using NdfsDisk a = new NdfsDisk();
            using NdfsDisk b = new NdfsDisk();
            byte[] onPack = WithParity(Plain);
            await a.Source.WriteAsync(a.Path("TEXT:SYMB"), new MemoryStream(onPack));

            using LocalFolderFileSource folder = new LocalFolderFileSource(_folder, false);
            FileCopyResult outward = await FileCopy.CopyWithPropertiesAsync(a.Source, a.Path("TEXT:SYMB"), folder, "/TEXT.SYMB", new FileCopyOptions { StripTextParity = true });

            Assert.That(outward.ParityStripped, Is.True);
            Assert.That(File.ReadAllBytes(Path.Combine(_folder, "TEXT.SYMB")), Is.EqualTo(Plain), "the host copy is plain 7-bit text");
            string json = File.ReadAllText(Path.Combine(_folder, "TEXT.SYMB.xat"));
            Assert.That(json, Does.Contain("\"" + NdfsPropertyBagKeys.Parity + "\": true"), "a JSON true, not the text \"true\"");

            FileCopyResult inward = await FileCopy.CopyWithPropertiesAsync(folder, "/TEXT.SYMB", b.Source, b.Path("TEXT:SYMB"));
            Assert.That(inward.ParityAdded, Is.True);
            Assert.That(b.Read("TEXT:SYMB"), Is.EqualTo(onPack), "the pack copy has its parity back");
            Assert.That(inward.Carried, Does.Contain(NdfsPropertyBagKeys.Parity));
            Assert.That(inward.NotCarried, Does.Not.Contain(NdfsPropertyBagKeys.Parity));
        }

        [Test]
        public async Task CopyOut_WithoutTheOption_KeepsTheBytes_AndWritesNoParityKey()
        {
            using NdfsDisk a = new NdfsDisk();
            byte[] onPack = WithParity(Plain);
            await a.Source.WriteAsync(a.Path("TEXT:SYMB"), new MemoryStream(onPack));

            using LocalFolderFileSource folder = new LocalFolderFileSource(_folder, false);
            FileCopyResult outward = await FileCopy.CopyWithPropertiesAsync(a.Source, a.Path("TEXT:SYMB"), folder, "/TEXT.SYMB");

            Assert.That(outward.ParityStripped, Is.False);
            Assert.That(File.ReadAllBytes(Path.Combine(_folder, "TEXT.SYMB")), Is.EqualTo(onPack));
            Assert.That(File.ReadAllText(Path.Combine(_folder, "TEXT.SYMB.xat")), Does.Not.Contain(NdfsPropertyBagKeys.Parity));
        }

        [Test]
        public async Task CopyOut_OfAMixedFile_IsNeverStripped_AndSaysSo()
        {
            using NdfsDisk a = new NdfsDisk();
            byte[] mixed = WithParity(Plain);
            mixed[2] = 0x01; // one ones bit: odd parity
            await a.Source.WriteAsync(a.Path("MIXED:DATA"), new MemoryStream(mixed));

            using LocalFolderFileSource folder = new LocalFolderFileSource(_folder, false);
            FileCopyResult outward = await FileCopy.CopyWithPropertiesAsync(a.Source, a.Path("MIXED:DATA"), folder, "/MIXED.DATA", new FileCopyOptions { StripTextParity = true });

            Assert.That(outward.ParityStripped, Is.False);
            Assert.That(outward.ParityNote, Does.Contain("even parity"));
            Assert.That(File.ReadAllBytes(Path.Combine(_folder, "MIXED.DATA")), Is.EqualTo(mixed), "the bytes are not changed");
            Assert.That(File.ReadAllText(Path.Combine(_folder, "MIXED.DATA.xat")), Does.Not.Contain(NdfsPropertyBagKeys.Parity));
        }

        [Test]
        public async Task CarryProperties_AfterTheCallerWroteTheCopy_StripsAndAddsTheSameWay()
        {
            // RetroCommander writes the content itself, then calls CarryPropertiesAsync.
            using NdfsDisk a = new NdfsDisk();
            using NdfsDisk b = new NdfsDisk();
            byte[] onPack = WithParity(Plain);
            await a.Source.WriteAsync(a.Path("TEXT:SYMB"), new MemoryStream(onPack));
            using LocalFolderFileSource folder = new LocalFolderFileSource(_folder, false);

            await folder.WriteAsync("/TEXT.SYMB", new MemoryStream(onPack));
            FileCopyResult outward = await FileCopy.CarryPropertiesAsync(a.Source, a.Path("TEXT:SYMB"), folder, "/TEXT.SYMB", new FileCopyOptions { StripTextParity = true });
            Assert.That(outward.ParityStripped, Is.True);
            Assert.That(File.ReadAllBytes(Path.Combine(_folder, "TEXT.SYMB")), Is.EqualTo(Plain));

            await b.Source.WriteAsync(b.Path("TEXT:SYMB"), new MemoryStream(Plain));
            FileCopyResult inward = await FileCopy.CarryPropertiesAsync(folder, "/TEXT.SYMB", b.Source, b.Path("TEXT:SYMB"));
            Assert.That(inward.ParityAdded, Is.True);
            Assert.That(b.Read("TEXT:SYMB"), Is.EqualTo(onPack));
        }

        [Test]
        public async Task CarryProperties_WhenTheCallerStrippedTheCopy_NeverOpensIt_AndStillWritesTheKey()
        {
            // RetroCommander BUGS.md B10: another program held the new file between the opens. With
            // CallerParity the copy is not opened again, so a copy held with no sharing does not matter.
            using NdfsDisk a = new NdfsDisk();
            await a.Source.WriteAsync(a.Path("TEXT:SYMB"), new MemoryStream(WithParity(Plain)));
            using LocalFolderFileSource folder = new LocalFolderFileSource(_folder, false);
            await folder.WriteAsync("/TEXT.SYMB", new MemoryStream(Plain));

            FileCopyResult outward;
            using (new FileStream(Path.Combine(_folder, "TEXT.SYMB"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                outward = await FileCopy.CarryPropertiesAsync(a.Source, a.Path("TEXT:SYMB"), folder, "/TEXT.SYMB",
                    new FileCopyOptions { StripTextParity = true, CallerParity = CallerTextParity.Stripped });
            }

            Assert.That(outward.ParityStripped, Is.True);
            Assert.That(outward.ParityNote, Is.Empty);
            Assert.That(File.ReadAllText(Path.Combine(_folder, "TEXT.SYMB.xat")), Does.Contain(NdfsPropertyBagKeys.Parity));
            Assert.That(File.ReadAllBytes(Path.Combine(_folder, "TEXT.SYMB")), Is.EqualTo(Plain));
        }

        [Test]
        public async Task CarryProperties_WhenTheCallerFoundMixedBytes_NeverOpensIt_AndSaysSo()
        {
            using NdfsDisk a = new NdfsDisk();
            byte[] mixed = WithParity(Plain);
            mixed[2] = 0x01;
            await a.Source.WriteAsync(a.Path("MIXED:DATA"), new MemoryStream(mixed));
            using LocalFolderFileSource folder = new LocalFolderFileSource(_folder, false);
            await folder.WriteAsync("/MIXED.DATA", new MemoryStream(mixed));

            FileCopyResult outward;
            using (new FileStream(Path.Combine(_folder, "MIXED.DATA"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                outward = await FileCopy.CarryPropertiesAsync(a.Source, a.Path("MIXED:DATA"), folder, "/MIXED.DATA",
                    new FileCopyOptions { StripTextParity = true, CallerParity = CallerTextParity.NotEvenThroughout });
            }

            Assert.That(outward.ParityStripped, Is.False);
            Assert.That(outward.ParityNote, Does.Contain("even parity"));
            Assert.That(File.ReadAllText(Path.Combine(_folder, "MIXED.DATA.xat")), Does.Not.Contain(NdfsPropertyBagKeys.Parity));
        }

        [Test]
        public async Task CopyIn_WithParityAskedFor_ButAByteWithBit7Set_FailsTheCopy()
        {
            using NdfsDisk b = new NdfsDisk();
            File.WriteAllBytes(Path.Combine(_folder, "BAD.SYMB"), new byte[] { 0x41, 0xC1 });
            File.WriteAllText(Path.Combine(_folder, "BAD.SYMB.xat"), "{ \"" + NdfsPropertyBagKeys.Parity + "\": true }");
            using LocalFolderFileSource folder = new LocalFolderFileSource(_folder, false);

            FileSourceException? error = Assert.ThrowsAsync<FileSourceException>(() => FileCopy.CopyWithPropertiesAsync(folder, "/BAD.SYMB", b.Source, b.Path("BAD:SYMB")));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.InvalidValue));
            Assert.That(error.Message, Does.Contain("bit 7"));
        }

        [Test]
        public async Task CopyIn_WithParityAskedFor_ButAByteWithBit7Set_WritesNothingToTheDisk()
        {
            // The check comes before the write: the disk gets no file at all.
            using NdfsDisk b = new NdfsDisk();
            File.WriteAllBytes(Path.Combine(_folder, "BAD.SYMB"), new byte[] { 0x41, 0xC1 });
            File.WriteAllText(Path.Combine(_folder, "BAD.SYMB.xat"), "{ \"" + NdfsPropertyBagKeys.Parity + "\": true }");
            using LocalFolderFileSource folder = new LocalFolderFileSource(_folder, false);

            Assert.ThrowsAsync<FileSourceException>(() => FileCopy.CopyWithPropertiesAsync(folder, "/BAD.SYMB", b.Source, b.Path("BAD:SYMB")));

            FileMetadata? onDisk = await b.Source.GetEntryAsync(b.Path("BAD:SYMB"));
            Assert.That(onDisk, Is.Null, "the refused file was never written to the disk image");
        }

        [Test]
        public async Task CheckBeforeWriting_ForACallerThatWritesItself_RefusesBit7_AndPassesPlainText()
        {
            // RetroCommander writes the content itself, then calls CarryPropertiesAsync; it checks first.
            using NdfsDisk b = new NdfsDisk();
            File.WriteAllBytes(Path.Combine(_folder, "BAD.SYMB"), new byte[] { 0x41, 0xC1 });
            File.WriteAllText(Path.Combine(_folder, "BAD.SYMB.xat"), "{ \"" + NdfsPropertyBagKeys.Parity + "\": true }");
            File.WriteAllBytes(Path.Combine(_folder, "GOOD.SYMB"), Plain);
            File.WriteAllText(Path.Combine(_folder, "GOOD.SYMB.xat"), "{ \"" + NdfsPropertyBagKeys.Parity + "\": true }");
            using LocalFolderFileSource folder = new LocalFolderFileSource(_folder, false);

            FileSourceException? error = Assert.ThrowsAsync<FileSourceException>(() => FileCopy.CheckParityCanBePutBackAsync(folder, "/BAD.SYMB", b.Source, b.Path("BAD:SYMB")));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.InvalidValue));
            Assert.That(await b.Source.GetEntryAsync(b.Path("BAD:SYMB")), Is.Null, "a check writes nothing");

            await FileCopy.CheckParityCanBePutBackAsync(folder, "/GOOD.SYMB", b.Source, b.Path("GOOD:SYMB"));
        }
    }
}
