//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using NUnit.Framework;

namespace RetroIO.Storage.Compression.Tests
{
    /// <summary>
    /// The bzip2 decoder against files made by the bzip2 1.0.8 command line tool (see
    /// TestData\SOURCES.md), and against damaged copies of them.
    /// </summary>
    [TestFixture]
    public sealed class Bzip2DecoderTests
    {
        /// <summary>
        /// SHA-256 of multi.bin as bzip2 was given it (recorded when the file was made).
        /// </summary>
        private const string MultiSha256 = "7ab6f0b81d306fbb95edd20120e48b5f8399b239bb37bf7db85164ed4fc0701d";

        /// <summary>
        /// A short text decodes to exactly its bytes.
        /// </summary>
        [Test]
        public void Hello_DecodesToOriginal()
        {
            AssertDecodesTo("hello.txt.bz2", Load("hello.txt"));
        }

        /// <summary>
        /// Runs of every length around the first-stage run coding's limits (3, 4, 5, 259, 260 and
        /// 1000 equal bytes) and all 256 byte values decode exactly.
        /// </summary>
        [Test]
        public void Runs_DecodeToOriginal()
        {
            AssertDecodesTo("runs.bin.bz2", Load("runs.bin"));
        }

        /// <summary>
        /// A 250 000-byte input packed with "bzip2 -1" (100 000-byte blocks) is three blocks; all
        /// decode, each block CRC and the stream CRC check, and the output has the recorded hash.
        /// </summary>
        [Test]
        public void MultiBlock_DecodesToRecordedHash()
        {
            byte[] packed = Load("multi.bin.bz2");
            byte[] output = new byte[300000];
            int n = Bzip2Decoder.Decompress(packed, output);
            Assert.That(n, Is.EqualTo(250000));
            string hash = Convert.ToHexString(SHA256.HashData(output.AsSpan(0, n))).ToLowerInvariant();
            Assert.That(hash, Is.EqualTo(MultiSha256));
        }

        /// <summary>
        /// The bzip2 file of an empty input (header and end marker only) decodes to nothing.
        /// </summary>
        [Test]
        public void EmptyStream_DecodesToNothing()
        {
            Assert.That(Load("empty.txt"), Is.Empty);
            Assert.That(Bzip2Decoder.Decompress(Load("empty.txt.bz2"), new byte[16]), Is.EqualTo(0));
        }

        /// <summary>
        /// Zero input bytes is not a bzip2 stream: it ends before the header.
        /// </summary>
        [Test]
        public void NoBytes_Throws()
        {
            Assert.Throws<InvalidDataException>(() => Bzip2Decoder.Decompress(ReadOnlySpan<byte>.Empty, new byte[16]));
        }

        /// <summary>
        /// Two streams one after the other decode as one output, as the bzip2 program does.
        /// </summary>
        [Test]
        public void TwoStreams_DecodeOneAfterTheOther()
        {
            byte[] a = Load("hello.txt");
            byte[] b = Load("runs.bin");
            byte[] expected = new byte[a.Length + b.Length];
            a.CopyTo(expected, 0);
            b.CopyTo(expected, a.Length);
            AssertDecodesTo("concat.bz2", expected);
        }

        /// <summary>
        /// Bytes after the last stream that are not another stream are an error.
        /// </summary>
        [Test]
        public void TrailingGarbage_Throws()
        {
            byte[] packed = Load("hello.txt.bz2");
            byte[] longer = new byte[packed.Length + 6];
            packed.CopyTo(longer, 0);
            "junk!!"u8.CopyTo(longer.AsSpan(packed.Length));
            Assert.Throws<InvalidDataException>(() => Bzip2Decoder.Decompress(longer, new byte[64]));
        }

        /// <summary>
        /// A changed byte in the stored block CRC (bytes 10..13) is a CRC error.
        /// </summary>
        [Test]
        public void WrongBlockCrc_Throws()
        {
            byte[] packed = Load("hello.txt.bz2");
            packed[10] ^= 0x01;
            InvalidDataException e = Assert.Throws<InvalidDataException>(() => Bzip2Decoder.Decompress(packed, new byte[64]));
            Assert.That(e!.Message, Does.Contain("CRC"));
        }

        /// <summary>
        /// A changed bit in the stored stream CRC (last bytes) is a CRC error.
        /// </summary>
        [Test]
        public void WrongStreamCrc_Throws()
        {
            byte[] packed = Load("hello.txt.bz2");
            // The stream CRC sits just before the final padding; the last byte holds part of it.
            packed[packed.Length - 2] ^= 0x10;
            InvalidDataException e = Assert.Throws<InvalidDataException>(() => Bzip2Decoder.Decompress(packed, new byte[64]));
            Assert.That(e!.Message, Does.Contain("stream CRC"));
        }

