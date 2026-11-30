//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using RetroIO.Management.Api.Controllers;
using RetroIO.Management.Contracts;

namespace RetroIO.Management.Api.Tests.Controllers;

/// <summary>
/// The folder picker shows only what is inside its chosen top folders: the list is kept in the
/// settings, a path outside is refused, and a link that leads outside is neither shown nor followed.
/// </summary>
[TestFixture]
public class HostFoldersControllerTests
{
    private string _top = null!;
    private string _data = null!;
    private string _images = null!;
    private string _outside = null!;

    [SetUp]
    public void SetUp()
    {
        _top = Path.Combine(Path.GetTempPath(), "retroio-host-folders-" + Guid.NewGuid().ToString("N"));
        _data = Path.Combine(_top, "data");
        _images = Path.Combine(_top, "images");
        _outside = Path.Combine(_top, "outside");
        Directory.CreateDirectory(_data);
        Directory.CreateDirectory(Path.Combine(_images, "sub"));
        Directory.CreateDirectory(_outside);
        File.WriteAllBytes(Path.Combine(_images, "a.img"), new byte[10]);
        File.WriteAllBytes(Path.Combine(_images, "b.img.gz"), new byte[5]);
        File.WriteAllBytes(Path.Combine(_images, "c.txt"), new byte[1]);
        File.WriteAllBytes(Path.Combine(_outside, "secret.img"), new byte[1]);
    }

    [TearDown]
    public void TearDown()
    {
        string link = Path.Combine(_images, "escape");
        if (new FileInfo(link).LinkTarget != null)
        {
            // Deleting a link folder removes only the link, never what it points at.
            Directory.Delete(link);
        }

        if (Directory.Exists(_top))
        {
            Directory.Delete(_top, true);
        }
    }

