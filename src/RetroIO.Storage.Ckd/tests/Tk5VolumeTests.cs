//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;

namespace RetroIO.Storage.Ckd.Tests
{
    /// <summary>
    /// Reads the real MVS 3.8J Turnkey 5 (TK5) volumes: every track of every volume, the volume
    /// label and the VTOC. Needs the TK5 download (see <see cref="Tk5Folder"/>); each test copies
    /// the volume it uses to a temp folder first, so the download is never opened for writing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Volume label: cylinder 0 head 0 record 3, key "VOL1" (EBCDIC), 80 data bytes: 0..3 "VOL1",
    /// 4..9 volume serial, 11..15 CCHHR of the first VTOC record, 41..50 owner. Checked against IBM
    /// ST68-0606-0 "OS/VS2 System Data Areas (VS2 Release 1)", Sep 1972, Volume Label (VOLLAB), page 259:
    /// VOLSERNO offset 4 length 6, VOLVTOC offset 11 length 5 (CCHHR of the VTOC DSCB), VOLOWNER offset
    /// 41 length 10; on DASD it is record 3 with a 4-byte key 'VOL1' and 80 data bytes.
    /// </para>
    /// <para>
    /// VTOC: records with a 44-byte key and 96 data bytes (DSCBs). Data byte 0 is the format id
    /// (0xF1 = format 1, one per data set; 0xF4 = format 4, the VTOC's own description). In the
    /// format 4 DSCB the VTOC extent sits at data bytes 61..70 (type, sequence, lower CCHH, upper
    /// CCHH). Checked against IBM data areas manuals (offsets there count the 44-byte key, so data
    /// byte n = manual offset n+44):
    /// ST68-0606-0 "OS/VS2 System Data Areas (VS2 Release 1)", Sep 1972 (bitsavers pdf/ibm/370/OS_VS2):
    /// page 111 DS1DSNAM offset 0 length 44 (the key), DS1FMTID offset 44 = X'F1'; pages 113-114 DS1EXT1
    /// offset 105 length 10 = byte 1 extent type, byte 2 sequence, bytes 3-6 lower CCHH, bytes 7-10
    /// upper CCHH, "also used in format 3 and 4 DSCBs"; page 124 DS4IDFMT offset 44; page 125 DS4VTOCE
    /// offset 105 (X'69') length 10, same layout as DS1EXT1. So the VTOC extent is data bytes 61..70,
    /// lower CCHH 63..66, upper CCHH 67..70, as used below.
    /// The format 4 id value: that VS2 manual prints "HEXADECIMAL 04" for DS4IDFMT (page 124, which is
    /// the key fill value; it looks like a misprint), while SY28-0605-5 "OS/VS1 System Data Areas"
    /// Release 6, Sep 1976 (bitsavers pdf/ibm/370/OS_VS1), Format 4 DSCB page 15-1, gives DS4IDFMT =
    /// X'F4' and DS4VTOCE at 105 (X'69'). The test uses X'F4', which the real TK5 volume holds.
    /// The format ids F1..F7 used to skip empty (format 0) DSCBs are not each checked here.
    /// </para>
    /// </remarks>
    [TestFixture]
    [Explicit("Needs the TK5 download (about 470 MB) and reads every track of every volume.")]
    [Category("RealImage")]
    public sealed class Tk5VolumeTests
    {
        private string _temp = string.Empty;

        /// <summary>
        /// Where the TK5 volumes are: %USERPROFILE%\OneDrive\Documents\RetroCore\Machines\S370\
        /// Downloads\prince-webdesign.nl\mvs-tk5\dasd (mvs-tk5.zip from
        /// https://www.prince-webdesign.nl/images/downloads/mvs-tk5.zip, the dasd folder unzipped
        /// beside it; SOURCE.txt there records the download).
        /// </summary>
        private static string Tk5Folder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "OneDrive", "Documents", "RetroCore", "Machines", "S370", "Downloads", "prince-webdesign.nl", "mvs-tk5", "dasd");

