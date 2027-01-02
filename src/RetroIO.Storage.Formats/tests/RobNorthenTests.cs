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
using RetroIO.Storage.Formats.Images;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Files packed by the program of Rob Northen. They are made here by a small packer.
    /// </summary>
    [TestFixture]
    public sealed class RobNorthenTests
    {
        private const int OldMethod1 = -1;
        private const int OldMethod2 = -2;

        [Test]
        public void File_IsUnpacked([Values(OldMethod1, OldMethod2, 1, 2)] int method, [Values(1, 2, 3, 4, 5, 17, 1000, 100_000)] int length)
        {
            byte[] data = Encoding.Latin1.GetBytes(LhaTests.LongText()).AsSpan(0, length).ToArray();
            byte[] file = Pack(data, method);
            Assert.That(RobNorthenFile.IsPacked(file), Is.True);
            Assert.That(RobNorthenFile.Unpack(file).AsSpan().SequenceEqual(data), Is.True);
        }

        // Some games have bytes after the packed data.
        [Test]
        public void BytesAfterTheEnd_DoNotMatter([Values(OldMethod1, OldMethod2, 1, 2)] int method, [Values(1, 5, 6, 300)] int more)
        {
            byte[] data = Encoding.Latin1.GetBytes(LhaTests.LongText()).AsSpan(0, 3000).ToArray();
            byte[] file = Pack(data, method);
            Array.Resize(ref file, file.Length + more);
            Assert.That(RobNorthenFile.Unpack(file).AsSpan().SequenceEqual(data), Is.True);
        }

        [Test]
        public void OtherFiles_AreNotTakenForOne([Values(OldMethod1, OldMethod2, 1, 2)] int method)
        {
            byte[] file = Pack(new byte[100], method);
            Assert.That(RobNorthenFile.IsPacked(file.AsSpan(1)), Is.False);
            Assert.That(RobNorthenFile.IsPacked(file.AsSpan(0, 12)), Is.False, "too short");
            Assert.That(() => RobNorthenFile.Unpack(new byte[3]), Throws.InstanceOf<InvalidDataException>());
            if (method < 0)
            {
                Assert.That(RobNorthenFile.IsPacked(file.AsSpan(0, file.Length - 1)), Is.False, "the end is missing");
            }

            file[4] = 1;
            Assert.That(RobNorthenFile.IsPacked(file), Is.False, "a size that no Amiga file has");
            file[4] = 0;
            file[3] = 0;
            Assert.That(RobNorthenFile.IsPacked(file), Is.False, "not packed");
            file[3] = 3;
            Assert.That(RobNorthenFile.IsPacked(file), Is.False, "a method that does not exist");
        }

        [Test]
        public void AnyDamage_IsFound([Values(1, 2)] int method)
        {
            byte[] good = Pack(Encoding.Latin1.GetBytes(LhaTests.LongText()).AsSpan(0, 3000).ToArray(), method);
            for (int i = 18; i < good.Length; i++)
            {
                byte[] bad = (byte[])good.Clone();
                bad[i] ^= 0x10;
                Assert.That(() => RobNorthenFile.Unpack(bad), Throws.InstanceOf<InvalidDataException>(), "byte " + i);
            }
        }

        // With the checksum of the packed data made right again, the damage gets to the unpacking, and to the second checksum.
        [Test]
        public void DamageBehindARightChecksum_IsFound([Values(1, 2)] int method)
        {
            byte[] data = Encoding.Latin1.GetBytes(LhaTests.LongText()).AsSpan(0, 3000).ToArray();
            byte[] good = Pack(data, method);
            Random random = new Random(1);
            for (int i = 0; i < 2000; i++)
            {
                byte[] bad = (byte[])good.Clone();
                bad[18 + random.Next(bad.Length - 18)] ^= (byte)(1 << random.Next(8));
                BinaryPrimitives.WriteUInt16BigEndian(bad.AsSpan(14), LhaTests.Sum(bad.AsSpan(18).ToArray()));
                try
                {
                    // A bit that is not used, at the start or the end.
                    Assert.That(RobNorthenFile.Unpack(bad).AsSpan().SequenceEqual(data), Is.True);
                }
                catch (InvalidDataException)
                {
                }
            }
        }

        // The old form has no checksum. Damage gives an error or wrong contents, but never another exception or a wrong length.
        [Test]
        public void AnyDamageOfTheOldForm_EndsWithAnAnswer([Values(OldMethod1, OldMethod2)] int method)
        {
            byte[] good = Pack(Encoding.Latin1.GetBytes(LhaTests.LongText()).AsSpan(0, 3000).ToArray(), method);
            Random random = new Random(1);
            int refused = 0;
            for (int i = 0; i < 2000; i++)
            {
                byte[] bad = (byte[])good.Clone();
                bad[12 + random.Next(bad.Length - 12)] = (byte)random.Next(256);
                try
                {
                    Assert.That(RobNorthenFile.Unpack(bad), Has.Length.EqualTo(3000));
                }
                catch (InvalidDataException)
                {
                    refused++;
                }
            }

            Assert.That(refused, Is.GreaterThan(100));
        }

        /// <summary>
        /// Real files, and beside each what another program made of it, with the ending .unpacked.
        /// </summary>
        [Test]
        public void RealFiles_AreAsAnotherProgramUnpacksThem()
        {
            string? folder = Environment.GetEnvironmentVariable("RNC_FILES");
            if (string.IsNullOrEmpty(folder))
            {
                Assert.Ignore("RNC_FILES names no folder with files.");
            }

            string[] others = Directory.GetFiles(folder!, "*.unpacked");
            Assert.That(others, Is.Not.Empty);
            for (int i = 0; i < others.Length; i++)
            {
                string file = others[i].Substring(0, others[i].Length - ".unpacked".Length);
                Assert.That(RobNorthenFile.Unpack(File.ReadAllBytes(file)).AsSpan().SequenceEqual(File.ReadAllBytes(others[i])), Is.True, file);
            }

            TestContext.Out.WriteLine(others.Length + " files");
        }

        internal static byte[] Pack(byte[] data, int method)
        {
            byte[] packed = method switch
            {
                1 => Pack1(data),
                2 => Pack2(data),
                _ => PackOld(data, method == OldMethod2),
            };
            byte[] file = new byte[(method < 0 ? 12 : 18) + packed.Length];
            "RNC"u8.CopyTo(file);
            file[3] = (byte)Math.Abs(method);
            BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(4), data.Length);
            BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(8), packed.Length);
            if (method > 0)
            {
                BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(12), LhaTests.Sum(data));
                BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(14), LhaTests.Sum(packed));
                file[17] = (byte)(data.Length / 5000 + 1);
            }

            packed.CopyTo(file.AsSpan(file.Length - packed.Length));
            return file;
        }

        // Plain bytes, and the copy after them. The last step has no copy.
        private readonly record struct Step(int From, int Plain, int Distance, int Count);

        // The steps for a part of the data. In the old form a copy may not run into itself, except at distance 1.
        private static List<Step> Steps(byte[] data, int start, int end, int mostCount, bool old)
        {
            int[] distances = { 1, 2, 5, 90, 500, 3000 };
            List<Step> steps = new List<Step>();
            int from = start;
            int at = start;
            while (at < end)
            {
                int best = 0;
                int back = 0;
                for (int i = 0; i < distances.Length; i++)
                {
                    int count = 0;
                    while (distances[i] <= at && at + count < end && count < mostCount && data[at + count] == data[at + count - distances[i]])
                    {
                        count++;
                    }

                    if (old && distances[i] != 1)
                    {
                        count = Math.Min(count, distances[i]);
                    }

                    if (count > best && (count > 3 || (count == 3 || distances[i] <= 256) && count >= 2))
                    {
                        (best, back) = (count, distances[i]);
                    }
                }

                if (best == 0)
                {
                    at++;
                    continue;
                }

                steps.Add(new Step(from, at - from, back, best));
                at += best;
                from = at;
            }

            steps.Add(new Step(from, end - from, 0, 0));
            return steps;
        }

        private static byte[] Pack1(byte[] data)
        {
            // How many bits the code of each number size has. The codes follow from that.
            byte[] lengths = { 2, 3, 3, 4, 4, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5 };
            int[] codes = { 0b00, 0b010, 0b011, 0b1000, 0b1001, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31 };
            Writer output = new Writer(2, true);

            void Number(int value, int bits)
            {
                for (int i = 0; i < bits; i++)
                {
                    output.Bit(value >> i & 1);
                }
            }

            void Coded(int value)
            {
                int size = value == 0 ? 0 : 32 - int.LeadingZeroCount(value);
                for (int i = lengths[size] - 1; i >= 0; i--)
                {
                    output.Bit(codes[size] >> i & 1);
                }

                if (size > 1)
                {
                    Number(value - (1 << (size - 1)), size - 1);
                }
            }

            Number(0, 2);
            for (int start = 0; start < data.Length; start += 5000)
            {
                for (int table = 0; table < 3; table++)
                {
                    Number(lengths.Length, 5);
                    for (int i = 0; i < lengths.Length; i++)
                    {
                        Number(lengths[i], 4);
                    }
                }

                List<Step> steps = Steps(data, start, Math.Min(start + 5000, data.Length), 4000, false);
                Number(steps.Count, 16);
                for (int i = 0; i < steps.Count; i++)
                {
                    Coded(steps[i].Plain);
                    output.Bytes(data, steps[i].From, steps[i].Plain);
                    if (i != steps.Count - 1)
                    {
                        Coded(steps[i].Distance - 1);
                        Coded(steps[i].Count - 2);
                    }
                }
            }

            return output.ToArray();
        }

        private static byte[] Pack2(byte[] data)
        {
            string[] high = { "0", "110", "1000", "1001", "10101", "10111", "11101", "11111", "101000", "101001", "101100", "101101" };
            string[] counts = { "00", "10", "010", "011", "110", "111" };
            Writer output = new Writer(1, false);
            output.Bits("00");
            for (int start = 0; start < data.Length; start += 5000)
            {
                List<Step> steps = Steps(data, start, Math.Min(start + 5000, data.Length), 263, false);
                for (int i = 0; i < steps.Count; i++)
                {
                    (int from, int plain, int distance, int count) = steps[i];
                    while (plain >= 12)
                    {
                        int fours = Math.Min(plain / 4, 18);
                        output.Bits("10" + counts[5] + Convert.ToString(fours - 3, 2).PadLeft(4, '0'));
                        output.Bytes(data, from, 4 * fours);
                        from += 4 * fours;
                        plain -= 4 * fours;
                    }

                    for (; plain > 0; plain--)
                    {
                        output.Bits("0");
                        output.Bytes(data, from++, 1);
                    }

                    if (count == 0)
                    {
                        continue;
                    }

                    distance--;
                    output.Bits(count == 2 ? "110" : count == 3 ? "1110" : count > 8 ? "1111" : "10" + counts[count - 4]);
                    if (count > 8)
                    {
                        output.Byte((byte)(count - 8));
                    }

                    if (count != 2)
                    {
                        output.Bits(high[distance >> 8]);
                    }

                    output.Byte((byte)distance);
                }

                output.Bits("1111");
                output.Byte(0);
                output.Bits(start + 5000 < data.Length ? "1" : "0");
            }

            return output.ToArray();
        }

        // The unpacker goes from the end to the start. So both the data and the result are turned around here.
        private static byte[] PackOld(byte[] forward, bool method2)
        {
            int[] plainSizes = method2 ? new[] { 1, 1, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 } : new[] { 1, 1, 2, 2, 3, 10 };
            byte[] data = (byte[])forward.Clone();
            Array.Reverse(data);
            Writer output = new Writer(1, false, true);

            void Number(int value, int bits)
            {
                for (int i = bits - 1; i >= 0; i--)
                {
                    output.Bit(value >> i & 1);
                }
            }

            List<Step> steps = Steps(data, 0, data.Length, 1033, true);
            for (int i = 0; i < steps.Count; i++)
            {
                (int from, int plain, int distance, int count) = steps[i];
                int left = plain;
                for (int size = 0; size < plainSizes.Length; size++)
                {
                    int part = Math.Min(left, (1 << plainSizes[size]) - 1);
                    Number(part, plainSizes[size]);
                    left -= part;
                    if (part != (1 << plainSizes[size]) - 1)
                    {
                        break;
                    }
                }

                output.Bytes(data, from, plain);
                if (i == steps.Count - 1)
                {
                    break;
                }

                switch (count)
                {
                    case 2: output.Bits("0"); break;
                    case 3: output.Bits("10"); break;
                    case < 6: output.Bits("110"); Number(count - 4, 1); break;
                    case < 10: output.Bits("1110"); Number(count - 6, 2); break;
                    default: output.Bits("1111"); Number(count - 10, 10); break;
                }

                distance = distance == 1 ? 0 : distance - count + 1;
                if (count == 2)
                {
                    output.Bits(distance < 64 ? "0" : "1");
                    Number(distance < 64 ? distance : distance - 64, distance < 64 ? 6 : 9);
                }
                else
                {
                    output.Bits(distance < 32 ? "10" : distance < 288 ? "0" : "11");
                    Number(distance < 32 ? distance : distance < 288 ? distance - 32 : distance - 288, distance < 32 ? 5 : distance < 288 ? 8 : 12);
                }
            }

            byte[] packed = output.ToArray();
            Array.Reverse(packed);
            if (method2)
            {
                // The sizes for this file: 12 bits for the largest distances, 10 for the longest copies.
                Array.Resize(ref packed, packed.Length + 1);
                packed[^1] = (9 << 4 | 12) - 1;
            }

            return packed;
        }

        // Bits go into bytes or words that are put down when their first bit comes. Whole bytes go behind them.
        private sealed class Writer
        {
            private readonly List<byte> _bytes = new List<byte>();
            private readonly int _unit;
            private readonly bool _lowFirst;
            private int _place;
            private int _used;
            private bool _marked;

            internal Writer(int unit, bool lowFirst, bool marked = false)
            {
                _unit = unit;
                _lowFirst = lowFirst;
                _used = 8 * unit;
                if (marked)
                {
                    // The first byte of the old form has seven bits; its lowest bit marks the end.
                    _bytes.Add(1);
                    _used = 0;
                    _marked = true;
                }
            }

            internal void Bit(int bit)
            {
                if (_used == 8 * _unit - (_marked ? 1 : 0))
                {
                    _marked = false;
                    _place = _bytes.Count;
                    _used = 0;
                    _bytes.AddRange(new byte[_unit]);
                }

                _bytes[_place + _used / 8] |= (byte)(bit << (_lowFirst ? _used % 8 : 7 - _used % 8));
                _used++;
            }

            internal void Bits(string bits)
            {
                for (int i = 0; i < bits.Length; i++)
                {
                    Bit(bits[i] - '0');
                }
            }

            internal void Byte(byte value) => _bytes.Add(value);

            internal void Bytes(byte[] data, int from, int count)
            {
                for (int i = 0; i < count; i++)
                {
                    _bytes.Add(data[from + i]);
                }
            }

            internal byte[] ToArray() => _bytes.ToArray();
        }
    }
}
