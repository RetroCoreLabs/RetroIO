//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Tests.FileSources
{
    /// <summary>
    /// Nothing outside a host folder source can be reached: not with dot-dot, and not in a sibling
    /// folder whose name starts with the folder's own name.
    /// </summary>
    /// <remarks>
    /// Carried over from the old host-folder volume provider's tests when it was removed; the
    /// sibling case is a past bug, where the check was a plain "starts with" on the full path, so
    /// root/../rootX counted as inside root.
    /// </remarks>
    [TestFixture]
    public class LocalFolderPathTests
    {
        private string _parent = null!;
        private string _sibling = null!;
        private LocalFolderFileSource _source = null!;

        [SetUp]
        public void SetUp()
        {
            _parent = Path.Combine(Path.GetTempPath(), "retroio-folder-path-" + Guid.NewGuid().ToString("N"));
            string root = Path.Combine(_parent, "root");
            _sibling = Path.Combine(_parent, "rootX");
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(_sibling);
            File.WriteAllText(Path.Combine(root, "inside.txt"), "inside");
            File.WriteAllText(Path.Combine(_sibling, "secret.txt"), "outside the folder");
            _source = new LocalFolderFileSource(root, false);
        }

        [TearDown]
        public void TearDown()
        {
            _source.Dispose();
            Directory.Delete(_parent, recursive: true);
        }

        [Test]
        public async Task AFileInside_Reads()
        {
            using Stream s = await _source.OpenReadAsync("/inside.txt");
            using StreamReader reader = new StreamReader(s, Encoding.UTF8);
            Assert.That(await reader.ReadToEndAsync(), Is.EqualTo("inside"));
        }

        [TestCase("/../rootX/secret.txt")]
        [TestCase("/../../etc/passwd")]
        [TestCase("/a/../../rootX/secret.txt")]
        public async Task APathOutside_ReadsNothingOutside(string path)
        {
            // Either refused, or read as a path inside the folder (where there is no such file).
            try
            {
                using Stream s = await _source.OpenReadAsync(path);
                using StreamReader reader = new StreamReader(s, Encoding.UTF8);
                Assert.That(await reader.ReadToEndAsync(), Is.Not.EqualTo("outside the folder"));
            }
            catch (FileSourceException)
            {
            }
        }

        [Test]
        public void AWriteIntoTheSibling_ChangesNothingThere()
        {
            try
            {
                _source.WriteAsync("/../rootX/new.txt", new MemoryStream(new byte[] { 1 })).GetAwaiter().GetResult();
            }
            catch (FileSourceException)
            {
            }

            Assert.That(File.Exists(Path.Combine(_sibling, "new.txt")), Is.False);
        }
    }
}
