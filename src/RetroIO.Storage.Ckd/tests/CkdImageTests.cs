//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.IO;
using NUnit.Framework;

namespace RetroIO.Storage.Ckd.Tests
{
    /// <summary>
    /// Plain and compressed CKD images the tests build themselves: create, write tracks, read them
    /// back, reopen, and the variants that must be refused.
    /// </summary>
    [TestFixture]
    public sealed class CkdImageTests
    {
        private string _folder = string.Empty;

        /// <summary>
        /// Makes an empty temp folder for this test.
        /// </summary>
        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(Path.GetTempPath(), "retroio-ckd-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
        }

        /// <summary>
        /// Removes the temp folder.
        /// </summary>
        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, recursive: true);
            }
        }

        /// <summary>
        /// A new image another program still has open (as a virus scanner does right after a file is
        /// written) is opened writable once that program lets go, within the wait.
        /// </summary>
        [Test]
        public void Open_WaitsForAnotherProgramToLetGoOfANewImage()
        {
            string path = Path.Combine(_folder, "held.3380");
            using (CkdImage.Create(path, CkdDeviceTable.FindByName("3380"), CkdImageFormat.Plain, 3, CkdCompression.None, "TEST"))
            {
            }

            FileStream holder = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using System.Threading.Timer release = new System.Threading.Timer(_ => holder.Dispose(), null, 300, System.Threading.Timeout.Infinite);
            long started = Environment.TickCount64;
            using CkdImage image = CkdImage.Open(path, writable: true);
            long took = Environment.TickCount64 - started;
            Assert.That(image.IsWritable, Is.True);
            Assert.That(took, Is.GreaterThanOrEqualTo(250), "the open waited for the other program, it did not get in past its handle");
            Assert.That(took, Is.LessThan(CkdImage.InUseWaitMilliseconds), "the open came as soon as the file was free");
        }

        /// <summary>
        /// An image held open for longer than the wait still fails with Windows' own file-in-use error.
        /// </summary>
        [Test]
        public void Open_GivesTheFileInUseErrorWhenTheImageStaysHeld()
        {
            string path = Path.Combine(_folder, "kept.3380");
            using (CkdImage.Create(path, CkdDeviceTable.FindByName("3380"), CkdImageFormat.Plain, 3, CkdCompression.None, "TEST"))
            {
            }

            using FileStream holder = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long started = Environment.TickCount64;
            IOException? error = Assert.Throws<IOException>(() => CkdImage.Open(path, writable: true));
            long took = Environment.TickCount64 - started;
            Assert.That(error!.HResult & 0xFFFF, Is.EqualTo(32), error.Message);
            Assert.That(took, Is.GreaterThanOrEqualTo(CkdImage.InUseWaitMilliseconds - 50));
        }

        /// <summary>
        /// Image track slot sizes: the 3390, 3380 and 3350 values are the ones the real TK5 volume headers carry.
        /// </summary>
        [Test]
        public void ImageTrackSize_MatchesRealVolumeHeaders()
        {
            Assert.That(CkdDeviceTable.FindByName("3390").ImageTrackSize, Is.EqualTo(0xDE00));
            Assert.That(CkdDeviceTable.FindByName("3380").ImageTrackSize, Is.EqualTo(0xBA00));
            Assert.That(CkdDeviceTable.FindByName("3350").ImageTrackSize, Is.EqualTo(0x4C00));
        }

        /// <summary>
        /// Lookups by name, type and header byte; unknown names are refused.
        /// </summary>
        [Test]
        public void DeviceTable_Lookups()
        {
            Assert.That(CkdDeviceTable.FindByName("3390").Name, Is.EqualTo("3390-1"));
            Assert.That(CkdDeviceTable.FindByName("3390-3").Cylinders, Is.EqualTo(3339));
            Assert.That(CkdDeviceTable.FindByType(0x3350).Heads, Is.EqualTo(30));
            Assert.That(CkdDeviceTable.FindByTypeLowByte(0x80).DeviceType, Is.EqualTo((ushort)0x3380));
            Assert.Throws<NotSupportedException>(() => CkdDeviceTable.FindByName("9345"));
            Assert.Throws<NotSupportedException>(() => CkdDeviceTable.FindByType(0x2305));
        }

        /// <summary>
        /// A new plain image reads back null tracks: R0 with 8 zero bytes and an end-of-file R1.
        /// </summary>
        [Test]
        public void Plain_Create_ReadsNullTracks()
        {
            string path = Path.Combine(_folder, "a.3330");
            using (CkdImage image = CkdImage.Create(path, CkdDeviceTable.FindByName("3330"), CkdImageFormat.Plain, cylinders: 2, serial: "123456789012"))
            {
                Assert.That(image.Cylinders, Is.EqualTo(2));
                Assert.That(image.TrackCount, Is.EqualTo(38));
            }
            Assert.That(new FileInfo(path).Length, Is.EqualTo(512 + 38 * CkdDeviceTable.FindByName("3330").ImageTrackSize));
            using (CkdImage image = CkdImage.Open(path))
            {
                Assert.That(image.Format, Is.EqualTo(CkdImageFormat.Plain));
                Assert.That(image.Serial, Is.EqualTo("123456789012"));
                byte[] track = image.ReadTrack(1, 18);
                Assert.That(CkdTrack.CountRecords(track), Is.EqualTo(2));
                Assert.That(CkdTrack.TryGetRecordAt(track, 1, out CkdRecord eof), Is.True);
                Assert.That(eof.Count, Is.EqualTo(new CkdRecordCount(1, 18, 1, 0, 0)));
            }
        }

        /// <summary>
        /// A plain image keeps a written track after closing and reopening; record helpers find it by CCHHR.
        /// </summary>
        [Test]
        public void Plain_WriteTrack_ReadsBackAfterReopen()
        {
            string path = Path.Combine(_folder, "b.3350");
            byte[] written = BuildTrack(1, 7, 3, 4000);
            using (CkdImage image = CkdImage.Create(path, CkdDeviceTable.FindByName("3350"), CkdImageFormat.Plain, cylinders: 3))
            {
                image.WriteTrack(1, 7, written);
            }
            using (CkdImage image = CkdImage.Open(path))
            {
                Assert.That(image.ReadTrack(1, 7), Is.EqualTo(written));
                Assert.That(image.TryReadRecord(1, 7, 2, out CkdRecordCount count, out byte[] key, out byte[] data), Is.True);
                Assert.That(count.KeyLength, Is.EqualTo(4));
                Assert.That(key, Is.EqualTo(new byte[] { 2, 2, 2, 2 }));
                Assert.That(data.Length, Is.EqualTo(4000 / 3), "BuildTrack splits the size over the records");
                Assert.That(data[0], Is.EqualTo((byte)(2 * 7)));
                Assert.That(image.TryReadRecord(1, 7, 9, out _, out _, out _), Is.False);
                // A neighbour track is untouched.
                Assert.That(CkdTrack.CountRecords(image.ReadTrack(1, 8)), Is.EqualTo(2));
            }
        }

        /// <summary>
        /// A compressed image stores a big track zlib-compressed (header byte 0 = 1 in the file) and
        /// reads it back byte for byte after reopening.
        /// </summary>
        [Test]
        public void Compressed_WriteTrack_StoredCompressed_ReadsBack()
        {
            string path = Path.Combine(_folder, "c.3390");
            byte[] written = BuildTrack(0, 1, 5, 8000);
            using (CkdImage image = CkdImage.Create(path, CkdDeviceTable.FindByName("3390"), CkdImageFormat.Compressed, cylinders: 20))
            {
                image.WriteTrack(0, 1, written);
            }
            using (CkdImage image = CkdImage.Open(path))
            {
                Assert.That(image.Format, Is.EqualTo(CkdImageFormat.Compressed));
                Assert.That(image.ReadTrack(0, 1), Is.EqualTo(written));
                Assert.That(CkdTrack.CountRecords(image.ReadTrack(0, 0)), Is.EqualTo(2), "unwritten track is a null track");
            }
            (uint offset, ushort length, _) = ReadL2Entry(path, 1);
            Assert.That(length, Is.LessThan(written.Length), "stored smaller than the track");
            byte[] file = File.ReadAllBytes(path);
            Assert.That(file[offset], Is.EqualTo(1), "compression byte says zlib");
            AssertSpaceAddsUp(path);
        }

        /// <summary>
        /// With compression off, a compressed image stores the track as it is.
        /// </summary>
        [Test]
        public void Compressed_NoCompression_StoresTrackAsIs()
        {
            string path = Path.Combine(_folder, "d.3380");
            byte[] written = BuildTrack(2, 3, 2, 3000);
            using (CkdImage image = CkdImage.Create(path, CkdDeviceTable.FindByName("3380"), CkdImageFormat.Compressed, cylinders: 4, compression: CkdCompression.None))
            {
                image.WriteTrack(2, 3, written);
            }
            (uint offset, ushort length, _) = ReadL2Entry(path, 2 * 15 + 3);
            Assert.That(length, Is.EqualTo(written.Length));
            byte[] file = File.ReadAllBytes(path);
            Assert.That(file.AsSpan((int)offset, length).ToArray(), Is.EqualTo(written));
            using CkdImage again = CkdImage.Open(path);
            Assert.That(again.ReadTrack(2, 3), Is.EqualTo(written));
        }

        /// <summary>
        /// Rewriting tracks with bigger and smaller images moves them, keeps a free-space list that
        /// adds up (used + free = file size), and every track still reads back right after reopening.
        /// </summary>
        [Test]
        public void Compressed_RewriteMany_SpaceAddsUp_AllTracksReadBack()
        {
            string path = Path.Combine(_folder, "e.3390");
            byte[][] expected = new byte[30][];
            using (CkdImage image = CkdImage.Create(path, CkdDeviceTable.FindByName("3390"), CkdImageFormat.Compressed, cylinders: 2, compression: CkdCompression.None))
            {
                for (int round = 0; round < 4; round++)
                {
                    for (int t = 0; t < 30; t++)
                    {
                        int cyl = t / 15;
                        int head = t % 15;
                        int records = 1 + ((t + round * 7) % 6);
                        int size = 200 + ((t * 977 + round * 3001) % 6000);
                        expected[t] = BuildTrack(cyl, head, records, size);
                        image.WriteTrack(cyl, head, expected[t]);
                    }
                }
            }
            AssertSpaceAddsUp(path);
            using (CkdImage image = CkdImage.Open(path, writable: true))
            {
                // Reopen for writing (reads the free list back) and change a few more.
                for (int t = 0; t < 30; t += 4)
                {
                    expected[t] = BuildTrack(t / 15, t % 15, 7, 9000);
                    image.WriteTrack(t / 15, t % 15, expected[t]);
                }
            }
            AssertSpaceAddsUp(path);
            using (CkdImage image = CkdImage.Open(path))
            {
                for (int t = 0; t < 30; t++)
                {
                    Assert.That(image.ReadTrack(t / 15, t % 15), Is.EqualTo(expected[t]), "track " + t);
                }
            }
        }

        /// <summary>
        /// A program killed while it had the image open: the tables are new, the header and the
        /// free-space list are those of the last proper close. Every track written reads back, and
        /// writing more afterwards destroys none of them.
        /// </summary>
        [Test]
        public void Compressed_KilledBeforeClose_LosesNoTrack()
        {
            string path = Path.Combine(_folder, "k.3390");
            byte[][] expected = new byte[30][];
            using (CkdImage image = CkdImage.Create(path, CkdDeviceTable.FindByName("3390"), CkdImageFormat.Compressed, cylinders: 2, compression: CkdCompression.None))
            {
                for (int t = 0; t < 30; t++)
                {
                    expected[t] = BuildTrack(t / 15, t % 15, 2, 3000);
                    image.WriteTrack(t / 15, t % 15, expected[t]);
                }

                // Moves out of the middle: leaves free areas, which the list names.
                for (int t = 3; t < 30; t += 9)
                {
                    expected[t] = BuildTrack(t / 15, t % 15, 3, 6000);
                    image.WriteTrack(t / 15, t % 15, expected[t]);
                }
            }
            byte[] headers = File.ReadAllBytes(path).AsSpan(0, 1024).ToArray();
            using (CkdImage image = CkdImage.Open(path, writable: true))
            {
                // Fills free areas (the chain is overwritten) and grows the file.
                for (int t = 0; t < 30; t += 4)
                {
                    expected[t] = BuildTrack(t / 15, t % 15, 5 + t % 3, 7000);
                    image.WriteTrack(t / 15, t % 15, expected[t]);
                }
            }

            // What the kill leaves: the headers of the last close.
            using (FileStream file = new FileStream(path, FileMode.Open, FileAccess.Write))
            {
                file.Write(headers);
            }
            using (CkdImage image = CkdImage.Open(path, writable: true))
            {
                for (int t = 1; t < 30; t += 5)
                {
                    expected[t] = BuildTrack(t / 15, t % 15, 4, 8000);
                    image.WriteTrack(t / 15, t % 15, expected[t]);
                }
            }
            AssertSpaceAddsUp(path);
            using (CkdImage image = CkdImage.Open(path))
            {
                for (int t = 0; t < 30; t++)
                {
                    Assert.That(image.ReadTrack(t / 15, t % 15), Is.EqualTo(expected[t]), "track " + t);
                }
            }
        }

        /// <summary>
        /// Two neighbouring track areas that both move out become ONE free area, not two
        /// (free-space areas that touch are joined).
        /// </summary>
        [Test]
        public void Compressed_NeighbouringFreedAreas_AreJoined()
        {
            string path = Path.Combine(_folder, "m.3390");
            byte[] a = BuildTrack(0, 0, 2, 3000);
            byte[] b = BuildTrack(0, 1, 2, 3000);
            using (CkdImage image = CkdImage.Create(path, CkdDeviceTable.FindByName("3390"), CkdImageFormat.Compressed, cylinders: 1, compression: CkdCompression.None))
            {
                image.WriteTrack(0, 0, a);
                image.WriteTrack(0, 1, b);
                image.WriteTrack(0, 0, BuildTrack(0, 0, 3, 6000));
                image.WriteTrack(0, 1, BuildTrack(0, 1, 3, 6000));
            }
            byte[] file = File.ReadAllBytes(path);
            int freeNum = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(512 + 32));
            uint freeOff = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(512 + 20));
            Assert.That(freeNum, Is.EqualTo(1));
            Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan((int)freeOff + 4)), Is.EqualTo((uint)(a.Length + b.Length)));
            AssertSpaceAddsUp(path);
        }

        /// <summary>
        /// The header's null track formats 1 (HA R0) and 2 (twelve 4096-byte records) are built for unwritten tracks.
        /// </summary>
        [Test]
        public void Compressed_NullTrackFormats_FromHeader()
        {
            string path = Path.Combine(_folder, "f.3390");
            using (CkdImage.Create(path, CkdDeviceTable.FindByName("3390"), CkdImageFormat.Compressed, cylinders: 1))
            {
            }
            PatchByte(path, 512 + 44, 1);
            using (CkdImage image = CkdImage.Open(path))
            {
                Assert.That(CkdTrack.CountRecords(image.ReadTrack(0, 4)), Is.EqualTo(1));
            }
            PatchByte(path, 512 + 44, 2);
            using (CkdImage image = CkdImage.Open(path))
            {
                byte[] t = image.ReadTrack(0, 4);
                Assert.That(CkdTrack.CountRecords(t), Is.EqualTo(13));
                Assert.That(CkdTrack.TryFindRecord(t, 12, out CkdRecord r12), Is.True);
                Assert.That(r12.Count.DataLength, Is.EqualTo(4096));
            }
        }

        /// <summary>
        /// Variants the package does not handle are refused with NotSupportedException, not read as something else.
        /// </summary>
        [TestCase("CKD_C064")]
        [TestCase("CKD_P064")]
        [TestCase("CKD_S370")]
        [TestCase("FBA_C370")]
        public void Open_UnsupportedId_Throws(string id)
        {
            string path = Path.Combine(_folder, "g.3390");
            using (CkdImage.Create(path, CkdDeviceTable.FindByName("3390"), CkdImageFormat.Compressed, cylinders: 1))
            {
            }
            byte[] file = File.ReadAllBytes(path);
            System.Text.Encoding.ASCII.GetBytes(id, file.AsSpan(0, 8));
            File.WriteAllBytes(path, file);
            Assert.Throws<NotSupportedException>(() => CkdImage.Open(path).Dispose());
        }

        /// <summary>
        /// A big-endian compressed image and a split (multi-file) image are refused.
        /// </summary>
        [Test]
        public void Open_BigEndianOrSplit_Throws()
        {
            string path = Path.Combine(_folder, "h.3390");
            using (CkdImage.Create(path, CkdDeviceTable.FindByName("3390"), CkdImageFormat.Compressed, cylinders: 1))
            {
            }
            PatchByte(path, 512 + 3, 0x02);
            Assert.Throws<NotSupportedException>(() => CkdImage.Open(path).Dispose());
            PatchByte(path, 512 + 3, 0x00);
            PatchByte(path, 17, 1);
            Assert.Throws<NotSupportedException>(() => CkdImage.Open(path).Dispose());
        }

        /// <summary>
        /// A header whose heads or track size do not match the device table is refused.
        /// </summary>
        [Test]
        public void Open_GeometryMismatch_Throws()
        {
            string path = Path.Combine(_folder, "i.3390");
            using (CkdImage.Create(path, CkdDeviceTable.FindByName("3390"), CkdImageFormat.Compressed, cylinders: 1))
            {
            }
            PatchByte(path, 8, 14);
            Assert.Throws<NotSupportedException>(() => CkdImage.Open(path).Dispose());
        }

        /// <summary>
        /// A track whose header byte says bzip2 but whose body is not bzip2 data is reported as
        /// damaged, not returned as garbage. Writing bzip2 tracks is still refused.
        /// </summary>
        [Test]
        public void Read_Bzip2TrackWithBadBody_Throws()
        {
            string path = Path.Combine(_folder, "j.3390");
            using (CkdImage image = CkdImage.Create(path, CkdDeviceTable.FindByName("3390"), CkdImageFormat.Compressed, cylinders: 1, compression: CkdCompression.None))
            {
                image.WriteTrack(0, 2, BuildTrack(0, 2, 1, 100));
            }
            (uint offset, _, _) = ReadL2Entry(path, 2);
            PatchByte(path, offset, 2);
            using CkdImage again = CkdImage.Open(path);
            Assert.Throws<InvalidDataException>(() => again.ReadTrack(0, 2));
            Assert.Throws<NotSupportedException>(() => again.WriteCompression = CkdCompression.Bzip2);
        }

        /// <summary>
        /// Round trip through a bzip2 track: a track written as it is, then replaced in place by the
        /// same track body packed by the bzip2 tool (header byte 0 = 2, as the image tools store
        /// it), reads back byte for byte after reopening.
        /// </summary>
        [Test]
        public void Read_Bzip2Track_ReadsBack()
        {
            string path = Path.Combine(_folder, "bz.3390");
            byte[] written = WriteThenPackAsBzip2(path, out _);
            using CkdImage again = CkdImage.Open(path);
            Assert.That(again.ReadTrack(0, 1), Is.EqualTo(written));
            Assert.That(again.TryReadRecord(0, 1, 3, out CkdRecordCount count, out byte[] key, out _), Is.True);
            Assert.That(count.DataLength, Is.EqualTo((ushort)1600));
            Assert.That(key, Is.EqualTo(new byte[] { 3, 3, 3, 3 }));
        }

        /// <summary>
        /// A bzip2 track with one bit of its stored block CRC changed is a damaged track.
        /// </summary>
        [Test]
        public void Read_Bzip2TrackWithWrongCrc_Throws()
        {
            string path = Path.Combine(_folder, "bzcrc.3390");
            WriteThenPackAsBzip2(path, out uint offset);
            // Track header 5 bytes, then "BZh9" (4), block marker (6), block CRC (4).
            PatchByte(path, offset + 5 + 4 + 6, (byte)(File.ReadAllBytes(path)[offset + 15] ^ 0x01));
            using CkdImage again = CkdImage.Open(path);
            InvalidDataException e = Assert.Throws<InvalidDataException>(() => again.ReadTrack(0, 1));
            Assert.That(e!.Message, Does.Contain("CRC"));
        }

        /// <summary>
        /// Writes track (0, 1) uncompressed, then overwrites its stored bytes with header byte 2
        /// and TestData\track-c0-h1.body.bz2 (the body of that same track, packed by the bzip2
        /// tool) and points the L2 entry's length at the new, shorter content.
        /// </summary>
        private static byte[] WriteThenPackAsBzip2(string path, out uint offset)
        {
            byte[] written = BuildTrack(0, 1, 5, 8000);
            byte[] packed = File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory, "TestData", "track-c0-h1.body.bz2"));
            using (CkdImage image = CkdImage.Create(path, CkdDeviceTable.FindByName("3390"), CkdImageFormat.Compressed, cylinders: 1, compression: CkdCompression.None))
            {
                image.WriteTrack(0, 1, written);
            }
            (offset, ushort length, _) = ReadL2Entry(path, 1);
            Assert.That(length, Is.EqualTo(written.Length), "stored as it is first");
            byte[] file = File.ReadAllBytes(path);
            file[offset] = (byte)CkdCompression.Bzip2;
            packed.CopyTo(file, offset + 5);
            uint l2 = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(1024));
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan((int)l2 + 8 + 4), (ushort)(5 + packed.Length));
            File.WriteAllBytes(path, file);
            return written;
        }

        /// <summary>
        /// A stored track that says it is another cylinder is reported as damaged.
        /// </summary>
        [Test]
        public void Read_TrackForWrongAddress_Throws()
        {
            string path = Path.Combine(_folder, "k.3390");
            using (CkdImage image = CkdImage.Create(path, CkdDeviceTable.FindByName("3390"), CkdImageFormat.Compressed, cylinders: 1, compression: CkdCompression.None))
            {
                image.WriteTrack(0, 2, BuildTrack(0, 2, 1, 100));
            }
            (uint offset, _, _) = ReadL2Entry(path, 2);
            PatchByte(path, offset + 4, 3); // head 2 -> 3
            using CkdImage again = CkdImage.Open(path);
            Assert.Throws<InvalidDataException>(() => again.ReadTrack(0, 2));
        }

        /// <summary>
        /// Writes are refused on a read-only image and for a malformed track.
        /// </summary>
        [Test]
        public void Write_ReadOnlyOrMalformed_Throws()
        {
            string path = Path.Combine(_folder, "l.3350");
            using (CkdImage image = CkdImage.Create(path, CkdDeviceTable.FindByName("3350"), CkdImageFormat.Plain, cylinders: 1))
            {
                byte[] noEnd = BuildTrack(0, 0, 1, 10);
                Assert.Throws<InvalidDataException>(() => image.WriteTrack(0, 0, noEnd.AsSpan(0, noEnd.Length - 8)));
                Assert.Throws<InvalidDataException>(() => image.WriteTrack(0, 1, BuildTrack(0, 0, 1, 10)));
                Assert.Throws<ArgumentOutOfRangeException>(() => image.WriteTrack(0, 30, BuildTrack(0, 30, 1, 10)));
            }
            using CkdImage ro = CkdImage.Open(path);
            Assert.Throws<InvalidOperationException>(() => ro.WriteTrack(0, 0, BuildTrack(0, 0, 1, 10)));
        }

        /// <summary>
        /// The track builder refuses a record that would not fit the track slot.
        /// </summary>
        [Test]
        public void TrackBuilder_Overflow_Throws()
        {
            CkdTrackBuilder b = new CkdTrackBuilder(0, 0, CkdDeviceTable.FindByName("2311").ImageTrackSize);
            b.AddRecord0();
            Assert.Throws<InvalidOperationException>(() => b.AddRecord(1, ReadOnlySpan<byte>.Empty, new byte[5000]));
        }

        /// <summary>
        /// Builds a track with R0 and <paramref name="records"/> keyed records of <paramref name="size"/> data bytes.
        /// </summary>
        internal static byte[] BuildTrack(int cylinder, int head, int records, int size)
        {
            CkdTrackBuilder b = new CkdTrackBuilder(cylinder, head, CkdDeviceTable.FindByName("3390").ImageTrackSize);
            b.AddRecord0();
            int perRecord = Math.Max(1, size / records);
            for (int r = 1; r <= records; r++)
            {
                byte[] key = { (byte)r, (byte)r, (byte)r, (byte)r };
                byte[] data = new byte[perRecord];
                for (int i = 0; i < data.Length; i++)
                {
                    // Partly repeating so zlib has something to save.
                    data[i] = (byte)((r * head) + (i % 13 == 0 ? i : 0));
                }
                b.AddRecord((byte)r, key, data);
            }
            return b.Finish().ToArray();
        }

        private static (uint Offset, ushort Length, ushort Size) ReadL2Entry(string path, int track)
        {
            byte[] file = File.ReadAllBytes(path);
            uint l2 = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(1024 + (track >> 8) * 4));
            int e = (int)l2 + (track & 0xFF) * 8;
            return (BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(e)),
                    BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(e + 4)),
                    BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(e + 6)));
        }

        private static void PatchByte(string path, long offset, byte value)
        {
            using FileStream f = new FileStream(path, FileMode.Open, FileAccess.ReadWrite);
            f.Position = offset;
            f.WriteByte(value);
        }

        /// <summary>
        /// Checks the compressed header bookkeeping: file size field = real length = bytes in use +
        /// total free, and the free chain in the file adds up to the free total minus the space
        /// inside used areas.
        /// </summary>
        internal static void AssertSpaceAddsUp(string path)
        {
            byte[] file = File.ReadAllBytes(path);
            Span<byte> ch = file.AsSpan(512);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(ch.Slice(12));
            uint used = BinaryPrimitives.ReadUInt32LittleEndian(ch.Slice(16));
            uint freeOff = BinaryPrimitives.ReadUInt32LittleEndian(ch.Slice(20));
            uint freeTotal = BinaryPrimitives.ReadUInt32LittleEndian(ch.Slice(24));
            int freeNum = BinaryPrimitives.ReadInt32LittleEndian(ch.Slice(32));
            uint imbed = BinaryPrimitives.ReadUInt32LittleEndian(ch.Slice(36));
            Assert.That(size, Is.EqualTo((uint)file.Length), "size field = file length");
            Assert.That(used + freeTotal, Is.EqualTo(size), "used + free = size");
            uint chain = 0;
            uint at = freeOff;
            for (int i = 0; i < freeNum; i++)
            {
                uint next = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan((int)at));
                chain += BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan((int)at + 4));
                at = next;
            }
            Assert.That(at, Is.EqualTo(0u), "chain ends");
            Assert.That(chain, Is.EqualTo(freeTotal - imbed), "chain = free total - space inside used areas");
        }
    }
}
