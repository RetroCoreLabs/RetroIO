//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using RetroIO.Protocols.Econet.Client;
using RetroIO.Protocols.Econet.FileServer;
using RetroIO.Protocols.Econet.FileServer.Bulk;
using RetroIO.Protocols.Econet.FileServer.Configuration;
using RetroIO.Protocols.Econet.FileServer.Discs;
using RetroIO.Protocols.Econet.FileServer.Handlers;
using RetroIO.Protocols.Econet.FileServer.Handles;
using RetroIO.Protocols.Econet.FileServer.Paths;
using RetroIO.Protocols.Econet.FileServer.Sessions;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Protocols.Econet.Server.Transport;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;
using RetroIO.Storage.Providers;
using RetroIO.Tests.TNFS;

namespace RetroIO.Tests.Econet;

[TestFixture]
[Category("Unit")]
public sealed class AunFileServerClientTests
{
    private InMemoryAunTransport _transport = null!;
    private IHost _host = null!;
    private AunFileServerClient _client = null!;

    [SetUp]
    public async Task SetUp()
    {
        _transport = new InMemoryAunTransport();

        MockFileSystemBackend fileSystem = new MockFileSystemBackend();
        EconetSampleCatalogFixture.Seed(fileSystem);

        EconetUserDirectory users = EconetTestUsers.CreateDirectory(out _);
        DiscCatalog discs = new DiscCatalog(fileSystem, "/econet-root", "RetroFS");
        FileServerSessionManager sessions = new FileServerSessionManager(fileSystem, users, discs, "/econet-root");
        FileServerHandleManager handles = new FileServerHandleManager();
        PathResolver paths = new PathResolver(fileSystem, discs, "/econet-root");
        BulkTransferManager bulk = new BulkTransferManager();
        FileServerContext context = new FileServerContext(
          fileSystem, users, discs, sessions, handles, paths, bulk,
          new FileServerConfiguration(), new FileServerClock(),
          "/econet-root", "RetroFS", FileServerCommandHandler.DefaultVersionString);

        _host = Host.CreateDefaultBuilder()
          .ConfigureServices(services =>
          {
              services.AddSingleton<IFileSystemBackend>(fileSystem);
              services.AddSingleton(context);
              services.AddSingleton(sessions);
              services.AddSingleton<FileServerCommandHandler>();
              services.AddSingleton<BulkTransferHandler>();
              services.AddSingleton<ITransport>(_transport);
              services.AddHostedService(sp =>
            new EconetFileServerService(
              new ITransport[] { _transport },
              sp.GetRequiredService<FileServerCommandHandler>(),
              sp.GetRequiredService<BulkTransferHandler>(),
              sp.GetRequiredService<FileServerSessionManager>(),
              NullLogger<EconetFileServerService>.Instance));
          })
          .Build();

        await _host.StartAsync();
        _client = new AunFileServerClient(_transport);
    }

    [TearDown]
    public async Task TearDown()
    {
        _client?.Dispose();

        if (_host != null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }

        _transport.Dispose();
    }

    [Test]
    public void Login_WithDefaultSyst_Succeeds()
    {
        _client.Login("SYST", string.Empty);

        Assert.That(_client.IsLoggedIn, Is.True);
        Assert.That(_client.UrdHandle, Is.GreaterThan(0));
    }

    [Test]
    public void ListDirectory_AfterLogin_ReturnsHelloFile()
    {
        _client.Login("SYST", string.Empty);

        AunDirectoryEntry[] entries = _client.ListDirectory(".");

        bool foundHello = false;
        for (int i = 0; i < entries.Length; i++)
        {
            if (entries[i].Name == "HELLO")
            {
                foundHello = true;
                Assert.That(entries[i].IsDirectory, Is.False);
                break;
            }
        }

        Assert.That(foundHello, Is.True);
    }

    [Test]
    public void ReadFile_AfterLogin_ReturnsFileContents()
    {
        _client.Login("SYST", string.Empty);

        byte[] data = _client.ReadFile("HELLO");

        Assert.That(Encoding.ASCII.GetString(data), Does.Contain("Hello from RetroFS Econet"));
    }

