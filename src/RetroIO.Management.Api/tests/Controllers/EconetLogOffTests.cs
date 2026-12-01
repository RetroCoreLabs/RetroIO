//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using RetroIO.Identity;
using RetroIO.Management.Api.Controllers;
using RetroIO.Management.Contracts;
using RetroIO.Protocols.Econet.FileServer;
using RetroIO.Protocols.Econet.FileServer.Bulk;
using RetroIO.Protocols.Econet.FileServer.Configuration;
using RetroIO.Protocols.Econet.FileServer.Discs;
using RetroIO.Protocols.Econet.FileServer.Handles;
using RetroIO.Protocols.Econet.FileServer.Paths;
using RetroIO.Protocols.Econet.FileServer.Sessions;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Server.Core.FileSystem;

namespace RetroIO.Management.Api.Tests.Controllers;

/// <summary>
/// The admin tool's Econet log-off (POST api/v1/econet/sessions/logoff), which ends a session with
/// the same routine as *FLOG and function 0x60 sub-code 20.
/// </summary>
[TestFixture]
public sealed class EconetLogOffTests
{
    private string _dir = string.Empty;
    private FileServerContext _context = null!;
    private EconetController _controller = null!;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "retroio-mgmt-econet-logoff-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        string root = Path.Combine(_dir, "econet-root");
        LocalFileSystemBackend backend = new LocalFileSystemBackend();
        FileServerBootstrap.EnsureLayout(backend, root, "RetroSrv");

        JsonRetroIDP idp = new JsonRetroIDP(Path.Combine(_dir, "users.json"), Path.Combine(_dir, "groups.json"));
        AddUser(idp, "ALICE");
        AddUser(idp, "BOB");
        idp.SaveAsync().AsTask().GetAwaiter().GetResult();

        EconetUserDirectory users = new EconetUserDirectory(idp);
        DiscCatalog discs = new DiscCatalog(backend, root, "RetroSrv");
        FileServerSessionManager sessions = new FileServerSessionManager(backend, users, discs, root);
        _context = new FileServerContext(
            backend,
            users,
            discs,
            sessions,
            new FileServerHandleManager(),
            new PathResolver(backend, discs, root),
            new BulkTransferManager(),
            new FileServerConfiguration(),
            new FileServerClock(),
            root,
            "RetroSrv",
            FileServerCommandHandler.DefaultVersionString);
        _controller = new EconetController(new Mock<ILogger<EconetController>>().Object, sessions, fileServer: _context);

        Assert.That(sessions.TryLogin(1, 10, "ALICE", string.Empty, out _, out _, out _), Is.True);
        Assert.That(sessions.TryLogin(1, 11, "ALICE", string.Empty, out _, out _, out _), Is.True);
        Assert.That(sessions.TryLogin(1, 12, "BOB", string.Empty, out _, out _, out _), Is.True);
    }

    [TearDown]
    public void TearDown()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
            // A temp folder left behind is harmless.
        }
    }

    private static void AddUser(JsonRetroIDP idp, string name)
    {
        RetroUser user = new RetroUser
        {
            UserId = Guid.NewGuid(),
            Username = name,
            DisplayName = name,
            IsActive = true,
            AllowEconet = true,
        };
        user.Metadata[EconetMetadataKeys.AllowEmptyPassword] = "true";
        user.Metadata[EconetMetadataKeys.DiscMask] = "65535";
        idp.CreateUserAsync(user).AsTask().GetAwaiter().GetResult();
    }

    private static int LoggedOff(ActionResult<ApiResponse<EconetLogOffResponse>> result)
    {
        OkObjectResult ok = (OkObjectResult)result.Result!;
        return ((ApiResponse<EconetLogOffResponse>)ok.Value!).Data!.LoggedOff;
    }

    [Test]
    public void ByStation_LogsOnlyThatStationOff()
    {
        Assert.That(LoggedOff(_controller.LogOff(new EconetLogOffRequest { Station = "1.12" })), Is.EqualTo(1));

        Assert.That(_context.Sessions.IsLoggedIn(1, 12), Is.False);
        Assert.That(_context.Sessions.IsLoggedIn(1, 10), Is.True);
        Assert.That(LoggedOff(_controller.LogOff(new EconetLogOffRequest { Station = "1.12" })), Is.EqualTo(0), "already off");
    }

    [Test]
    public void ByUser_LogsEveryStationOfThatUserOff()
    {
        Assert.That(LoggedOff(_controller.LogOff(new EconetLogOffRequest { Username = "alice" })), Is.EqualTo(2));

        Assert.That(_context.Sessions.IsLoggedIn(1, 10), Is.False);
        Assert.That(_context.Sessions.IsLoggedIn(1, 11), Is.False);
        Assert.That(_context.Sessions.IsLoggedIn(1, 12), Is.True);
    }

    [Test]
    public void ByStation_ClosesTheStationsFiles_AndReleasesItsTransfers()
    {
        string file = Path.Combine(_dir, "open-file");
        using FileStream stream = new FileStream(file, FileMode.Create, FileAccess.ReadWrite);
        byte handle = _context.Handles.AllocateHandle(1, 12, manyHandles: false);
        Assert.That(_context.Handles.TryOpen(handle, file, stream, false, 1, 12, out OpenFileHandle _), Is.True);
        _context.BulkTransfers.RegisterLoadTransfer(new OutboundLoadTransfer
        {
            ClientNet = 1,
            ClientStation = 12,
            DataPort = 0x91,
            ReplyPort = 0x90,
            TriggerSequence = 0,
            Queue = new Queue<BulkPacket>(),
        });

        Assert.That(LoggedOff(_controller.LogOff(new EconetLogOffRequest { Station = "1.12" })), Is.EqualTo(1));

        Assert.That(_context.Handles.Get(1, 12, handle), Is.Null, "open file still listed");
        Assert.That(stream.CanRead, Is.False, "open file stream still open");
        Assert.That(_context.BulkTransfers.GetLoadTransfer(1, 12), Is.Null, "load transfer");
    }

    [Test]
    public void NeitherOrBoth_OrABadStation_AreRefused()
    {
        Assert.That(_controller.LogOff(new EconetLogOffRequest()).Result, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That(_controller.LogOff(new EconetLogOffRequest { Station = "1.10", Username = "BOB" }).Result, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That(_controller.LogOff(new EconetLogOffRequest { Station = "1.999" }).Result, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That(_context.Sessions.GetActiveSessionCount(), Is.EqualTo(3));
    }

    [Test]
    public void WithoutAnEconetServer_Is503()
    {
        EconetController controller = new EconetController(new Mock<ILogger<EconetController>>().Object);

        ObjectResult result = (ObjectResult)controller.LogOff(new EconetLogOffRequest { Station = "1.10" }).Result!;

        Assert.That(result.StatusCode, Is.EqualTo(503));
    }
}
