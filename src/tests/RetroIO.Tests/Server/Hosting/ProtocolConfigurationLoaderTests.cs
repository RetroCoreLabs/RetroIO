//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Extensions.Configuration;
using NUnit.Framework;
using RetroIO.Protocols.Econet.FileServer.Configuration;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;

namespace RetroIO.Tests.Server.Hosting;

[TestFixture]
public sealed class ProtocolConfigurationLoaderTests
{
    [Test]
    public void LoadTnfsConfiguration_AppliesOverrides()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);

        try
        {
            IConfiguration config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Tnfs:RootDirectory"] = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tnfs-override"),
                    ["Tnfs:UdpPort"] = "17000"
                })
                .Build();

            TnfsServerConfiguration result = ProtocolConfigurationLoader.LoadTnfsConfiguration(tempPath, config);

            Assert.That(result.RootDirectory, Is.EqualTo(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tnfs-override")));
            Assert.That(result.UdpPort, Is.EqualTo(17000));
        }
        finally
        {
            if (Directory.Exists(tempPath))
                Directory.Delete(tempPath, true);
        }
    }

    [Test]
    public void LoadTnfsConfiguration_ExistingFile_IsLeftAloneAndNotReportedAsCreated()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);
        TextWriter originalOut = Console.Out;

        try
        {
            string configPath = Path.Combine(tempPath, "tnfs-config.json");
            const string original = "{ \"Enabled\": true, \"UdpPort\": 12345 }";
            File.WriteAllText(configPath, original);

            StringWriter captured = new StringWriter();
            Console.SetOut(captured);
            List<string> notices = new List<string>();
            TnfsServerConfiguration result = ProtocolConfigurationLoader.LoadTnfsConfiguration(
                tempPath, new ConfigurationBuilder().Build(), Collect(notices));
            Console.SetOut(originalOut);

            Assert.That(result.UdpPort, Is.EqualTo(12345));
            Assert.That(File.ReadAllText(configPath), Is.EqualTo(original), "an existing file was rewritten");
            Assert.That(notices, Is.Empty, "an existing file is not reported as written");
            Assert.That(captured.ToString(), Is.Empty, "nothing goes to the console");
        }
        finally
        {
            Console.SetOut(originalOut);
            if (Directory.Exists(tempPath))
                Directory.Delete(tempPath, true);
        }
    }

    [Test]
    public void LoadEconetConfiguration_MissingFile_IsCreatedAndReported()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);
        TextWriter originalOut = Console.Out;

        try
        {
            string configPath = Path.Combine(tempPath, "econet-config.json");

            StringWriter captured = new StringWriter();
            Console.SetOut(captured);
            List<string> notices = new List<string>();
            ProtocolConfigurationLoader.LoadEconetConfiguration(tempPath, new ConfigurationBuilder().Build(), Collect(notices));
            Console.SetOut(originalOut);

            Assert.That(File.Exists(configPath), Is.True);
            Assert.That(notices.Count, Is.EqualTo(1));
            Assert.That(notices[0], Does.Contain("default settings were written"));
            Assert.That(captured.ToString(), Is.Empty, "nothing goes to the console");
        }
        finally
        {
            Console.SetOut(originalOut);
            if (Directory.Exists(tempPath))
                Directory.Delete(tempPath, true);
        }
    }

    [Test]
    public void ThePageRead_AndTheStartRead_AgreeOnTheFile_AndOnlyTheStartUsesTheOverrides()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);
        try
        {
            // An old file with no on/off switch: it was on before, and both reads must say so.
            File.WriteAllText(Path.Combine(tempPath, ProtocolConfigurationLoader.TnfsConfigurationFileName), "{ \"UdpPort\": 12345, \"TcpPort\": 12346 }");
            IConfiguration overrides = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Tnfs:UdpPort"] = "23456" })
                .Build();

            TnfsServerConfiguration page = ProtocolConfigurationLoader.ReadSettingsFile(
                tempPath, ProtocolConfigurationLoader.TnfsConfigurationFileName, TnfsServerConfiguration.GetDefault);
            TnfsServerConfiguration start = ProtocolConfigurationLoader.LoadTnfsConfiguration(tempPath, overrides);

            Assert.That(page.Enabled, Is.True, "the page shows the old file as on");
            Assert.That(start.Enabled, Is.True);
            Assert.That(page.UdpPort, Is.EqualTo(12345), "the page shows what is on disk");
            Assert.That(start.UdpPort, Is.EqualTo(23456), "the start uses the disk and the override");
            Assert.That(page.TcpPort, Is.EqualTo(start.TcpPort));
        }
        finally
        {
            Directory.Delete(tempPath, true);
        }
    }

    [TestCase("{ this is not json")]
    [TestCase("null")]
    public void AnUnreadableFile_FailsBothReads_WithTheFileNamed_AndIsLeftAsItIs(string text)
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);
        try
        {
            string path = Path.Combine(tempPath, ProtocolConfigurationLoader.EconetConfigurationFileName);
            File.WriteAllText(path, text);

            SettingsFileException? start = Assert.Throws<SettingsFileException>(
                () => ProtocolConfigurationLoader.LoadEconetConfiguration(tempPath, new ConfigurationBuilder().Build()));
            SettingsFileException? page = Assert.Throws<SettingsFileException>(
                () => ProtocolConfigurationLoader.ReadSettingsFile(tempPath, ProtocolConfigurationLoader.EconetConfigurationFileName, EconetServerConfiguration.GetDefault));
            Assert.That(start!.Message, Does.Contain(ProtocolConfigurationLoader.EconetConfigurationFileName));
            Assert.That(page!.Message, Does.Contain(ProtocolConfigurationLoader.EconetConfigurationFileName));
            Assert.That(File.ReadAllText(path), Is.EqualTo(text));
        }
        finally
        {
            Directory.Delete(tempPath, true);
        }
    }

    private static SettingsNotices Collect(List<string> into)
    {
        SettingsNotices notices = new SettingsNotices();
        notices.Attach((level, message) => into.Add(message));
        return notices;
    }

    [Test]
    public void LoadEconetConfiguration_AppliesOverrides()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);

        try
        {
            IConfiguration config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Econet:RootDirectory"] = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "econet-override"),
                    ["Econet:UdpPort"] = "33000"
                })
                .Build();

            EconetServerConfiguration result = ProtocolConfigurationLoader.LoadEconetConfiguration(tempPath, config);

            Assert.That(result.RootDirectory, Is.EqualTo(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "econet-override")));
            Assert.That(result.UdpPort, Is.EqualTo(33000));
        }
        finally
        {
            if (Directory.Exists(tempPath))
                Directory.Delete(tempPath, true);
        }
    }

    [Test]
    public void LoadDriveWireConfiguration_MissingFile_GivesTheDefaults_AndIsCreated()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);
        TextWriter originalOut = Console.Out;

        try
        {
            Console.SetOut(new StringWriter());
            DriveWireServerConfiguration result =
                ProtocolConfigurationLoader.LoadDriveWireConfiguration(tempPath, new ConfigurationBuilder().Build());
            Console.SetOut(originalOut);

            Assert.That(result.Enabled, Is.False, "every protocol is off until switched on");
            Assert.That(result.Port, Is.EqualTo(65504), "the Becker port default");
            Assert.That(result.BindAddress, Is.EqualTo("127.0.0.1"));
            Assert.That(result.TransactionTimeoutMilliseconds, Is.EqualTo(250), "the specification's time limit");
            Assert.That(result.Drives, Is.Empty);
            Assert.That(File.Exists(Path.Combine(tempPath, "drivewire-config.json")), Is.True);
        }
        finally
        {
            Console.SetOut(originalOut);
            if (Directory.Exists(tempPath))
                Directory.Delete(tempPath, true);
        }
    }

    [Test]
    public void LoadDriveWireConfiguration_OverridesSetPortAndDrives_ByDriveNumber()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);

        try
        {
            File.WriteAllText(
                Path.Combine(tempPath, "drivewire-config.json"),
                "{ \"Port\": 7000, \"Drives\": [ { \"Drive\": 0, \"Path\": \"a.dsk\" }, { \"Drive\": 1, \"Path\": \"b.dsk\", \"ReadOnly\": true } ] }");
            IConfiguration config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["DriveWire:Port"] = "65510",
                    ["DriveWire:BindAddress"] = "0.0.0.0",
                    ["DriveWire:Drives:0:Path"] = "boot.dsk",
                    ["DriveWire:Drives:0:ReadOnly"] = "true",
                    ["DriveWire:Drives:3:Path"] = "work.dsk"
                })
                .Build();

            DriveWireServerConfiguration result = ProtocolConfigurationLoader.LoadDriveWireConfiguration(tempPath, config);

            Assert.That(result.Port, Is.EqualTo(65510));
            Assert.That(result.BindAddress, Is.EqualTo("0.0.0.0"));
            Assert.That(result.Drives, Has.Count.EqualTo(3));
            DriveWireDriveConfiguration? drive0 = result.Drives.Find(d => d.Drive == 0);
            DriveWireDriveConfiguration? drive1 = result.Drives.Find(d => d.Drive == 1);
            DriveWireDriveConfiguration? drive3 = result.Drives.Find(d => d.Drive == 3);
            Assert.That(drive0!.Path, Is.EqualTo("boot.dsk"), "the override replaces drive 0 from the file");
            Assert.That(drive0.ReadOnly, Is.True);
            Assert.That(drive1!.Path, Is.EqualTo("b.dsk"));
            Assert.That(drive1.ReadOnly, Is.True);
            Assert.That(drive3!.Path, Is.EqualTo("work.dsk"));
            Assert.That(drive3.ReadOnly, Is.False);
        }
        finally
        {
            if (Directory.Exists(tempPath))
                Directory.Delete(tempPath, true);
        }
    }

    [Test]
    public void LoadXmsgHubConfiguration_MissingFile_GivesTheHubOff_OnPort5010_ThisComputerOnly_AndIsCreated()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);
        TextWriter originalOut = Console.Out;

        try
        {
            Console.SetOut(new StringWriter());
            XmsgHubServerConfiguration result =
                ProtocolConfigurationLoader.LoadXmsgHubConfiguration(tempPath, new ConfigurationBuilder().Build());
            Console.SetOut(originalOut);

            Assert.That(result.Enabled, Is.False, "a new protocol starts switched off");
            Assert.That(result.Port, Is.EqualTo(5010), "the port of the standalone xmsghub");
            Assert.That(result.BindAddress, Is.EqualTo("127.0.0.1"));
            Assert.That(result.Uplink, Is.Null);
            Assert.That(result.CaptureFile, Is.Null);
            Assert.That(result.FrameBufferSize, Is.EqualTo(4096));
            Assert.That(File.Exists(Path.Combine(tempPath, "xmsghub-config.json")), Is.True);
        }
        finally
        {
            Console.SetOut(originalOut);
            if (Directory.Exists(tempPath))
                Directory.Delete(tempPath, true);
        }
    }

    [Test]
    public void LoadXmsgNodeConfiguration_MissingFile_GivesTheNodeOff_WithTheDefaultOwnNumber_AndIsCreated()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);
        TextWriter originalOut = Console.Out;

        try
        {
            Console.SetOut(new StringWriter());
            XmsgNodeServerConfiguration result =
                ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(tempPath, new ConfigurationBuilder().Build());
            Console.SetOut(originalOut);

            Assert.That(result.Enabled, Is.False, "a new protocol starts switched off");
            // Ronny, 2026-12-25 (RetroServer BUGS B1): the node has an own number of its own on a fresh install; no peer number.
            Assert.That(result.SystemNumber, Is.EqualTo(XmsgNodeServerConfiguration.DefaultSystemNumber));
            Assert.That(result.PeerSystemNumber, Is.EqualTo(0));
            Assert.That(result.Ethernet, Is.EqualTo("tcp:127.0.0.1:5010"), "RetroServer's own hub");
            Assert.That(result.ProgramBindAddress, Is.EqualTo("127.0.0.1"));
            Assert.That(result.ProgramPort, Is.EqualTo(5011));
            Assert.That(result.ProgramLogMinimum, Is.EqualTo("Information"));
            Assert.That(File.Exists(Path.Combine(tempPath, "xmsgnode-config.json")), Is.True);
        }
        finally
        {
            Console.SetOut(originalOut);
            if (Directory.Exists(tempPath))
                Directory.Delete(tempPath, true);
        }
    }

    [Test]
    public void LoadXmsgNodeConfiguration_FileThenOverrides()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);

        try
        {
            File.WriteAllText(Path.Combine(tempPath, "xmsgnode-config.json"),
                "{ \"Enabled\": true, \"SystemNumber\": 19998, \"PeerSystemNumber\": 100 }");
            IConfiguration config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["XmsgNode:PeerSystemNumber"] = "102",
                    ["XmsgNode:ProgramPort"] = "5099",
                    ["XmsgNode:Ethernet"] = "tcp:10.0.0.1:5010",
                    ["XmsgNode:ProgramLogMinimum"] = "Debug",
                    ["XmsgNode:FileServerEnabled"] = "true",
                    ["XmsgNode:FileServerProvider"] = "tnfs",
                    ["XmsgNode:FileServerUri"] = "tnfs://host:16384/cosmos",
                    ["XmsgNode:FileServerMountRef"] = "cosmos-volume",
                })
                .Build();

            XmsgNodeServerConfiguration result = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(tempPath, config);
            Assert.That(result.FileServerEnabled, Is.True);
            Assert.That(result.FileServerProvider, Is.EqualTo("tnfs"));
            Assert.That(result.FileServerUri, Is.EqualTo("tnfs://host:16384/cosmos"));
            Assert.That(result.FileServerMountRef, Is.EqualTo("cosmos-volume"));

            Assert.That(result.Enabled, Is.True);
            Assert.That(result.SystemNumber, Is.EqualTo(19998));
            Assert.That(result.PeerSystemNumber, Is.EqualTo(102));
            Assert.That(result.ProgramPort, Is.EqualTo(5099));
            Assert.That(result.Ethernet, Is.EqualTo("tcp:10.0.0.1:5010"));
            Assert.That(result.ProgramLogMinimum, Is.EqualTo("Debug"));
        }
        finally
        {
            if (Directory.Exists(tempPath))
                Directory.Delete(tempPath, true);
        }
    }

    /// <summary>
    /// A node file written before the HDLC link existed (only the Ethernet setting) still means
    /// Ethernet, with that segment, and the file is not rewritten.
    /// </summary>
    [Test]
    public void LoadXmsgNodeConfiguration_OldFileWithOnlyEthernet_IsStillEthernet()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);

        try
        {
            string file = Path.Combine(tempPath, "xmsgnode-config.json");
            string old = "{ \"Enabled\": true, \"SystemNumber\": 19998, \"PeerSystemNumber\": 100, \"Ethernet\": \"tcp:10.0.0.7:5010\" }";
            File.WriteAllText(file, old);

            XmsgNodeServerConfiguration result = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(tempPath, new ConfigurationBuilder().Build());
            Assert.That(result.EthernetEnabled, Is.True);
            Assert.That(result.HdlcTcpEnabled, Is.False);
            Assert.That(result.HdlcSerialEnabled, Is.False);
            Assert.That(result.Ethernet, Is.EqualTo("tcp:10.0.0.7:5010"));
            Assert.That(result.SystemNumber, Is.EqualTo(19998));
            Assert.That(result.PeerSystemNumber, Is.EqualTo(100));
            Assert.That(result.HdlcTcpMode, Is.EqualTo(XmsgNodeServerConfiguration.HdlcTcpConnect));
            Assert.That(result.HdlcPort, Is.EqualTo(10362));
            Assert.That(result.SerialSpeed, Is.EqualTo(115200));
            Assert.That(File.ReadAllText(file), Is.EqualTo(old));
        }
        finally
        {
            if (Directory.Exists(tempPath))
                Directory.Delete(tempPath, true);
        }
    }

    /// <summary>
    /// An HDLC-over-TCP file is read as its one line, and the start-up overrides move it to the serial port.
    /// </summary>
    [Test]
    public void LoadXmsgNodeConfiguration_HdlcFile_ThenOverrides()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);

        try
        {
            File.WriteAllText(Path.Combine(tempPath, "xmsgnode-config.json"),
                "{ \"SystemNumber\": 19998, \"PeerSystemNumber\": 100, \"HdlcTcpEnabled\": true, \"HdlcTcpMode\": \"tcp_client\", \"HdlcHost\": \"10.0.0.9\", \"HdlcPort\": 10364 }");
            IConfiguration config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["XmsgNode:HdlcTcpEnabled"] = "false",
                    ["XmsgNode:HdlcSerialEnabled"] = "true",
                    ["XmsgNode:SerialPort"] = "COM7",
                    ["XmsgNode:SerialSpeed"] = "921600",
                    ["XmsgNode:FrameLogEnabled"] = "true",
                    ["XmsgNode:FrameLogPath"] = "frames.log",
                    ["XmsgNode:FrameLogMaxBytes"] = "8192",
                    ["XmsgNode:FrameLogFiles"] = "4",
                })
                .Build();

            XmsgNodeServerConfiguration result = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(tempPath, config);

            // The overrides turn the TCP line off and the serial line on.
            Assert.That(result.EthernetEnabled, Is.False);
            Assert.That(result.HdlcTcpEnabled, Is.False);
            Assert.That(result.HdlcSerialEnabled, Is.True);
            Assert.That(result.HdlcHost, Is.EqualTo("10.0.0.9"));
            Assert.That(result.HdlcPort, Is.EqualTo(10364));
            Assert.That(result.SerialPort, Is.EqualTo("COM7"));
            Assert.That(result.SerialSpeed, Is.EqualTo(921600));

            // The frame log overrides.
            Assert.That(result.FrameLogEnabled, Is.True);
            Assert.That(result.FrameLogPath, Is.EqualTo("frames.log"));
            Assert.That(result.FrameLogMaxBytes, Is.EqualTo(8192));
            Assert.That(result.FrameLogFiles, Is.EqualTo(4));
        }
        finally
        {
            if (Directory.Exists(tempPath))
                Directory.Delete(tempPath, true);
        }
    }

    /// <summary>
    /// The link switches load as the file names them, a switch not named is off, and a file with none gets Ethernet
    /// only. The old single keys Link and HdlcMode are not read any more: a file with only them gets the defaults.
    /// </summary>
    [TestCase("{ \"Link\": \"hdlc\", \"HdlcMode\": \"serial\", \"SerialPort\": \"COM3\" }", true, false, false, "tcp_client")]
    [TestCase("{ }", true, false, false, "tcp_client")]
    [TestCase("{ \"HdlcSerialEnabled\": true, \"SerialPort\": \"COM3\" }", false, false, true, "tcp_client")]
    [TestCase("{ \"EthernetEnabled\": true, \"HdlcSerialEnabled\": true }", true, false, true, "tcp_client")]
    [TestCase("{ \"HdlcTcpEnabled\": true, \"HdlcTcpMode\": \"tcp_server\" }", false, true, false, "tcp_server")]
    public void LoadXmsgNodeConfiguration_LinkFiles(string json, bool ethernet, bool tcp, bool serial, string tcpMode)
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);

        try
        {
            string file = Path.Combine(tempPath, "xmsgnode-config.json");
            File.WriteAllText(file, json);
            XmsgNodeServerConfiguration result = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(tempPath, new ConfigurationBuilder().Build());
            Assert.That(result.EthernetEnabled, Is.EqualTo(ethernet), "Ethernet");
            Assert.That(result.HdlcTcpEnabled, Is.EqualTo(tcp), "HDLC over TCP");
            Assert.That(result.HdlcSerialEnabled, Is.EqualTo(serial), "HDLC serial");
            Assert.That(result.HdlcTcpMode, Is.EqualTo(tcpMode));
            Assert.That(File.ReadAllText(file), Is.EqualTo(json), "an existing file is not rewritten");
        }
        finally
        {
            if (Directory.Exists(tempPath))
                Directory.Delete(tempPath, true);
        }
    }

    /// <summary>
    /// A new file gets the three switches (Ethernet on); the switch overrides turn
    /// several links on at once.
    /// </summary>
    [Test]
    public void LoadXmsgNodeConfiguration_NewFileHasTheSwitches_AndOverridesTurnSeveralOn()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);

        try
        {
            IConfiguration config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["XmsgNode:HdlcTcpEnabled"] = "true",
                    ["XmsgNode:HdlcTcpMode"] = "tcp_server",
                    ["XmsgNode:HdlcSerialEnabled"] = "true",
                })
                .Build();
            XmsgNodeServerConfiguration result = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(tempPath, config);
            Assert.That(result.EthernetEnabled, Is.True);
            Assert.That(result.HdlcTcpEnabled, Is.True);
            Assert.That(result.HdlcTcpMode, Is.EqualTo("tcp_server"));
            Assert.That(result.HdlcSerialEnabled, Is.True);

            string written = File.ReadAllText(Path.Combine(tempPath, "xmsgnode-config.json"));
            Assert.That(written, Does.Contain("\"EthernetEnabled\": true"));
            Assert.That(written, Does.Contain("\"HdlcTcpEnabled\": false"), "the override is for this run only");
            Assert.That(written, Does.Not.Contain("\"Link\""));
            Assert.That(written, Does.Not.Contain("\"HdlcMode\""));
        }
        finally
        {
            if (Directory.Exists(tempPath))
                Directory.Delete(tempPath, true);
        }
    }

    [Test]
    public void LoadXmsgHubConfiguration_FileThenOverrides_AndTheFileIsNotRewritten()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);

        try
        {
            string file = Path.Combine(tempPath, "xmsghub-config.json");
            string json = "{ \"Enabled\": true, \"Port\": 5020, \"CaptureFile\": \"a.pcap\" }";
            File.WriteAllText(file, json);
            IConfiguration config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["XmsgHub:Port"] = "5030",
                    ["XmsgHub:BindAddress"] = "0.0.0.0",
                    ["XmsgHub:Uplink"] = "far:5010",
                    ["XmsgHub:FrameBufferSize"] = "10",
                })
                .Build();

            XmsgHubServerConfiguration result = ProtocolConfigurationLoader.LoadXmsgHubConfiguration(tempPath, config);

            Assert.That(result.Enabled, Is.True);
            Assert.That(result.Port, Is.EqualTo(5030));
            Assert.That(result.BindAddress, Is.EqualTo("0.0.0.0"));
            Assert.That(result.Uplink, Is.EqualTo("far:5010"));
            Assert.That(result.CaptureFile, Is.EqualTo("a.pcap"));
            Assert.That(result.FrameBufferSize, Is.EqualTo(10));
            Assert.That(File.ReadAllText(file), Is.EqualTo(json));
        }
        finally
        {
            if (Directory.Exists(tempPath))
                Directory.Delete(tempPath, true);
        }
    }

    /// <summary>
    /// The hub's TLS port and uplink login are read from the file and can be overridden on the command line, like the
    /// other hub keys; with neither, the TLS port is off on 5012, this computer only.
    /// </summary>
    [Test]
    public void LoadXmsgHubConfiguration_TlsKeys_FileThenOverrides()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);

        try
        {
            XmsgHubServerConfiguration defaults =
                ProtocolConfigurationLoader.LoadXmsgHubConfiguration(tempPath, new ConfigurationBuilder().Build());
            Assert.That(defaults.TlsEnabled, Is.False);
            Assert.That(defaults.TlsPort, Is.EqualTo(5012));
            Assert.That(defaults.TlsBindAddress, Is.EqualTo("127.0.0.1"));

            string file = Path.Combine(tempPath, "xmsghub-config.json");
            File.WriteAllText(file, "{ \"TlsEnabled\": true, \"TlsCertificatePath\": \"hub.pfx\" }");
            IConfiguration config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["XmsgHub:TlsPort"] = "5112",
                    ["XmsgHub:TlsBindAddress"] = "0.0.0.0",
                    ["XmsgHub:TlsCertificatePassword"] = "test-only-pfx",
                    ["XmsgHub:UplinkLoginUser"] = "near",
                    ["XmsgHub:UplinkLoginPassword"] = "test-only-uplink",
                })
                .Build();

            XmsgHubServerConfiguration result = ProtocolConfigurationLoader.LoadXmsgHubConfiguration(tempPath, config);

            Assert.That(result.TlsEnabled, Is.True);
            Assert.That(result.TlsCertificatePath, Is.EqualTo("hub.pfx"));
            Assert.That(result.TlsPort, Is.EqualTo(5112));
            Assert.That(result.TlsBindAddress, Is.EqualTo("0.0.0.0"));
            Assert.That(result.TlsCertificatePassword, Is.EqualTo("test-only-pfx"));
            Assert.That(result.UplinkLoginUser, Is.EqualTo("near"));
            Assert.That(result.UplinkLoginPassword, Is.EqualTo("test-only-uplink"));
        }
        finally
        {
            if (Directory.Exists(tempPath))
                Directory.Delete(tempPath, true);
        }
    }

    [Test]
    public void LoadEconetConfiguration_ParsesDiscsAndWireProfileFromJson()
    {
        // Exercises the REAL loader (System.Text.Json, default options) over a representative
        // econet-config.json — the Discs[] surface AND the WireProfile enum-as-string binding. Without
        // the JsonStringEnumConverter on WireProfile, "Classic1983" would throw and the loader would
        // silently fall back to defaults (Discs=null, WireProfile=LaterFS) — this test would then fail.
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);

        try
        {
            string json = """
            {
              "RootDirectory": "/econet-root",
              "DiscName": "RetroFS",
              "WireProfile": "Classic1983",
              "WireProfileOverrides": [
                { "Net": 1, "Station": 42, "Profile": "LaterFS" }
              ],
              "Discs": [
                { "Index": 0, "AcornName": "LOCAL", "Provider": "native", "Uri": "/data/local", "ReadOnly": false },
                { "Index": 1, "AcornName": "CLOUD", "Provider": "tnfs", "Uri": "tnfs://tnfs.example:16384/", "ReadOnly": true }
              ]
            }
            """;
            File.WriteAllText(Path.Combine(tempPath, "econet-config.json"), json);

            EconetServerConfiguration result =
                ProtocolConfigurationLoader.LoadEconetConfiguration(tempPath, new ConfigurationBuilder().Build());

            // WireProfile bound from the string name.
            Assert.That(result.WireProfile, Is.EqualTo(WireProfile.Classic1983));

            // Discs[] bound.
            Assert.That(result.Discs, Is.Not.Null);
            Assert.That(result.Discs!.Count, Is.EqualTo(2));
            Assert.That(result.Discs[0].Provider, Is.EqualTo("native"));
            Assert.That(result.Discs[0].ReadOnly, Is.False);
            Assert.That(result.Discs[1].Provider, Is.EqualTo("tnfs"));
            Assert.That(result.Discs[1].Uri, Is.EqualTo("tnfs://tnfs.example:16384/"));
            Assert.That(result.Discs[1].ReadOnly, Is.True);
            Assert.That(result.Discs[1].ResolveDirName(), Is.EqualTo("1CLOUD"));

            // Per-machine override → resolver array (Profile also bound from its string name).
            WireProfileResolver.MachineOverride[]? overrides = result.ToWireProfileOverrides();
            Assert.That(overrides, Is.Not.Null);
            Assert.That(overrides!.Length, Is.EqualTo(1));
            Assert.That(overrides[0].Net, Is.EqualTo(1));
            Assert.That(overrides[0].Station, Is.EqualTo(42));
            Assert.That(overrides[0].Profile, Is.EqualTo(WireProfile.LaterFS));
        }
        finally
        {
            if (Directory.Exists(tempPath))
                Directory.Delete(tempPath, true);
        }
    }

    [Test]
    public void AnOldFile_WithoutTheSwitch_StaysOn_AndGetsItWritten_ButAFileThatSaysOffStaysOff()
    {
        // TNFS, Econet and DriveWire were on unless the file said otherwise. An install from before
        // the default changed to off keeps running them (Ronny, 2026-11-08).
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);
        TextWriter originalOut = Console.Out;

        try
        {
            File.WriteAllText(Path.Combine(tempPath, "tnfs-config.json"), "{ \"UdpPort\": 12345 }");
            File.WriteAllText(Path.Combine(tempPath, "econet-config.json"), "{ \"Enabled\": false }");
            File.WriteAllText(Path.Combine(tempPath, "drivewire-config.json"), "{ \"Port\": 65504 }");

            Console.SetOut(new StringWriter());
            IConfiguration none = new ConfigurationBuilder().Build();
            TnfsServerConfiguration tnfs = ProtocolConfigurationLoader.LoadTnfsConfiguration(tempPath, none);
            EconetServerConfiguration econet = ProtocolConfigurationLoader.LoadEconetConfiguration(tempPath, none);
            DriveWireServerConfiguration driveWire = ProtocolConfigurationLoader.LoadDriveWireConfiguration(tempPath, none);
            Console.SetOut(originalOut);

            Assert.That(tnfs.Enabled, Is.True, "an old TNFS file without the switch keeps TNFS on");
            Assert.That(tnfs.UdpPort, Is.EqualTo(12345), "and keeps its other settings");
            Assert.That(File.ReadAllText(Path.Combine(tempPath, "tnfs-config.json")), Does.Contain("\"Enabled\": true"),
                "the old value is written into the file");
            Assert.That(econet.Enabled, Is.False, "a file that says off stays off");
            Assert.That(File.ReadAllText(Path.Combine(tempPath, "econet-config.json")), Is.EqualTo("{ \"Enabled\": false }"));
            Assert.That(driveWire.Enabled, Is.True);
            Assert.That(driveWire.Port, Is.EqualTo(65504));
        }
        finally
        {
            Console.SetOut(originalOut);
            if (Directory.Exists(tempPath))
                Directory.Delete(tempPath, true);
        }
    }

    [Test]
    public void TnfsAndEconet_EnabledOverride_SwitchesThemForThisRun()
    {
        // A fresh data folder writes TNFS and Econet switched off; Tnfs:Enabled / Econet:Enabled
        // (Tnfs__Enabled in a container) switch them on for the run without changing the files.
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);
        TextWriter originalOut = Console.Out;

        try
        {
            Console.SetOut(new StringWriter());
            IConfiguration overrides = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Tnfs:Enabled"] = "true", ["Econet:Enabled"] = "true" })
                .Build();
            TnfsServerConfiguration tnfs = ProtocolConfigurationLoader.LoadTnfsConfiguration(tempPath, overrides);
            EconetServerConfiguration econet = ProtocolConfigurationLoader.LoadEconetConfiguration(tempPath, overrides);
            TnfsServerConfiguration tnfsFromFile = ProtocolConfigurationLoader.LoadTnfsConfiguration(tempPath, new ConfigurationBuilder().Build());
            Console.SetOut(originalOut);

            Assert.That(tnfs.Enabled, Is.True);
            Assert.That(econet.Enabled, Is.True);
            Assert.That(tnfsFromFile.Enabled, Is.False, "the new file keeps the default: off");
        }
        finally
        {
            Console.SetOut(originalOut);
            if (Directory.Exists(tempPath))
                Directory.Delete(tempPath, true);
        }
    }

    [Test]
    public void LoadDialUpConfiguration_AnOverride_IsForThisRunOnly_AndNeverWrittenIntoANewFile()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);
        TextWriter originalOut = Console.Out;

        try
        {
            Console.SetOut(new StringWriter());
            IConfiguration overrides = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["DialUp:Enabled"] = "true", ["DialUp:Port"] = "7100" })
                .Build();
            DialUpServerConfiguration result = ProtocolConfigurationLoader.LoadDialUpConfiguration(tempPath, overrides);
            Console.SetOut(originalOut);

            Assert.That(result.Enabled, Is.True, "the override applies to this run");
            Assert.That(result.Port, Is.EqualTo(7100));

            string json = File.ReadAllText(Path.Combine(tempPath, ProtocolConfigurationLoader.DialUpConfigurationFileName));
            DialUpServerConfiguration? saved = System.Text.Json.JsonSerializer.Deserialize<DialUpServerConfiguration>(json);
            Assert.That(saved, Is.Not.Null);
            Assert.That(saved!.Enabled, Is.False, "the new file keeps the default: off");
            Assert.That(saved.Port, Is.EqualTo(6400));
        }
        finally
        {
            Console.SetOut(originalOut);
            if (Directory.Exists(tempPath))
                Directory.Delete(tempPath, true);
        }
    }

    /// <summary>
    /// The HDLC listener's limits come from the start-up keys XmsgNode:HdlcMaxLines and XmsgNode:HdlcIdleSeconds, and
    /// default to 16 lines and 60 seconds.
    /// </summary>
    [Test]
    public void LoadXmsgNodeConfiguration_HdlcListenerLimits()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);
        try
        {
            XmsgNodeServerConfiguration defaults = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(tempPath, new ConfigurationBuilder().Build());
            Assert.That(defaults.HdlcMaxLines, Is.EqualTo(16));
            Assert.That(defaults.HdlcIdleSeconds, Is.EqualTo(60));
            Assert.That(defaults.HdlcAnnounceRestart, Is.True, "the announcement is on by default");
            Assert.That(defaults.ReachedThrough, Is.EqualTo(string.Empty));

            IConfiguration config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["XmsgNode:HdlcMaxLines"] = "3",
                    ["XmsgNode:HdlcIdleSeconds"] = "5",
                    ["XmsgNode:HdlcAnnounceRestart"] = "false",
                    ["XmsgNode:ReachedThrough"] = "102:100",
                })
                .Build();
            XmsgNodeServerConfiguration result = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(tempPath, config);
            Assert.That(result.HdlcMaxLines, Is.EqualTo(3));
            Assert.That(result.HdlcIdleSeconds, Is.EqualTo(5));
            Assert.That(result.HdlcAnnounceRestart, Is.False);
            Assert.That(result.ReachedThrough, Is.EqualTo("102:100"));
        }
        finally
        {
            Directory.Delete(tempPath, true);
        }
    }

    /// <summary>
    /// The list of HDLC lines: read from the file and from the start-up key XmsgNode:HdlcLinks; a file whose only link
    /// is the list does not get Ethernet switched on behind it.
    /// </summary>
    [Test]
    public void LoadXmsgNodeConfiguration_HdlcLinks()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);
        try
        {
            File.WriteAllText(Path.Combine(tempPath, ProtocolConfigurationLoader.XmsgNodeConfigurationFileName),
                "{ \"Enabled\": true, \"HdlcLinks\": \"in 100, out 103 10.0.0.5:10362\" }");
            XmsgNodeServerConfiguration fromFile = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(tempPath, new ConfigurationBuilder().Build());
            Assert.That(fromFile.HdlcLinks, Is.EqualTo("in 100, out 103 10.0.0.5:10362"));
            Assert.That(fromFile.EthernetEnabled, Is.False, "the list is a link, so Ethernet stays off");
            Assert.That(fromFile.HdlcTcpEnabled, Is.False);

            IConfiguration config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["XmsgNode:HdlcLinks"] = "in 101" })
                .Build();
            XmsgNodeServerConfiguration fromKey = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(tempPath, config);
            Assert.That(fromKey.HdlcLinks, Is.EqualTo("in 101"));
        }
        finally
        {
            Directory.Delete(tempPath, true);
        }
    }

    /// <summary>
    /// The TLS and login settings: off and on this computer only by default, and each read from its start-up key.
    /// </summary>
    [Test]
    public void LoadXmsgNodeConfiguration_TlsSettings()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), "retrofs-hosting-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);
        try
        {
            XmsgNodeServerConfiguration plain = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(tempPath, new ConfigurationBuilder().Build());
            Assert.That(plain.HdlcBindAddress, Is.EqualTo("127.0.0.1"));
            Assert.That(plain.ProgramTlsEnabled, Is.False);
            Assert.That(plain.TlsCertificatePath, Is.Null);
            Assert.That(plain.HdlcLoginUser, Is.Null);

            IConfiguration config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["XmsgNode:HdlcBindAddress"] = "0.0.0.0",
                    ["XmsgNode:HdlcLoginUser"] = "relay",
                    ["XmsgNode:HdlcLoginPassword"] = "pw",
                    ["XmsgNode:TlsCertificatePath"] = "node.pfx",
                    ["XmsgNode:TlsCertificatePassword"] = "certpw",
                    ["XmsgNode:ProgramTlsEnabled"] = "true",
                })
                .Build();
            XmsgNodeServerConfiguration fromKeys = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(tempPath, config);
            Assert.That(fromKeys.HdlcBindAddress, Is.EqualTo("0.0.0.0"));
            Assert.That(fromKeys.HdlcLoginUser, Is.EqualTo("relay"));
            Assert.That(fromKeys.HdlcLoginPassword, Is.EqualTo("pw"));
            Assert.That(fromKeys.TlsCertificatePath, Is.EqualTo("node.pfx"));
            Assert.That(fromKeys.TlsCertificatePassword, Is.EqualTo("certpw"));
            Assert.That(fromKeys.ProgramTlsEnabled, Is.True);
        }
        finally
        {
            Directory.Delete(tempPath, true);
        }
    }

}
