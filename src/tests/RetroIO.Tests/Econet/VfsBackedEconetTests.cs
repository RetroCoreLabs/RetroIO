//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using RetroIO.Protocols.Econet.FileServer;
using RetroIO.Protocols.Econet.FileServer.Bulk;
using RetroIO.Protocols.Econet.FileServer.Configuration;
using RetroIO.Protocols.Econet.FileServer.Discs;
using RetroIO.Protocols.Econet.FileServer.Handles;
using RetroIO.Protocols.Econet.FileServer.Paths;
using RetroIO.Protocols.Econet.FileServer.Sessions;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers.FileSources;
using RetroIO.Storage.Providers;

namespace RetroIO.Tests.Econet;

/// <summary>
/// End-to-end proof that the Econet file server is transparent over a <see cref="FileSourceFileSystemBackend"/>:
/// the whole stack (disc catalogue, path resolver, login, ReadUserEnv, GetObjectInfo) runs against a
/// real <c>native</c> VFS mount instead of the local/mock backend, and produces the expected replies.
/// The logical Econet root (<c>/econet-root</c>) is mapped by the adapter onto a real temp directory
/// through the mount, so this exercises the host-path→URN translation under real fsops.
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class VfsBackedEconetTests
{
    private const string EconetRoot = "/econet-root";

    private string _diskRoot = null!;   // the real dir the native mount points at (== logical /econet-root)
    private string _cacheDir = null!;
    private IFileSource _vfs = null!;

    // A size no real drive has: 1234 free and 56789 total sectors of 256 bytes.
    private const uint FreeSectors = 1234;
    private const uint TotalSectors = 56789;
    private const long FreeBytes = FreeSectors * 256L;
    private const long TotalBytes = TotalSectors * 256L;
    private FileServerCommandHandler _handler = null!;

    [SetUp]
    public void SetUp()
    {
        // Real on-disk catalogue: <diskRoot>/0RetroFS/USER/DATA — mirrors the mock sample layout so the
        // disc enumerates as "RetroFS" and the default home resolves to .../USER (leaf "USER").
        _diskRoot = Path.Combine(Path.GetTempPath(), "retrofs-vfseconet-" + Guid.NewGuid().ToString("N"));
        _cacheDir = _diskRoot + "-cache"; // OUTSIDE the mount so it isn't seen as a disc
        Directory.CreateDirectory(Path.Combine(_diskRoot, "0RetroFS", "USER"));
        File.WriteAllText(Path.Combine(_diskRoot, "0RetroFS", "USER", "DATA"), "hello vfs");

        // The folder source, with a made-up size, so a free-space answer can only be right if it came
        // from the source and not from a drive of this computer.
        _vfs = new SizedSource(new LocalFolderFileSource(_diskRoot, false), FreeBytes, TotalBytes);
        _handler = BuildHandler(_vfs);
    }

    private FileServerCommandHandler BuildHandler(IFileSource source)
    {
        // The bridge maps the logical /econet-root onto the folder source (whose top is _diskRoot).
        FileSourceFileSystemBackend backend = new FileSourceFileSystemBackend(source, EconetRoot, _cacheDir);

        EconetUserDirectory users = EconetTestUsers.CreateDirectory(out _);
        DiscCatalog discs = new DiscCatalog(backend, EconetRoot, "RetroFS");
        FileServerSessionManager sessions = new FileServerSessionManager(backend, users, discs, EconetRoot);
        FileServerHandleManager handles = new FileServerHandleManager();
        PathResolver paths = new PathResolver(backend, discs, EconetRoot);
        BulkTransferManager bulk = new BulkTransferManager();

        FileServerContext context = new FileServerContext(
            backend, users, discs, sessions, handles, paths, bulk,
            new FileServerConfiguration(), new FileServerClock(),
            EconetRoot, "RetroFS", FileServerCommandHandler.DefaultVersionString);

        return new FileServerCommandHandler(context, NullLogger<FileServerCommandHandler>.Instance);
    }

    [TearDown]
    public void TearDown()
    {
        _vfs?.Dispose();
        try { Directory.Delete(_diskRoot, recursive: true); } catch { }
        try { Directory.Delete(_cacheDir, recursive: true); } catch { }
    }

    private EconetMessage OsCli(string command) =>
        _handler.Handle(EconetFsTestHarness.CreateRequest(FileServerOpcodes.OsCli, Encoding.ASCII.GetBytes(command)))!;

    private EconetMessage LoggedIn(byte opcode, byte[] p) =>
        _handler.Handle(EconetFsTestHarness.CreateLoggedInRequest(opcode, p))!;

    [Test]
    public void DiscFreeSpace_IsTheSourcesOwn_NotTheHostDrives()
    {
        OsCli("I AM SYST \r");

        EconetMessage reply = LoggedIn(FileServerOpcodes.FreeSpace, Encoding.ASCII.GetBytes("RetroFS\r"));

        // Space is counted in 256-byte sectors on the wire.
        Assert.That(reply.Payload, Is.EqualTo(FileServerReply.DiscFreeSpace(FreeSectors, TotalSectors)));
    }

    [Test]
    public void DiscFreeSpace_WhenTheSourceCannotTell_Is100MB()
    {
        // Ronny, 2026-11-29: 100 MB, free and in all, in sectors of 256 bytes.
        _handler = BuildHandler(new SizedSource(new LocalFolderFileSource(_diskRoot, false), null, null));
        OsCli("I AM SYST \r");
        EconetMessage reply = LoggedIn(FileServerOpcodes.FreeSpace, Encoding.ASCII.GetBytes("RetroFS\r"));
        Assert.That(reply.Payload, Is.EqualTo(FileServerReply.DiscFreeSpace(409600, 409600)));
    }

    [Test]
    public void Login_OverVfsBackend_Succeeds()
    {
        EconetMessage reply = OsCli("I AM SYST \r");

        Assert.That(reply.Payload[0], Is.EqualTo(FileServerOpcodes.LoginSuccessReturnCode));
        Assert.That(reply.Payload[1], Is.EqualTo(0));
    }

    [Test]
    public void ReadUserEnv_OverVfsBackend_ReportsDiscAndHomeLeaf()
    {
        OsCli("I AM SYST \r");

        EconetMessage env = LoggedIn(FileServerOpcodes.ReadUserEnv, Array.Empty<byte>());

        // 0x15: [0,0,16, disc[16], CSD leaf[10], lib leaf[10]]. Disc "RetroFS", home leaf "USER" -- the
        // disc catalogue enumeration + home resolution + catalogue naming all went through the adapter.
        Assert.That(env.Payload, Has.Length.EqualTo(39));
        Assert.That(Encoding.ASCII.GetString(env.Payload, 3, 16).TrimEnd(), Is.EqualTo("RetroFS"));
        Assert.That(Encoding.ASCII.GetString(env.Payload, 19, 10).TrimEnd(), Is.EqualTo("USER"));
    }
}

