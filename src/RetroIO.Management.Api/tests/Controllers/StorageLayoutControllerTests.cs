//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using NUnit.Framework;
using RetroIO.Management.Api.Controllers;
using RetroIO.Management.Contracts;
using RetroIO.Server.Core.FileSystem;

namespace RetroIO.Management.Api.Tests.Controllers;

/// <summary>
/// The move action of the storage layout through the API: a dry run lists the moves and changes nothing,
/// Apply makes them, and with no root known the request is refused.
/// </summary>
[TestFixture]
public sealed class StorageLayoutControllerTests
{
    private string _top = null!;
    private string _app = null!;
    private string _data = null!;
    private string _root = null!;
    private string _tnfs = null!;

    [SetUp]
    public void SetUp()
    {
        _top = Path.Combine(Path.GetTempPath(), "retroio-layout-api-" + Guid.NewGuid().ToString("N"));
        _app = Path.Combine(_top, "app");
        _data = Path.Combine(_top, "data");
        _root = Path.Combine(_top, "root");
        _tnfs = Path.Combine(_top, "tnfs");
        Directory.CreateDirectory(_app);
        Directory.CreateDirectory(_data);
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_tnfs);
        File.WriteAllText(Path.Combine(_tnfs, "DEMO.ATR"), "x");

        // The TNFS folder the server served before the layout, as the TNFS settings page saves it.
        string json = "{ \"RootDirectory\": " + System.Text.Json.JsonSerializer.Serialize(_tnfs) + " }";
        File.WriteAllText(Path.Combine(_data, "tnfs-config.json"), json);
    }

    [TearDown]
    public void TearDown()
    {
        Directory.Delete(_top, true);
    }

    [Test]
    public void DryRun_ListsTheMove_AndChangesNothing()
    {
        StorageLayoutController controller = new StorageLayoutController(null, null, new LocalFileSystemBackend(), _app, _data);

        StorageLayoutMoveResultDto result = Data(controller.Move(new StorageLayoutMoveRequest { Root = _root }));

        Assert.That(result.Applied, Is.False);
        Assert.That(result.MoveCount, Is.EqualTo(1));
        Assert.That(result.Items[0].To, Is.EqualTo(Path.Combine(_root, "public", "DEMO.ATR")));
        Assert.That(result.Items[0].Done, Is.False);
        Assert.That(File.Exists(Path.Combine(_tnfs, "DEMO.ATR")), Is.True, "a dry run moved a file");
        Assert.That(Directory.GetFileSystemEntries(_root), Is.Empty, "a dry run wrote into the root");
    }

    [Test]
    public void Apply_MakesTheMove()
    {
        StorageLayoutController controller = new StorageLayoutController(null, null, new LocalFileSystemBackend(), _app, _data);

        StorageLayoutMoveResultDto result = Data(controller.Move(new StorageLayoutMoveRequest { Root = _root, Apply = true }));

        Assert.That(result.Applied, Is.True);
        Assert.That(result.Items[0].Done, Is.True);
        Assert.That(File.Exists(Path.Combine(_root, "public", "DEMO.ATR")), Is.True);
        Assert.That(File.Exists(Path.Combine(_tnfs, "DEMO.ATR")), Is.False);
    }

    [Test]
    public void NoRootKnown_IsRefused()
    {
        StorageLayoutController controller = new StorageLayoutController(null, null, new LocalFileSystemBackend(), _app, _data);

        Assert.That(controller.Move(new StorageLayoutMoveRequest()).Result, Is.InstanceOf<BadRequestObjectResult>());
    }

    private static T Data<T>(ActionResult<ApiResponse<T>> result)
    {
        OkObjectResult ok = (OkObjectResult)result.Result!;
        ApiResponse<T> response = (ApiResponse<T>)ok.Value!;
        return response.Data!;
    }
}
