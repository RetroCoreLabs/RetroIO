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
            BlankImageStream stream = BlankImageStream.Create(ndfs, layoutId);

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
            byte[] streamed = new byte[array.Length];
            Assert.That(stream.Length, Is.EqualTo(array.Length));
            stream.ReadExactly(streamed);
            Assert.That(streamed.AsSpan().SequenceEqual(array), Is.True, "same bytes");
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

        // The rule tests build every layout, the biggest disks included. A 630 MB disk was held in
        // memory three or four times by one of them, and a full run stopped with OutOfMemoryException.
        [Test]
        public void TheRuleTests_OnTheBiggestDisk_DoNotHoldItInMemory()
        {
            AssertAllocatesLittle("paths", () => new EntryPathRuleTests().EveryListedEntry_HasItsFolderPathAndIsFoundByIt(new NdfsDriverProvider(), "ndfs-scsi-630m"));
            AssertAllocatesLittle("raw names", () => Passing(() => new RawDirectoryNamesRuleTests().RawNamesSeparatorsAndHeader_ReadBackAsWritten(new NdfsDriverProvider(), "ndfs-scsi-630m")));
            AssertAllocatesLittle("declared keys", () => new ExtendedAttributeRuleTests().DeclaredKeys_AreTheKeysAFileCarries(LastProvider, "ndfs-scsi-630m"));
            AssertAllocatesLittle("writable keys", () => new ExtendedAttributeRuleTests().WritableKeys_RoundTripThroughAXatFile(LastProvider, "ndfs-scsi-630m"));
            AssertAllocatesLittle("descriptions", () => new PropertyDescriptionRuleTests().EveryKey_IsDescribedOnce_AndRealValuesPassTheirChecks(LastProvider, "ndfs-scsi-630m"));
            AssertAllocatesLittle("changes in place", () => new PropertyDescriptionRuleTests().ChangeableKeys_ChangeInPlace_AndStayChangedOnTheImage(LastProvider, "ndfs-scsi-630m"));
            AssertAllocatesLittle("refusals", () => new PropertyDescriptionRuleTests().UnchangeableKeysAndBadValues_AreRefused_AndNothingChanges(LastProvider, "ndfs-scsi-630m"));
            AssertAllocatesLittle("blank", () => new BlankImageRuleTests().BlankImage_IsDetectedMountsAndTakesAFile("NDFS", "ndfs-scsi-630m"));
            AssertAllocatesLittle("release", () => new BlankImageRuleTests().DisposingTheDriver_ClosesTheImageFile("NDFS", "ndfs-scsi-630m"));
        }

        // The NDFS provider is the last one in the providers of ExtendedAttributeRuleTests and
        // PropertyDescriptionRuleTests; a wrong number fails, the layout is not known to any other.
        private const int LastProvider = 13;

        private static void Passing(Action test)
        {
            try
            {
                test();
            }
            catch (SuccessException)
            {
                // Assert.Pass: the format does not offer raw names.
            }
        }

        private static void AssertAllocatesLittle(string what, Action test)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            test();
            long used = GC.GetAllocatedBytesForCurrentThread() - before;
            TestContext.Out.WriteLine(what + ": " + used);
            Assert.That(used, Is.LessThan(64L * 1024 * 1024), what + ": bytes allocated");
        }
    }
}