        /// <summary>
        /// Makes a temp folder.
        /// </summary>
        [SetUp]
        public void SetUp()
        {
            _temp = Path.Combine(Path.GetTempPath(), "retroio-ckd-tk5", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_temp);
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        /// <summary>
        /// Removes the temp folder and the copies in it.
        /// </summary>
        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_temp))
            {
                Directory.Delete(_temp, recursive: true);
            }
        }

        /// <summary>
        /// Every TK5 volume opens, every track decodes (zlib or null) with the right CCHH, and the
        /// volume label's serial is the file name (tk5res.390 -> TK5RES).
        /// </summary>
        [TestCase("tk5res.390", "TK5RES", 0x3390)]
        [TestCase("tk5cat.391", "TK5CAT", 0x3390)]
        [TestCase("tk5dlb.392", "TK5DLB", 0x3390)]
        [TestCase("tk5001.298", "TK5001", 0x3390)]
        [TestCase("tk5002.299", "TK5002", 0x3390)]
        [TestCase("int001.380", "INT001", 0x3380)]
        [TestCase("page00.248", "PAGE00", 0x3350)]
        [TestCase("spool0.249", "SPOOL0", 0x3350)]
        [TestCase("tso001.190", "TSO001", 0x3390)]
        [TestCase("work01.290", "WORK01", 0x3390)]
        public void Volume_AllTracksRead_LabelMatches(string file, string volser, int deviceType)
        {
            string path = CopyToTemp(file);
            using CkdImage image = CkdImage.Open(path);
            Assert.That(image.Format, Is.EqualTo(CkdImageFormat.Compressed));
            Assert.That(image.DeviceType, Is.EqualTo((ushort)deviceType));
            byte[] buffer = new byte[image.TrackSize];
            long records = 0;
            for (int c = 0; c < image.Cylinders; c++)
            {
                for (int h = 0; h < image.Heads; h++)
                {
                    int length = image.ReadTrack(c, h, buffer);
                    records += CkdTrack.CountRecords(buffer.AsSpan(0, length));
                }
            }
            Assert.That(image.TryReadRecord(0, 0, 3, out CkdRecordCount count, out byte[] key, out byte[] data), Is.True, "VOL1 record");
            Assert.That(Ebcdic(key), Is.EqualTo("VOL1"));
            Assert.That(Ebcdic(data.AsSpan(0, 4)), Is.EqualTo("VOL1"));
            Assert.That(Ebcdic(data.AsSpan(4, 6)), Is.EqualTo(volser));
            TestContext.Out.WriteLine(file + ": " + image.Device.Name + " " + image.Cylinders + " cyl x " + image.Heads
                + " heads, " + image.TrackCount + " tracks, " + records + " records, label count " + count + ", serial " + Ebcdic(data.AsSpan(4, 6)));
        }

        /// <summary>
        /// TK5RES: the label points at the VTOC, the first VTOC record is the format 4 DSCB, and the
        /// VTOC holds format 1 DSCBs (data sets) whose names include SYS1.LINKLIB.
        /// </summary>
        [Test]
        public void Tk5Res_Vtoc_ListsDataSets()
        {
            string path = CopyToTemp("tk5res.390");
            using CkdImage image = CkdImage.Open(path);
            Assert.That(image.TryReadRecord(0, 0, 3, out _, out _, out byte[] label), Is.True);
            int vtocCyl = (label[11] << 8) | label[12];
            int vtocHead = (label[13] << 8) | label[14];
            byte vtocRec = label[15];
            Assert.That(image.TryReadRecord(vtocCyl, vtocHead, vtocRec, out CkdRecordCount f4Count, out byte[] f4Key, out byte[] f4), Is.True, "first VTOC record");
            Assert.That(f4Count.KeyLength, Is.EqualTo(44));
            Assert.That(f4[0], Is.EqualTo(0xF4), "format 4 DSCB");
            int lowCyl = (f4[63] << 8) | f4[64];
            int lowHead = (f4[65] << 8) | f4[66];
            int highCyl = (f4[67] << 8) | f4[68];
            int highHead = (f4[69] << 8) | f4[70];
            Assert.That(lowCyl, Is.EqualTo(vtocCyl));
            Assert.That(lowHead, Is.EqualTo(vtocHead));

            int dscbs = 0;
            int format1 = 0;
            bool linklib = false;
            StringBuilder names = new StringBuilder();
            byte[] buffer = new byte[image.TrackSize];
            int first = lowCyl * image.Heads + lowHead;
            int last = highCyl * image.Heads + highHead;
            for (int t = first; t <= last; t++)
            {
                int length = image.ReadTrack(t / image.Heads, t % image.Heads, buffer);
                ReadOnlySpan<byte> track = buffer.AsSpan(0, length);
                for (int i = 1; CkdTrack.TryGetRecordAt(track, i, out CkdRecord r); i++)
                {
                    if (r.Count.KeyLength != 44 || r.Count.DataLength != 96)
                    {
                        continue;
                    }
                    byte id = r.Data(track)[0];
                    if (id < 0xF1 || id > 0xF7)
                    {
                        continue; // format 0: empty
                    }
                    dscbs++;
                    if (id == 0xF1)
                    {
                        format1++;
                        string name = Ebcdic(r.Key(track)).TrimEnd();
                        if (name == "SYS1.LINKLIB")
                        {
                            linklib = true;
                        }
                        if (format1 <= 10)
                        {
                            names.Append(name).Append(' ');
                        }
                    }
                }
            }
            TestContext.Out.WriteLine("TK5RES VTOC at CCHHR " + vtocCyl + "/" + vtocHead + "/" + vtocRec + ", extent " + lowCyl + "/" + lowHead
                + " to " + highCyl + "/" + highHead + ": " + dscbs + " DSCBs in use, " + format1 + " data sets. First: " + names);
            Assert.That(format1, Is.GreaterThan(0));
            Assert.That(linklib, Is.True, "SYS1.LINKLIB is on the IPL volume");
        }

        /// <summary>
        /// Write on a COPY of PAGE00 (a volume with a free-space list): rewrite one track with a
        /// changed record, close, reopen; that track reads back changed and every other track
        /// reads back exactly as before.
        /// </summary>
        [Test]
        public void Page00Copy_WriteOneTrack_OthersUnchanged()
        {
            string path = CopyToTemp("page00.248");
            string original = Path.Combine(Tk5Folder, "page00.248");
            byte[] before = Sha256(original);
            byte[][] hashes;
            byte[] changed;
            using (CkdImage image = CkdImage.Open(path, writable: true))
            {
                hashes = HashAllTracks(image);
                byte[] track = image.ReadTrack(0, 0);
                Assert.That(CkdTrack.TryFindRecord(track, 3, out CkdRecord vol1), Is.True);
                // Change the volume label's owner field (data bytes 41..50) only.
                byte[] owner = Encoding.GetEncoding(37).GetBytes("RETROIO   ");
                owner.CopyTo(track.AsSpan(vol1.DataOffset + 41));
                changed = track;
                image.WriteTrack(0, 0, track);
            }
            CkdImageTests.AssertSpaceAddsUp(path);
            using (CkdImage image = CkdImage.Open(path))
            {
                Assert.That(image.ReadTrack(0, 0), Is.EqualTo(changed));
                byte[][] after = HashAllTracks(image);
                for (int t = 1; t < after.Length; t++)
                {
                    Assert.That(after[t], Is.EqualTo(hashes[t]), "track " + t);
                }
            }
            Assert.That(Sha256(original), Is.EqualTo(before), "the download is untouched");
        }

        private static byte[][] HashAllTracks(CkdImage image)
        {
            byte[][] hashes = new byte[image.TrackCount][];
            byte[] buffer = new byte[image.TrackSize];
            for (int t = 0; t < image.TrackCount; t++)
            {
                int length = image.ReadTrack(t / image.Heads, t % image.Heads, buffer);
                hashes[t] = SHA256.HashData(buffer.AsSpan(0, length));
            }
            return hashes;
        }

        private static byte[] Sha256(string path)
        {
            using FileStream f = File.OpenRead(path);
            return SHA256.HashData(f);
        }

        private string CopyToTemp(string file)
        {
            string source = Path.Combine(Tk5Folder, file);
            if (!File.Exists(source))
            {
                Assert.Fail("TK5 volume not found: " + source + ". Download https://www.prince-webdesign.nl/images/downloads/mvs-tk5.zip "
                    + "and unzip its mvs-tk5/dasd folder into " + Path.GetDirectoryName(Path.GetDirectoryName(source)) + ".");
            }
            string target = Path.Combine(_temp, file);
            File.Copy(source, target);
            return target;
        }

        private static string Ebcdic(ReadOnlySpan<byte> bytes)
        {
            return Encoding.GetEncoding(37).GetString(bytes);
        }
    }
}
