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
    /// Reading .lha archives.
    /// </summary>
    [TestFixture]
    [Category("Amiga")]
    public sealed class LhaTests
    {
        [Test]
        public void Archive_IsRecognised_ByItsHeader()
        {
            LhaDriverProvider provider = new LhaDriverProvider();
            for (int level = 0; level < 3; level++)
            {
                Assert.That(Confidence(provider, Entry("a", "text", level: level)), Is.GreaterThan(0.9f), "level " + level);
            }

            byte[] broken = Entry("a", "text", level: 1);
            broken[1] ^= 1;
            Assert.That(Confidence(provider, broken), Is.Zero, "the sum of the header is wrong");
            Assert.That(Confidence(provider, new byte[1000]), Is.Zero);
            Assert.That(Confidence(provider, new byte[3]), Is.Zero);
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void Files_AndFolders_AreRead(int level)
        {
            using LhaDriver driver = Mount(Join(
                Entry("Game.slave", "slave", level: level, path: "Game"),
                Entry("disk.1", "data", level: level, path: "Game/data"),
                Entry(string.Empty, string.Empty, level: level, path: "Game/empty", method: "-lhd-"),
                Entry("Game.info", "icon", level: level)));
            Assert.That(Names(driver, "/"), Is.EqualTo("Game Game.info"));
            Assert.That(Names(driver, "/Game"), Is.EqualTo("Game.slave data empty"));
            Assert.That(driver.GetMetadata("/Game/empty")!.IsDirectory, Is.True);
            Assert.That(Text(driver, "/Game/data/disk.1"), Is.EqualTo("data"));
            Assert.That(driver.GetMetadata("/Game.info")!.ModifiedTime, Is.EqualTo(new DateTime(1993, 5, 7, 12, 34, 56)));
            Assert.That(driver.VolumeLabel, Is.Empty);
            Assert.Throws<UnauthorizedAccessException>(() => driver.WriteFile("/new", new byte[1]));
        }

        [Test]
        public void ProtectionAndNote_AreThoseOfTheAmiga()
        {
            using LhaDriver driver = Mount(Join(
                Entry("a\0made by hand", "x", level: 0, attributes: 0x42),
                Entry("b", "x", level: 1, note: "in a header"),
                Entry("c", "x", level: 1, system: 'U', attributes: 0x20)));
            IDictionary<string, object> a = driver.GetFileProperties("/a")!;
            Assert.That(a[AmigaFloppyDriver.CommentKey], Is.EqualTo("made by hand"));
            Assert.That(a[AmigaFloppyDriver.ExecuteKey], Is.False);
            Assert.That(a[AmigaFloppyDriver.ReadKey], Is.True);
            Assert.That(a[AmigaFloppyDriver.ScriptKey], Is.True);
            Assert.That(a.ContainsKey(AmigaFloppyDriver.UserKey), Is.False);
            Assert.That(driver.GetFileProperties("/b")![AmigaFloppyDriver.CommentKey], Is.EqualTo("in a header"));
            Assert.That(driver.GetFileProperties("/c")!.ContainsKey(AmigaFloppyDriver.ReadKey), Is.False, "not packed on an Amiga");
            Assert.That(driver.GetCapabilities().WritablePropertyKeys, Is.Empty);
        }

        // 100 kB, so that lh5 (8 kB back) and lh6 (32 kB) and lh7 (64 kB) need more than one block and copies from far back.
        [TestCase("-lh5-", 8192)]
        [TestCase("-lh6-", 32768)]
        [TestCase("-lh7-", 65536)]
        public void PackedFile_IsUnpacked(string method, int window)
        {
            string text = LongText();
            using LhaDriver driver = Mount(Entry("text", text, method: method, packed: Pack(text, method, window)));
            Assert.That(Text(driver, "/text"), Is.EqualTo(text));
        }

        /// <summary>
        /// The text needs more than 32768 commands, so the counts behind the codes are halved on the way.
        /// </summary>
        [Test]
        public void PackedFile_IsUnpacked_WhenTheCodesChange()
        {
            StringBuilder numbers = new StringBuilder(LongText());
            Random random = new Random(1);
            for (int i = 0; i < 25_000; i++)
            {
                numbers.Append((char)random.Next(256));
            }

            string text = numbers.ToString();
            byte[] packed = PackLh1(text, out int commands);
            Assert.That(commands, Is.GreaterThan(33_000));
            using LhaDriver driver = Mount(Entry("text", text, method: "-lh1-", packed: packed));
            Assert.That(Text(driver, "/text"), Is.EqualTo(text));

            using LhaDriver cut = Mount(Entry("text", text, method: "-lh1-", packed: packed.AsSpan(0, packed.Length / 2).ToArray()));
            Assert.That(Assert.Throws<InvalidDataException>(() => cut.ReadFile("/text"))!.Message, Does.Contain("damaged"));
        }

        [Test]
        public void Damage_IsSaid()
        {
            byte[] first = Entry("first", "good");
            byte[] both = Join(first, Entry("second", "text"));
            using (LhaDriver cut = Mount(both.AsSpan(0, both.Length - 3).ToArray()))
            {
                Assert.That(Text(cut, "/first"), Is.EqualTo("good"));
                Assert.Throws<InvalidDataException>(() => cut.ReadFile("/second"));
                Assert.That(cut.GetVolumeInfo()!.Sections[0].Fields[1].Value, Is.EqualTo("the archive ends in second"));
                Assert.That(cut.VolumeLabel, Does.Contain("DAMAGED"));
            }

            both[first.Length + 5] ^= 1;
            using (LhaDriver broken = Mount(both))
            {
                Assert.That(broken.GetVolumeInfo()!.Sections[0].Fields[1].Value, Is.EqualTo("the archive is damaged after first"));
            }

            first[^2] ^= 1; // the last byte of the file, before the zero that ends the archive
            using (LhaDriver wrong = Mount(first))
            {
                Assert.That(Assert.Throws<InvalidDataException>(() => wrong.ReadFile("/first"))!.Message, Does.Contain("checksum"));
            }

            byte[] noise = new byte[500];
            new Random(1).NextBytes(noise);
            using (LhaDriver noisy = Mount(Entry("noise", new string('x', 5000), method: "-lh5-", packed: noise)))
            {
                Assert.Throws<InvalidDataException>(() => noisy.ReadFile("/noise"));
            }

            Assert.Throws<InvalidDataException>(() => Mount(new byte[100]));
        }

        [Test]
        public void MethodThatIsNotRead_IsNamed()
        {
            using LhaDriver driver = Mount(Entry("old", "text", method: "-lh2-"));
            Assert.That(driver.GetMetadata("/old")!.Size, Is.EqualTo(4));
            Assert.That(Assert.Throws<InvalidDataException>(() => driver.ReadFile("/old"))!.Message, Does.Contain("lh2"));
        }

        /// <summary>
        /// Real archives, such as installs from whdload.de. They are not in the repository. Every file is read, and its checksum is
        /// checked by reading it.
        /// </summary>
        [Test]
        public void RealArchives_AreReadWhole()
        {
            ReadAllWhole("LHA_ARCHIVES", "*.lha", Mount);
        }

        internal static void ReadAllWhole(string variable, string pattern, Func<byte[], AmigaArchiveDriver> mount)
        {
            string folder = Environment.GetEnvironmentVariable(variable) ?? string.Empty;
            if (!Directory.Exists(folder))
            {
                Assert.Ignore("Set " + variable + " to a folder with " + pattern + " files to run this test");
            }

            string[] files = Directory.GetFiles(folder, pattern);
            Assert.That(files, Is.Not.Empty);
            for (int f = 0; f < files.Length; f++)
            {
                using AmigaArchiveDriver driver = mount(File.ReadAllBytes(files[f]));
                Assert.That(driver.VolumeLabel, Is.Empty, files[f]);
                Queue<string> folders = new Queue<string>(new[] { "/" });
                while (folders.Count > 0)
                {
                    DirectoryEntry[] entries = driver.ListDirectory(folders.Dequeue());
                    for (int i = 0; i < entries.Length; i++)
                    {
                        if (entries[i].Metadata!.IsDirectory)
                        {
                            folders.Enqueue(entries[i].Metadata!.Path);
                        }
                        else
                        {
                            Assert.That(driver.ReadFile(entries[i].Metadata!.Path), Has.Length.EqualTo(entries[i].Metadata!.Size));
                        }
                    }
                }
            }
        }

        // ------------------------------------------------------------------ archives made by hand

        // One file with its headers, and the zero that ends an archive; Join takes that away again.
        internal static byte[] Entry(string name, string text, int level = 1, string path = "", string method = "-lh0-", byte[]? packed = null, char system = 'A', byte attributes = 0, string note = "")
        {
            byte[] data = packed ?? Encoding.Latin1.GetBytes(text);
            List<byte> added = new List<byte>();
            if (level > 0)
            {
                Added(added, 0x00, "\0\0");
                Added(added, 0x01, level == 2 ? name : string.Empty);
                Added(added, 0x02, path.Replace('/', '\xFF'));
                Added(added, 0x3F, note);
                added.AddRange(new byte[2]);
            }
            else if (path.Length != 0)
            {
                name = path + "/" + name;
            }

            DateTime time = new DateTime(1993, 5, 7, 12, 34, 56, DateTimeKind.Utc);
            uint stamp = level == 2 ? (uint)new DateTimeOffset(time).ToUnixTimeSeconds() : (uint)((time.Year - 1980) << 25 | time.Month << 21 | time.Day << 16 | time.Hour << 11 | time.Minute << 5 | time.Second / 2);
            using MemoryStream entry = new MemoryStream();
            using BinaryWriter writer = new BinaryWriter(entry);
            writer.Write((ushort)0);
            writer.Write(Encoding.ASCII.GetBytes(method));
            writer.Write(data.Length + (level == 1 ? added.Count - 2 : 0));
            writer.Write(text.Length);
            writer.Write(stamp);
            writer.Write(attributes);
            writer.Write((byte)level);
            if (level < 2)
            {
                writer.Write((byte)name.Length);
                writer.Write(Encoding.Latin1.GetBytes(name));
            }

            writer.Write(Sum(Encoding.Latin1.GetBytes(text)));
            writer.Write((byte)system);
            int start = (int)entry.Length;
            writer.Write(added.ToArray());
            byte[] header = entry.ToArray();
            if (level == 2)
            {
                BitConverter.TryWriteBytes(header, (ushort)header.Length);
            }
            else
            {
                header[0] = (byte)(start + (level == 1 ? 2 : 0) - 2);
                for (int i = 2; i < header[0] + 2; i++)
                {
                    header[1] += header[i];
                }
            }

            if (level > 0)
            {
                BitConverter.TryWriteBytes(header.AsSpan(start + 3), Sum(header));
            }

            byte[] all = new byte[header.Length + data.Length + 1];
            header.CopyTo(all, 0);
            data.CopyTo(all, header.Length);
            return all;
        }

        private static void Added(List<byte> added, byte kind, string data)
        {
            if (data.Length != 0)
            {
                added.AddRange(BitConverter.GetBytes((ushort)(data.Length + 3)));
                added.Add(kind);
                added.AddRange(Encoding.Latin1.GetBytes(data));
            }
        }

        private static byte[] Join(params byte[][] entries)
        {
            using MemoryStream all = new MemoryStream();
            for (int i = 0; i < entries.Length; i++)
            {
                all.Write(entries[i], 0, entries[i].Length - 1);
            }

            all.WriteByte(0);
            return all.ToArray();
        }

        internal static ushort Sum(byte[] data)
        {
            int sum = 0;
            for (int i = 0; i < data.Length * 8; i++)
            {
                sum ^= data[i / 8] >> (i % 8) & 1;
                sum = (sum & 1) != 0 ? sum >> 1 ^ 0xA001 : sum >> 1;
            }

            return (ushort)sum;
        }

        // 100 kB with repeats of many lengths.
        internal static string LongText()
        {
            StringBuilder text = new StringBuilder("   starts with spaces");
            for (int i = 0; text.Length < 100_000; i++)
            {
                text.Append(i % 5 == 0 ? new string('=', i % 400) : (i * 7919L % 100003).ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            return text.ToString();
        }

        // A packer for lh1. It keeps the tree of codes as a list of nodes and does each change by hand, as the description of the
        // method says, without the tables of the reader.
        private static byte[] PackLh1(string text, out int commands)
        {
            Lh1Tree tree = new Lh1Tree();
            StringBuilder bits = new StringBuilder();
            commands = 0;
            for (int at = 0; at < text.Length; commands++)
            {
                // The longest repeat from 1, 2, 5, 100 or 4096 bytes back. Before the start of the text are spaces.
                int best = 0;
                int back = 0;
                foreach (int distance in new[] { 1, 2, 5, 100, 4096 })
                {
                    int count = 0;
                    while (count < 60 && at + count < text.Length && text[at + count] == (at + count < distance ? ' ' : text[at + count - distance]))
                    {
                        count++;
                    }

                    back = count > best ? distance : back;
                    best = Math.Max(best, count);
                }

                if (best < 3)
                {
                    bits.Append(tree.Use(text[at++]));
                    continue;
                }

                bits.Append(tree.Use(256 + best - 3));
                bits.Append(HighDistance((back - 1) >> 6)).Append(Binary((back - 1) & 63, 6));
                at += best;
            }

            return ToBytes(bits);
        }

        // The code for the upper six bits of a distance: 1 of 3 bits, 3 of 4 bits, and so on.
        internal static string HighDistance(int high)
        {
            int code = 0;
            int length = 3;
            int first = 0;
            foreach (int count in new[] { 1, 3, 8, 12, 24, 16 })
            {
                if (high < first + count)
                {
                    code += high - first;
                    break;
                }

                code = (code + count) << 1;
                first += count;
                length++;
            }

            return Binary(code, length);
        }

        internal sealed class Lh1Tree
        {
            private readonly List<Node> _nodes = new List<Node>();

            internal Lh1Tree()
            {
                for (int i = 0; i < 314; i++)
                {
                    _nodes.Add(new Node { Command = i, Used = 1 });
                }

                for (int i = 0; i < _nodes.Count - 1; i += 2)
                {
                    _nodes.Add(Node.Above(_nodes[i], _nodes[i + 1]));
                }
            }

            // Gives the code of a command, and then counts it.
            internal string Use(int command)
            {
                Node node = _nodes.Find(n => n.Command == command)!;
                string code = string.Empty;
                for (Node at = node; at.Parent != null; at = at.Parent)
                {
                    code = (at.Parent.Second == at ? "1" : "0") + code;
                }

                if (_nodes[^1].Used == 32768)
                {
                    Halve();
                }

                for (Node? at = node; at != null; at = at.Parent)
                {
                    int from = _nodes.IndexOf(at);
                    int to = _nodes.FindLastIndex(n => n.Used == at.Used);
                    Node other = _nodes[to];
                    if (other != at)
                    {
                        // The two change places in the list and in the tree.
                        (_nodes[from], _nodes[to]) = (other, at);
                        Node mine = at.Parent!;
                        Node its = other.Parent!;
                        bool second = mine.Second == at;
                        bool itsSecond = its.Second == other;
                        mine.Put(other, second);
                        its.Put(at, itsSecond);
                    }

                    at.Used++;
                }

                return code;
            }

            private void Halve()
            {
                _nodes.RemoveAll(n => n.Command < 0);
                _nodes.ForEach(n => n.Used = (n.Used + 1) / 2);
                for (int i = 0; i < _nodes.Count - 1; i += 2)
                {
                    Node above = Node.Above(_nodes[i], _nodes[i + 1]);
                    _nodes.Insert(_nodes.FindLastIndex(n => n.Used <= above.Used) + 1, above);
                }
            }

            private sealed class Node
            {
                internal int Command = -1;
                internal int Used;
                internal Node? Parent;
                internal Node? First;
                internal Node? Second;

                internal static Node Above(Node first, Node second)
                {
                    Node node = new Node { Used = first.Used + second.Used };
                    node.Put(first, false);
                    node.Put(second, true);
                    return node;
                }

                internal void Put(Node child, bool second)
                {
                    First = second ? First : child;
                    Second = second ? child : Second;
                    child.Parent = this;
                }
            }
        }

        // A simple packer: every command has a code of 9 bits and every distance one of 4 or 5, in blocks of 5000 commands.
        private static byte[] Pack(string text, string method, int window)
        {
            int countBits = method == "-lh5-" ? 4 : 5;
            int distances = method switch { "-lh5-" => 14, "-lh6-" => 16, _ => 17 };
            StringBuilder bits = new StringBuilder();
            Dictionary<string, int> seen = new Dictionary<string, int>();
            List<string> commands = new List<string>();
            int at = 0;
            while (at < text.Length)
            {
                string three = at + 3 <= text.Length ? text.Substring(at, 3) : string.Empty;
                int count = 0;
                if (three.Length != 0 && seen.TryGetValue(three, out int from) && at - from <= window)
                {
                    while (count < 256 && at + count < text.Length && text[from + count] == text[at + count])
                    {
                        count++;
                    }

                    int distance = at - from - 1;
                    int size = distance == 0 ? 0 : 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)distance);
                    commands.Add(Binary(count + 253, 9) + Binary(size, countBits) + (size < 2 ? string.Empty : Binary(distance, size).Substring(1)));
                }
                else
                {
                    commands.Add(Binary(text[at], 9));
                    count = 1;
                }

                // The oldest place inside the window is kept, for copies from far back.
                for (int i = 0; i < count; i++, at++)
                {
                    three = at + 3 <= text.Length ? text.Substring(at, 3) : string.Empty;
                    if (!seen.TryGetValue(three, out int old) || at - old > window - 300)
                    {
                        seen[three] = at;
                    }
                }
            }

            for (int i = 0; i < commands.Count; i++)
            {
                if (i % 5000 == 0)
                {
                    // One length for all 510 command codes: 9, which is written as 11 in a table with that value only.
                    bits.Append(Binary(Math.Min(5000, commands.Count - i), 16)).Append(Binary(0, 5)).Append(Binary(11, 5)).Append(Binary(510, 9));
                    bits.Append(Binary(distances, countBits));
                    for (int d = 0; d < distances; d++)
                    {
                        bits.Append(Binary(countBits, 3));
                    }
                }

                bits.Append(commands[i]);
            }

            return ToBytes(bits);
        }

        internal static byte[] ToBytes(StringBuilder text)
        {
            string bits = text.ToString();
            byte[] packed = new byte[(bits.Length + 7) / 8];
            for (int i = 0; i < bits.Length; i++)
            {
                packed[i / 8] |= (byte)((bits[i] - '0') << (7 - i % 8));
            }

            return packed;
        }

        internal static string Binary(int value, int bits) => Convert.ToString(value, 2).PadLeft(bits, '0');

        private static float Confidence(LhaDriverProvider provider, byte[] file)
        {
            byte[] start = file.AsSpan(0, Math.Min(file.Length, provider.RequiredHeaderBytes)).ToArray();
            return provider.DetectConfidence(new DetectionHints { HeaderBytes = start, FileSize = file.Length });
        }

        private static string Text(LhaDriver driver, string path) => Encoding.Latin1.GetString(driver.ReadFile(path));

        private static LhaDriver Mount(byte[] file)
        {
            LhaDriver driver = new LhaDriver();
            driver.Mount(new MemoryStream(file), readOnly: true);
            return driver;
        }

        private static string Names(LhaDriver driver, string path)
        {
            DirectoryEntry[] entries = driver.ListDirectory(path);
            string[] names = new string[entries.Length];
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = entries[i].Name;
            }

            return string.Join(' ', names);
        }
    }
}
