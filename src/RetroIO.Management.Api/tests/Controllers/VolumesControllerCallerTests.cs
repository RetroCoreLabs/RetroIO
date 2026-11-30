//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using RetroIO.Management.Api.Controllers;
using RetroIO.Management.Contracts;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;

namespace RetroIO.Management.Api.Tests.Controllers;

/// <summary>
/// Tests that the volume browser passes the signed-in administrator with every call to the storage.
/// </summary>
[TestFixture]
public class VolumesControllerCallerTests
{
    [Test]
    public void SignedInAdmin_IsPassedWithEveryStorageCall()
    {
        List<ISecurityContext> callers = new List<ISecurityContext>();
        Mock<IFileSystemBackend> backend = new Mock<IFileSystemBackend>();
        backend.Setup(b => b.DirectoryExists(It.IsAny<ISecurityContext>(), It.IsAny<string>()))
            .Returns<ISecurityContext, string>((c, p) =>
            {
                callers.Add(c);
                return true;
            });
        backend.Setup(b => b.EnumerateFileSystemEntries(It.IsAny<ISecurityContext>(), It.IsAny<string>()))
            .Returns<ISecurityContext, string>((c, p) =>
            {
                callers.Add(c);
                return Array.Empty<string>();
            });

        string userId = Guid.NewGuid().ToString("D");
        ClaimsPrincipal user = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Name, "admin"),
            new Claim(ManagementAuth.UserIdClaim, userId),
            new Claim(ManagementAuth.AdminClaim, "true")
        }, "test"));

        VolumesController controller = new VolumesController(backend.Object, new Mock<ILogger<VolumesController>>().Object);
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = user } };
        controller.GetVolumes();

        Assert.That(callers.Count, Is.EqualTo(2), "the folder check and the listing");
        for (int i = 0; i < callers.Count; i++)
        {
            Assert.That(callers[i].UserId, Is.EqualTo(userId));
            Assert.That(callers[i].UserDisplayName, Is.EqualTo("admin"));
            Assert.That(callers[i].IsAdministrator, Is.True);
        }

        Assert.That(callers[1], Is.SameAs(callers[0]), "one context per request");
    }
}