    [Test]
    public void ReadFile_WithoutLogin_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => _client.ReadFile("HELLO"));
    }

    [Test]
    public void Examine_OfTheObjectsLevel3WasCapturedWith_GivesTheSameEntriesAsTheRealServer()
    {
        // The same steps as the capture in Fixtures/level3-1.25-examine.txt, against this server.
        _client.Login("SYST", string.Empty);
        _client.CreateDirectory("D");
        _client.WriteFile("D/EMPTY", Array.Empty<byte>());
        _client.WriteFile("D/TWO", new byte[] { 0x41, 0x42 });
        _client.WriteFile("D/LOCKED", new byte[] { 1 });
        _client.WriteFile("D/OPEN", new byte[] { 2 });
        _client.WriteFile("D/SHUT", new byte[] { 3 });
        AssertCommandOk("ACCESS D.LOCKED LWR/");
        AssertCommandOk("ACCESS D.OPEN WR/WR");
        AssertCommandOk("ACCESS D.SHUT WR/");

        byte[] request = { 0, 0, 20, (byte)'D', 0x0D };
        byte[] reply = _client.SendRawCommand(FileServerOpcodes.Examine, request);

        // Name, load address, execute address, access and length must match byte for byte. The
        // date and the server's own 3 bytes (entry bytes 19 to 23) differ by nature.
        byte[] real = Level3MeasuredBehaviourTests.ReadExamineFixture();
        Assert.That(reply[1], Is.EqualTo(0), "return code");
        Assert.That(reply[2], Is.EqualTo(real[2]), "number of entries");
        Assert.That(reply[^1], Is.EqualTo(0x80), "end marker");
        for (int entry = 0; entry < real[2]; entry++)
        {
            int at = 4 + (entry * 27);
            string name = Encoding.ASCII.GetString(real, at, 10).TrimEnd();
            Assert.That(reply.AsSpan(at, 19).ToArray(), Is.EqualTo(real.AsSpan(at, 19).ToArray()), name + ": name, load, exec and access");
            Assert.That(reply.AsSpan(at + 24, 3).ToArray(), Is.EqualTo(real.AsSpan(at + 24, 3).ToArray()), name + ": length");
        }
    }

    [Test]
    public void ListDirectory_OfMoreEntriesThanOneRequestAsksFor_ListsThemAll()
    {
        _client.Login("SYST", string.Empty);
        _client.CreateDirectory("MANY");
        for (int i = 0; i < 45; i++)
            _client.WriteFile("MANY/F" + i.ToString("D2", System.Globalization.CultureInfo.InvariantCulture), new byte[] { (byte)i });

        AunDirectoryEntry[] entries = _client.ListDirectory("MANY");

        Assert.That(entries.Length, Is.EqualTo(45));
        Assert.That(entries[0].Name, Is.EqualTo("F00"));
        Assert.That(entries[44].Name, Is.EqualTo("F44"));
    }

    private void AssertCommandOk(string line)
    {
        byte[] reply = _client.SendRawCommand(0, Encoding.ASCII.GetBytes(line + "\r"));
        Assert.That(reply[1], Is.EqualTo(0), line);
    }
}

[TestFixture]
[Category("Unit")]
public sealed class EconetFileSourceTests
{
    private InMemoryAunTransport _transport = null!;
    private IHost _host = null!;
    private MockFileSystemBackend _fileSystem = null!;

    [SetUp]
    public async Task SetUp()
    {
        _transport = new InMemoryAunTransport();

        MockFileSystemBackend fileSystem = new MockFileSystemBackend();
        EconetSampleCatalogFixture.Seed(fileSystem);
        _fileSystem = fileSystem;

        EconetUserDirectory users = EconetTestUsers.CreateDirectory(out _);
        DiscCatalog discs = new DiscCatalog(fileSystem, "/econet-root", "RetroFS");
        FileServerSessionManager sessions = new FileServerSessionManager(fileSystem, users, discs, "/econet-root");
        FileServerHandleManager handles = new FileServerHandleManager();
        PathResolver paths = new PathResolver(fileSystem, discs, "/econet-root");
        BulkTransferManager bulk = new BulkTransferManager();
        FileServerContext context = new FileServerContext(
          fileSystem, users, discs, sessions, handles, paths, bulk,
          new FileServerConfiguration(), new FileServerClock(),
          "/econet-root", "RetroFS", FileServerCommandHandler.DefaultVersionString);

        _host = Host.CreateDefaultBuilder()
          .ConfigureServices(services =>
          {
              services.AddSingleton<IFileSystemBackend>(fileSystem);
              services.AddSingleton(context);
              services.AddSingleton(sessions);
              services.AddSingleton<FileServerCommandHandler>();
              services.AddSingleton<BulkTransferHandler>();
              services.AddSingleton<ITransport>(_transport);
              services.AddHostedService(sp =>
            new EconetFileServerService(
              new ITransport[] { _transport },
              sp.GetRequiredService<FileServerCommandHandler>(),
              sp.GetRequiredService<BulkTransferHandler>(),
              sp.GetRequiredService<FileServerSessionManager>(),
              NullLogger<EconetFileServerService>.Instance));
          })
          .Build();

        await _host.StartAsync();
    }

