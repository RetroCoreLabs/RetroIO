//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using RetroIO.Management.Api.Controllers;
using RetroIO.Management.Contracts;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;

namespace RetroIO.Management.Api.Tests.Controllers;

/// <summary>
/// The volume browser stays inside its volumes folder: a sibling folder whose name starts with
/// the same letters, such as "volumes-x" beside "volumes", is not inside it.
/// </summary>
/// <remarks>
/// The backend is a mock, so nothing on the disk is touched.
/// </remarks>
[TestFixture]
public class VolumesControllerPathTests
{
    private Mock<IFileSystemBackend> _backend = null!;
    private VolumesController _controller = null!;
    private string _volumesPath = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _backend = new Mock<IFileSystemBackend>();
        _backend.Setup(b => b.DirectoryExists(It.IsAny<ISecurityContext>(), It.IsAny<string>()))
            .Returns<ISecurityContext, string>((c, p) =>
            {
                // The first path the controller asks about is its own volumes folder.
                if (_volumesPath.Length == 0)
                    _volumesPath = p;
                return true;
            });
        _backend.Setup(b => b.GetFileName(It.IsAny<string>())).Returns<string>(Path.GetFileName);
        _backend.Setup(b => b.GetFullPath(It.IsAny<string>())).Returns<string>(p => p);
        _backend.Setup(b => b.FileExists(It.IsAny<ISecurityContext>(), It.IsAny<string>())).Returns(true);
        _backend.Setup(b => b.IsDirectory(It.IsAny<ISecurityContext>(), It.IsAny<string>())).Returns(false);
        _backend.Setup(b => b.EnumerateFileSystemEntries(It.IsAny<ISecurityContext>(), It.IsAny<string>())).Returns(Array.Empty<string>());
        _backend.Setup(b => b.GetFileInfo(It.IsAny<ISecurityContext>(), It.IsAny<string>())).Returns(new BackendFileInfo(10, null, null, null));

        _controller = new VolumesController(_backend.Object, new Mock<ILogger<VolumesController>>().Object);
        _controller.GetVolumes();
        Assert.That(_volumesPath, Is.Not.Empty);
    }

    /// <summary>
    /// Browsing a sibling folder named like the volumes folder plus "-x" is refused as an invalid path.
    /// </summary>
    [Test]
    public void BrowseVolume_SiblingFolderWithSameStart_IsRefused()
    {
        ActionResult<ApiResponse<VolumeContentsResponse>> result =
            _controller.BrowseVolume(new VolumeContentsRequest { Path = _volumesPath + "-x" });

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
    }

    /// <summary>
    /// Volume information for a file in a sibling folder named like the volumes folder plus "-x" is refused.
    /// </summary>
    [Test]
    public void GetVolumeInfo_FileInSiblingFolderWithSameStart_IsRefused()
    {
        ActionResult<ApiResponse<VolumeDto>> result =
            _controller.GetVolumeInfo(Path.Combine(_volumesPath + "-x", "DISK.d64"));

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
    }

    /// <summary>
    /// The volumes folder itself and a file inside it are still allowed.
    /// </summary>
    [Test]
    public void TheVolumesFolderAndAFileInIt_AreAllowed()
    {
        Assert.That(_controller.BrowseVolume(new VolumeContentsRequest { Path = _volumesPath }).Result, Is.InstanceOf<OkObjectResult>());
        Assert.That(_controller.GetVolumeInfo(Path.Combine(_volumesPath, "DISK.d64")).Result, Is.InstanceOf<OkObjectResult>());
    }
}
