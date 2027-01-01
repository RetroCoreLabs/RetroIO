//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using NUnit.Framework;
using RetroIO.Storage.Formats.Images;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Files packed by PowerPacker. They are made here by a small packer.
    /// </summary>
    [TestFixture]
    public sealed class PowerPackerTests
    {
        private const uint Fast = 0x09090909;
        private const uint Best = 0x090A0C0D;

        [Test]
        public void File_IsUnpacked([Values(Fast, Best)] uint distances, [Values(1, 2, 3, 4, 5, 1000, 100_000)] int length)
        {
            byte[] data = Encoding.Latin1.GetBytes(LhaTests.LongText()).AsSpan(0, length).ToArray();
            byte[] file = Pack(data, distances);
            Assert.That(PowerPackerFile.IsPacked(file), Is.True);
            Assert.That(PowerPackerFile.Unpack(file).AsSpan().SequenceEqual(data), Is.True);
        }

        [Test]
        public void OtherFiles_AreNotTakenForOne()
        {
            byte[] file = Pack(new byte[100], Best);
            Assert.That(PowerPackerFile.IsPacked(file.AsSpan(1)), Is.False);
            Assert.That(PowerPackerFile.IsPacked(file.AsSpan(0, 11)), Is.False, "too short");
            file[7]++;
            Assert.That(PowerPackerFile.IsPacked(file), Is.False, "a setting the program does not have");
            Assert.That(() => PowerPackerFile.Unpack(file), Throws.InstanceOf<InvalidDataException>());
            file[7]--;
            "PX20"u8.CopyTo(file);
            Assert.That(PowerPackerFile.IsPacked(file), Is.False, "with a password");
        }

        // The file has no checksum. Damage gives an error or wrong contents, but never another exception or a wrong length.
        [Test]
        public void AnyDamage_EndsWithAnAnswer()
        {
            byte[] good = Pack(Encoding.Latin1.GetBytes(LhaTests.LongText()).AsSpan(0, 3000).ToArray(), Best);
            Random random = new Random(1);
            int refused = 0;
            for (int i = 0; i < 2000; i++)
            {
                byte[] bad = (byte[])good.Clone();
                bad[8 + random.Next(bad.Length - 12)] = (byte)random.Next(256);
                try
                {
                    Assert.That(PowerPackerFile.Unpack(bad), Has.Length.EqualTo(3000));
                }
                catch (InvalidDataException)
                {
                    refused++;
                }
            }

            Assert.That(refused, Is.GreaterThan(100));
        }

        // Goes from the end of the data to its start, as the unpacker does.
        internal static byte[] Pack(byte[] data, uint distances)
        {
            StringBuilder bits = new StringBuilder();
            int plain = 0;
            for (int at = data.Length; at > 0;)
            {
                int best = 0;
                int back = 0;
                foreach (int distance in new[] { 1, 2, 5, 90, 500, 5000 })
                {
                    int count = 0;
                    while (at - 1 - count >= 0 && at - 1 + distance < data.Length && data[at - 1 - count] == data[at - 1 - count + distance])
                    {
                        count++;
                    }

                    int kind = Math.Min(count, 5) - 2;
                    if (count > best && kind >= 0 && distance <= 1 << (int)(distances >> (24 - 8 * kind) & 0xFF))
                    {
                        (best, back) = (count, distance);
                    }
                }

                if (best == 0)
                {
                    plain++;
                    at--;
                    if (at != 0)
                    {
                        continue;
                    }
                }

                // The bytes that were not copies, and then the copy.
                bits.Append(plain == 0 ? "1" : "0");
                if (plain != 0)
                {
                    Append(bits, plain - 1, 2);
                    for (int i = at + plain - 1; i >= at; i--)
                    {
                        bits.Append(LhaTests.Binary(data[i], 8));
                    }

                    plain = 0;
                }

                if (best != 0)
                {
                    int kind = Math.Min(best, 5) - 2;
                    int distanceBits = (int)(distances >> (24 - 8 * kind) & 0xFF);
                    bits.Append(LhaTests.Binary(kind, 2));
                    if (kind == 3)
                    {
                        bits.Append(back <= 128 ? "0" : "1");
                        distanceBits = back <= 128 ? 7 : distanceBits;
                    }

                    bits.Append(LhaTests.Binary(back - 1, distanceBits));
                    if (kind == 3)
                    {
                        Append(bits, best - 5, 3);
                    }

                    at -= best;
                }
            }

            int skip = (32 - bits.Length % 32) % 32;
            char[] turned = (new string('0', skip) + bits).ToCharArray();
            Array.Reverse(turned);
            byte[] packed = LhaTests.ToBytes(new StringBuilder(new string(turned)));
            byte[] file = new byte[packed.Length + 12];
            "PP20"u8.CopyTo(file);
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(4), distances);
            packed.CopyTo(file, 8);
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(file.Length - 4), (uint)data.Length << 8 | (uint)skip);
            return file;
        }

        // A number as a sum: groups of bits, and another group after each one with the highest value.
        private static void Append(StringBuilder bits, int number, int groupBits)
        {
            int most = (1 << groupBits) - 1;
            for (; number >= most; number -= most)
            {
                bits.Append(LhaTests.Binary(most, groupBits));
            }

            bits.Append(LhaTests.Binary(number, groupBits));
        }
    }
}