        /// <summary>
        /// Every byte of the compressed data flipped in turn: the decoder either throws or (never)
        /// returns the right text. It must not return wrong bytes without an error.
        /// </summary>
        [Test]
        public void EveryFlippedByte_NeverReturnsWrongData()
        {
            byte[] original = Load("runs.bin");
            byte[] packed = Load("runs.bin.bz2");
            byte[] output = new byte[original.Length * 2];
            for (int i = 0; i < packed.Length; i++)
            {
                byte[] damaged = (byte[])packed.Clone();
                damaged[i] ^= 0x5A;
                try
                {
                    int n = Bzip2Decoder.Decompress(damaged, output);
                    Assert.That(output.AsSpan(0, n).SequenceEqual(original), Is.True, "byte " + i + " changed but decoding gave other data without an error");
                }
                catch (InvalidDataException)
                {
                    // Expected.
                }
                catch (NotSupportedException)
                {
                    // The flip set the "randomised" bit.
                }
            }
        }

        /// <summary>
        /// A stream cut short at any length is an error ("ends early"), never a short result.
        /// </summary>
        [Test]
        public void Truncated_AtEveryLength_Throws()
        {
            byte[] packed = Load("runs.bin.bz2");
            byte[] output = new byte[8192];
            for (int length = 0; length < packed.Length; length++)
            {
                Assert.Throws<InvalidDataException>(() => Bzip2Decoder.Decompress(packed.AsSpan(0, length), output), "cut at " + length);
            }
        }

        /// <summary>
        /// A destination one byte too small is an error, not a silent cut.
        /// </summary>
        [Test]
        public void DestinationTooSmall_Throws()
        {
            byte[] original = Load("runs.bin");
            Assert.Throws<InvalidDataException>(() => Bzip2Decoder.Decompress(Load("runs.bin.bz2"), new byte[original.Length - 1]));
            Assert.That(Bzip2Decoder.Decompress(Load("runs.bin.bz2"), new byte[original.Length]), Is.EqualTo(original.Length));
        }

        /// <summary>
        /// Input that does not start with "BZh" plus a digit '1'..'9' is refused.
        /// </summary>
        [Test]
        public void BadHeader_Throws()
        {
            byte[] packed = Load("hello.txt.bz2");
            packed[3] = (byte)'0';
            Assert.Throws<InvalidDataException>(() => Bzip2Decoder.Decompress(packed, new byte[64]));
            packed[3] = (byte)'9';
            packed[0] = (byte)'X';
            Assert.Throws<InvalidDataException>(() => Bzip2Decoder.Decompress(packed, new byte[64]));
        }

        /// <summary>
        /// One decoder instance used again gives the same results (its tables are rebuilt each block).
        /// </summary>
        [Test]
        public void Instance_Reuse_GivesSameResults()
        {
            Bzip2Decoder decoder = new Bzip2Decoder();
            byte[] output = new byte[300000];
            Assert.That(decoder.Decode(Load("multi.bin.bz2"), output), Is.EqualTo(250000));
            int n = decoder.Decode(Load("runs.bin.bz2"), output);
            Assert.That(output.AsSpan(0, n).SequenceEqual(Load("runs.bin")), Is.True);
        }

        /// <summary>
        /// Speed: decodes the three-block sample many times and prints output megabytes per second.
        /// </summary>
        [Test]
        [Explicit("Speed measurement, prints a number; run by name.")]
        public void Speed_MultiBlock()
        {
            byte[] packed = Load("multi.bin.bz2");
            byte[] output = new byte[300000];
            Bzip2Decoder decoder = new Bzip2Decoder();
            decoder.Decode(packed, output);
            const int Rounds = 200;
            Stopwatch watch = Stopwatch.StartNew();
            long total = 0;
            for (int i = 0; i < Rounds; i++)
            {
                total += decoder.Decode(packed, output);
            }
            watch.Stop();
            double mbPerSecond = total / 1e6 / watch.Elapsed.TotalSeconds;
            TestContext.Out.WriteLine("bzip2 decode: " + total + " bytes in " + watch.Elapsed.TotalMilliseconds.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)
                + " ms = " + mbPerSecond.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " MB/s");
        }

        private static void AssertDecodesTo(string name, byte[] expected)
        {
            byte[] output = new byte[expected.Length + 64];
            int n = Bzip2Decoder.Decompress(Load(name), output);
            Assert.That(n, Is.EqualTo(expected.Length));
            Assert.That(output.AsSpan(0, n).SequenceEqual(expected), Is.True, name + " decoded to other bytes");
        }

        private static byte[] Load(string name)
        {
            return File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory, "TestData", name));
        }
    }
}
