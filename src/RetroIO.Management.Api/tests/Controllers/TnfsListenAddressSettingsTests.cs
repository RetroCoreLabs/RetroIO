//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using RetroIO.Management.Api.Controllers;
using RetroIO.Management.Contracts;

namespace RetroIO.Management.Api.Tests.Controllers;

/// <summary>
/// The addresses TNFS listens on, over UDP and over TCP, through the management API: shown, changed, and
/// written to tnfs-config.json, the file the server loads; a bad address is refused.
/// </summary>
[TestFixture]
public class TnfsListenAddressSettingsTests
{
    private string _folder = null!;

    [SetUp]
    public void SetUp()
    {
        _folder = Path.Combine(Path.GetTempPath(), "tnfs-listen-api-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    /// <summary>
    /// The default is every address (0.0.0.0) for both; a change reaches the file the server loads.
    /// </summary>
    [Test]
    public void TheListenAddresses_AreShown_AndChanged_InTheFileTheServerLoads()
    {
        SettingsController controller = new SettingsController(NullLogger<SettingsController>.Instance, _folder, _folder);
        TnfsSettingsDto before = ((ApiResponse<TnfsSettingsDto>)((OkObjectResult)controller.GetTnfsSettings().Result!).Value!).Data!;
        Assert.That(before.UdpBindAddresses, Is.EqualTo(new[] { "0.0.0.0" }));
        Assert.That(before.TcpBindAddresses, Is.EqualTo(new[] { "0.0.0.0" }));

        UpdateTnfsSettingsRequest request = new UpdateTnfsSettingsRequest
        {
            UdpBindAddresses = new List<string> { "127.0.0.1" },
            TcpBindAddresses = new List<string> { "127.0.0.1", "::1" },
        };
        Assert.That(controller.UpdateTnfsSettings(request).Result, Is.InstanceOf<OkObjectResult>());

        RetroIO.Server.Hosting.Configuration.TnfsServerConfiguration loaded =
            RetroIO.Server.Hosting.ProtocolConfigurationLoader.LoadTnfsConfiguration(
                _folder, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        Assert.That(loaded.UdpBindAddresses, Is.EqualTo(new[] { "127.0.0.1" }));
        Assert.That(loaded.TcpBindAddresses, Is.EqualTo(new[] { "127.0.0.1", "::1" }));
    }

    /// <summary>
    /// An entry that is not an IP address, or an empty list, refuses the whole change.
    /// </summary>
    [TestCase("localhost")]
    [TestCase("300.1.1.1")]
    [TestCase(null)]
    public void ABadListenAddress_IsRefused(string? address)
    {
        SettingsController controller = new SettingsController(NullLogger<SettingsController>.Instance, _folder, _folder);
        List<string> list = address == null ? new List<string>() : new List<string> { address };

        Assert.That(controller.UpdateTnfsSettings(new UpdateTnfsSettingsRequest { TcpBindAddresses = list }).Result, Is.InstanceOf<BadRequestObjectResult>(), "TCP");
        Assert.That(controller.UpdateTnfsSettings(new UpdateTnfsSettingsRequest { UdpBindAddresses = list }).Result, Is.InstanceOf<BadRequestObjectResult>(), "UDP");
    }
}