/// <summary>
/// A file source that passes every call on, but reports a fixed free and total space.
/// </summary>
internal sealed class SizedSource : IFileSource
{
    private readonly IFileSource _inner;
    private readonly long? _free;
    private readonly long? _total;

    public SizedSource(IFileSource inner, long? free, long? total)
    {
        _inner = inner;
        _free = free;
        _total = total;
    }

    public FileSourceDescription Describe()
    {
        FileSourceDescription d = _inner.Describe();
        return new FileSourceDescription
        {
            Kind = d.Kind,
            Name = d.Name,
            IsReadOnly = d.IsReadOnly,
            Abilities = d.Abilities,
            Properties = d.Properties,
            Information = d.Information,
            FreeBytes = _free,
            TotalBytes = _total,
        };
    }

    public System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<RetroIO.Storage.Core.FileMetadata>> ListAsync(string path, System.Threading.CancellationToken cancellationToken = default) => _inner.ListAsync(path, cancellationToken);

    public System.Threading.Tasks.Task<RetroIO.Storage.Core.FileMetadata?> GetEntryAsync(string path, System.Threading.CancellationToken cancellationToken = default) => _inner.GetEntryAsync(path, cancellationToken);

    public System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyDictionary<string, string>> GetPropertiesAsync(string path, System.Threading.CancellationToken cancellationToken = default) => _inner.GetPropertiesAsync(path, cancellationToken);

    public System.Threading.Tasks.Task<Stream> OpenReadAsync(string path, System.Threading.CancellationToken cancellationToken = default) => _inner.OpenReadAsync(path, cancellationToken);

    public System.Threading.Tasks.Task WriteAsync(string path, Stream content, System.Collections.Generic.IReadOnlyDictionary<string, string>? properties = null, System.Threading.CancellationToken cancellationToken = default) => _inner.WriteAsync(path, content, properties, cancellationToken);

    public System.Threading.Tasks.Task DeleteAsync(string path, System.Threading.CancellationToken cancellationToken = default) => _inner.DeleteAsync(path, cancellationToken);

    public System.Threading.Tasks.Task RenameAsync(string fromPath, string toPath, System.Threading.CancellationToken cancellationToken = default) => _inner.RenameAsync(fromPath, toPath, cancellationToken);

    public System.Threading.Tasks.Task CreateFolderAsync(string path, System.Threading.CancellationToken cancellationToken = default) => _inner.CreateFolderAsync(path, cancellationToken);

    public System.Threading.Tasks.Task DeleteFolderAsync(string path, System.Threading.CancellationToken cancellationToken = default) => _inner.DeleteFolderAsync(path, cancellationToken);

    public System.Threading.Tasks.Task SetPropertiesAsync(string path, System.Collections.Generic.IReadOnlyDictionary<string, string> changes, System.Threading.CancellationToken cancellationToken = default) => _inner.SetPropertiesAsync(path, changes, cancellationToken);

    public void Dispose() => _inner.Dispose();
}
