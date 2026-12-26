//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Local.BSD.Partitions;
using RetroIO.Storage.Local.MBR.Partitions;
using RetroIO.Storage.Local.Sun.Partitions;

namespace RetroIO.Storage.Local.Tests
{
    /// <summary>
    /// The three partition finders report a disk image they cannot read as an error, and an image
    /// that simply has no table of theirs as no partitions.
    /// </summary>
    /// <remarks>
    /// BUGS.md, "partition finders hide read errors" (2026-12-24): each finder caught every
    /// exception and returned an empty list, so an image held open by another program read as
    /// "no partitions" and the caller went on as if the disk were blank.
    /// </remarks>
    [TestFixture]
    public sealed class PartitionFinderReadErrorTests
    {
        [Test]
        public void Bsd_ImageHeldByAnotherProgram_ReportsTheError()
        {
            WithLockedImage(path => Assert.Throws<IOException>(() => BsdPartitionManager.DetectFromFile(path)));
        }

        [Test]
        public void Mbr_ImageHeldByAnotherProgram_ReportsTheError()
        {
            WithLockedImage(path => Assert.Throws<IOException>(() => MbrPartitionManager.DetectFromFile(path)));
        }

        [Test]
        public void Sun_StreamThatFailsToRead_ReportsTheError()
        {
            using FailingStream image = new FailingStream(4096);
            Assert.Throws<IOException>(() => SunPartitionManager.Detect(image, "failing.img"));
        }

        [Test]
        public void AllThree_BlankImage_FindNothing()
        {
            WithImage(new byte[4096], path =>
            {
                Assert.That(BsdPartitionManager.DetectFromFile(path), Is.Empty);
                Assert.That(MbrPartitionManager.DetectFromFile(path), Is.Empty);
                Assert.That(SunPartitionManager.DetectFromFile(path), Is.Empty);
            });
        }

        [Test]
        public void AllThree_ImageTooShortForAnyLabel_FindNothing()
        {
            WithImage(new byte[100], path =>
            {
                Assert.That(BsdPartitionManager.DetectFromFile(path), Is.Empty);
                Assert.That(MbrPartitionManager.DetectFromFile(path), Is.Empty);
                Assert.That(SunPartitionManager.DetectFromFile(path), Is.Empty);
            });
        }

        [Test]
        public void AllThree_ImageNotAWholeNumberOfSectors_FindNothing()
        {
            // The size of a .d64: 683 blocks of 256 bytes.
            WithImage(new byte[174848], path =>
            {
                Assert.That(BsdPartitionManager.DetectFromFile(path), Is.Empty);
                Assert.That(MbrPartitionManager.DetectFromFile(path), Is.Empty);
                Assert.That(SunPartitionManager.DetectFromFile(path), Is.Empty);
                Assert.That(RetroIO.Storage.Core.PartitionDetector.DetectFromFile(path).HasPartitions, Is.False);
            });
        }

        [Test]
        public void PcPartitions_AreShownFrom1_AndOpenedFrom0_ByBothSearches()
        {
            byte[] image = new byte[64 * 512];
            RetroIO.Storage.Local.MBR.Structures.MbrPartitionTable.CreateWithSinglePartition(64, 0x01).CopyTo(image, 0);
            WithImage(image, path =>
            {
                RetroIO.Storage.Core.PartitionMetadata[] found =
                {
                    RetroIO.Storage.Core.PartitionDetector.DetectFromFile(path).Partitions[0],
                    RetroIO.Storage.Local.Partitions.PartitionDetectionService.DetectPartitions(path)[0],
                };
                for (int i = 0; i < found.Length; i++)
                {
                    Assert.That(found[i].DisplayText, Does.StartWith("1 - FAT12"));
                    Assert.That(found[i].Id, Is.EqualTo("0"));
                    Assert.That(found[i].RecommendedUrn, Does.EndWith("#0"));
                }
            });
        }

        [Test]
        public void AllThree_MissingFile_FindNothing()
        {
            string path = Path.Combine(Path.GetTempPath(), "retroio-no-such-" + Guid.NewGuid().ToString("N") + ".img");
            Assert.That(BsdPartitionManager.DetectFromFile(path), Is.Empty);
            Assert.That(MbrPartitionManager.DetectFromFile(path), Is.Empty);
            Assert.That(SunPartitionManager.DetectFromFile(path), Is.Empty);
        }

        private static void WithImage(byte[] content, Action<string> body)
        {
            string path = Path.Combine(Path.GetTempPath(), "retroio-finder-" + Guid.NewGuid().ToString("N") + ".img");
            File.WriteAllBytes(path, content);
            try
            {
                body(path);
            }
            finally
            {
                File.Delete(path);
            }
        }

        private static void WithLockedImage(Action<string> body)
        {
            WithImage(new byte[4096], path =>
            {
                // Held with no sharing, the way another program holding the image would.
                using FileStream held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                body(path);
            });
        }

        /// <summary>
        /// A seekable stream of a given length whose every read fails, like a disk that cannot be read.
        /// </summary>
        private sealed class FailingStream : Stream
        {
            private readonly long _length;
            private long _position;

            public FailingStream(long length)
            {
                _length = length;
            }

            public override bool CanRead => true;

            public override bool CanSeek => true;

            public override bool CanWrite => false;

            public override long Length => _length;

            public override long Position
            {
                get => _position;
                set => _position = value;
            }

            public override void Flush()
            {
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                throw new IOException("The test image cannot be read.");
            }

            public override long Seek(long offset, SeekOrigin origin)
            {
                _position = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.Current ? _position + offset : _length + offset;
                return _position;
            }

            public override void SetLength(long value)
            {
                throw new NotSupportedException();
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                throw new NotSupportedException();
            }
        }
    }
}
