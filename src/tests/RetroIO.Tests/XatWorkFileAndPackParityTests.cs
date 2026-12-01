//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using RetroIO.Protocols.Econet.FileServer.Metadata;
using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Azure;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers;
using RetroIO.Storage.Providers.FileSources;
using RetroIO.Tests.FileSources;

namespace RetroIO.Tests;

/// <summary>
/// The .xat work file (NAME.xat.tmp) left from a one-step write is hidden like .xat and .xat.bad; the
/// file-source and Azure backends write a .xat in one step too; and a SINTRAN disk image served by the
/// COSMOS file server gets no parity added or taken off, because it already holds SINTRAN's bytes.
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class XatWorkFileAndPackParityTests
{
    private string _dir = null!;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "retroio-xatwork-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown()
    {
        try
        {
            if (Directory.Exists(_dir))
            {
                Directory.Delete(_dir, true);
            }
        }
        catch (IOException)
        {
            // Leaving a temp folder behind is harmless.
        }
    }

    /// <summary>
    /// Every listing test that hides .xat hides NAME.xat.tmp too.
    /// </summary>
    [Test]
    public void WorkFileName_IsHiddenByEveryListingTest()
    {
        Assert.That(SideFile.IsSideFile("A.SYMB.xat.tmp"), Is.True);
        Assert.That(SideFile.IsSideFile("A.SYMB.XAT.TMP"), Is.True);
        Assert.That(SideFile.IsSideFile("A.tmp"), Is.False);
        Assert.That(XatSidecar.IsHiddenName("A.SYMB.xat.tmp"), Is.True);
        Assert.That(XatSidecar.IsHiddenName("A.SYMB.xat.bad"), Is.True);
        Assert.That(XatSidecar.IsHiddenName("A.SYMB"), Is.False);
        Assert.That(AcornAttributeStore.IsStoreName("FILE.xat.tmp"), Is.True, "the Econet catalogue hides it");
        Assert.That(AcornAttributeStore.IsStoreName("FILE.tmp"), Is.False);
    }

    /// <summary>
    /// Through a file source, a .xat whose new content cannot be written keeps its old content. The old
    /// write opened the file with FileMode.Create, which the source sends as a replacing write, so the
    /// half that came through replaced the old file.
    /// </summary>
    [Test]
    public void FileSourceBackend_XatWriteThatFails_KeepsTheOldFileWhole()
    {
        using LocalFolderFileSource folder = new LocalFolderFileSource(_dir, false);
        FailingWriteSource failing = new FailingWriteSource(folder);
        FileSourceFileSystemBackend backend = new FileSourceFileSystemBackend(failing, "/m", Path.Combine(_dir, "cache"));
        File.WriteAllBytes(Path.Combine(_dir, "KEEP.DATA"), new byte[] { 1 });
        XatSidecar.Write(backend, SystemSecurityContext.Instance, "/m/KEEP.DATA", new Dictionary<string, object> { ["rights"] = 31 });
        byte[] before = File.ReadAllBytes(Path.Combine(_dir, "KEEP.DATA.xat"));

        failing.FailWrites = true;
        Assert.That(
            () => XatSidecar.Write(backend, SystemSecurityContext.Instance, "/m/KEEP.DATA", new Dictionary<string, object> { ["rights"] = 1183 }),
            Throws.InstanceOf<Exception>());

        Assert.That(File.ReadAllBytes(Path.Combine(_dir, "KEEP.DATA.xat")), Is.EqualTo(before), "the old .xat file is untouched");
        Assert.That(File.Exists(Path.Combine(_dir, "KEEP.DATA.xat.tmp")), Is.False, "the work file is taken away");
    }

    /// <summary>
    /// Through a file source, a rewrite replaces the .xat and leaves no work file.
    /// </summary>
    [Test]
    public void FileSourceBackend_XatRewrite_ReplacesItAndLeavesNoWorkFile()
    {
        using LocalFolderFileSource folder = new LocalFolderFileSource(_dir, false);
        FileSourceFileSystemBackend backend = new FileSourceFileSystemBackend(folder, "/m", Path.Combine(_dir, "cache"));
        File.WriteAllBytes(Path.Combine(_dir, "A.DATA"), new byte[] { 1 });

        XatSidecar.Write(backend, SystemSecurityContext.Instance, "/m/A.DATA", new Dictionary<string, object> { ["rights"] = 1 });
        XatSidecar.Write(backend, SystemSecurityContext.Instance, "/m/A.DATA", new Dictionary<string, object> { ["rights"] = 1183 });

        IDictionary<string, object>? bag = XatSidecar.Read(backend, SystemSecurityContext.Instance, "/m/A.DATA");
        Assert.That(bag!["rights"], Is.EqualTo(1183));
        Assert.That(File.Exists(Path.Combine(_dir, "A.DATA.xat.tmp")), Is.False);
    }

    /// <summary>
    /// The Azure backend writes a .xat as one upload of the whole blob from memory. The old way went
    /// through a temporary file in the cache folder (and uploaded whatever it held when the stream
    /// closed), so with no cache folder it could not write at all.
    /// </summary>
    [Test]
    public async Task Azure_WriteWholeFile_IsOneUploadOfTheWholeBlob()
    {
        string cache = Path.Combine(_dir, "azure-cache");
        using FakeUploadServer server = new FakeUploadServer();
        AzureBlobFileSystemBackend backend = server.CreateBackend(cache);
        Directory.Delete(cache, true);

        byte[] content = { 1, 2, 3, 4, 5 };
        await Task.Run(() => ((IFileSystemBackend)backend).WriteWholeFile(SystemSecurityContext.Instance, "/A.DATA.xat", content));

        Assert.That(server.Puts, Is.EqualTo(1), "one upload");
        Assert.That(server.LastBody, Is.EqualTo(content));
        Assert.That(server.LastPath, Is.EqualTo("/devstoreaccount1/retrofs/A.DATA.xat"));
    }

    /// <summary>
    /// A SINTRAN disk image served by the COSMOS file server already holds SINTRAN's bytes: a file is
    /// read exactly as stored, and a new all-even-parity file is stored exactly as the client sent it.
    /// Adding or taking off the parity here would put it on twice (or take SINTRAN's own bit away).
    /// </summary>
    [Test]
    public async Task ImagePack_AddsNoParity_AndTakesNoneOff()
    {
        byte[] sintranText = { 0x48, 0xC5, 0xCC, 0xCC, 0xCF, 0x8D };
        using NdfsDisk disk = new NdfsDisk();
        await disk.Source.WriteAsync(disk.Path("OLD:SYMB"), new MemoryStream(sintranText));
        FileSourceFileSystemBackend backend = new FileSourceFileSystemBackend(disk.Source, "/fa-server", Path.Combine(_dir, "cache"));
        string user = disk.Path(string.Empty).Trim('/');
        FaUserFolders folders = new FaUserFolders(backend, "/fa-server", "image");
        IFaFileStore store = folders.ForUser(user)!;
        Assert.That(store, Is.Not.Null);

        Assert.That(store.Open("OLD:SYMB", false, out ushort read), Is.EqualTo(FaStoreStatus.Ok));
        byte[] back = new byte[16];
        Assert.That(store.Read(read, 0, back, out int got), Is.EqualTo(FaStoreStatus.Ok));
        Assert.That(back.AsSpan(0, got).ToArray(), Is.EqualTo(sintranText), "read as stored, no second parity");
        Assert.That(store.Close(read), Is.EqualTo(FaStoreStatus.Ok));

        Assert.That(store.Create("NEW:SYMB", out ushort _), Is.EqualTo(FaStoreStatus.Ok));
        Assert.That(store.Open("NEW:SYMB", true, out ushort write), Is.EqualTo(FaStoreStatus.Ok));
        Assert.That(store.Write(write, 0, sintranText), Is.EqualTo(FaStoreStatus.Ok));
        Assert.That(store.Close(write), Is.EqualTo(FaStoreStatus.Ok));
        Assert.That(disk.Read("NEW:SYMB"), Is.EqualTo(sintranText), "stored as SINTRAN sent it, bit 7 kept");
    }

    /// <summary>
    /// Passes every call on, and can be told to fail a write half way, after part of the content has
    /// gone through to the folder.
    /// </summary>
    private sealed class FailingWriteSource : IFileSource
    {
        private readonly IFileSource _inner;

        public FailingWriteSource(IFileSource inner)
        {
            _inner = inner;
        }

        public bool FailWrites { get; set; }

        public FileSourceDescription Describe() => _inner.Describe();

        public Task<IReadOnlyDictionary<string, string>> GetPropertiesAsync(string path, CancellationToken cancellationToken = default) => _inner.GetPropertiesAsync(path, cancellationToken);

        public Task<IReadOnlyList<FileMetadata>> ListAsync(string path, CancellationToken cancellationToken = default) => _inner.ListAsync(path, cancellationToken);

        public Task<FileMetadata?> GetEntryAsync(string path, CancellationToken cancellationToken = default) => _inner.GetEntryAsync(path, cancellationToken);

        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default) => _inner.OpenReadAsync(path, cancellationToken);

        public Task WriteAsync(string path, Stream content, IReadOnlyDictionary<string, string>? properties = null, CancellationToken cancellationToken = default)
        {
            return _inner.WriteAsync(path, FailWrites ? new HalfStream(content) : content, properties, cancellationToken);
        }

        public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => _inner.DeleteAsync(path, cancellationToken);

        public Task RenameAsync(string fromPath, string toPath, CancellationToken cancellationToken = default) => _inner.RenameAsync(fromPath, toPath, cancellationToken);

        public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default) => _inner.CreateFolderAsync(path, cancellationToken);

        public Task DeleteFolderAsync(string path, CancellationToken cancellationToken = default) => _inner.DeleteFolderAsync(path, cancellationToken);

        public Task SetPropertiesAsync(string path, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken = default) => _inner.SetPropertiesAsync(path, changes, cancellationToken);

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// Gives the first few bytes of a stream, then fails as a broken connection would.
    /// </summary>
    private sealed class HalfStream : Stream
    {
        private readonly Stream _inner;
        private bool _gaveSome;

        public HalfStream(Stream inner)
        {
            _inner = inner;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_gaveSome)
            {
                throw new IOException("The connection broke half way.");
            }

            _gaveSome = true;
            return _inner.Read(buffer, offset, Math.Min(count, 4));
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>
    /// A web server on the loopback address that takes blob uploads and remembers the last one.
    /// </summary>
    private sealed class FakeUploadServer : IDisposable
    {
        private readonly HttpListener _listener = new HttpListener();
        private readonly int _port;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly Task _loop;
        private int _puts;

        public FakeUploadServer()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            _port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _listener.Prefixes.Add("http://127.0.0.1:" + _port.ToString(CultureInfo.InvariantCulture) + "/");
            _listener.Start();
            _loop = Task.Run(Serve);
        }

        public int Puts => Volatile.Read(ref _puts);

        public byte[] LastBody { get; private set; } = Array.Empty<byte>();

        public string LastPath { get; private set; } = string.Empty;

        public AzureBlobFileSystemBackend CreateBackend(string cacheDirectory)
        {
            string key = Convert.ToBase64String(new byte[32]);
            AzureBlobOptions options = new AzureBlobOptions
            {
                ConnectionString = "DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;AccountKey=" + key
                    + ";BlobEndpoint=http://127.0.0.1:" + _port.ToString(CultureInfo.InvariantCulture) + "/devstoreaccount1;",
                ContainerName = "retrofs",
                CreateContainerIfNotExists = false,
                TempCacheDirectory = cacheDirectory,
            };
            return new AzureBlobFileSystemBackend(options, NullLogger<AzureBlobFileSystemBackend>.Instance);
        }

        private async Task Serve()
        {
            while (!_stop.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception ex) when (ex is HttpListenerException || ex is ObjectDisposedException || ex is InvalidOperationException)
                {
                    return;
                }

                HttpListenerResponse response = context.Response;
                if (context.Request.HttpMethod == "PUT")
                {
                    using MemoryStream body = new MemoryStream();
                    await context.Request.InputStream.CopyToAsync(body);
                    LastBody = body.ToArray();
                    LastPath = context.Request.Url!.AbsolutePath;
                    Interlocked.Increment(ref _puts);
                    response.StatusCode = 201;
                    response.Headers["ETag"] = "\"0x8DA2\"";
                    response.Headers["Last-Modified"] = DateTime.UtcNow.ToString("R", CultureInfo.InvariantCulture);
                }
                else
                {
                    response.StatusCode = 404;
                    response.Headers["x-ms-error-code"] = "BlobNotFound";
                }

                response.Close();
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Close();
            try
            {
                _loop.Wait(TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
                // The loop ends by exception when the listener closes.
            }

            _stop.Dispose();
        }
    }
}
