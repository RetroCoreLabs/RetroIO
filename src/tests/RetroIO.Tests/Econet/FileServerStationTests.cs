//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using RetroIO.Identity;
using RetroIO.Protocols.Econet.FileServer;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Tests.TNFS;

namespace RetroIO.Tests.Econet;

/// <summary>
/// The station number of the file server itself.
/// An AUN datagram has no station field: it
/// holds ptype, port, ctrl, pad and the 32-bit seq, then the data.
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class FileServerStationTests
{
    [Test]
    public void Options_StationDefaultsTo254()
    {
        Assert.That(new EconetFileServerOptions().Station, Is.EqualTo(254));
    }

    [Test]
    public void Registration_PassesTheConfiguredNetAndStationToTheContext()
    {
        ServiceCollection services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IFileSystemBackend>(new MockFileSystemBackend());
        EconetTestUsers.CreateDirectory(out IRetroIDP idp);
        services.AddSingleton(idp);

        services.AddEconetFileServer(o =>
        {
            o.EnableUdp = false;
            o.Net = 7;
            o.Station = 99;
        });

        using ServiceProvider provider = services.BuildServiceProvider();
        FileServerContext context = provider.GetRequiredService<FileServerContext>();

        Assert.That(context.ServerNet, Is.EqualTo(7));
        Assert.That(context.ServerStation, Is.EqualTo(99));
    }
}
