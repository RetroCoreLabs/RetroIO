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
        XmsgNodeController controller = new XmsgNodeController(retroFsPath: _data);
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
    /// The frame log settings: off by default, saved through the API, loaded by the server and read back; a save without
    /// them keeps them; a size limit under 4096 bytes is refused.
    /// </summary>
    [Test]
    public void XmsgNode_FrameLog_RoundTrip_AndASaveWithoutTheFieldsKeepsThem()
    {
        XmsgNodeController controller = new XmsgNodeController(retroFsPath: _data);
        XmsgNodeSettingsDto settings = Data(controller.GetSettings());
        Assert.That(settings.FrameLogEnabled, Is.False, "off by default");
        Assert.That(settings.FrameLogMaxBytes, Is.EqualTo(10L * 1024 * 1024));
        Assert.That(settings.FrameLogFiles, Is.EqualTo(3));
        settings.FrameLogEnabled = true;
        settings.FrameLogPath = "d100-frames.log";
        settings.FrameLogMaxBytes = 65536;
        settings.FrameLogFiles = 5;
        Data(controller.PutSettings(settings));

        XmsgNodeServerConfiguration loaded = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(_data, Empty());
        Assert.That(loaded.FrameLogEnabled, Is.True);
        Assert.That(loaded.FrameLogPath, Is.EqualTo("d100-frames.log"));
        Assert.That(loaded.FrameLogMaxBytes, Is.EqualTo(65536));
        Assert.That(loaded.FrameLogFiles, Is.EqualTo(5));

        XmsgNodeSettingsDto older = Data(controller.GetSettings());
        older.FrameLogEnabled = null;
        older.FrameLogPath = null;
        older.FrameLogMaxBytes = 0;
        older.FrameLogFiles = 0;
        XmsgNodeSettingsDto kept = Data(controller.PutSettings(older));
        Assert.That(kept.FrameLogEnabled, Is.True);
        Assert.That(kept.FrameLogPath, Is.EqualTo("d100-frames.log"));
        Assert.That(kept.FrameLogMaxBytes, Is.EqualTo(65536));
        Assert.That(kept.FrameLogFiles, Is.EqualTo(5));

        kept.FrameLogMaxBytes = 100;
        Assert.That(controller.PutSettings(kept).Result, Is.InstanceOf<Microsoft.AspNetCore.Mvc.BadRequestObjectResult>());
    }

    /// <summary>
    /// The login console settings: off by default (port 0) on 127.0.0.1 with 8 users, saved through the API and loaded
    /// by the server; a save without them keeps them; a bad port, address or user limit is refused.
    /// </summary>
    [Test]
    public void XmsgNode_Console_RoundTrip_AndASaveWithoutTheFieldsKeepsThem()
    {
        XmsgNodeController controller = new XmsgNodeController(retroFsPath: _data);
        XmsgNodeSettingsDto settings = Data(controller.GetSettings());
        Assert.That(settings.ConsolePort, Is.EqualTo(0), "no console by default");
        Assert.That(settings.ConsoleBindAddress, Is.EqualTo("127.0.0.1"));
        Assert.That(settings.ConsoleMaxUsers, Is.EqualTo(8));
        settings.ConsolePort = 2323;
        settings.ConsoleBindAddress = "0.0.0.0";
        settings.ConsoleMaxUsers = 3;
        Data(controller.PutSettings(settings));

        XmsgNodeServerConfiguration loaded = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(_data, Empty());
        Assert.That(loaded.ConsolePort, Is.EqualTo(2323));
        Assert.That(loaded.ConsoleBindAddress, Is.EqualTo("0.0.0.0"));
        Assert.That(loaded.ConsoleMaxUsers, Is.EqualTo(3));

        XmsgNodeSettingsDto older = Data(controller.GetSettings());
        older.ConsolePort = null;
        older.ConsoleBindAddress = null;
        older.ConsoleMaxUsers = null;
        XmsgNodeSettingsDto kept = Data(controller.PutSettings(older));
        Assert.That(kept.ConsolePort, Is.EqualTo(2323));
        Assert.That(kept.ConsoleBindAddress, Is.EqualTo("0.0.0.0"));
        Assert.That(kept.ConsoleMaxUsers, Is.EqualTo(3));

        kept.ConsolePort = 70000;
        Assert.That(controller.PutSettings(kept).Result, Is.InstanceOf<BadRequestObjectResult>(), "port");
        kept.ConsolePort = 2323;
        kept.ConsoleBindAddress = "not an address";
        Assert.That(controller.PutSettings(kept).Result, Is.InstanceOf<BadRequestObjectResult>(), "address");
        kept.ConsoleBindAddress = "127.0.0.1";
        kept.ConsoleMaxUsers = 0;
        Assert.That(controller.PutSettings(kept).Result, Is.InstanceOf<BadRequestObjectResult>(), "user limit");
    }

    /// <summary>
    /// The names of far machines: empty by default, saved through the API and loaded by the server; a save without
    /// the field keeps them; a name given twice is refused.
    /// </summary>
    [Test]
    public void XmsgNode_RemoteNames_RoundTrip_AndASaveWithoutTheFieldKeepsThem()
    {
        XmsgNodeController controller = new XmsgNodeController(retroFsPath: _data);
        XmsgNodeSettingsDto settings = Data(controller.GetSettings());
        Assert.That(settings.RemoteNames, Is.EqualTo(string.Empty), "no names by default");
        settings.RemoteNames = "D102:102, ARCHIVE:102";
        Data(controller.PutSettings(settings));

        XmsgNodeServerConfiguration loaded = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(_data, Empty());
        Assert.That(loaded.RemoteNames, Is.EqualTo("D102:102, ARCHIVE:102"));

        XmsgNodeSettingsDto older = Data(controller.GetSettings());
        older.RemoteNames = null;
        XmsgNodeSettingsDto kept = Data(controller.PutSettings(older));
        Assert.That(kept.RemoteNames, Is.EqualTo("D102:102, ARCHIVE:102"));

        kept.RemoteNames = "D102:102, d102:100";
        Assert.That(controller.PutSettings(kept).Result, Is.InstanceOf<BadRequestObjectResult>(), "a name twice");
    }

    /// <summary>
    /// The list of HDLC lines: empty by default, saved through the API and loaded by the server; a save without the
    /// field keeps it; a link security that is not built (ssh) is refused, not stored.
    /// </summary>
    [Test]
    public void XmsgNode_HdlcLinks_RoundTrip_AndASecurityThatIsNotBuiltIsRefused()
    {
        XmsgNodeController controller = new XmsgNodeController(retroFsPath: _data);
        XmsgNodeSettingsDto settings = Data(controller.GetSettings());
        Assert.That(settings.HdlcLinks, Is.EqualTo(string.Empty), "no lines by default");
        settings.HdlcLinks = "in 100, in 101, out 103 10.0.0.5:10362";
        Data(controller.PutSettings(settings));

        XmsgNodeServerConfiguration loaded = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(_data, Empty());
        Assert.That(loaded.HdlcLinks, Is.EqualTo("in 100, in 101, out 103 10.0.0.5:10362"));

        XmsgNodeSettingsDto older = Data(controller.GetSettings());
        older.HdlcLinks = null;
        XmsgNodeSettingsDto kept = Data(controller.PutSettings(older));
        Assert.That(kept.HdlcLinks, Is.EqualTo("in 100, in 101, out 103 10.0.0.5:10362"));

        kept.HdlcLinks = "out 103 10.0.0.5:10362 ssh";
        Assert.That(controller.PutSettings(kept).Result, Is.InstanceOf<BadRequestObjectResult>(), "ssh is not built");
        Assert.That(Data(controller.GetSettings()).HdlcLinks, Is.EqualTo("in 100, in 101, out 103 10.0.0.5:10362"), "the refused list was not stored");
    }

    /// <summary>
    /// The three link switches saved through the API are what the server loads and what the API reads back, with two
    /// on at once; a save that leaves the link fields out (a client from before them) keeps them; the Ethernet setting
    /// is kept while Ethernet is off.
    /// </summary>
    [Test]
    public void XmsgNode_FreshInstall_HasItsOwnNumber_AndSwitchesOnWithNoPeerNumber()
    {
        // RetroServer BUGS B1 (2026-12-25): on a fresh install both numbers were 0 and the node could not be switched
        // on. Ronny: the node needs its own number (a default will do); the machine it talks to is learned from its
        // link.
        XmsgNodeController controller = new XmsgNodeController(retroFsPath: _data);
        XmsgNodeSettingsDto settings = Data(controller.GetSettings());
        Assert.That(settings.SystemNumber, Is.EqualTo(XmsgNodeServerConfiguration.DefaultSystemNumber), "a fresh install has the default own number");
        Assert.That(settings.PeerSystemNumber, Is.EqualTo(0), "no peer number on a fresh install");

        settings.Enabled = true;
        ActionResult<ApiResponse<XmsgNodeSettingsDto>> result = controller.PutSettings(settings);
        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>(), "switching on with no peer number is taken");
        XmsgNodeServerConfiguration loaded = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(_data, Empty());
        Assert.That(loaded.Enabled, Is.True);
        Assert.That(loaded.SystemNumber, Is.EqualTo(XmsgNodeServerConfiguration.DefaultSystemNumber));
        Assert.That(loaded.PeerSystemNumber, Is.EqualTo(0));

        // The own number is still needed: 0 is refused for a node that is switched on.
        settings.SystemNumber = 0;
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [Test]
    public void XmsgNode_LinkSwitches_RoundTrip_TwoOnAtOnce_AndASaveWithoutTheFieldsKeepsThem()
    {
        XmsgNodeController controller = new XmsgNodeController(retroFsPath: _data);
        XmsgNodeSettingsDto settings = Data(controller.GetSettings());
        Assert.That(settings.EthernetEnabled, Is.True, "the default");
        Assert.That(settings.HdlcTcpEnabled, Is.False, "the default");
        Assert.That(settings.HdlcSerialEnabled, Is.False, "the default");
        settings.Enabled = true;
        settings.SystemNumber = 19998;
        settings.PeerSystemNumber = 100;
        settings.EthernetEnabled = false;
        settings.HdlcTcpEnabled = true;
        settings.HdlcTcpMode = "TCP_SERVER";
        settings.HdlcPort = 10364;
        settings.HdlcSerialEnabled = true;
        settings.SerialPort = "COM7";
        settings.SerialSpeed = 921600;

        XmsgNodeSettingsDto saved = Data(controller.PutSettings(settings));
        Assert.That(saved.HdlcTcpEnabled, Is.True);
        Assert.That(saved.HdlcSerialEnabled, Is.True);
        Assert.That(saved.HdlcTcpMode, Is.EqualTo("tcp_server"));

        XmsgNodeServerConfiguration loaded = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(_data, Empty());
        Assert.That(loaded.EthernetEnabled, Is.False);
        Assert.That(loaded.HdlcTcpEnabled, Is.True);
        Assert.That(loaded.HdlcTcpMode, Is.EqualTo("tcp_server"));
        Assert.That(loaded.HdlcPort, Is.EqualTo(10364));
        Assert.That(loaded.HdlcSerialEnabled, Is.True);
        Assert.That(loaded.SerialPort, Is.EqualTo("COM7"));
        Assert.That(loaded.SerialSpeed, Is.EqualTo(921600));
        Assert.That(loaded.Ethernet, Is.EqualTo("tcp:127.0.0.1:5010"));

        XmsgNodeSettingsDto read = Data(controller.GetSettings());
        Assert.That(read.EthernetEnabled, Is.False);
        Assert.That(read.HdlcTcpEnabled, Is.True);
        Assert.That(read.HdlcSerialEnabled, Is.True);
        Assert.That(read.HdlcPort, Is.EqualTo(10364));

        // An older client sends none of the link fields: nothing changes.
        XmsgNodeSettingsDto older = new XmsgNodeSettingsDto
        {
            Enabled = true,
            SystemNumber = 19998,
            PeerSystemNumber = 100,
            ProgramBindAddress = read.ProgramBindAddress,
            ProgramPort = read.ProgramPort,
            ProgramLogMinimum = read.ProgramLogMinimum,
            Motd = "older client",
        };
        Assert.That(controller.PutSettings(older).Result, Is.InstanceOf<OkObjectResult>());
        loaded = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(_data, Empty());
        Assert.That(loaded.EthernetEnabled, Is.False);
        Assert.That(loaded.HdlcTcpEnabled, Is.True);
        Assert.That(loaded.HdlcSerialEnabled, Is.True);
        Assert.That(loaded.HdlcPort, Is.EqualTo(10364));

        // All three on, the Ethernet segment still there.
        read = Data(controller.GetSettings());
        read.EthernetEnabled = true;
        Data(controller.PutSettings(read));
        loaded = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(_data, Empty());
        Assert.That(loaded.EthernetEnabled, Is.True);
        Assert.That(loaded.HdlcTcpEnabled, Is.True);
        Assert.That(loaded.HdlcSerialEnabled, Is.True);
        Assert.That(loaded.Ethernet, Is.EqualTo("tcp:127.0.0.1:5010"));
    }

    /// <summary>
    /// A link that cannot work is refused and nothing is saved: no link on for a node switched on, an unknown way
    /// over TCP, a TCP port out of range, a serial line with no port or a speed not in the list.
    /// </summary>
    [Test]
    public void XmsgNode_BadLinkSettings_AreRefused()
    {
        XmsgNodeController controller = new XmsgNodeController(retroFsPath: _data);
        XmsgNodeSettingsDto settings = Data(controller.GetSettings());
        settings.Enabled = true;
        settings.SystemNumber = 19998;
        settings.PeerSystemNumber = 100;

        settings.EthernetEnabled = false;
        settings.HdlcTcpEnabled = false;
        settings.HdlcSerialEnabled = false;
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>(), "no link on");

        settings.HdlcTcpEnabled = true;
        settings.HdlcTcpMode = "serial";
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>(), "serial is not a way over TCP");

        settings.HdlcTcpMode = "tcp_client";
        settings.HdlcPort = 70000;
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>(), "port");

        settings.HdlcPort = 10362;
        settings.HdlcSerialEnabled = true;
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>(), "no serial port");

        settings.SerialPort = "COM7";
        settings.SerialSpeed = 300;
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>(), "speed");

        Assert.That(File.Exists(Path.Combine(_data, ProtocolConfigurationLoader.XmsgNodeConfigurationFileName)), Is.False);
    }

    /// <summary>
    /// The HDLC listener's limits are kept, read back, and refused outside 1 to 256 lines and 1 to 3600 seconds.
    /// </summary>
    [Test]
    public void XmsgNode_HdlcListenerLimits_AreKept_AndRefusedOutOfRange()
    {
        XmsgNodeController controller = new XmsgNodeController(retroFsPath: _data);
        XmsgNodeSettingsDto settings = Data(controller.GetSettings());
        Assert.That(settings.HdlcMaxLines, Is.EqualTo(16), "default lines");
        Assert.That(settings.HdlcIdleSeconds, Is.EqualTo(60), "default seconds");
        Assert.That(settings.HdlcAnnounceRestart, Is.True, "announcement on by default");

        settings.Enabled = true;
        settings.SystemNumber = 19998;
        settings.PeerSystemNumber = 100;
        settings.HdlcTcpEnabled = true;
        settings.HdlcTcpMode = "tcp_server";

        settings.HdlcMaxLines = 257;
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>(), "too many lines");
        settings.HdlcMaxLines = 4;
        settings.HdlcIdleSeconds = 3601;
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>(), "too many seconds");

        settings.HdlcIdleSeconds = 30;
        settings.HdlcAnnounceRestart = false;
        Assert.That(controller.PutSettings(settings).Result, Is.Not.InstanceOf<BadRequestObjectResult>(), "in range");
        XmsgNodeSettingsDto back = Data(controller.GetSettings());
        Assert.That(back.HdlcMaxLines, Is.EqualTo(4));
        Assert.That(back.HdlcIdleSeconds, Is.EqualTo(30));
        Assert.That(back.HdlcAnnounceRestart, Is.False, "switched off and stored");
    }

    /// <summary>
    /// Machines reached through a neighbour are kept, null keeps the stored text, and bad text is refused.
    /// </summary>
    [Test]
    public void XmsgNode_ReachedThrough_IsKept_AndBadTextRefused()
    {
        XmsgNodeController controller = new XmsgNodeController(retroFsPath: _data);
        XmsgNodeSettingsDto settings = Data(controller.GetSettings());
        Assert.That(settings.ReachedThrough, Is.EqualTo(string.Empty), "none by default");

        settings.Enabled = true;
        settings.SystemNumber = 19998;
        settings.PeerSystemNumber = 100;
        settings.ReachedThrough = "102:19998";
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>(), "through this node");

        settings.ReachedThrough = " 102:100, 103:100 ";
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<OkObjectResult>());
        Assert.That(Data(controller.GetSettings()).ReachedThrough, Is.EqualTo("102:100, 103:100"));

        settings.ReachedThrough = null;
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<OkObjectResult>());
        Assert.That(ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(_data, Empty()).ReachedThrough, Is.EqualTo("102:100, 103:100"), "null keeps it");
    }

    /// <summary>
    /// With no node running, the routes read-out says so and lists none.
    /// </summary>
    [Test]
    public void XmsgNode_Routes_WithNoNode_AreEmpty()
    {
        XmsgNodeController controller = new XmsgNodeController(retroFsPath: _data);
        XmsgNodeRoutesResponse routes = ((ApiResponse<XmsgNodeRoutesResponse>)((OkObjectResult)controller.GetRoutes().Result!).Value!).Data!;
        Assert.That(routes.IsRunning, Is.False);
        Assert.That(routes.Routes, Is.Empty);
    }

    /// <summary>
    /// A node switched off may be saved with no link on.
    /// </summary>
    [Test]
    public void XmsgNode_SwitchedOff_MayHaveNoLinkOn()
    {
        XmsgNodeController controller = new XmsgNodeController(retroFsPath: _data);
        XmsgNodeSettingsDto settings = Data(controller.GetSettings());
        settings.Enabled = false;
        settings.EthernetEnabled = false;
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<OkObjectResult>());
        Assert.That(ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(_data, Empty()).EthernetEnabled, Is.False);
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
        XmsgNodeController controller = new XmsgNodeController(retroFsPath: _data);
        XmsgNodeSettingsDto settings = Data(controller.GetSettings());
        settings.Enabled = true;

        // Switched on with no own number (Ronny, 2026-12-25: only the node's own number is needed; a fresh install has
        // a default, so it is set to 0 here on purpose).
        settings.SystemNumber = 0;
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>());

        settings.SystemNumber = 19998;
        settings.PeerSystemNumber = 102;
        settings.ProgramLogMinimum = "Loud";
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>());
    }

    /// <summary>
    /// The file server's storage setting is saved as given, and an unusable one is refused: both a mount and a place at
    /// once, or a kind of storage that is not served. Neither is a fresh install, and is taken: the server then serves
    /// the cosmos folder in its data folder.
    /// </summary>
    [Test]
    public void XmsgNode_FileServer_IsSaved_AndBadStorageIsRefused()
    {
        XmsgNodeController controller = new XmsgNodeController(retroFsPath: _data);
        XmsgNodeSettingsDto settings = Data(controller.GetSettings());
        settings.FileServerEnabled = true;

        // Refused until 2026-12-26, so the file server switched on in RetroAdmin on a fresh install did not start.
        Assert.That(controller.PutSettings(settings).Result, Is.InstanceOf<OkObjectResult>(), "neither form: the default folder");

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
