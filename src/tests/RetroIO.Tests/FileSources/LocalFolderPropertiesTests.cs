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
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Tests.FileSources
{
    /// <summary>
    /// A folder on this computer shows and changes its own file flags (read-only, hidden) and dates
    /// (created, last written, last read), and still keeps other sources' properties in side files.
    /// </summary>
    [TestFixture]
    public class LocalFolderPropertiesTests
    {
        private string _folder = null!;

        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(Path.GetTempPath(), "retroio-local-props-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
            File.WriteAllText(Path.Combine(_folder, "A.TXT"), "hello");
        }

        [TearDown]
        public void TearDown()
        {
            string file = Path.Combine(_folder, "A.TXT");
            if (File.Exists(file))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(_folder, recursive: true);
        }

        /// <summary>
        /// The description names the five keys, each changeable (hidden only on Windows), and marks them
        /// as the host's own, so the source does not count as holding other sources' properties.
        /// </summary>
        [Test]
        public void TheDescription_NamesTheFlagsAndDates_AsTheHostsOwn()
        {
            using LocalFolderFileSource source = new LocalFolderFileSource(_folder, readOnly: false);
            FileSystemCapabilities caps = source.Describe().Properties;

            Assert.That(caps.SupportedPropertyKeys, Is.EqualTo(new[] { LocalFolderFileSource.ReadOnlyKey, LocalFolderFileSource.HiddenKey, LocalFolderFileSource.CreatedKey, LocalFolderFileSource.LastWrittenKey, LocalFolderFileSource.LastReadKey }));
            Assert.That(caps.HostPropertiesOnly, Is.True);
            Assert.That(caps.HoldsForeignProperties, Is.False);
            Assert.That(caps.Describe(LocalFolderFileSource.ReadOnlyKey)!.Kind, Is.EqualTo(OptionKind.Flag));
            Assert.That(caps.Describe(LocalFolderFileSource.CreatedKey)!.Kind, Is.EqualTo(OptionKind.Date));
            Assert.That(caps.Describe(LocalFolderFileSource.LastWrittenKey)!.CanChange, Is.True);
            Assert.That(caps.Describe(LocalFolderFileSource.HiddenKey)!.CanChange, Is.EqualTo(OperatingSystem.IsWindows()));
        }

        /// <summary>
        /// A read-only source describes every key as not changeable, and refuses a change.
        /// </summary>
        [Test]
        public void AReadOnlySource_ChangesNothing()
        {
            using LocalFolderFileSource source = new LocalFolderFileSource(_folder, readOnly: true);
            FileSystemCapabilities caps = source.Describe().Properties;
            Assert.That(caps.WritablePropertyKeys, Is.Empty);

            FileSourceException error = Assert.ThrowsAsync<FileSourceException>(() => source.SetPropertiesAsync("/A.TXT", new Dictionary<string, string> { { LocalFolderFileSource.ReadOnlyKey, "true" } }))!;
            Assert.That(error.Error, Is.EqualTo(FileSourceError.ReadOnly));
        }

        /// <summary>
        /// The flags and dates read back as the host holds them.
        /// </summary>
        [Test]
        public async Task ThePropertiesRead_AsTheHostHoldsThem()
        {
            string file = Path.Combine(_folder, "A.TXT");
            DateTime written = new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Local);
            File.SetLastWriteTime(file, written);
            File.SetAttributes(file, FileAttributes.ReadOnly);
            using LocalFolderFileSource source = new LocalFolderFileSource(_folder, readOnly: false);

            IReadOnlyDictionary<string, string> bag = await source.GetPropertiesAsync("/A.TXT");

            Assert.That(bag[LocalFolderFileSource.ReadOnlyKey], Is.EqualTo("true"));
            Assert.That(bag[LocalFolderFileSource.HiddenKey], Is.EqualTo("false"));
            Assert.That(bag[LocalFolderFileSource.LastWrittenKey], Is.EqualTo("2001-02-03T04:05:06"));
            Assert.That(bag.ContainsKey(LocalFolderFileSource.CreatedKey), Is.True);
            Assert.That(bag.ContainsKey(LocalFolderFileSource.LastReadKey), Is.True);
        }

        /// <summary>
        /// A change of the dates and the read-only flag in one call lands on the file: the dates are
        /// written before the flag is set, so a read-only result still gets its new dates.
        /// </summary>
        [Test]
        public async Task DatesAndReadOnly_ChangeTogether()
        {
            using LocalFolderFileSource source = new LocalFolderFileSource(_folder, readOnly: false);
            await source.SetPropertiesAsync("/A.TXT", new Dictionary<string, string>
            {
                { LocalFolderFileSource.LastWrittenKey, "1999-12-31T23:59:58" },
                { LocalFolderFileSource.CreatedKey, "1999-01-01T00:00:00" },
                { LocalFolderFileSource.ReadOnlyKey, "true" },
            });

            string file = Path.Combine(_folder, "A.TXT");
            Assert.That(File.GetLastWriteTime(file), Is.EqualTo(new DateTime(1999, 12, 31, 23, 59, 58)));
            Assert.That((File.GetAttributes(file) & FileAttributes.ReadOnly) != 0, Is.True);
            if (OperatingSystem.IsWindows())
            {
                Assert.That(File.GetCreationTime(file), Is.EqualTo(new DateTime(1999, 1, 1)));
            }

            // A read-only file can still get a new date, and be made writable again.
            await source.SetPropertiesAsync("/A.TXT", new Dictionary<string, string>
            {
                { LocalFolderFileSource.LastWrittenKey, "2000-06-01T12:00:00" },
            });
            Assert.That(File.GetLastWriteTime(file), Is.EqualTo(new DateTime(2000, 6, 1, 12, 0, 0)));
            Assert.That((File.GetAttributes(file) & FileAttributes.ReadOnly) != 0, Is.True);

            await source.SetPropertiesAsync("/A.TXT", new Dictionary<string, string> { { LocalFolderFileSource.ReadOnlyKey, "false" } });
            Assert.That((File.GetAttributes(file) & FileAttributes.ReadOnly) != 0, Is.False);
        }

        /// <summary>
        /// The hidden flag is set and cleared on Windows.
        /// </summary>
        [Test]
        public async Task Hidden_IsSetAndCleared_OnWindows()
        {
            if (!OperatingSystem.IsWindows())
            {
                Assert.Ignore("Off Windows a file is hidden by a leading dot in its name; the flag is described as not changeable.");
            }

            using LocalFolderFileSource source = new LocalFolderFileSource(_folder, readOnly: false);
            string file = Path.Combine(_folder, "A.TXT");

            await source.SetPropertiesAsync("/A.TXT", new Dictionary<string, string> { { LocalFolderFileSource.HiddenKey, "true" } });
            Assert.That((File.GetAttributes(file) & FileAttributes.Hidden) != 0, Is.True);
            Assert.That((await source.GetPropertiesAsync("/A.TXT"))[LocalFolderFileSource.HiddenKey], Is.EqualTo("true"));

            await source.SetPropertiesAsync("/A.TXT", new Dictionary<string, string> { { LocalFolderFileSource.HiddenKey, "false" } });
            Assert.That((File.GetAttributes(file) & FileAttributes.Hidden) != 0, Is.False);
        }

        /// <summary>
        /// A bad value, an unknown key or an empty date is refused and nothing at all is changed, not
        /// even the good values in the same call.
        /// </summary>
        [Test]
        public void ABadValue_ChangesNothing()
        {
            string file = Path.Combine(_folder, "A.TXT");
            DateTime before = File.GetLastWriteTime(file);
            using LocalFolderFileSource source = new LocalFolderFileSource(_folder, readOnly: false);

            FileSourceException bad = Assert.ThrowsAsync<FileSourceException>(() => source.SetPropertiesAsync("/A.TXT", new Dictionary<string, string>
            {
                { LocalFolderFileSource.ReadOnlyKey, "true" },
                { LocalFolderFileSource.LastWrittenKey, "yesterday" },
            }))!;
            Assert.That(bad.Error, Is.EqualTo(FileSourceError.InvalidValue));

            FileSourceException unknown = Assert.ThrowsAsync<FileSourceException>(() => source.SetPropertiesAsync("/A.TXT", new Dictionary<string, string> { { "ndfs.access_bits", "1" } }))!;
            Assert.That(unknown.Error, Is.EqualTo(FileSourceError.InvalidValue));

            FileSourceException empty = Assert.ThrowsAsync<FileSourceException>(() => source.SetPropertiesAsync("/A.TXT", new Dictionary<string, string> { { LocalFolderFileSource.CreatedKey, string.Empty } }))!;
            Assert.That(empty.Error, Is.EqualTo(FileSourceError.InvalidValue));

            Assert.That((File.GetAttributes(file) & FileAttributes.ReadOnly) != 0, Is.False);
            Assert.That(File.GetLastWriteTime(file), Is.EqualTo(before));
        }

        /// <summary>
        /// A missing file is not found, for reading and for changing.
        /// </summary>
        [Test]
        public void AMissingFile_IsNotFound()
        {
            using LocalFolderFileSource source = new LocalFolderFileSource(_folder, readOnly: false);
            Assert.That(Assert.ThrowsAsync<FileSourceException>(() => source.GetPropertiesAsync("/NONE.TXT"))!.Error, Is.EqualTo(FileSourceError.NotFound));
            Assert.That(Assert.ThrowsAsync<FileSourceException>(() => source.SetPropertiesAsync("/NONE.TXT", new Dictionary<string, string> { { LocalFolderFileSource.ReadOnlyKey, "true" } }))!.Error, Is.EqualTo(FileSourceError.NotFound));
        }
    }
}
