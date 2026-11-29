//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Azure.Storage.Blobs;
using NUnit.Framework;
using RetroIO.Storage.Azure;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Tests.FileSources
{
    /// <summary>
    /// The registry of kinds, the local folder source, and the Azure source on the Azurite emulator.
    /// </summary>
    [TestFixture]
    public class MoreFileSourceTests
    {
        private string _folder = null!;

        [SetUp]
        public void MakeFolder()
        {
            _folder = Path.Combine(Path.GetTempPath(), "retroio-local-filesource-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_folder, "sub"));
            File.WriteAllText(Path.Combine(_folder, "a.txt"), "alpha");
        }

        [TearDown]
        public void RemoveFolder()
        {
            Directory.Delete(_folder, recursive: true);
        }

        [Test]
        public void TheRegistry_HoldsEveryKindOnce_AndAzureIsNotOfferedToAFileManager()
        {
            FileSourceKindRegistry registry = new FileSourceKindRegistry();
            FileSourceKinds.AddTo(registry);
            AzureBlobFileSourceKind.AddTo(registry);
            string ids = string.Empty;
            string offered = string.Empty;
            for (int i = 0; i < registry.Kinds.Count; i++)
            {
                ids += registry.Kinds[i].Id + " ";
                if (registry.Kinds[i].OfferInFileManager)
                {
                    offered += registry.Kinds[i].Id + " ";
                }
            }

            Assert.That(ids, Is.EqualTo("local ftp ftps sftp tnfs econet zip cosmos azure "));
            Assert.That(offered, Is.EqualTo("local ftp ftps sftp tnfs econet zip cosmos "));
            Assert.That(registry.Find("TNFS"), Is.Not.Null, "found without regard to case");
            Assert.Throws<ArgumentException>(() => registry.Add(new TnfsFileSourceKind()), "a second kind with the same id is refused");

            // Every kind's settings are described: a label and a description each.
            for (int i = 0; i < registry.Kinds.Count; i++)
            {
                IReadOnlyList<OptionDescription> options = registry.Kinds[i].ConnectionOptions;
                for (int j = 0; j < options.Count; j++)
                {
                    Assert.That(options[j].Label, Is.Not.Empty, registry.Kinds[i].Id + "." + options[j].Id);
                    Assert.That(options[j].Description, Is.Not.Empty, registry.Kinds[i].Id + "." + options[j].Id);
                }
            }
        }

        [Test]
        public async Task TheLocalFolder_ReadsWritesAndRefuses_LikeEveryOtherSource()
        {
            using IFileSource source = await new LocalFolderFileSourceKind().OpenAsync(new Dictionary<string, string> { { "path", _folder } });
            IReadOnlyList<FileMetadata> top = await source.ListAsync("/");
            Assert.That(top.Count, Is.EqualTo(2));

            await source.WriteAsync("/sub/b.bin", new MemoryStream(new byte[] { 9, 8, 7 }));
            Assert.That(File.ReadAllBytes(Path.Combine(_folder, "sub", "b.bin")), Is.EqualTo(new byte[] { 9, 8, 7 }));
            await source.RenameAsync("/sub/b.bin", "/sub/c.bin");
            Assert.That((await source.GetEntryAsync("/sub/c.bin"))!.Size, Is.EqualTo(3));
            Assert.That(await source.GetEntryAsync("/sub/b.bin"), Is.Null);

            FileSourceException? error = Assert.ThrowsAsync<FileSourceException>(() => source.RenameAsync("/sub/c.bin", "/a.txt"));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.AlreadyExists), "a rename never replaces another file");
            error = Assert.ThrowsAsync<FileSourceException>(() => source.DeleteAsync("/nothing"));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.NotFound));
            error = Assert.ThrowsAsync<FileSourceException>(() => source.DeleteFolderAsync("/sub"));
            Assert.That(Directory.Exists(Path.Combine(_folder, "sub")), Is.True, "a folder that is not empty is not deleted");
            Assert.Throws<FileSourceException>(() => source.ListAsync("/../x"), "nothing outside the folder");

            using IFileSource readOnly = await new LocalFolderFileSourceKind().OpenAsync(new Dictionary<string, string> { { "path", _folder }, { "read_only", "true" } });
            error = Assert.ThrowsAsync<FileSourceException>(() => readOnly.DeleteAsync("/a.txt"));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.ReadOnly));
            Assert.That(File.Exists(Path.Combine(_folder, "a.txt")), Is.True);

            error = Assert.ThrowsAsync<FileSourceException>(() => new LocalFolderFileSourceKind().OpenAsync(new Dictionary<string, string> { { "path", Path.Combine(_folder, "missing") } }));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.NotFound));
        }

        [Test]
        public async Task Azure_OnTheEmulator_WritesListsReadsAndDeletes()
        {
            AzuriteSupport.SkipIfUnavailable();
            string container = "fs" + Guid.NewGuid().ToString("N").Substring(0, 12);
            BlobContainerClient made = new BlobContainerClient("UseDevelopmentStorage=true", container);
            await made.CreateAsync();
            try
            {
                Dictionary<string, string> options = new Dictionary<string, string> { { "connection_string", "UseDevelopmentStorage=true" }, { "container", container } };
                using IFileSource source = await new AzureBlobFileSourceKind().OpenAsync(options);
                await source.WriteAsync("/dir/x.txt", new MemoryStream(Encoding.ASCII.GetBytes("blob")));
                IReadOnlyList<FileMetadata> top = await source.ListAsync("/");
                Assert.That(top.Count, Is.EqualTo(1));
                Assert.That(top[0].IsDirectory, Is.True, "the part before the slash shows as a folder");
                IReadOnlyList<FileMetadata> inner = await source.ListAsync("/dir");
                Assert.That(inner[0].Path, Is.EqualTo("/dir/x.txt"));
                Assert.That(inner[0].Size, Is.EqualTo(4));
                using (Stream s = await source.OpenReadAsync("/dir/x.txt"))
                using (StreamReader r = new StreamReader(s))
                {
                    Assert.That(await r.ReadToEndAsync(), Is.EqualTo("blob"));
                }

                Assert.That((await source.GetEntryAsync("/dir"))!.IsDirectory, Is.True);
                await source.DeleteAsync("/dir/x.txt");
                FileSourceException? error = Assert.ThrowsAsync<FileSourceException>(() => source.DeleteAsync("/dir/x.txt"));
                Assert.That(error!.Error, Is.EqualTo(FileSourceError.NotFound));
                error = Assert.ThrowsAsync<FileSourceException>(() => source.ListAsync("/dir"));
                Assert.That(error!.Error, Is.EqualTo(FileSourceError.NotFound), "the folder went with its last file");

                options["container"] = "nosuch" + container;
                error = Assert.ThrowsAsync<FileSourceException>(() => new AzureBlobFileSourceKind().OpenAsync(options));
                Assert.That(error!.Error, Is.EqualTo(FileSourceError.NotFound));
            }
            finally
            {
                await made.DeleteIfExistsAsync();
            }
        }
    }
}
