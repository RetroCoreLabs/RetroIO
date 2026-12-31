//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Core.Utilities;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// A <c>#</c> starts a partition after an image name, but a file or folder name may hold one too.
    /// </summary>
    [TestFixture]
    public sealed class PathCleanerPartitionTests
    {
        [TestCase("file:///images/disk.img", "/images/disk.img", null)]
        [TestCase("bsd:///images/disk.img#a", "/images/disk.img", "a")]
        [TestCase("file:///images/disk.img#0", "/images/disk.img", "0")]
        [TestCase("file:///images/disk.hdf#DH0", "/images/disk.hdf", "DH0")]
        [TestCase("file:///images/disk.img#raw", "/images/disk.img", "raw")]
        [TestCase("file:///images/Game #1.d64", "/images/Game #1.d64", null)]
        [TestCase("file:///images/Game #1.d64#a", "/images/Game #1.d64", "a")]
        [TestCase("file:///Set #2/disk.img", "/Set #2/disk.img", null)]
        [TestCase("file:///Set #2/disk.img#b", "/Set #2/disk.img", "b")]
        [TestCase("file:///work/C#", "/work/C#", null)]
        public void OnlyAPartitionNameAfterTheLastMark_IsAPartition(string uri, string path, string? partition)
        {
            PathCleaner.SplitPartition(uri, out string foundPath, out string? foundPartition);
            Assert.That(foundPath.Replace('\\', '/'), Is.EqualTo(path));
            Assert.That(foundPartition, Is.EqualTo(partition));
            Assert.That(PathCleaner.ExtractFilePathFromUri(uri).Replace('\\', '/'), Is.EqualTo(path));
        }

        [Test]
        public void AFolderThatExists_IsAPath_EvenWhenItsEndCouldBeAPartition()
        {
            string folder = Path.Combine(Directory.CreateTempSubdirectory("retroio_hash_").FullName, "Disk #1");
            Directory.CreateDirectory(folder);
            try
            {
                Assert.That(PathCleaner.ExtractFilePathFromUri("file:///" + folder.TrimStart('/')), Is.EqualTo(folder));
            }
            finally
            {
                Directory.Delete(Path.GetDirectoryName(folder)!, recursive: true);
            }
        }
    }
}
