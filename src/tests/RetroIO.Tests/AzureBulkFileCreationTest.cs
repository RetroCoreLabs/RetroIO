//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Azure.Storage.Blobs;
using NUnit.Framework;
using RetroIO.Storage.Azure;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Tests
{
    /// <summary>
    /// A hundred files through the Azure file source on the Azurite emulator: written into nested
    /// folders in several sizes, listed folder by folder, and read back byte for byte.
    /// </summary>
    [TestFixture]
    [Category("Azure")]
    [Category("BulkTest")]
    public class AzureBulkFileCreationTest
    {
        private const string AzuriteConnectionString = "UseDevelopmentStorage=true";

        private string _container = null!;

        /// <summary>
        /// Makes sure Azurite is running before any test in this fixture executes.
        /// </summary>
        /// <remarks>
        /// Starts the emulator if it is not already up, and skips the whole fixture if it cannot
        /// be started - a missing emulator is a missing prerequisite, not a defect in RetroIO.
        /// An emulator the developer started is used as-is and left running afterwards.
        /// </remarks>
        [OneTimeSetUp]
        public void EnsureAzuriteIsRunning()
        {
            AzuriteSupport.SkipIfUnavailable();
        }

        [SetUp]
        public void NameTheContainer()
        {
            // A fresh container each run, so nothing left from an earlier run is counted. The source
            // opens only a container that is there, so the test makes it.
            _container = "retroio-bulk-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            new BlobContainerClient(AzuriteConnectionString, _container).Create();
        }

        [TearDown]
        public void RemoveTheContainer()
        {
            new BlobContainerClient(AzuriteConnectionString, _container).DeleteIfExists();
        }

        [Test]
        public async Task AHundredFiles_InNestedFolders_ListAndReadBackExactly()
        {
            using AzureBlobFileSource source = await AzureBlobFileSource.OpenAsync(AzuriteConnectionString, _container, readOnly: false);
            Random random = new Random(42);
            Dictionary<string, byte[]> written = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            int[] sizes = { 0, 1, 255, 1000, 4096, 65537 };
            for (int i = 0; i < 100; i++)
            {
                string folder = "/disk" + (i % 5) + "/sub" + (i % 3);
                byte[] data = new byte[sizes[i % sizes.Length]];
                random.NextBytes(data);
                string path = folder + "/FILE" + i.ToString("D3", System.Globalization.CultureInfo.InvariantCulture) + ".BIN";
                await source.WriteAsync(path, new MemoryStream(data));
                written[path] = data;
            }

            int listed = 0;
            for (int d = 0; d < 5; d++)
            {
                for (int s = 0; s < 3; s++)
                {
                    IReadOnlyList<FileMetadata> entries = await source.ListAsync("/disk" + d + "/sub" + s);
                    for (int e = 0; e < entries.Count; e++)
                    {
                        Assert.That(entries[e].IsDirectory, Is.False);
                        listed++;
                    }
                }
            }

            Assert.That(listed, Is.EqualTo(100), "every file is listed once, in its own folder");
            Assert.That((await source.ListAsync("/")).Count, Is.EqualTo(5), "the five top folders");

            using IEnumerator<KeyValuePair<string, byte[]>> each = written.GetEnumerator();
            while (each.MoveNext())
            {
                using Stream back = await source.OpenReadAsync(each.Current.Key);
                using MemoryStream copy = new MemoryStream();
                await back.CopyToAsync(copy);
                Assert.That(copy.ToArray(), Is.EqualTo(each.Current.Value), each.Current.Key);
            }
        }

        /// <summary>
        /// An empty folder is kept by its .keep marker: made, listed with nothing in it, refused for
        /// delete while a file is in it, and gone once deleted. The marker is never listed.
        /// </summary>
        /// <returns>
        /// A task that ends when the test has run.
        /// </returns>
        [Test]
        public async Task AFolder_IsKeptByItsMarker_AndDeletedOnlyWhenEmpty()
        {
            using AzureBlobFileSource source = await AzureBlobFileSource.OpenAsync(AzuriteConnectionString, _container, readOnly: false);
            Assert.That((source.Describe().Abilities & DriverCapabilities.CreateDirectory) != 0, Is.True, "folders are offered");

            await source.CreateFolderAsync("/EMPTY");
            FileMetadata? entry = await source.GetEntryAsync("/EMPTY");
            Assert.That(entry, Is.Not.Null);
            Assert.That(entry!.IsDirectory, Is.True);
            Assert.That((await source.ListAsync("/EMPTY")).Count, Is.EqualTo(0), "the marker is not listed");
            IReadOnlyList<FileMetadata> top = await source.ListAsync("/");
            Assert.That(top.Count, Is.EqualTo(1));
            Assert.That(top[0].IsDirectory, Is.True);

            FileSourceException? again = Assert.ThrowsAsync<FileSourceException>(() => source.CreateFolderAsync("/EMPTY"));
            Assert.That(again!.Error, Is.EqualTo(FileSourceError.AlreadyExists));

            await source.WriteAsync("/EMPTY/A.TXT", new MemoryStream(new byte[] { 1 }));
            Assert.ThrowsAsync<FileSourceException>(() => source.DeleteFolderAsync("/EMPTY"), "not empty");
            await source.DeleteAsync("/EMPTY/A.TXT");

            await source.DeleteFolderAsync("/EMPTY");
            Assert.That(await source.GetEntryAsync("/EMPTY"), Is.Null);
            FileSourceException? gone = Assert.ThrowsAsync<FileSourceException>(() => source.DeleteFolderAsync("/EMPTY"));
            Assert.That(gone!.Error, Is.EqualTo(FileSourceError.NotFound));
        }
    }
}
