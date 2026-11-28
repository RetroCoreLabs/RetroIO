//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Ndfs.Drivers;

namespace RetroIO.Tests
{
    /// <summary>
    /// A blank image written to a stream: the same bytes as the array form, and for NDFS without
    /// holding the whole disk in memory (a 601 MB SCSI disk ran a test run out of memory).
    /// </summary>
    [TestFixture]
    public class BlankImageStreamTests
    {
        private static IEnumerable<TestCaseData> NdfsLayouts()
        {
            NdfsDriverProvider ndfs = new NdfsDriverProvider();
            IReadOnlyList<BlankImageLayout> layouts = ndfs.BlankLayouts;
            for (int i = 0; i < layouts.Count; i++)
            {
                yield return new TestCaseData(layouts[i].Id).SetName("Stream " + layouts[i].Id);
            }
        }

        [TestCaseSource(nameof(NdfsLayouts))]
        public void Ndfs_StreamForm_GivesTheSameBytesAsTheArrayForm(string layoutId)
        {
            IBlankImageProvider ndfs = new NdfsDriverProvider();
            Dictionary<string, string> options = new Dictionary<string, string>();
            MemoryStream stream = new MemoryStream();
            ndfs.CreateBlank(layoutId, options, stream);

            // Over 200 MB the array form is not made: two copies of a 601 MB disk are the memory
            // load this stream form exists to avoid. The streamed disk must still mount and list.
            if (stream.Length > 200L * 1024 * 1024)
            {
                stream.Position = 0;
                IFileSystemDriver driver = ndfs.Mount(stream, true, layoutId);
                Assert.That(driver.ListDirectory("/").Length, Is.GreaterThan(0), "the streamed disk lists its users");
                return;
            }

            byte[] array = ndfs.CreateBlank(layoutId, options);
            Assert.That(stream.Length, Is.EqualTo(array.Length));
            Assert.That(stream.GetBuffer().AsSpan(0, array.Length).SequenceEqual(array), Is.True, "same bytes");
        }

        [Test]
        public void Ndfs_TheBiggestDisk_IsWrittenWithoutHoldingItInMemory()
        {
            IBlankImageProvider ndfs = new NdfsDriverProvider();
            string path = Path.Combine(Path.GetTempPath(), "retroio-blank-" + Guid.NewGuid().ToString("N") + ".img");
            try
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                using (FileStream file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                {
                    ndfs.CreateBlank("ndfs-scsi-630m", new Dictionary<string, string>(), file);
                }

                long used = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(new FileInfo(path).Length, Is.GreaterThan(600L * 1024 * 1024));
                Assert.That(used, Is.LessThan(64L * 1024 * 1024), "bytes allocated to write the disk");
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
