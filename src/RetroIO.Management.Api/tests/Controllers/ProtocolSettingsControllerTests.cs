//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using RetroIO.Management.Api.Controllers;
using RetroIO.Management.Contracts;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;

namespace RetroIO.Management.Api.Tests.Controllers;

/// <summary>
/// The DriveWire and XMSG node settings pages write the files the server itself loads at start.
/// </summary>
[TestFixture]
public class ProtocolSettingsControllerTests
{
    private string _data = null!;

    [SetUp]
    public void SetUp()
    {
        _data = Path.Combine(Path.GetTempPath(), "retroserver-settings-test-" + Guid.NewGuid().ToString("N"));
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_data))
        {
            Directory.Delete(_data, true);
        }
    }

    /// <summary>
    /// DriveWire settings saved through the API are what the server's own loader reads at the next start.
    /// </summary>
    [Test]
    public void DriveWire_Saved_IsWhatTheServerLoads()
    {
        DriveWireController controller = new DriveWireController(null, _data);
        DriveWireSettingsDto settings = Data(controller.GetSettings());
        settings.Port = 65500;
        settings.TransactionTimeoutMilliseconds = 400;
        settings.PrintDirectory = "/print";
        settings.Drives.Add(new DriveWireDriveSettingDto { Drive = 1, Path = "/disks/games.dsk", ReadOnly = true });

        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<OkObjectResult>());

        DriveWireServerConfiguration loaded = ProtocolConfigurationLoader.LoadDriveWireConfiguration(_data, Empty());
        Assert.That(loaded.Port, Is.EqualTo(65500));
        Assert.That(loaded.TransactionTimeoutMilliseconds, Is.EqualTo(400));
        Assert.That(loaded.PrintDirectory, Is.EqualTo("/print"));
        Assert.That(loaded.Drives.Count, Is.EqualTo(1));
        Assert.That(loaded.Drives[0].Path, Is.EqualTo("/disks/games.dsk"));
        Assert.That(loaded.Drives[0].ReadOnly, Is.True);
    }

    /// <summary>
    /// A drive listed twice, or a bad address, is refused and nothing is written.
    /// </summary>
    [Test]
    public void DriveWire_BadSettings_AreRefused()
    {
        DriveWireController controller = new DriveWireController(null, _data);
        DriveWireSettingsDto settings = Data(controller.GetSettings());
        settings.Drives.Add(new DriveWireDriveSettingDto { Drive = 0, Path = "a.dsk" });
        settings.Drives.Add(new DriveWireDriveSettingDto { Drive = 0, Path = "b.dsk" });
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>());

        settings.Drives.Clear();
        settings.BindAddress = "not-an-address";
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>());

        Assert.That(File.Exists(Path.Combine(_data, ProtocolConfigurationLoader.DriveWireConfigurationFileName)), Is.False);
    }

    /// <summary>
    /// Node settings saved through the API are what the server loads; the token is never sent back, is kept when
    /// no new one is given, and is removed by an empty one.
    /// </summary>
    [Test]
    public void XmsgNode_Saved_IsWhatTheServerLoads_AndTheTokenIsNeverShown()
    {
        XmsgNodeController controller = new XmsgNodeController(_data);
        XmsgNodeSettingsDto settings = Data(controller.GetSettings());
        settings.Enabled = true;
        settings.SystemNumber = 19998;
        settings.PeerSystemNumber = 102;
        settings.ProgramLogMinimum = "debug";
        settings.NewProgramToken = "secret";

        XmsgNodeSettingsDto saved = Data(controller.PutSettings(settings));
        Assert.That(saved.ProgramTokenSet, Is.True);
        Assert.That(saved.NewProgramToken, Is.Null);

        XmsgNodeServerConfiguration loaded = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(_data, Empty());
        Assert.That(loaded.Enabled, Is.True);
        Assert.That(loaded.SystemNumber, Is.EqualTo(19998));
        Assert.That(loaded.PeerSystemNumber, Is.EqualTo(102));
        Assert.That(loaded.ProgramLogMinimum, Is.EqualTo("Debug"));
        Assert.That(loaded.ProgramToken, Is.EqualTo("secret"));

        // No new token: the stored one stays.
        XmsgNodeSettingsDto again = Data(controller.GetSettings());
        again.Motd = "hello";
        controller.PutSettings(again);
        Assert.That(ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(_data, Empty()).ProgramToken, Is.EqualTo("secret"));

        // An empty one removes it.
        again.NewProgramToken = string.Empty;
        controller.PutSettings(again);
        Assert.That(ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(_data, Empty()).ProgramToken, Is.Null);
    }

    /// <summary>
    /// The HDLC link choice saved through the API is what the server loads and what the API reads back;
    /// a save that leaves the link fields out (a client from before them) keeps them; the Ethernet
    /// setting is kept for switching back.
    /// </summary>
    [Test]
    public void XmsgNode_HdlcLink_RoundTrips_AndASaveWithoutTheFieldsKeepsThem()
    {
        XmsgNodeController controller = new XmsgNodeController(_data);
        XmsgNodeSettingsDto settings = Data(controller.GetSettings());
        Assert.That(settings.Link, Is.EqualTo("ethernet"), "the default");
        settings.Enabled = true;
        settings.SystemNumber = 19998;
        settings.PeerSystemNumber = 100;
        settings.Link = "HDLC";
        settings.HdlcMode = "tcp_client";
        settings.HdlcHost = "127.0.0.1";
        settings.HdlcPort = 10362;

        XmsgNodeSettingsDto saved = Data(controller.PutSettings(settings));
        Assert.That(saved.Link, Is.EqualTo("hdlc"));

        XmsgNodeServerConfiguration loaded = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(_data, Empty());
        Assert.That(loaded.Link, Is.EqualTo("hdlc"));
        Assert.That(loaded.HdlcMode, Is.EqualTo("tcp_client"));
        Assert.That(loaded.HdlcHost, Is.EqualTo("127.0.0.1"));
        Assert.That(loaded.HdlcPort, Is.EqualTo(10362));
        Assert.That(loaded.Ethernet, Is.EqualTo("tcp:127.0.0.1:5010"));

        XmsgNodeSettingsDto read = Data(controller.GetSettings());
        Assert.That(read.Link, Is.EqualTo("hdlc"));
        Assert.That(read.HdlcHost, Is.EqualTo("127.0.0.1"));
        Assert.That(read.HdlcPort, Is.EqualTo(10362));

        // An older client sends none of the link fields.
        XmsgNodeSettingsDto older = new XmsgNodeSettingsDto
        {
            Enabled = true,
            SystemNumber = 19998,
            PeerSystemNumber = 100,
            Ethernet = read.Ethernet,
            ProgramBindAddress = read.ProgramBindAddress,
            ProgramPort = read.ProgramPort,
            ProgramLogMinimum = read.ProgramLogMinimum,
            Motd = "older client",
        };
        Assert.That(controller.PutSettings(older).Result, Is.InstanceOf<OkObjectResult>());
        loaded = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(_data, Empty());
        Assert.That(loaded.Link, Is.EqualTo("hdlc"));
        Assert.That(loaded.HdlcPort, Is.EqualTo(10362));

        // Serial, then back to Ethernet with the old segment still there.
        read = Data(controller.GetSettings());
        read.HdlcMode = "serial";
        read.SerialPort = "COM7";
        read.SerialSpeed = 921600;
        Data(controller.PutSettings(read));
        loaded = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(_data, Empty());
        Assert.That(loaded.HdlcMode, Is.EqualTo("serial"));
        Assert.That(loaded.SerialPort, Is.EqualTo("COM7"));
        Assert.That(loaded.SerialSpeed, Is.EqualTo(921600));

        read.Link = "ethernet";
        Data(controller.PutSettings(read));
        loaded = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(_data, Empty());
        Assert.That(loaded.Link, Is.EqualTo("ethernet"));
        Assert.That(loaded.Ethernet, Is.EqualTo("tcp:127.0.0.1:5010"));
    }

    /// <summary>
    /// An HDLC link that cannot work is refused and nothing is saved: an unknown link or way, a TCP
    /// port out of range, a serial line with no port or a speed not in the list.
    /// </summary>
    [Test]
    public void XmsgNode_BadHdlcSettings_AreRefused()
    {
        XmsgNodeController controller = new XmsgNodeController(_data);
        XmsgNodeSettingsDto settings = Data(controller.GetSettings());
        settings.SystemNumber = 19998;
        settings.PeerSystemNumber = 100;

        settings.Link = "x25";
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>(), "unknown link");

        settings.Link = "hdlc";
        settings.HdlcMode = "modem";
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>(), "unknown way");

        settings.HdlcMode = "tcp_client";
        settings.HdlcPort = 70000;
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>(), "port");

        settings.HdlcMode = "serial";
        settings.HdlcPort = 10362;
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>(), "no serial port");

        settings.SerialPort = "COM7";
        settings.SerialSpeed = 300;
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>(), "speed");

        Assert.That(File.Exists(Path.Combine(_data, ProtocolConfigurationLoader.XmsgNodeConfigurationFileName)), Is.False);
    }

    /// <summary>
    /// The serial speeds the settings take are the ones the serial HDLC line can open.
    /// </summary>
    [Test]
    public void XmsgNode_SerialSpeeds_AreTheSerialLinesSpeeds()
    {
        Assert.That(XmsgNodeServerConfiguration.SerialSpeeds, Is.EqualTo(RetroIO.Protocols.Xmsg.Live.SerialBridgeTransport.Speeds));
    }

    /// <summary>
    /// Switching the node on without system numbers, or with an unknown log level, is refused.
    /// </summary>
    [Test]
    public void XmsgNode_BadSettings_AreRefused()
    {
        XmsgNodeController controller = new XmsgNodeController(_data);
        XmsgNodeSettingsDto settings = Data(controller.GetSettings());
        settings.Enabled = true;
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>());

        settings.SystemNumber = 19998;
        settings.PeerSystemNumber = 102;
        settings.ProgramLogMinimum = "Loud";
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>());
    }

    /// <summary>
    /// The file server's storage setting is saved as given, and an unusable one is refused: neither a
    /// mount nor a place, both at once, or a kind of storage that is not served.
    /// </summary>
    [Test]
    public void XmsgNode_FileServer_IsSaved_AndBadStorageIsRefused()
    {
        XmsgNodeController controller = new XmsgNodeController(_data);
        XmsgNodeSettingsDto settings = Data(controller.GetSettings());
        settings.FileServerEnabled = true;
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>(), "neither form");

        settings.FileServerProvider = "TNFS";
        settings.FileServerUri = "tnfs://host:16384/cosmos";
        settings.FileServerMountRef = "cosmos-volume";
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>(), "both forms");

        settings.FileServerMountRef = null;
        settings.FileServerProvider = "ftp";
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>(), "not served");

        settings.FileServerProvider = "TNFS";
        controller.PutSettings(settings);
        XmsgNodeServerConfiguration loaded = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(_data, Empty());
        Assert.That(loaded.FileServerEnabled, Is.True);
        Assert.That(loaded.FileServerProvider, Is.EqualTo("tnfs"));
        Assert.That(loaded.FileServerUri, Is.EqualTo("tnfs://host:16384/cosmos"));
        Assert.That(loaded.FileServerMountRef, Is.Null);
    }

    /// <summary>
    /// Security settings saved through the API are what AddRetroSecurity reads; an empty limit stays "no limit".
    /// </summary>
    [Test]
    public void Security_Saved_IsWhatTheServerLoads()
    {
        SecurityController controller = new SecurityController(_data);
        SecuritySettingsDto settings = Data(controller.GetSettings());
        Assert.That(settings.PerIpRequestsPerSecond, Is.EqualTo(200), "the default is the number that was built in");
        settings.PerIpRequestsPerSecond = 5;
        settings.ServerMegabytesPerHour = null;
        settings.AuditFlushIntervalSeconds = 30;

        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<OkObjectResult>());

        SecurityServerConfiguration loaded = ProtocolConfigurationLoader.ReadSettingsFile(
            _data, ProtocolConfigurationLoader.SecurityConfigurationFileName, SecurityServerConfiguration.GetDefault);
        Assert.That(loaded.PerIpRequestsPerSecond, Is.EqualTo(5));
        Assert.That(loaded.ServerMegabytesPerHour, Is.Null);
        Assert.That(loaded.AuditFlushIntervalSeconds, Is.EqualTo(30));
    }

    /// <summary>
    /// A limit of 0 or an audit batch of 0 is refused and nothing is written.
    /// </summary>
    [Test]
    public void Security_BadSettings_AreRefused()
    {
        SecurityController controller = new SecurityController(_data);
        SecuritySettingsDto settings = Data(controller.GetSettings());
        settings.PerUserRequestsPerSecond = 0;
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>());

        settings.PerUserRequestsPerSecond = null;
        settings.AuditBatchSize = 0;
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>());

        Assert.That(File.Exists(Path.Combine(_data, ProtocolConfigurationLoader.SecurityConfigurationFileName)), Is.False);
    }

    private static T Data<T>(ActionResult<ApiResponse<T>> result)
    {
        return ((ApiResponse<T>)((OkObjectResult)result.Result!).Value!).Data!;
    }

    private static IConfiguration Empty()
    {
        return new ConfigurationBuilder().Build();
    }
}
