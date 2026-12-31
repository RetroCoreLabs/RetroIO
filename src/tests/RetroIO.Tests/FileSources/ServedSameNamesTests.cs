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
using Microsoft.Extensions.Hosting;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Formats.Drivers;
using RetroIO.Storage.Providers;

namespace RetroIO.Tests.FileSources
{
    /// <summary>
    /// A Commodore disk with files and folders of the same name, served through <see cref="FileSourceFileSystemBackend"/>: each name in
    /// the list must lead to its own file, because a client of a file server has nothing but that name.
    /// </summary>
    [TestFixture]
    public sealed class ServedSameNamesTests
    {
        // Distinct from the other TNFS test ports (16666, 16667, 16690 to 16692).
        private const int Port = 16693;

        private string _root = null!;
        private string _temp = null!;

        [SetUp]
        public void MakePaths()
        {
            string own = Guid.NewGuid().ToString("N");
            _root = Path.Combine(Path.GetTempPath(), "retroio-same-root-" + own).Replace('\\', '/');
            _temp = Path.Combine(Path.GetTempPath(), "retroio-same-temp-" + own);
            Directory.CreateDirectory(_temp);
        }

        [TearDown]
        public void RemoveTemp()
        {
            Assert.That(Directory.GetFiles(_temp), Is.Empty, "every temporary copy is deleted when its stream closes");
            Directory.Delete(_temp);
        }

        [Test]
        public void EachListedPath_ReadsItsOwnFile()
        {
            using IFileSource disk = Floppy();
            FileSourceFileSystemBackend backend = new FileSourceFileSystemBackend(disk, _root, _temp);
            List<string> paths = List(backend, _root);
            Assert.That(paths, Is.EqualTo(new[] { _root + "/SAME{1}", _root + "/SAME{2}", _root + "/OTHER" }));
            Assert.That(Read(backend, paths[0]), Is.EqualTo("first"));
            Assert.That(Read(backend, paths[1]), Is.EqualTo("the second"));
            Assert.That(Read(backend, paths[2]), Is.EqualTo("other"));

            backend.DeleteFile(SystemSecurityContext.Instance, paths[1]);
            Assert.That(List(backend, _root), Is.EqualTo(new[] { _root + "/SAME", _root + "/OTHER" }));
            Assert.That(Read(backend, _root + "/SAME"), Is.EqualTo("first"));
        }

        // The list of a folder can be asked for with its own path, in other letters, or with the name alone, which is the first folder.
        [TestCase("/NATIVE1/SUB1{1}", "first")]
        [TestCase("/NATIVE1/SUB1{2}", "the second")]
        [TestCase("/native1/sub1{2}/", "the second")]
        [TestCase("/NATIVE1/SUB1", "first")]
        public void FilesInFoldersOfTheSameName_AreTheRightOnes(string folder, string expected)
        {
            using IFileSource disk = HardDisk();
            FileSourceFileSystemBackend backend = new FileSourceFileSystemBackend(disk, _root, _temp);
            List<string> paths = List(backend, _root + folder);
            string start = _root + folder.TrimEnd('/');
            Assert.That(paths, Is.EqualTo(new[] { start + "/SAME{1}", start + "/SAME{2}" }));
            Assert.That(Read(backend, paths[0]), Is.EqualTo("no"));
            Assert.That(Read(backend, paths[1]), Is.EqualTo(expected));
        }

        [Test]
        [Category("RealNetwork")]
        public async Task OverTnfs_EachFileIsReadByTheNameInTheList()
        {
            using IFileSource disk = Floppy();
            using IHost host = FileSourceFileSystemBackendTests.Server(new FileSourceFileSystemBackend(disk, _root, _temp), _root, Port);
            await host.StartAsync();
            using (IFileSource client = await FileSourceFileSystemBackendTests.OpenAsync(Port))
            {
                IReadOnlyList<FileMetadata> list = await client.ListAsync("/");
                List<string> texts = new List<string>();
                for (int i = 0; i < list.Count; i++)
                {
                    using StreamReader reader = new StreamReader(await client.OpenReadAsync("/" + list[i].Name), Encoding.ASCII);
                    texts.Add(await reader.ReadToEndAsync());
                }

                Assert.That(texts, Is.EquivalentTo(new[] { "first", "the second", "other" }));
            }

            await host.StopAsync();
        }

        private static IFileSource Floppy()
        {
            return Disk(new CommodoreDiskDriverProvider(), "cbm-d64", driver =>
            {
                Write(driver, "/SAME", "first");
                Write(driver, "/SAMX", "the second");
                Write(driver, "/OTHER", "other");
            });
        }

        private static IFileSource HardDisk()
        {
            return Disk(new CmdHdDriverProvider(), "cmd-hd", driver =>
            {
                string[] folders = { "/NATIVE1/SUB1", "/NATIVE1/SUBX" };
                for (int i = 0; i < folders.Length; i++)
                {
                    driver.CreateDirectory(folders[i]);
                    Write(driver, folders[i] + "/SAME", "no");
                    Write(driver, folders[i] + "/SAMX", i == 0 ? "first" : "the second");
                }
            });
        }

        private static void Write(IFileSystemDriver driver, string path, string text) => driver.WriteFile(path, Encoding.ASCII.GetBytes(text));

        // No Commodore drive and no call here makes the same name twice, so the names are made the same in the bytes of the disk.
        private static IFileSource Disk<T>(T provider, string layout, Action<IFileSystemDriver> fill)
            where T : IFileSystemDriverProvider, IBlankImageProvider
        {
            using MemoryStream stream = new MemoryStream();
            stream.Write(provider.CreateBlank(layout, new Dictionary<string, string>()));
            stream.Position = 0;
            IFileSystemDriver writer = provider.Mount(stream, false, layout);
            fill(writer);
            writer.Dispose();
            byte[] bytes = stream.ToArray();
            Replace(bytes, "SAMX"u8, "SAME"u8);
            Replace(bytes, "SUBX"u8, "SUB1"u8);
            return new DriverFileSource(provider.Mount(new MemoryStream(bytes), false, layout), "disk", string.Empty, false);
        }

        private static void Replace(Span<byte> bytes, ReadOnlySpan<byte> old, ReadOnlySpan<byte> name)
        {
            for (int at = bytes.IndexOf(old); at >= 0; at = bytes.IndexOf(old))
            {
                name.CopyTo(bytes.Slice(at));
            }
        }

        private static List<string> List(FileSourceFileSystemBackend backend, string folder)
        {
            return new List<string>(backend.EnumerateFileSystemEntries(SystemSecurityContext.Instance, folder));
        }

        private static string Read(FileSourceFileSystemBackend backend, string path)
        {
            using StreamReader reader = new StreamReader(backend.OpenFile(SystemSecurityContext.Instance, path, FileMode.Open, FileAccess.Read), Encoding.ASCII);
            return reader.ReadToEnd();
        }
    }
}