    [TearDown]
    public async Task TearDown()
    {
        if (_host != null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }

        _transport.Dispose();
    }

    [Test]
    public async Task FileSource_ListsAndReads_AndRefusesChanges()
    {
        using RetroIO.Storage.Core.FileSources.IFileSource source = RetroIO.Storage.Providers.FileSources.EconetFileSource.LogIn(new AunFileServerClient(_transport), "SYST", string.Empty, "test");
        System.Collections.Generic.IReadOnlyList<FileMetadata> top = await source.ListAsync("/");
        Assert.That(top.Count, Is.GreaterThan(0));
        using (System.IO.Stream s = await source.OpenReadAsync("/HELLO"))
        using (System.IO.StreamReader r = new System.IO.StreamReader(s, Encoding.ASCII))
        {
            Assert.That(await r.ReadToEndAsync(), Does.Contain("Hello from RetroFS Econet"));
        }

        Assert.That((await source.GetEntryAsync("/hello"))!.Name, Is.EqualTo("HELLO").IgnoreCase, "Acorn names match without regard to case");
        RetroIO.Storage.Core.FileSources.FileSourceException? error = Assert.ThrowsAsync<RetroIO.Storage.Core.FileSources.FileSourceException>(() => source.OpenReadAsync("/NOSUCH"));
        Assert.That(error!.Error, Is.EqualTo(RetroIO.Storage.Core.FileSources.FileSourceError.NotFound));
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(0x500)]
    [TestCase(0x500 * 3 + 17)]
    public async Task FileSource_SavesAFile_InBlocks_ByteForByte(int size)
    {
        byte[] data = new byte[size];
        for (int i = 0; i < size; i++)
            data[i] = (byte)(i * 7 + 3);
        using RetroIO.Storage.Core.FileSources.IFileSource source = RetroIO.Storage.Providers.FileSources.EconetFileSource.LogIn(new AunFileServerClient(_transport), "SYST", string.Empty, "test");
        await source.WriteAsync("/SAVED", new System.IO.MemoryStream(data));
        using System.IO.Stream back = await source.OpenReadAsync("/SAVED");
        using System.IO.MemoryStream copy = new System.IO.MemoryStream();
        await back.CopyToAsync(copy);
        Assert.That(copy.ToArray(), Is.EqualTo(data));
    }

    [Test]
    public async Task FileSource_MakesRenamesAndDeletes_OnTheServersOwnStorage()
    {
        string home = EconetSampleCatalogFixture.UserDirectory;
        using RetroIO.Storage.Core.FileSources.IFileSource source = RetroIO.Storage.Providers.FileSources.EconetFileSource.LogIn(new AunFileServerClient(_transport), "SYST", string.Empty, "test");

        await source.CreateFolderAsync("/BOX");
        Assert.That(_fileSystem.DirectoryExists(SystemSecurityContext.Instance, home + "/BOX"), Is.True, "made through Create directory");

        await source.RenameAsync("/HELLO", "/BOX/GREET");
        Assert.That(_fileSystem.FileExists(SystemSecurityContext.Instance, home + "/HELLO"), Is.False);
        Assert.That(_fileSystem.FileExists(SystemSecurityContext.Instance, home + "/BOX/GREET"), Is.True, "moved by *RENAME");

        await source.DeleteAsync("/BOX/GREET");
        Assert.That(_fileSystem.FileExists(SystemSecurityContext.Instance, home + "/BOX/GREET"), Is.False, "gone through Delete object");
        // A new folder is locked, as on Level 3 (access 30h, measured). A delete stays a plain
        // delete and is refused; the user unlocks the folder through its properties first.
        RetroIO.Storage.Core.FileSources.FileSourceException? locked = Assert.ThrowsAsync<RetroIO.Storage.Core.FileSources.FileSourceException>(() => source.DeleteFolderAsync("/BOX"));
        Assert.That(locked!.Error, Is.EqualTo(RetroIO.Storage.Core.FileSources.FileSourceError.AccessDenied), "Entry locked");
        Assert.That(_fileSystem.DirectoryExists(SystemSecurityContext.Instance, home + "/BOX"), Is.True);
        await source.SetPropertiesAsync("/BOX", new System.Collections.Generic.Dictionary<string, string> { { RetroIO.Storage.Providers.FileSources.EconetFileSource.LockedKey, "false" } });
        await source.DeleteFolderAsync("/BOX");
        Assert.That(_fileSystem.DirectoryExists(SystemSecurityContext.Instance, home + "/BOX"), Is.False);

        // The server's own refusal comes back with its meaning.
        RetroIO.Storage.Core.FileSources.FileSourceException? error = Assert.ThrowsAsync<RetroIO.Storage.Core.FileSources.FileSourceException>(() => source.DeleteAsync("/NOSUCH"));
        Assert.That(error!.Error, Is.EqualTo(RetroIO.Storage.Core.FileSources.FileSourceError.NotFound));
        Assert.That(source.Describe().IsReadOnly, Is.False);
    }

