//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Formats.Drivers;
using RetroIO.Storage.Providers;

namespace RetroIO.Tests.Security;

/// <summary>
/// The owner of a file made on a disk image. A format with no place for an owner stores none: the user
/// whose home folder the file lies in counts as its owner, a file in no home folder has none, and
/// nothing extra is written into the image (Ronny, 2026-12-02).
/// </summary>
[TestFixture]
public sealed class DiskImageOwnerTests
{
    private static readonly ISecurityContext Bob = new UserSecurityContext("1", "bob");
    private static readonly ISecurityContext Eve = new UserSecurityContext("2", "eve");

    private string _directory = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _directory = Path.Combine(Path.GetTempPath(), "retrofs-image-owner", Guid.NewGuid().ToString("N"));
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, true);
        }
    }

    private static IBlankImageProvider[] BlankProviders()
    {
        return new IBlankImageProvider[]
        {
            new CommodoreDiskDriverProvider(),
            new CpmDriverProvider(),
            new DragonDmkDriverProvider(),
            new DragonDskDriverProvider(),
            new DragonVdkDriverProvider(),
            new PcFloppyDriverProvider(),
            new AtariFloppyDriverProvider(),
            new AtariMsaDriverProvider(),
        };
    }

    private static IEnumerable<TestCaseData> Layouts()
    {
        IBlankImageProvider[] providers = BlankProviders();
        for (int p = 0; p < providers.Length; p++)
        {
            IReadOnlyList<BlankImageLayout> layouts = providers[p].BlankLayouts;
            for (int i = 0; i < layouts.Count; i++)
            {
                yield return new TestCaseData(p, layouts[i].Id);
            }
        }
    }

    private static IFileSystemDriver MountBlank(int provider, string layoutId)
    {
        IBlankImageProvider blank = BlankProviders()[provider];
        return blank.Mount(BlankImageStream.Create(blank, layoutId), false, layoutId);
    }

    // The image is served at the given path, as a disc or a mapped folder is.
    private RightsCheckingFileSystemBackend Serve(IFileSource source, string at)
    {
        StorageFolderSettings settings = new StorageFolderSettings { HomeFolderPattern = "homes/{user}", CheckRights = true };
        return new RightsCheckingFileSystemBackend(new FileSourceFileSystemBackend(source, at, Path.Combine(_directory, "temp")), settings, null);
    }

    private static void Write(IFileSystemBackend backend, ISecurityContext caller, string path)
    {
        using FileStream stream = backend.OpenFile(caller, path, FileMode.Create, FileAccess.Write);
        stream.Write(new byte[] { 1, 2, 3 });
    }

    [TestCaseSource(nameof(Layouts))]
    public void InAHomeFolder_TheHomesUserIsTheOwner_AndOthersGetOnlyWhatTheWordAllows(int provider, string layoutId)
    {
        IFileSystemDriver driver = MountBlank(provider, layoutId);
        using DriverFileSource source = new DriverFileSource(driver, layoutId, string.Empty, false);
        RightsCheckingFileSystemBackend backend = Serve(source, "/homes/bob");
        string file = "/homes/bob/TEST" + driver.ExtensionSeparator + "DAT";
        int before = driver.ListDirectory("/").Length;

        Write(backend, Bob, file);

        FileRights rights = backend.GetEffectiveRights(file, out string? owner);
        Assert.That(owner, Is.EqualTo("bob"));
        Assert.That(rights, Is.EqualTo(FileRights.SintranDefault));
        Assert.That(driver.ListDirectory("/").Length, Is.EqualTo(before + 1), "the file and nothing else");

        // Eve has what the word gives everybody: she may read, and nothing more.
        backend.OpenFile(Eve, file, FileMode.Open, FileAccess.Read).Dispose();
        Assert.Throws<UnauthorizedAccessException>(() => backend.OpenFile(Eve, file, FileMode.Create, FileAccess.Write).Dispose());
        Assert.Throws<UnauthorizedAccessException>(() => backend.DeleteFile(Eve, file));
        Assert.Throws<UnauthorizedAccessException>(() => backend.Demand(Eve, file, FileOperation.ChangeRights));
        Assert.Throws<UnauthorizedAccessException>(() => Write(backend, Eve, "/homes/bob/EVE" + driver.ExtensionSeparator + "DAT"));
        Assert.Throws<UnauthorizedAccessException>(() => backend.Demand(new PublicStandingSecurityContext(Bob), file, FileOperation.Delete), "bob by a public path is other");

        Write(backend, Bob, file);
        backend.Demand(Bob, file, FileOperation.Delete);

        // The Dragon and Commodore drivers delete nothing; the right is checked above for them too.
        if ((driver.Capabilities & DriverCapabilities.Delete) != 0)
        {
            backend.DeleteFile(Bob, file);
            Assert.That(backend.FileExists(Bob, file), Is.False);
        }
    }

    [TestCaseSource(nameof(Layouts))]
    public void InASharedFolder_TheFileHasNoOwner(int provider, string layoutId)
    {
        IFileSystemDriver driver = MountBlank(provider, layoutId);
        using DriverFileSource source = new DriverFileSource(driver, layoutId, string.Empty, false);
        RightsCheckingFileSystemBackend backend = Serve(source, "/public");
        string file = "/public/TEST" + driver.ExtensionSeparator + "DAT";

        Write(backend, SystemSecurityContext.Instance, file);

        backend.GetEffectiveRights(file, out string? owner);
        Assert.That(owner, Is.Null);
        Assert.Throws<UnauthorizedAccessException>(() => backend.OpenFile(Bob, file, FileMode.Create, FileAccess.Write).Dispose());
        Assert.Throws<UnauthorizedAccessException>(() => backend.DeleteFile(Bob, file));
        Assert.Throws<UnauthorizedAccessException>(() => Write(backend, Bob, "/public/BOB" + driver.ExtensionSeparator + "DAT"));
    }

    [Test]
    public void APlaceForTheOwner_IsAskedOfTheFileSystem()
    {
        // V7 and FFS disks are read-only here and describe the user number as a key nobody can change.
        string owner = FileRights.OwnerPropertyKey;
        Assert.That(new V7Driver().GetCapabilities().Describe(owner), Is.Null);
        Assert.That(new FfsDriver().GetCapabilities().Describe(owner), Is.Null);

        // A disk image without file properties gets no side file for the owner; a host folder does.
        using (MemorySource image = new MemorySource(false, false))
        {
            Assert.That(Serve(image, "/homes/bob").CanHoldProperty(Bob, "/homes/bob/A", owner), Is.False);
            Write(Serve(image, "/homes/bob"), Bob, "/homes/bob/A");
            Assert.That(image.Files.Keys, Is.EquivalentTo(new[] { "/A" }), "no side file in the image");
        }

        using MemorySource folder = new MemorySource(false, true);
        Assert.That(Serve(folder, "/data").CanHoldProperty(Bob, "/data/A", owner), Is.True);

        using MemorySource natural = new MemorySource(true, false);
        Assert.That(Serve(natural, "/data").CanHoldProperty(Bob, "/data/A", owner), Is.True);
        CompositeVfsFileSystemBackend.DiscMount disc = new CompositeVfsFileSystemBackend.DiscMount("0D", Serve(natural, "/root/0D"));
        Assert.That(((IFileSystemBackend)new CompositeVfsFileSystemBackend("/root", new[] { disc })).CanHoldProperty(Bob, "/root/0D/A", owner), Is.True);
    }

    [Test]
    public void AFormatThatCanHoldTheOwner_GetsIt_WhenTheStreamCloses()
    {
        using MemorySource image = new MemorySource(true, false);
        // Bob may make files in /homes/eve only because the whole word of that folder says so.
        image.Properties["/eve"] = new Dictionary<string, string> { [FileRights.PropertyKey] = "32767" };
        RightsCheckingFileSystemBackend backend = Serve(image, "/homes");

        using (FileStream stream = backend.OpenFile(Bob, "/homes/eve/A", FileMode.Create, FileAccess.Write))
        {
            stream.WriteByte(1);
            Assert.That(image.Files.ContainsKey("/eve/A"), Is.False, "the file is there only after the close");
        }

        backend.GetEffectiveRights("/homes/eve/A", out string? owner);
        Assert.That(owner, Is.EqualTo("bob"), "the stored owner, not the home's user");
        Assert.That(image.Properties["/eve/A"][FileRights.OwnerPropertyKey], Is.EqualTo("bob"));
    }

    [Test]
    public void AFormatThatCanHoldTheOwner_AndFailsToStoreIt_IsNotSilent()
    {
        using MemorySource image = new MemorySource(true, false) { FailProperties = true };
        RightsCheckingFileSystemBackend backend = Serve(image, "/homes");

        Assert.Throws<IOException>(() => Write(backend, Bob, "/homes/bob/A"));
        Assert.That(image.Files.ContainsKey("/bob/A"), Is.True, "the file itself was stored");
    }

    [Test]
    public void AStorageThatFailsToStoreTheOwnerAtOpen_LeavesNoStreamOpen()
    {
        // Side files: the owner is stored when the file is opened, and the stream is not handed out.
        using MemorySource folder = new MemorySource(false, true) { FailSideFiles = true };
        RightsCheckingFileSystemBackend backend = Serve(folder, "/homes");

        Assert.Throws<IOException>(() => backend.OpenFile(Bob, "/homes/bob/A", FileMode.Create, FileAccess.Write));

        // An open stream keeps its temporary file; closing it deletes the file.
        Assert.That(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories), Is.Empty);
    }

    /// <summary>
    /// Files in memory. It can keep the owner and the rights word on the file, or say it keeps side files.
    /// </summary>
    private sealed class MemorySource : IFileSource
    {
        private readonly bool _holdsOwner;
        private readonly bool _sideFiles;

        public MemorySource(bool holdsOwner, bool sideFiles)
        {
            _holdsOwner = holdsOwner;
            _sideFiles = sideFiles;
        }

        public Dictionary<string, byte[]> Files { get; } = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        public Dictionary<string, Dictionary<string, string>> Properties { get; } = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

        public bool FailProperties { get; set; }

        public bool FailSideFiles { get; set; }

        public FileSourceDescription Describe()
        {
            string[] keys = { FileRights.OwnerPropertyKey, FileRights.PropertyKey };
            return new FileSourceDescription
            {
                Kind = "memory",
                Name = "memory",
                KeepsSideFiles = _sideFiles,
                Properties = !_holdsOwner
                    ? FileSystemCapabilities.Basic
                    : new FileSystemCapabilities
                    {
                        SupportsExtendedAttributes = true,
                        SupportedPropertyKeys = keys,
                        WritablePropertyKeys = keys,
                        PropertyDescriptions = new[]
                        {
                            new OptionDescription { Id = keys[0], Label = "Owner", Kind = OptionKind.Text },
                            new OptionDescription { Id = keys[1], Label = "Rights", Kind = OptionKind.Text },
                        },
                    },
            };
        }

        public Task<IReadOnlyList<FileMetadata>> ListAsync(string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<FileMetadata?> GetEntryAsync(string path, CancellationToken cancellationToken = default)
        {
            FileMetadata? entry = null;
            if (Files.TryGetValue(path, out byte[]? content))
            {
                entry = new FileMetadata { Name = path, Path = path, Size = content.Length };
            }
            else if (path == "/" || path == "/bob" || path == "/eve")
            {
                entry = new FileMetadata { Name = path, Path = path, IsDirectory = true };
            }

            return Task.FromResult(entry);
        }

        public Task<IReadOnlyDictionary<string, string>> GetPropertiesAsync(string path, CancellationToken cancellationToken = default)
        {
            if (Properties.TryGetValue(path, out Dictionary<string, string>? bag))
            {
                return Task.FromResult<IReadOnlyDictionary<string, string>>(bag);
            }

            if (!Files.ContainsKey(path))
            {
                return Task.FromException<IReadOnlyDictionary<string, string>>(new FileSourceException(FileSourceError.NotFound, path, "not found"));
            }

            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }

        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult<Stream>(new MemoryStream(Files[path], false));

        public Task WriteAsync(string path, Stream content, IReadOnlyDictionary<string, string>? properties = null, CancellationToken cancellationToken = default)
        {
            if (FailSideFiles && path != "/bob/A")
            {
                return Task.FromException(new FileSourceException(FileSourceError.Other, path, "the write of the side file failed"));
            }

            using MemoryStream bytes = new MemoryStream();
            content.CopyTo(bytes);
            Files[path] = bytes.ToArray();
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string path, CancellationToken cancellationToken = default)
        {
            Files.Remove(path);
            return Task.CompletedTask;
        }

        public Task RenameAsync(string fromPath, string toPath, CancellationToken cancellationToken = default)
        {
            Files[toPath] = Files[fromPath];
            Files.Remove(fromPath);
            return Task.CompletedTask;
        }

        public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DeleteFolderAsync(string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task SetPropertiesAsync(string path, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken = default)
        {
            if (FailProperties || !Files.ContainsKey(path))
            {
                return Task.FromException(new FileSourceException(FileSourceError.Other, path, "the write of the properties failed"));
            }

            Properties[path] = new Dictionary<string, string>(changes);
            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }
    }
}
