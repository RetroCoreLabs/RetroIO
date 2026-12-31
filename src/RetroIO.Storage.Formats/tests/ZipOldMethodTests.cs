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
using System.IO.Compression;
using System.Text;
using NUnit.Framework;
using RetroIO.Storage.Formats.Drivers;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Files in .zip archives that are packed with the methods Shrink and Implode of PKZIP 1.
    /// </summary>
    /// <remarks>
    /// The archives are packed here, by simple packers written from sections 5.1 and 5.3 of PKWARE's APPNOTE.TXT. That they are right is
    /// checked with 7-Zip, and the unpacking also with a real archive (<see cref="ZipTests.RealArchives_AreReadWhole"/>).
    /// </remarks>
    [TestFixture]
    public sealed class ZipOldMethodTests
    {
        private const int Shrink = 1;
        private const int Implode = 6;

        [TestCase(Shrink, 0)]
        [TestCase(Implode, 0)]
        [TestCase(Implode, 2)]
        [TestCase(Implode, 4)]
        [TestCase(Implode, 6)]
        public void AFile_IsUnpacked(int method, int flags)
        {
            byte[] large = Content(200_000);
            byte[] small = Encoding.ASCII.GetBytes("aaaaaaaaaaaaaaa");
            using ZipDriver driver = Mount(Archive(method, flags, ("large", large), ("small", small), ("none", [])));
            Assert.That(driver.ReadFile("/large"), Is.EqualTo(large));
            Assert.That(driver.ReadFile("/small"), Is.EqualTo(small));
            Assert.That(driver.ReadFile("/none"), Is.Empty);
        }

        [TestCase(Shrink, 0)]
        [TestCase(Implode, 6)]
        public void Damage_IsSaid(int method, int flags)
        {
            byte[] content = Content(20_000);
            byte[] archive = Archive(method, flags, ("bad", content), ("good", content));
            int said = 0;
            for (int i = 0; i < 50; i++)
            {
                byte[] damaged = (byte[])archive.Clone();
                damaged[33 + i * 97] ^= 0x10; // behind the 30 bytes and the name in front of the first file
                using ZipDriver driver = Mount(damaged);
                if (Assert.Throws<InvalidDataException>(() => driver.ReadFile("/bad"))!.Message.Contains("is damaged", StringComparison.Ordinal))
                {
                    said++;
                }

                Assert.That(driver.ReadFile("/good"), Is.EqualTo(content));
            }

            Assert.That(said, Is.EqualTo(50));
        }

        [Test]
        public void SevenZip_ReadsTheSameFilesInTheArchivesOfTheseTests()
        {
            string? program = Environment.GetEnvironmentVariable("SEVENZIP");
            if (string.IsNullOrEmpty(program) || !File.Exists(program))
            {
                Assert.Ignore("Set SEVENZIP to the program 7z to run this test");
                return;
            }

            string folder = Directory.CreateTempSubdirectory("retroio_zip_").FullName;
            try
            {
                byte[] large = Content(200_000);
                (int Method, int Flags)[] kinds = [(Shrink, 0), (Implode, 0), (Implode, 2), (Implode, 4), (Implode, 6)];
                for (int i = 0; i < kinds.Length; i++)
                {
                    string archive = Path.Combine(folder, "a" + i + ".zip");
                    string output = Path.Combine(folder, "out" + i);
                    File.WriteAllBytes(archive, Archive(kinds[i].Method, kinds[i].Flags, ("large", large)));
                    ProcessStartInfo start = new ProcessStartInfo(program) { RedirectStandardOutput = true };
                    start.ArgumentList.Add("x");
                    start.ArgumentList.Add("-o" + output);
                    start.ArgumentList.Add(archive);
                    using Process process = Process.Start(start)!;
                    string said = process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                    Assert.That(process.ExitCode, Is.Zero, said);
                    Assert.That(File.ReadAllBytes(Path.Combine(output, "large")), Is.EqualTo(large));
                }
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        // Words in an order that never repeats, so that Shrink runs out of codes, and long runs of one byte.
        private static byte[] Content(int size)
        {
            Random random = new Random(1571);
            byte[] data = new byte[size];
            for (int at = 0; at < size;)
            {
                int kind = random.Next(100);
                int length = Math.Min(size - at, kind == 0 ? 700 : random.Next(2, 12));
                int from = random.Next(Math.Max(1, at - 7000), at + 1);
                for (int i = 0; i < length; i++, at++)
                {
                    data[at] = kind == 0 ? (byte)'*' : kind < 60 && from + i < at ? data[from + i] : (byte)random.Next(32, 127);
                }
            }

            return data;
        }

        private static ZipDriver Mount(byte[] archive)
        {
            ZipDriver driver = new ZipDriver();
            driver.Mount(new MemoryStream(archive), readOnly: true);
            return driver;
        }

        private static byte[] Archive(int method, int flags, params (string Name, byte[] Content)[] files)
        {
            using MemoryStream archive = new MemoryStream();
            using MemoryStream list = new MemoryStream();
            using BinaryWriter to = new BinaryWriter(archive);
            using BinaryWriter toList = new BinaryWriter(list);
            for (int i = 0; i < files.Length; i++)
            {
                byte[] name = Encoding.ASCII.GetBytes(files[i].Name);
                byte[] packed = method == Shrink ? new Shrinker().Pack(files[i].Content) : new Imploder((flags & 2) != 0, (flags & 4) != 0).Pack(files[i].Content);
                uint start = (uint)archive.Position;
                to.Write(0x04034B50);
                WriteFields(to, method, flags, files[i].Content, packed.Length, name.Length);
                to.Write(name);
                to.Write(packed);

                toList.Write(0x02014B50);
                toList.Write((ushort)10);
                WriteFields(toList, method, flags, files[i].Content, packed.Length, name.Length);
                toList.Write(new byte[10]); // no comment, first disk, no attributes
                toList.Write(start);
                toList.Write(name);
            }

            uint listStart = (uint)archive.Position;
            to.Write(list.ToArray());
            to.Write(0x06054B50);
            to.Write(0);
            to.Write((ushort)files.Length);
            to.Write((ushort)files.Length);
            to.Write((uint)list.Length);
            to.Write(listStart);
            to.Write((ushort)0);
            return archive.ToArray();
        }

        private static void WriteFields(BinaryWriter to, int method, int flags, byte[] content, int packed, int name)
        {
            to.Write((ushort)10);
            to.Write((ushort)flags);
            to.Write((ushort)method);
            to.Write(0x1A210000); // a day in 1993
            to.Write(Checksum(content));
            to.Write(packed);
            to.Write(content.Length);
            to.Write((ushort)name);
            to.Write((ushort)0);
        }

        // .NET works the checksum out when it makes an archive.
        private static uint Checksum(byte[] content)
        {
            using MemoryStream file = new MemoryStream();
            using (ZipArchive zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
            {
                using Stream entry = zip.CreateEntry("a", CompressionLevel.NoCompression).Open();
                entry.Write(content);
            }

            using ZipArchive made = new ZipArchive(file);
            return made.Entries[0].Crc32;
        }

        /// <summary>
        /// Collects bits, the lowest first.
        /// </summary>
        private sealed class BitWriter
        {
            private readonly List<byte> _bytes = new List<byte>();
            private int _free;

            internal void Write(int value, int count)
            {
                for (int i = 0; i < count; i++)
                {
                    if (_free == 0)
                    {
                        _bytes.Add(0);
                        _free = 8;
                    }

                    _bytes[^1] |= (byte)((value >> i & 1) << (8 - _free));
                    _free--;
                }
            }

            internal byte[] ToArray() => _bytes.ToArray();
        }

        /// <summary>
        /// Packs with Shrink. When there are no more codes, those that no other code is built on are freed.
        /// </summary>
        private sealed class Shrinker
        {
            private readonly BitWriter _to = new BitWriter();
            private readonly Dictionary<(int Parent, byte Last), int> _codes = new Dictionary<(int Parent, byte Last), int>();
            private readonly (int Parent, byte Last)?[] _table = new (int Parent, byte Last)?[8192];
            private int _width = 9;
            private int _newest = 256;

            internal byte[] Pack(byte[] content)
            {
                if (content.Length == 0)
                {
                    return [];
                }

                int code = content[0];
                for (int i = 1; i < content.Length; i++)
                {
                    if (_codes.TryGetValue((code, content[i]), out int longer))
                    {
                        code = longer;
                        continue;
                    }

                    Write(code);
                    Add(code, content[i]);
                    code = content[i];
                }

                Write(code);
                return _to.ToArray();
            }

            private void Write(int code)
            {
                while (code >= 1 << _width)
                {
                    _to.Write(256, _width);
                    _to.Write(1, _width);
                    _width++;
                }

                _to.Write(code, _width);
            }

            private void Add(int parent, byte last)
            {
                int next = NextFree();
                if (next == _table.Length)
                {
                    _to.Write(256, _width);
                    _to.Write(2, _width);
                    FreeLeaves();
                    next = NextFree();
                }

                _table[next] = (parent, last);
                _newest = next;
                if (next != parent)
                {
                    _codes[(parent, last)] = next;
                }
            }

            private int NextFree()
            {
                int next = _newest + 1;
                while (next < _table.Length && _table[next] != null)
                {
                    next++;
                }

                return next;
            }

            private void FreeLeaves()
            {
                HashSet<int> parents = new HashSet<int>();
                for (int i = 257; i < _table.Length; i++)
                {
                    parents.Add(_table[i]!.Value.Parent);
                }

                for (int i = 257; i < _table.Length; i++)
                {
                    if (!parents.Contains(i))
                    {
                        _codes.Remove(_table[i]!.Value);
                        _table[i] = null;
                    }
                }

                _newest = 256;
            }
        }

        /// <summary>
        /// Packs with Implode. The code tables are always the same, with codes of three lengths.
        /// </summary>
        private sealed class Imploder
        {
            private readonly BitWriter _to = new BitWriter();
            private readonly bool _packedBytes;
            private readonly int _lowBits;

            internal Imploder(bool largeWindow, bool packedBytes)
            {
                _packedBytes = packedBytes;
                _lowBits = largeWindow ? 7 : 6;
            }

            internal byte[] Pack(byte[] content)
            {
                if (_packedBytes)
                {
                    WriteTable(256);
                }

                WriteTable(64);
                WriteTable(64);
                int shortest = _packedBytes ? 3 : 2;
                Dictionary<int, int> seen = new Dictionary<int, int>();
                for (int at = 0; at < content.Length;)
                {
                    int count = 0;
                    int from = 0;
                    if (at + 2 < content.Length && seen.TryGetValue(KeyAt(content, at), out from) && at - from <= 64 << _lowBits)
                    {
                        while (count < shortest + 63 + 255 && at + count < content.Length && content[from + count] == content[at + count])
                        {
                            count++;
                        }
                    }

                    int step = Math.Max(1, count);
                    if (count < shortest)
                    {
                        step = 1;
                        _to.Write(1, 1);
                        if (_packedBytes)
                        {
                            WriteCode(content[at], 256);
                        }
                        else
                        {
                            _to.Write(content[at], 8);
                        }
                    }
                    else
                    {
                        int distance = at - from - 1;
                        _to.Write(0, 1);
                        _to.Write(distance, _lowBits);
                        WriteCode(distance >> _lowBits, 64);
                        WriteCode(Math.Min(63, count - shortest), 64);
                        if (count - shortest >= 63)
                        {
                            _to.Write(count - shortest - 63, 8);
                        }
                    }

                    for (; step > 0; step--, at++)
                    {
                        if (at + 2 < content.Length)
                        {
                            seen[KeyAt(content, at)] = at;
                        }
                    }
                }

                return _to.ToArray();
            }

            private static int KeyAt(byte[] content, int at) => content[at] | content[at + 1] << 8 | content[at + 2] << 16;

            // Symbol 10 has a code that is a bit shorter than the others, and the first and the last symbol one that is a bit longer.
            private static int LengthOf(int symbol, int symbols)
                => (symbols == 256 ? 8 : 6) + (symbol == 10 ? -1 : symbol == 0 || symbol == symbols - 1 ? 1 : 0);

            private void WriteTable(int symbols)
            {
                List<int> runs = new List<int>();
                for (int symbol = 0; symbol < symbols;)
                {
                    int count = 1;
                    while (count < 16 && symbol + count < symbols && LengthOf(symbol + count, symbols) == LengthOf(symbol, symbols))
                    {
                        count++;
                    }

                    runs.Add(count - 1 << 4 | LengthOf(symbol, symbols) - 1);
                    symbol += count;
                }

                _to.Write(runs.Count - 1, 8);
                for (int i = 0; i < runs.Count; i++)
                {
                    _to.Write(runs[i], 8);
                }
            }

            // The codes as the format says it: sorted by length, and numbered from the last one, which is 0, in 16 bits from the left.
            private void WriteCode(int wanted, int symbols)
            {
                int code = 0;
                for (int length = 9; length > 0; length--)
                {
                    for (int symbol = symbols - 1; symbol >= 0; symbol--)
                    {
                        if (LengthOf(symbol, symbols) != length)
                        {
                            continue;
                        }

                        if (symbol == wanted)
                        {
                            for (int bit = 0; bit < length; bit++)
                            {
                                _to.Write(code >> (15 - bit) & 1, 1);
                            }

                            return;
                        }

                        code += 1 << (16 - length);
                    }
                }
            }
        }
    }
}