    [Test]
    public async Task FileSource_AFolderIsAFolder_AndATwoByteFileIsAFile()
    {
        // The examine entry says "directory" in bit 5 of the access byte (RISC OS PRM volume 2,
        // chapter 48, Attributes; bits 0 to 4 measured on Level 3 1.25, bit 5 not yet, BUGS.md);
        // the length is three bytes of its own. A two-byte file once read as a folder, because
        // the low length byte was tested for 2.
        _fileSystem.AddDirectory(EconetSampleCatalogFixture.UserDirectory + "/GAMES");
        _fileSystem.AddFile(EconetSampleCatalogFixture.UserDirectory + "/TWO", new byte[] { 1, 2 });
        using RetroIO.Storage.Core.FileSources.IFileSource source = RetroIO.Storage.Providers.FileSources.EconetFileSource.LogIn(new AunFileServerClient(_transport), "SYST", string.Empty, "test");
        System.Collections.Generic.IReadOnlyList<FileMetadata> top = await source.ListAsync("/");
        FileMetadata? games = null;
        FileMetadata? two = null;
        for (int i = 0; i < top.Count; i++)
        {
            if (top[i].Name == "GAMES")
                games = top[i];
            if (top[i].Name == "TWO")
                two = top[i];
        }

        Assert.That(games, Is.Not.Null);
        Assert.That(games!.IsDirectory, Is.True, "a folder");
        Assert.That(two, Is.Not.Null);
        Assert.That(two!.IsDirectory, Is.False, "a file");
        Assert.That(two.Size, Is.EqualTo(2));
    }

    [Test]
    public async Task FileSource_SetsAFilesAccess_WithAccess_AndReadsItBack()
    {
        // The server's own *ACCESS and Examine: the flags set through the properties come back
        // in the next Examine.
        using RetroIO.Storage.Core.FileSources.IFileSource source = RetroIO.Storage.Providers.FileSources.EconetFileSource.LogIn(new AunFileServerClient(_transport), "SYST", string.Empty, "test");
        System.Collections.Generic.Dictionary<string, string> changes = new System.Collections.Generic.Dictionary<string, string>
        {
            { RetroIO.Storage.Providers.FileSources.EconetFileSource.OwnerReadKey, "true" },
            { RetroIO.Storage.Providers.FileSources.EconetFileSource.OwnerWriteKey, "true" },
            { RetroIO.Storage.Providers.FileSources.EconetFileSource.LockedKey, "true" },
            { RetroIO.Storage.Providers.FileSources.EconetFileSource.PublicReadKey, "true" },
            { RetroIO.Storage.Providers.FileSources.EconetFileSource.PublicWriteKey, "false" },
        };

        await source.SetPropertiesAsync("/HELLO", changes);

        System.Collections.Generic.IReadOnlyDictionary<string, string> back = await source.GetPropertiesAsync("/HELLO");
        Assert.That(back[RetroIO.Storage.Providers.FileSources.EconetFileSource.LockedKey], Is.EqualTo("true"));
        Assert.That(back[RetroIO.Storage.Providers.FileSources.EconetFileSource.PublicReadKey], Is.EqualTo("true"));
        Assert.That(back[RetroIO.Storage.Providers.FileSources.EconetFileSource.PublicWriteKey], Is.EqualTo("false"));
        Assert.That(back[RetroIO.Storage.Providers.FileSources.EconetFileSource.OwnerWriteKey], Is.EqualTo("true"));

        await source.SetPropertiesAsync("/HELLO", new System.Collections.Generic.Dictionary<string, string> { { RetroIO.Storage.Providers.FileSources.EconetFileSource.LockedKey, "false" } });
        Assert.That((await source.GetPropertiesAsync("/HELLO"))[RetroIO.Storage.Providers.FileSources.EconetFileSource.LockedKey], Is.EqualTo("false"));
    }

    [Test]
    public void FileSource_AWrongUser_IsAccessDenied()
    {
        RetroIO.Storage.Core.FileSources.FileSourceException? error = Assert.Throws<RetroIO.Storage.Core.FileSources.FileSourceException>(() => RetroIO.Storage.Providers.FileSources.EconetFileSource.LogIn(new AunFileServerClient(_transport), "NOBODY", "x", "test"));
        Assert.That(error!.Error, Is.EqualTo(RetroIO.Storage.Core.FileSources.FileSourceError.AccessDenied));
    }
}