    [Test]
    public void Roots_StartWithTheDataFolder_AndAreAddedAndRemovedAndSaved()
    {
        HostFoldersController controller = new HostFoldersController(_data);
        List<HostFolderRootDto> roots = Data(controller.GetRoots());
        Assert.That(roots.Count, Is.EqualTo(1));
        Assert.That(roots[0].Path, Is.EqualTo(Path.GetFullPath(_data)));
        Assert.That(roots[0].Exists, Is.True);

        roots = Data(controller.AddRoot(new HostFolderRootRequest { Path = _images }));
        Assert.That(roots.Count, Is.EqualTo(2));
        Assert.That(File.Exists(Path.Combine(_data, HostFoldersController.SettingsFileName)), Is.True);
        Assert.That(Data(new HostFoldersController(_data).GetRoots()).Count, Is.EqualTo(2), "kept in the settings file");

        Assert.That(controller.AddRoot(new HostFolderRootRequest { Path = _images }).Result, Is.InstanceOf<ConflictObjectResult>());
        Assert.That(controller.AddRoot(new HostFolderRootRequest { Path = Path.Combine(_top, "not-there") }).Result, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That(controller.AddRoot(new HostFolderRootRequest { Path = "relative" }).Result, Is.InstanceOf<BadRequestObjectResult>());

        roots = Data(controller.RemoveRoot(_data));
        Assert.That(roots.Count, Is.EqualTo(1));
        Assert.That(roots[0].Path, Is.EqualTo(Path.GetFullPath(_images)));
        Assert.That(Directory.Exists(_data), Is.True, "nothing on the disk is touched");
        Assert.That(controller.RemoveRoot(_data).Result, Is.InstanceOf<NotFoundObjectResult>());
    }

    [Test]
    public void Browse_ShowsFoldersThenFilesWithTheFilter_MatchingADoubleEnding()
    {
        HostFoldersController controller = Controller();

        List<HostFolderEntryDto> all = Data(controller.Browse(_images, null));
        Assert.That(Names(all), Is.EqualTo(new[] { "sub", "a.img", "b.img.gz", "c.txt" }));
        Assert.That(all[0].IsFolder, Is.True);
        Assert.That(all[1].IsFolder, Is.False);
        Assert.That(all[1].Size, Is.EqualTo(10));
        Assert.That(all[1].FullPath, Is.EqualTo(Path.Combine(Path.GetFullPath(_images), "a.img")));

        Assert.That(Names(Data(controller.Browse(_images, ".img.gz"))), Is.EqualTo(new[] { "sub", "b.img.gz" }));
        Assert.That(Names(Data(controller.Browse(_images, ".img, .img.gz"))), Is.EqualTo(new[] { "sub", "a.img", "b.img.gz" }));
        Assert.That(Names(Data(controller.Browse(Path.Combine(_images, "sub"), null))), Is.Empty);

        List<HostFolderEntryDto> top = Data(controller.Browse(null, null));
        Assert.That(top.Count, Is.EqualTo(1));
        Assert.That(top[0].FullPath, Is.EqualTo(Path.GetFullPath(_images)));
    }

    [Test]
    public void Browse_OutsideTheTopFolders_IsRefused_DotDotAndASiblingToo()
    {
        HostFoldersController controller = Controller();

        Assert.That(Status(controller.Browse(_outside, null)), Is.EqualTo(403));
        Assert.That(Status(controller.Browse(Path.Combine(_images, "..", "outside"), null)), Is.EqualTo(403));
        Assert.That(Status(controller.Browse(_images + "-x", null)), Is.EqualTo(403));
        Assert.That(Status(controller.Browse("relative", null)), Is.EqualTo(403));
    }

    [Test]
    public void ALinkThatLeadsOutside_IsNotShown_AndBrowsingThroughItIsRefused()
    {
        string link = Path.Combine(_images, "escape");
        MakeJunctionOrSkip(link, _outside);
        HostFoldersController controller = Controller();

        Assert.That(Names(Data(controller.Browse(_images, null))), Does.Not.Contain("escape"));
        Assert.That(Status(controller.Browse(link, null)), Is.EqualTo(403));
        Assert.That(Directory.GetFiles(link).Length, Is.EqualTo(1), "the link itself works; only the picker refuses it");
    }

    private HostFoldersController Controller()
    {
        HostFoldersController controller = new HostFoldersController(_data);
        Data(controller.AddRoot(new HostFolderRootRequest { Path = _images }));
        Data(controller.RemoveRoot(_data));
        return controller;
    }

    private static List<T> Data<T>(ActionResult<ApiResponse<List<T>>> result)
    {
        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>(), () => ((ObjectResult)result.Result!).Value is ApiResponse<List<T>> r ? r.Error?.Message ?? string.Empty : string.Empty);
        return ((ApiResponse<List<T>>)((OkObjectResult)result.Result!).Value!).Data!;
    }

    private static int? Status<T>(ActionResult<T> result)
    {
        return ((ObjectResult)result.Result!).StatusCode;
    }

    private static string[] Names(List<HostFolderEntryDto> entries)
    {
        string[] names = new string[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            names[i] = entries[i].Name;
        }

        return names;
    }

    // A directory junction needs no special rights on Windows; elsewhere a symbolic link is tried.
    private static void MakeJunctionOrSkip(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                Directory.CreateSymbolicLink(link, target);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Assert.Ignore("A symbolic link cannot be made here: " + e.Message);
            }

            return;
        }

        ProcessStartInfo start = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("/c");
        start.ArgumentList.Add("mklink");
        start.ArgumentList.Add("/J");
        start.ArgumentList.Add(link);
        start.ArgumentList.Add(target);
        using Process? process = Process.Start(start);
        if (process == null)
        {
            Assert.Ignore("cmd.exe could not be started to make a junction.");
            return;
        }

        string error = process.StandardError.ReadToEnd();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0 || !Directory.Exists(link))
        {
            Assert.Ignore("A directory junction cannot be made here: " + error);
        }
    }
}
