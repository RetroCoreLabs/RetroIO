//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Drivers;
using RetroIO.Storage.Formats.Images;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Packed Amiga floppies (.dms). The files are made here, by a small packer for each method. Real ones are read when the folder
    /// DMS_FILES is set.
    /// </summary>
    [TestFixture]
    public sealed class DmsTests
    {
        private const int CylinderBytes = 11264;
        private const int None = 0;
        private const int Simple = 1;
        private const int Quick = 2;
        private const int Medium = 3;
        private const int Deep = 4;
        private const int Heavy1 = 5;
        private const int Heavy2 = 6;

        [TestCase(None)]
        [TestCase(Simple)]
        [TestCase(Quick)]
        [TestCase(Medium)]
        [TestCase(Deep)]
        [TestCase(Heavy1)]
        [TestCase(Heavy2)]
        public void EveryMethod_GivesTheFloppy(int method)
        {
            byte[] floppy = Floppy();
            byte[] file = Pack(floppy, method);
            string? folder = Environment.GetEnvironmentVariable("DMS_MADE");
            if (folder != null)
            {
                // For a look at them with another program.
                File.WriteAllBytes(Path.Combine(folder, "method" + method + ".dms"), file);
                File.WriteAllBytes(Path.Combine(folder, "method" + method + ".adf"), floppy);
            }

            DmsImage image = DmsImage.Unpack(file);

            Assert.That(image.Damage, Is.Empty);
            Assert.That(image.Sectors.AsSpan().SequenceEqual(floppy), Is.True);
        }

        [Test]
        public void File_IsRecognised_AndOnlyRead()
        {
            DmsDriverProvider provider = new DmsDriverProvider();
            byte[] file = Pack(Floppy(), Heavy2);
            Assert.That(Confidence(provider, file), Is.GreaterThan(0.9f));
            Assert.That(Confidence(provider, Floppy()), Is.Zero);
            file[20] ^= 1;
            Assert.That(Confidence(provider, file), Is.Zero, "the checksum of the header is wrong");

            using IFileSystemDriver driver = provider.CreateDriver();
            driver.Mount(new MemoryStream(Pack(Floppy(), Heavy2)), readOnly: false);
            Assert.That(driver.CanWrite, Is.False);
            Assert.That(driver.ReadFile("/texts/letter"), Is.EqualTo(Letter()));
        }

        // A banner, a description and a boot block with advertising can be between the cylinders, and anything after the last.
        [Test]
        public void Texts_AreLeftOut()
        {
            byte[] floppy = Floppy();
            List<byte[]> parts = Cylinders(floppy, Simple);
            byte[] text = Encoding.ASCII.GetBytes("Call this BBS");
            parts.Insert(0, Cylinder(0xFFFF, text, text.Length, text, 0, None));
            byte[] advertising = new byte[1024];
            advertising.AsSpan().Fill(7);
            parts.Insert(3, Cylinder(0, advertising, advertising.Length, advertising, 0, None));
            parts.Add(Cylinder(80, text, text.Length, text, 0, None));
            parts.Add(text);

            DmsImage image = DmsImage.Unpack(Join(parts));

            Assert.That(image.Damage, Is.Empty);
            Assert.That(image.Sectors.AsSpan().SequenceEqual(floppy), Is.True);
        }

        [Test]
        public void ADamagedCylinder_IsNamed_AndTheOthersAreRead()
        {
            byte[] floppy = Floppy();
            List<byte[]> parts = Cylinders(floppy, Simple);
            parts[50][25] ^= 1;
            byte[] file = Join(parts);

            DmsImage image = DmsImage.Unpack(file);

            Assert.That(image.Damage, Has.Length.EqualTo(1));
            Assert.That(image.Damage[0], Does.Contain("Cylinder 50 ").And.Contain("checksum"));
            Assert.That(image.HasCylinder(50), Is.False);
            Assert.That(image.HasCylinder(49), Is.True);
            floppy.AsSpan(50 * CylinderBytes, CylinderBytes).Clear();
            Assert.That(image.Sectors.AsSpan().SequenceEqual(floppy), Is.True);
            AssertRefused(file, "Cylinder 50 ");
        }

        [Test]
        public void AWrongChecksumOfTheContents_IsSeen()
        {
            List<byte[]> parts = Cylinders(Floppy(), Simple);
            parts[3][15] ^= 1;
            FixHeader(parts[3]);
            Assert.That(DmsImage.Unpack(Join(parts)).Damage, Is.EqualTo(new[] { "Cylinder 3 cannot be read: its checksum is wrong" }));
        }

        [TestCase(0, 41, "0 to 40")]
        [TestCase(41, 39, "41 to 79")]
        public void HalfAFloppy_SaysWhatIsInTheFile(int first, int count, string expected)
        {
            byte[] file = Join(Cylinders(Floppy(), Simple).GetRange(first, count));
            DmsImage image = DmsImage.Unpack(file);
            Assert.That(image.Damage, Has.Length.EqualTo(1));
            Assert.That(image.Damage[0], Does.Contain(expected));
            Assert.That(image.HasCylinder(0), Is.EqualTo(first == 0));
            AssertRefused(file, expected);
        }

        [Test]
        public void AMissingCylinder_AndACutFile_AreNamed()
        {
            List<byte[]> parts = Cylinders(Floppy(), Simple);
            byte[] whole = Join(parts);
            parts.RemoveAt(7);
            Assert.That(DmsImage.Unpack(Join(parts)).Damage, Is.EqualTo(new[] { "Cylinder 7 is not in the file" }));

            string[] damage = DmsImage.Unpack(whole.AsSpan(0, whole.Length - 1)).Damage;
            Assert.That(damage, Is.EqualTo(new[] { "Cylinder 79 cannot be read: the file ends in the middle of it" }));
        }

        [TestCase(10, 2, "password")]
        [TestCase(10, 32, "MS-DOS")]
        [TestCase(50, 7, "FMS")]
        public void OtherKinds_AreRefused_WithTheReason(int at, byte value, string expected)
        {
            byte[] file = Pack(Floppy(), Simple);
            file[at + 1] = value;
            BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(54), LhaTests.Sum(file.AsSpan(4, 50).ToArray()));
            AssertRefused(file, expected);
            Assert.That(Confidence(new DmsDriverProvider(), file), Is.Zero);
        }

        // Whatever is in the packed data, there is an answer: the floppy or what is wrong with it.
        [Test]
        public void AnyDamage_EndsWithAnAnswer([Values(Quick, Medium, Deep, Heavy1, Heavy2)] int method)
        {
            byte[] data = Floppy();
            List<byte[]> all = Cylinders(data, method);
            byte[] packed = all[0];
            for (int i = 10; i < all.Count; i += 10)
            {
                packed = all[i].Length > packed.Length ? all[i] : packed; // one that starts anew and is not nearly empty
            }

            Random random = new Random(method);
            for (int i = 0; i < 300; i++)
            {
                byte[] bad = (byte[])packed.Clone();
                bad[20 + random.Next(i < 100 ? 40 : bad.Length - 20)] = (byte)random.Next(256);
                BinaryPrimitives.WriteUInt16BigEndian(bad.AsSpan(16), LhaTests.Sum(bad.AsSpan(20).ToArray()));
                FixHeader(bad);
                Assert.That(() => DmsImage.Unpack(Join(new List<byte[]> { bad })), Throws.Nothing);
            }
        }

        /// <summary>
        /// Real files. They are not in the repository. Each cylinder has a checksum of what it holds.
        /// </summary>
        [Test]
        public void RealFiles_AreReadWhole()
        {
            string folder = Environment.GetEnvironmentVariable("DMS_FILES") ?? string.Empty;
            if (!Directory.Exists(folder))
            {
                Assert.Ignore("Set DMS_FILES to a folder with .dms files to run this test");
            }

            string[] files = Directory.GetFiles(folder, "*.dms");
            Assert.That(files, Is.Not.Empty);
            for (int i = 0; i < files.Length; i++)
            {
                string damage = string.Join("; ", DmsImage.Unpack(File.ReadAllBytes(files[i])).Damage);
                Assert.That(damage, Does.Not.Contain("cannot be read"), files[i]);
            }
        }

        private static float Confidence(DmsDriverProvider provider, byte[] file)
        {
            return provider.DetectConfidence(new DetectionHints
            {
                FileSize = file.Length,
                Reader = (offset, buffer) =>
                {
                    bool fits = offset + buffer.Length <= file.Length;
                    file.AsSpan((int)offset, fits ? buffer.Length : 0).CopyTo(buffer);
                    return fits;
                },
            });
        }

        private static void AssertRefused(byte[] file, string expected)
        {
            using DmsDriver driver = new DmsDriver();
            Assert.That(() => driver.Mount(new MemoryStream(file), readOnly: true), Throws.InstanceOf<InvalidDataException>().With.Message.Contains(expected));
        }

        // ------------------------------------------------------------------ the packer

        private static byte[] Letter() => Encoding.Latin1.GetBytes(LhaTests.LongText());

        // A floppy with a long text, runs, and the byte 90h that starts a run when it is packed.
        private static byte[] Floppy()
        {
            MemoryStream stream = new MemoryStream();
            stream.Write(new AmigaFloppyDriverProvider().CreateBlank("amiga-880k", new Dictionary<string, string>()));
            using AmigaFloppyDriver driver = new AmigaFloppyDriver();
            driver.Mount(stream, readOnly: false);
            driver.CreateDirectory("/texts");
            driver.WriteFile("/texts/letter", Letter());
            byte[] marks = new byte[20_000];
            marks.AsSpan(5000, 9000).Fill(0x90);
            marks[2] = 0x90;
            driver.WriteFile("/marks", marks);
            return stream.ToArray();
        }

        internal static byte[] Pack(byte[] floppy, int method) => Join(Cylinders(floppy, method));

        private static byte[] Join(List<byte[]> parts)
        {
            byte[] header = new byte[56];
            Encoding.ASCII.GetBytes("DMS!").CopyTo(header, 0);
            header[19] = 79;
            header[51] = 1;
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(54), LhaTests.Sum(header.AsSpan(4, 50).ToArray()));
            using MemoryStream file = new MemoryStream();
            file.Write(header);
            for (int i = 0; i < parts.Count; i++)
            {
                file.Write(parts[i]);
            }

            return file.ToArray();
        }

        private static byte[] Cylinder(int number, byte[] packed, int middle, byte[] data, int flags, int method)
        {
            int sum = 0;
            for (int i = 0; i < data.Length; i++)
            {
                sum += data[i];
            }

            byte[] cylinder = new byte[20 + packed.Length];
            cylinder[0] = (byte)'T';
            cylinder[1] = (byte)'R';
            BinaryPrimitives.WriteUInt16BigEndian(cylinder.AsSpan(2), (ushort)number);
            BinaryPrimitives.WriteUInt16BigEndian(cylinder.AsSpan(6), (ushort)packed.Length);
            BinaryPrimitives.WriteUInt16BigEndian(cylinder.AsSpan(8), (ushort)middle);
            BinaryPrimitives.WriteUInt16BigEndian(cylinder.AsSpan(10), (ushort)data.Length);
            cylinder[12] = (byte)flags;
            cylinder[13] = (byte)method;
            BinaryPrimitives.WriteUInt16BigEndian(cylinder.AsSpan(14), (ushort)sum);
            BinaryPrimitives.WriteUInt16BigEndian(cylinder.AsSpan(16), LhaTests.Sum(packed));
            FixHeader(cylinder);
            packed.CopyTo(cylinder, 20);
            return cylinder;
        }

        private static void FixHeader(byte[] cylinder) => BinaryPrimitives.WriteUInt16BigEndian(cylinder.AsSpan(18), LhaTests.Sum(cylinder.AsSpan(0, 18).ToArray()));

        // Every tenth cylinder starts anew. The codes of Heavy are only in those.
        private static List<byte[]> Cylinders(byte[] floppy, int method)
        {
            List<byte[]> parts = new List<byte[]>();
            Packer packer = new Packer(method);
            for (int i = 0; i < floppy.Length / CylinderBytes; i++)
            {
                byte[] data = floppy.AsSpan(i * CylinderBytes, CylinderBytes).ToArray();
                bool keeps = i % 10 != 9;
                bool codes = method >= Heavy1 && i % 10 == 0;
                byte[] middle = method == None ? data : PackRuns(data);
                byte[] packed = method <= Simple ? middle : packer.Pack(middle, codes, keeps);
                parts.Add(Cylinder(i, packed, middle.Length, data, (keeps ? 1 : 0) + (codes ? 2 : 0) + (method >= Heavy1 ? 4 : 0), method));
            }

            return parts;
        }

        private static byte[] PackRuns(byte[] data)
        {
            List<byte> packed = new List<byte>();
            for (int at = 0; at < data.Length;)
            {
                int count = 1;
                while (at + count < data.Length && data[at + count] == data[at])
                {
                    count++;
                }

                if (count < 4)
                {
                    packed.Add(data[at]);
                    if (data[at] == 0x90)
                    {
                        packed.Add(0);
                    }

                    at++;
                    continue;
                }

                packed.Add(0x90);
                packed.Add((byte)Math.Min(count, 255));
                packed.Add(data[at]);
                if (count >= 255)
                {
                    packed.Add((byte)(count >> 8));
                    packed.Add((byte)count);
                }

                at += count;
            }

            return packed.ToArray();
        }

        // Finds repeats and writes them in the way of one method.
        private sealed class Packer
        {
            private static readonly int[] Distances = { 1, 2, 3, 5, 100, 250, 3000, 7000 };

            private readonly int _method;
            private readonly List<int> _before = new List<int>();
            private readonly string[] _commands;
            private readonly string[] _lengths;
            private LhaTests.Lh1Tree _tree = new LhaTests.Lh1Tree();
            private int _last = -1;

            internal Packer(int method)
            {
                _method = method;
                _commands = CodesOf(CommandLengths());
                _lengths = CodesOf(DistanceLengths());
            }

            internal byte[] Pack(byte[] data, bool codes, bool keeps)
            {
                StringBuilder bits = new StringBuilder();
                if (codes)
                {
                    Append(bits, CommandLengths(), 9, 5);
                    Append(bits, DistanceLengths(), 5, 4);
                }

                (int shortest, int longest, int farthest) = _method switch
                {
                    Quick => (2, 5, 256),
                    Medium => (3, 66, 0x3F00),
                    Deep => (3, 60, 0x3F00),
                    Heavy1 => (3, 256, 4096),
                    _ => (3, 256, 8192),
                };
                for (int at = 0; at < data.Length;)
                {
                    int best = 0;
                    int back = 0;
                    for (int i = 0; i < Distances.Length && Distances[i] <= Math.Min(farthest, _before.Count); i++)
                    {
                        int from = _before.Count - Distances[i];
                        int count = 0;
                        while (count < longest && at + count < data.Length && data[at + count] == (from + count < _before.Count ? _before[from + count] : data[at + count - Distances[i]]))
                        {
                            count++;
                        }

                        back = count > best ? Distances[i] : back;
                        best = Math.Max(best, count);
                    }

                    int length = best < shortest ? 1 : best;
                    bits.Append(length == 1 ? Byte(data[at]) : Repeat(best, back - 1));
                    for (int i = 0; i < length; i++)
                    {
                        _before.Add(data[at++]);
                    }
                }

                // Between two cylinders the methods leave a gap in what came before.
                for (int gap = _method switch { Quick => 5, Medium => 66, Deep => 60, _ => 0 }; gap > 0; gap--)
                {
                    _before.Add(-1);
                }

                if (!keeps)
                {
                    _before.Clear();
                    _tree = new LhaTests.Lh1Tree();
                    _last = -1;
                }

                return LhaTests.ToBytes(bits);
            }

            private string Byte(byte value) => _method switch
            {
                Quick or Medium => "1" + LhaTests.Binary(value, 8),
                Deep => _tree.Use(value),
                _ => _commands[value],
            };

            private string Repeat(int count, int distance)
            {
                string far = LhaTests.HighDistance(distance >> 8) + LhaTests.Binary(distance & 255, 8);
                switch (_method)
                {
                    case Quick:
                        return "0" + LhaTests.Binary(count - 2, 2) + LhaTests.Binary(distance, 8);
                    case Medium:
                        return "0" + LhaTests.HighDistance(count - 3) + far;
                    case Deep:
                        return _tree.Use(256 + count - 3) + far;
                }

                string command = _commands[256 + count - 3];
                if (distance == _last)
                {
                    return command + _lengths[^1];
                }

                _last = distance;
                int length = distance == 0 ? 0 : 32 - int.LeadingZeroCount(distance);
                return command + _lengths[length] + (length < 2 ? string.Empty : LhaTests.Binary(distance - (1 << (length - 1)), length - 1));
            }

            // Codes of 2 to 17 bits, as real floppies have them, longer than in any archive.
            private static int[] CommandLengths()
            {
                int[] lengths = new int[510];
                for (int i = 0; i < lengths.Length; i++)
                {
                    lengths[i] = i switch { < 16 => i + 2, 16 => 17, < 17 + 19 => 9, _ => 10 };
                }

                return lengths;
            }

            private int[] DistanceLengths() => _method == Heavy1
                ? new[] { 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 3, 3 }
                : new[] { 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 3 };

            private static void Append(StringBuilder bits, int[] lengths, int countBits, int lengthBits)
            {
                bits.Append(LhaTests.Binary(lengths.Length, countBits));
                for (int i = 0; i < lengths.Length; i++)
                {
                    bits.Append(LhaTests.Binary(lengths[i], lengthBits));
                }
            }

            private static string[] CodesOf(int[] lengths)
            {
                string[] codes = new string[lengths.Length];
                int next = 0;
                for (int length = 1; length <= 17; length++)
                {
                    next <<= 1;
                    for (int i = 0; i < lengths.Length; i++)
                    {
                        if (lengths[i] == length)
                        {
                            codes[i] = LhaTests.Binary(next++, length);
                        }
                    }
                }

                return codes;
            }
        }
    }
}
