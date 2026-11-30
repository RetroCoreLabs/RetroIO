//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using RetroIO.Protocols.Econet.FileServer.Discs;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.FileServer.Paths;
using RetroIO.Protocols.Econet.FileServer.Sessions;
using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Protocols.Tnfs.Protocol;
using RetroIO.Protocols.Tnfs.Server;
using RetroIO.Protocols.Tnfs.Server.Handlers;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Tests.Security;

/// <summary>
/// Nothing outside the served folder can be reached through a mount point or through a link.
/// </summary>
/// <remarks>
/// Each test has a served folder with two folder links in it: "OUT" points at a folder
/// beside the served folder that holds SFILE, and "IN" points at a folder inside the served
/// folder that holds IFILE. The outside link must be refused; the inside link must still work.
/// Every link test runs once with a symbolic link and once with a directory junction.
/// </remarks>
[TestFixture]
[Category("Security")]
public sealed class ServedRootEscapeTests
{
    private string _parent = string.Empty;
    private string _served = string.Empty;
    private string _outLink = string.Empty;
    private string _inLink = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _parent = Path.Combine(Path.GetTempPath(), "retroio-escape-" + Guid.NewGuid().ToString("N"));
        _served = Path.Combine(_parent, "served");
        string outside = Path.Combine(_parent, "secret");
        string inside = Path.Combine(_served, "inside");
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(inside);
        File.WriteAllText(Path.Combine(outside, "SFILE"), "outside the served folder");
        File.WriteAllText(Path.Combine(inside, "IFILE"), "inside");
        _outLink = Path.Combine(_served, "OUT");
        _inLink = Path.Combine(_served, "IN");
    }

    [TearDown]
    public void TearDown()
    {
        LinkMaker.RemoveLinkThenFolder(_outLink, string.Empty);
        LinkMaker.RemoveLinkThenFolder(_inLink, _parent);
    }

    private void MakeLinks(FolderLinkKind kind)
    {
        LinkMaker.MakeFolderLinkOrSkip(kind, _outLink, Path.Combine(_parent, "secret"));
        LinkMaker.MakeFolderLinkOrSkip(kind, _inLink, Path.Combine(_served, "inside"));
    }

    // ---------------------------------------------------------------- TNFS

    /// <summary>
    /// A mount point with dot-dot that leaves the served folder is refused with the access
    /// denied answer that TNFS already gives a file path that tries to escape.
    /// </summary>
    [Test]
    public void Tnfs_MountPointWithDotDot_IsRefused()
    {
        using SessionManager sessions = new SessionManager(NullLogger<SessionManager>.Instance, TimeSpan.FromMinutes(10), maxSessionsPerIP: 8);
        SessionCommandHandler handler = new SessionCommandHandler(sessions, NullLogger<SessionCommandHandler>.Instance, _served, new LocalFileSystemBackend());

        TnfsMessage response = handler.HandleMount(MountRequest("/../secret"));

        Assert.That(response.Header.Status, Is.EqualTo((byte)TnfsReturnCode.EACCES));
    }

    /// <summary>
    /// A mount point that is a link out of the served folder is refused; one that is a link to
    /// a folder inside it mounts.
    /// </summary>
    [TestCase(FolderLinkKind.Symlink)]
    [TestCase(FolderLinkKind.Junction)]
    public void Tnfs_MountPointThroughLink_OutsideRefused_InsideMounts(FolderLinkKind kind)
    {
        MakeLinks(kind);
        using SessionManager sessions = new SessionManager(NullLogger<SessionManager>.Instance, TimeSpan.FromMinutes(10), maxSessionsPerIP: 8);
        SessionCommandHandler handler = new SessionCommandHandler(sessions, NullLogger<SessionCommandHandler>.Instance, _served, new LocalFileSystemBackend());

        Assert.That(handler.HandleMount(MountRequest("/OUT")).Header.Status, Is.EqualTo((byte)TnfsReturnCode.EACCES));
        Assert.That(handler.HandleMount(MountRequest("/IN")).Header.Status, Is.EqualTo((byte)TnfsReturnCode.SUCCESS));
    }

    /// <summary>
    /// The TNFS path check refuses a file reached through a link out of the served folder and
    /// allows a file reached through a link inside it.
    /// </summary>
    [TestCase(FolderLinkKind.Symlink)]
    [TestCase(FolderLinkKind.Junction)]
    public void Tnfs_FilePathThroughLink_OutsideRefused_InsideAllowed(FolderLinkKind kind)
    {
        MakeLinks(kind);
        LocalFileSystemBackend backend = new LocalFileSystemBackend();

        Assert.That(PathValidator.IsPathSafe("/OUT/SFILE", _served, backend), Is.False, "through the outside link");
        Assert.That(PathValidator.IsPathSafe("/OUT", _served, backend), Is.False, "the outside link itself");
        Assert.That(PathValidator.IsPathSafe("/IN/IFILE", _served, backend), Is.True, "through the inside link");
        Assert.That(PathValidator.IsPathSafe("/OUT/SFILE", _served), Is.False, "without a backend");
    }

    // ---------------------------------------------------------------- Econet

    /// <summary>
    /// The Econet path resolver answers "Not found" for a file reached through a link out of the
    /// disc, and finds a file reached through a link inside it.
    /// </summary>
    [TestCase(FolderLinkKind.Symlink)]
    [TestCase(FolderLinkKind.Junction)]
    public void Econet_PathThroughLink_OutsideNotFound_InsideFound(FolderLinkKind kind)
    {
        // The Econet root holds disc folders; disc 0 here is the served folder, named 0RetroFS.
        string econetRoot = Path.Combine(_parent, "econet");
        Directory.CreateDirectory(econetRoot);
        string disc = Path.Combine(econetRoot, "0RetroFS");
        Directory.Move(_served, disc);
        _served = disc;
        _outLink = Path.Combine(disc, "OUT");
        _inLink = Path.Combine(disc, "IN");
        MakeLinks(kind);

        LocalFileSystemBackend backend = new LocalFileSystemBackend();
        DiscCatalog discs = new DiscCatalog(backend, econetRoot, "RetroFS");
        PathResolver resolver = new PathResolver(backend, discs, econetRoot);
        FileServerSession session = new FileServerSession();

        bool outside = resolver.TryResolve(session, "$.OUT.SFILE", out string _, out byte outsideError, out string _);
        bool inside = resolver.TryResolve(session, "$.IN.IFILE", out string insidePath, out byte _, out string _);

        Assert.That(outside, Is.False, "through the outside link");
        Assert.That(outsideError, Is.EqualTo(FileServerErrors.NotFound));
        Assert.That(inside, Is.True, "through the inside link: " + insidePath);
    }

    // ---------------------------------------------------------------- Local folder file source

    /// <summary>
    /// A host folder file source answers "not found" for a file reached through a link out of
    /// the folder, and reads a file reached through a link inside it.
    /// </summary>
    [TestCase(FolderLinkKind.Symlink)]
    [TestCase(FolderLinkKind.Junction)]
    public async Task LocalFolderSource_ThroughLink_OutsideNotFound_InsideReads(FolderLinkKind kind)
    {
        MakeLinks(kind);
        using LocalFolderFileSource source = new LocalFolderFileSource(_served, false);

        FileSourceException? refused = null;
        try
        {
            using Stream s = await source.OpenReadAsync("/OUT/SFILE");
        }
        catch (FileSourceException e)
        {
            refused = e;
        }

        Assert.That(refused, Is.Not.Null, "the file outside was read");
        Assert.That(refused!.Error, Is.EqualTo(FileSourceError.NotFound));
        Assert.That(await source.GetEntryAsync("/OUT/SFILE"), Is.Null);

        using Stream inside = await source.OpenReadAsync("/IN/IFILE");
        using StreamReader reader = new StreamReader(inside, Encoding.UTF8);
        Assert.That(await reader.ReadToEndAsync(), Is.EqualTo("inside"));
    }

    // ---------------------------------------------------------------- COSMOS folder store

    /// <summary>
    /// The COSMOS folder store refuses a file name that is a link to a file outside the served
    /// folder, with the same bad name answer it gives a name with dot-dot, and opens a name that
    /// is a link to a file inside it. A file cannot be a junction, so only a symbolic link is tested.
    /// </summary>
    /// <param name="withBackend">
    /// True to run the store over the local file system backend, false over the host disk directly.
    /// </param>
    [TestCase(false)]
    [TestCase(true)]
    public void CosmosStore_FileLink_OutsideRefused_InsideOpens(bool withBackend)
    {
        // Links on top-level files: a COSMOS name has no folders in it.
        string outsideFileLink = Path.Combine(_served, "LEAK.DATA");
        string insideFileLink = Path.Combine(_served, "NEAR.DATA");
        LinkMaker.MakeFileLinkOrSkip(outsideFileLink, Path.Combine(_parent, "secret", "SFILE"));
        LinkMaker.MakeFileLinkOrSkip(insideFileLink, Path.Combine(_served, "inside", "IFILE"));

        FolderFileStore store = withBackend
            ? new FolderFileStore(new LocalFileSystemBackend(), _served, "local backend")
            : new FolderFileStore(_served);

        Assert.That(store.Open("LEAK:DATA", forWrite: false, out ushort _), Is.EqualTo(FaStoreStatus.BadName));
        Assert.That(store.Open("NEAR:DATA", forWrite: false, out ushort handle), Is.EqualTo(FaStoreStatus.Ok));
        Assert.That(store.Close(handle), Is.EqualTo(FaStoreStatus.Ok));
    }

    private static TnfsMessage MountRequest(string mountPoint)
    {
        byte[] mountBytes = Encoding.ASCII.GetBytes(mountPoint);
        byte[] packet = new byte[4 + 2 + mountBytes.Length + 1 + 1 + 1];
        int offset = 0;
        packet[offset++] = 0x00;
        packet[offset++] = 0x00;
        packet[offset++] = 0x00;
        packet[offset++] = TnfsConstants.TNFS_MOUNT;
        packet[offset++] = (byte)TnfsConstants.PROTOVERSION_LSB;
        packet[offset++] = (byte)TnfsConstants.PROTOVERSION_MSB;
        mountBytes.CopyTo(packet, offset);
        offset += mountBytes.Length;

        // The mount point, then an empty user name and an empty password, each ending in zero.
        packet[offset++] = 0;
        packet[offset++] = 0;
        packet[offset++] = 0;
        return TnfsMessage.ParseRequest(packet, IPAddress.Parse("127.0.0.1"), 12345, 0);
    }
}
