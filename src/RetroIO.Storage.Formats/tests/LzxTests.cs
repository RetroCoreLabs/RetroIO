//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Drivers;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Reading .lzx archives.
    /// </summary>
    [TestFixture]
    [Category("Amiga")]
    public sealed class LzxTests
    {
        private static readonly byte[] Start = { (byte)'L', (byte)'Z', (byte)'X', 0, 12, 0, 10, 4, 0, 0 };

        [Test]
        public void Archive_IsRecognised_ByItsHeader()
        {
            LzxDriverProvider provider = new LzxDriverProvider();
            byte[] file = Archive(Entry("a", "text"));
            Assert.That(Confidence(provider, file), Is.GreaterThan(0.9f));
            file[12] ^= 1;
            Assert.That(Confidence(provider, file), Is.Zero, "the sum of the header is wrong");
            Assert.That(Confidence(provider, Start), Is.Zero);
            Assert.That(Confidence(provider, new byte[1000]), Is.Zero);
        }

        [Test]
        public void Files_AndFolders_AreRead()
        {
            using LzxDriver driver = Mount(Archive(
                Entry("Game/Game.slave", "slave"),
                Entry("Game/data/disk.1", "data"),
                Entry("Game/empty/", string.Empty),
                Entry("Game/nothing", string.Empty),
                Entry("Game.info", "icon")));
            Assert.That(Names(driver, "/"), Is.EqualTo("Game Game.info"));
            Assert.That(Names(driver, "/Game"), Is.EqualTo("Game.slave data empty nothing"));
            Assert.That(driver.GetMetadata("/Game/empty")!.IsDirectory, Is.True);
            Assert.That(driver.ReadFile("/Game/nothing"), Is.Empty);
            Assert.That(Text(driver, "/Game/data/disk.1"), Is.EqualTo("data"));
            Assert.That(driver.VolumeLabel, Is.Empty);
            Assert.Throws<UnauthorizedAccessException>(() => driver.WriteFile("/new", new byte[1]));
        }

        [Test]
        public void ProtectionAndNote_AreThoseOfTheAmiga()
        {
            // The bits of the archive: r 1, w 2, d 4, e 8, a 10h, h 20h, s 40h, p 80h.
            using LzxDriver driver = Mount(Archive(Entry("a", "x", attributes: 0x45, note: "made by hand"), Entry("b", "x", system: 20)));
            IDictionary<string, object> a = driver.GetFileProperties("/a")!;
            Assert.That(a[AmigaFloppyDriver.CommentKey], Is.EqualTo("made by hand"));
            Assert.That(a[AmigaFloppyDriver.ReadKey], Is.True);
            Assert.That(a[AmigaFloppyDriver.WriteKey], Is.False);
            Assert.That(a[AmigaFloppyDriver.DeleteKey], Is.True);
            Assert.That(a[AmigaFloppyDriver.ExecuteKey], Is.False);
            Assert.That(a[AmigaFloppyDriver.ScriptKey], Is.True);
            Assert.That(a[AmigaFloppyDriver.HoldKey], Is.False);
            Assert.That(a[AmigaFloppyDriver.PureKey], Is.False);
            Assert.That(a[AmigaFloppyDriver.ArchiveKey], Is.False);
            Assert.That(driver.GetFileProperties("/b")!.ContainsKey(AmigaFloppyDriver.ReadKey), Is.False, "not packed on an Amiga");
        }

        // The year has six bits, and the row of years has two jumps.
        [TestCase(23, 1993)]
        [TestCase(29, 1999)]
        [TestCase(58, 2000)]
        [TestCase(63, 2005)]
        [TestCase(30, 2006)]
        [TestCase(49, 2025)]
        [TestCase(0, 2034)]
        public void Year_IsRight(int bits, int year)
        {
            using LzxDriver driver = Mount(Archive(Entry("a", "x", year: bits)));
            Assert.That(driver.GetMetadata("/a")!.ModifiedTime, Is.EqualTo(new DateTime(year, 5, 7, 12, 34, 56)));
        }

        /// <summary>
        /// Three files packed together, with every kind of block in the data, read in any order.
        /// </summary>
        [Test]
        public void FilesPackedTogether_AreUnpacked()
        {
            // The zeros at the start are packed as a copy from before the start, as LZX does it.
            string text = "\0\0\0\0\0" + LhaTests.LongText();
            string[] parts = { text.Substring(0, 40_000), string.Empty, text.Substring(40_000) };
            byte[] packed = Pack(text);
            byte[] file = Archive(
                Entry("one", parts[0], inGroup: true),
                Entry("two", parts[1], inGroup: true),
                Entry("three", parts[2], packed: packed, inGroup: true),
                Entry("alone", text, packed: packed));
            using LzxDriver driver = Mount(file);
            Assert.That(Text(driver, "/three"), Is.EqualTo(parts[2]));
            Assert.That(Text(driver, "/alone"), Is.EqualTo(text));
            Assert.That(Text(driver, "/one"), Is.EqualTo(parts[0]));
            Assert.That(Text(driver, "/two"), Is.Empty);
        }

        [Test]
        public void Damage_IsSaid()
        {
            byte[] first = Entry("first", "good");
            byte[] file = Archive(first, Entry("second", "text"));
            using (LzxDriver cut = Mount(file.AsSpan(0, file.Length - 2).ToArray()))
            {
                Assert.That(Text(cut, "/first"), Is.EqualTo("good"));
                Assert.Throws<InvalidDataException>(() => cut.ReadFile("/second"));
                Assert.That(cut.GetVolumeInfo()!.Sections[0].Fields[1].Value, Is.EqualTo("the archive ends in second"));
                Assert.That(cut.VolumeLabel, Does.Contain("DAMAGED"));
            }

            file[Start.Length + first.Length + 3] ^= 1;
            using (LzxDriver broken = Mount(file))
            {
                Assert.That(broken.GetVolumeInfo()!.Sections[0].Fields[1].Value, Is.EqualTo("the archive is damaged after first"));
            }

            first[^1] ^= 1;
            using (LzxDriver wrong = Mount(Archive(first)))
            {
                Assert.That(Assert.Throws<InvalidDataException>(() => wrong.ReadFile("/first"))!.Message, Does.Contain("checksum"));
            }

            using (LzxDriver open = Mount(Archive(Entry("no data", "text", packed: Array.Empty<byte>(), inGroup: true))))
            {
                Assert.That(open.VolumeLabel, Does.Contain("DAMAGED"));
                Assert.That(Assert.Throws<InvalidDataException>(() => open.ReadFile("/no data"))!.Message, Does.Contain("before the data"));
            }

            byte[] noise = new byte[500];
            for (int seed = 0; seed < 200; seed++)
            {
                new Random(seed).NextBytes(noise);
                using LzxDriver noisy = Mount(Archive(Entry("noise", new string('x', 5000), packed: noise)));
                Assert.Throws<InvalidDataException>(() => noisy.ReadFile("/noise"));
            }

            Assert.Throws<InvalidDataException>(() => Mount(new byte[100]));
        }

        [Test]
        public void MethodThatIsNotRead_IsNamed()
        {
            using LzxDriver driver = Mount(Archive(Entry("new", "text", method: 7)));
            Assert.That(driver.GetMetadata("/new")!.Size, Is.EqualTo(4));
            Assert.That(Assert.Throws<InvalidDataException>(() => driver.ReadFile("/new"))!.Message, Does.Contain("method 7"));
        }

        /// <summary>
        /// Real archives. They are not in the repository. Every file is read, and its checksum is checked by reading it.
        /// </summary>
        [Test]
        public void RealArchives_AreReadWhole()
        {
            LhaTests.ReadAllWhole("LZX_ARCHIVES", "*.lzx", Mount);
        }

        // ------------------------------------------------------------------ archives made by hand

        internal static byte[] Archive(params byte[][] entries)
        {
            using MemoryStream all = new MemoryStream();
            all.Write(Start);
            for (int i = 0; i < entries.Length; i++)
            {
                all.Write(entries[i]);
            }

            return all.ToArray();
        }

        // One file: its header, name and note, and its data. In a group a file without packed data gets none.
        internal static byte[] Entry(string name, string text, byte[]? packed = null, bool inGroup = false, byte? method = null, byte system = 10, byte attributes = 0x0F, string note = "", int year = 23)
        {
            byte[] content = Encoding.Latin1.GetBytes(text);
            byte[] data = packed ?? (inGroup ? Array.Empty<byte>() : content);
            using MemoryStream entry = new MemoryStream();
            using BinaryWriter writer = new BinaryWriter(entry);
            writer.Write((ushort)attributes);
            writer.Write(content.Length);
            writer.Write(data.Length);
            writer.Write(system);
            writer.Write(method ?? (byte)(packed != null || inGroup ? 2 : 0));
            writer.Write((ushort)(inGroup ? 1 : 0));
            writer.Write((byte)note.Length);
            writer.Write((byte)10);
            writer.Write((ushort)0);
            uint time = (uint)(7 << 27 | 4 << 23 | year << 17 | 12 << 12 | 34 << 6 | 56);
            writer.Write(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(time));
            writer.Write(Sum(content));
            writer.Write(0);
            writer.Write((byte)name.Length);
            writer.Write(Encoding.Latin1.GetBytes(name));
            writer.Write(Encoding.Latin1.GetBytes(note));
            uint sum = Sum(entry.ToArray());
            writer.Write(data);
            byte[] all = entry.ToArray();
            BitConverter.TryWriteBytes(all.AsSpan(26), sum);
            return all;
        }

        private static uint Sum(byte[] data)
        {
            uint sum = uint.MaxValue;
            for (int i = 0; i < data.Length * 8; i++)
            {
                sum ^= (uint)(data[i / 8] >> (i % 8) & 1);
                sum = (sum & 1) != 0 ? sum >> 1 ^ 0xEDB88320 : sum >> 1;
            }

            return ~sum;
        }

        // A simple packer. The kinds of block follow each other: a new table, the same table, and a table for the lowest bits of
        // distances. The first block has a code for each command, the later ones with a new table only for those they need.
        private static byte[] Pack(string text)
        {
            StringBuilder bits = new StringBuilder();
            int[] lengths = new int[768];
            Dictionary<int, string> codes = new Dictionary<int, string>();
            int last = 1;
            int at = 0;
            for (int block = 0; at < text.Length; block++)
            {
                int kind = block % 4 == 0 ? 2 : block % 4 == 1 ? 1 : block % 4 == 2 ? 3 : 2;
                int end = Math.Min(text.Length, at + 9000);
                int size = end - at;
                List<(int Command, string Extra)> commands = new List<(int Command, string Extra)>();
                while (at < end)
                {
                    commands.Add(Command(text, ref at, end, kind == 3, ref last));
                }

                bits.Append(LowFirst(kind, 3));
                if (kind == 3)
                {
                    // Codes of 3 bits for all eight.
                    for (int i = 0; i < 8; i++)
                    {
                        bits.Append(LowFirst(3, 3));
                    }
                }

                bits.Append(LowFirst(size >> 16, 8)).Append(LowFirst(size >> 8 & 255, 8)).Append(LowFirst(size & 255, 8));
                if (kind != 1)
                {
                    SortedSet<int> used = new SortedSet<int>();
                    for (int i = 0; i < (block % 4 == 0 ? 768 : commands.Count); i++)
                    {
                        used.Add(block % 4 == 0 ? i : commands[i].Command);
                    }

                    int[] next = LengthsFor(used, 768);
                    AddChanges(bits, lengths.AsSpan(0, 256), next.AsSpan(0, 256), 1);
                    AddChanges(bits, lengths.AsSpan(256), next.AsSpan(256), 0);
                    lengths = next;
                    codes = CodesFor(next);
                }

                for (int i = 0; i < commands.Count; i++)
                {
                    bits.Append(codes[commands[i].Command]).Append(commands[i].Extra);
                }
            }

            // Words of 16 bits, high byte first, filled from the lowest bit up.
            bits.Append('0', (16 - (bits.Length % 16)) % 16);
            byte[] packed = new byte[bits.Length / 8];
            string all = bits.ToString();
            for (int i = 0; i < all.Length; i++)
            {
                packed[(i / 8) ^ 1] |= (byte)((all[i] - '0') << (i % 8));
            }

            return packed;
        }

        private static (int Command, string Extra) Command(string text, ref int at, int end, bool hasLow, ref int last)
        {
            int best = 0;
            int back = 0;
            foreach (int distance in new[] { last, 1, 2, 5, 100, 5000, 40_000, 65_535 })
            {
                int count = 0;
                while (count < 258 && at + count < end && text[at + count] == (at + count < distance ? '\0' : text[at + count - distance]))
                {
                    count++;
                }

                back = count > best ? distance : back;
                best = Math.Max(best, count);
            }

            if (best < 3)
            {
                return (text[at++], string.Empty);
            }

            string extra;
            int step = 0;
            if (back == last)
            {
                extra = string.Empty;
            }
            else
            {
                step = Step(back, out int more, out int size);
                extra = hasLow && size >= 3 ? LowFirst(more >> 3, size - 3) + LhaTests.Binary(more & 7, 3) : LowFirst(more, size);
            }

            last = back;
            int length = Step(best - 3, out int moreLength, out int lengthSize);
            at += best;
            return (256 + (length << 5) + step, extra + LowFirst(moreLength, lengthSize));
        }

        // The step of a number: 0, 1, 2, 3, 4-5, 6-7, 8-11, 12-15 and so on, two of each size.
        private static int Step(int value, out int more, out int bits)
        {
            int step = 0;
            int first = 0;
            bits = 0;
            while (value >= first + (1 << bits))
            {
                first += 1 << bits;
                step++;
                bits = step < 4 ? 0 : (step / 2) - 1;
            }

            more = value - first;
            return step;
        }

        // Codes of two lengths that use up all the room.
        private static int[] LengthsFor(SortedSet<int> used, int size)
        {
            int[] lengths = new int[size];
            int most = 1;
            while (1 << most < used.Count)
            {
                most++;
            }

            int shorter = (1 << most) - used.Count;
            foreach (int symbol in used)
            {
                lengths[symbol] = shorter-- > 0 ? most - 1 : most;
            }

            return lengths;
        }

        private static Dictionary<int, string> CodesFor(int[] lengths)
        {
            Dictionary<int, string> codes = new Dictionary<int, string>();
            int code = 0;
            for (int length = 1; length <= 16; length++)
            {
                for (int i = 0; i < lengths.Length; i++)
                {
                    if (lengths[i] == length)
                    {
                        codes[i] = LhaTests.Binary(code++, length);
                    }
                }

                code <<= 1;
            }

            return codes;
        }

        // Writes the change from one table to the next, with the longest runs that are possible.
        private static void AddChanges(StringBuilder bits, Span<int> old, Span<int> next, int more)
        {
            int[] lengths = LengthsFor(new SortedSet<int>(System.Linq.Enumerable.Range(0, 20)), 20);
            Dictionary<int, string> codes = CodesFor(lengths);
            for (int i = 0; i < 20; i++)
            {
                bits.Append(LowFirst(lengths[i], 4));
            }

            for (int at = 0; at < next.Length;)
            {
                int run = 1;
                while (at + run < next.Length && next[at + run] == next[at])
                {
                    run++;
                }

                int change = (old[at] + 17 - next[at]) % 17;
                if (next[at] == 0 && run >= 19 + more)
                {
                    run = Math.Min(run, 18 + more + (1 << (6 - more)));
                    bits.Append(codes[18]).Append(LowFirst(run - 19 - more, 6 - more));
                }
                else if (next[at] == 0 && run >= 3 + more)
                {
                    run = Math.Min(run, 18 + more);
                    bits.Append(codes[17]).Append(LowFirst(run - 3 - more, 4));
                }
                else if (run >= 3 + more)
                {
                    run = Math.Min(run, 4 + more);
                    bits.Append(codes[19]).Append(LowFirst(run - 3 - more, 1)).Append(codes[change]);
                }
                else
                {
                    run = 1;
                    bits.Append(codes[change]);
                }

                at += run;
            }
        }

        private static string LowFirst(int value, int count)
        {
            StringBuilder bits = new StringBuilder();
            for (int i = 0; i < count; i++)
            {
                bits.Append(value >> i & 1);
            }

            return bits.ToString();
        }

        private static float Confidence(LzxDriverProvider provider, byte[] file)
        {
            byte[] start = file.AsSpan(0, Math.Min(file.Length, provider.RequiredHeaderBytes)).ToArray();
            return provider.DetectConfidence(new DetectionHints { HeaderBytes = start, FileSize = file.Length });
        }

        private static string Text(LzxDriver driver, string path) => Encoding.Latin1.GetString(driver.ReadFile(path));

        private static LzxDriver Mount(byte[] file)
        {
            LzxDriver driver = new LzxDriver();
            driver.Mount(new MemoryStream(file), readOnly: true);
            return driver;
        }

        private static string Names(LzxDriver driver, string path)
        {
            DirectoryEntry[] entries = driver.ListDirectory(path);
            return string.Join(' ', Array.ConvertAll(entries, entry => entry.Name));
        }
    }
}
