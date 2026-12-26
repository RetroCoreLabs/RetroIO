//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Net;
using Microsoft.AspNetCore.Mvc;
using RetroIO.Management.Api.Services;
using RetroIO.Management.Contracts;
using RetroIO.Protocols.Xmsg.Plugins.Server;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Storage.Utilities;

namespace RetroIO.Management.Api.Controllers;

/// <summary>
/// RetroServer's own XMSG node: its settings in xmsgnode-config.json.
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
public class XmsgNodeController : ControllerBase
{
    private static readonly string[] LogLevels = { "Trace", "Debug", "Information", "Warning", "Error", "Critical", "None" };

    private readonly string _retroFsPath;
    private readonly XmsgNodeService? _node;

    /// <summary>
    /// Creates the controller.
    /// </summary>
    /// <param name="node">
    /// The running node service, or null when this server does not host one.
    /// </param>
    /// <param name="retroFsPath">
    /// The data folder holding xmsgnode-config.json; null (what DI does) means the real one. Tests pass a temp folder.
    /// </param>
    public XmsgNodeController(XmsgNodeService? node = null, string? retroFsPath = null)
    {
        _node = node;
        _retroFsPath = retroFsPath ?? PathHelper.GetRetroFSPath();
    }

    /// <summary>
    /// Gets the node's routes now: each machine, whether it has a link of its own or is reached through a neighbour,
    /// and whether its way is up.
    /// </summary>
    /// <returns>
    /// The routes; none when the node is not running.
    /// </returns>
    [HttpGet("routes")]
    public ActionResult<ApiResponse<XmsgNodeRoutesResponse>> GetRoutes()
    {
        XmsgNodeRoutesResponse response = new XmsgNodeRoutesResponse();
        if (_node != null)
        {
            XmsgNodeRoute[] routes = _node.Routes();
            response.IsRunning = routes.Length > 0;
            for (int i = 0; i < routes.Length; i++)
            {
                response.Routes.Add(new XmsgNodeRouteInfo
                {
                    System = routes[i].System,
                    Kind = routes[i].Through == 0 ? "Direct" : "Through",
                    Through = routes[i].Through,
                    Up = routes[i].Up,
                    Path = routes[i].Path,
                });
            }
        }

        return Ok(ApiResponse<XmsgNodeRoutesResponse>.Ok(response));
    }

    /// <summary>
    /// Gets the node settings as stored (what applies at the next start). The program token is never sent back; only
    /// whether one is set.
    /// </summary>
    /// <returns>
    /// The settings.
    /// </returns>
    [HttpGet("settings")]
    public ActionResult<ApiResponse<XmsgNodeSettingsDto>> GetSettings()
    {
        return Ok(ApiResponse<XmsgNodeSettingsDto>.Ok(ToDto(Read())));
    }

    /// <summary>
    /// Writes the node settings to xmsgnode-config.json. Enabled applies at once (the node is started or stopped), and
    /// FileServerEnabled too (a running node puts its file server on or takes it off within a second); the others apply
    /// the next time the node starts (switch it off and on), since 2026-12-25 without a restart of RetroServer.
    /// </summary>
    /// <param name="request">
    /// The settings. <see cref="XmsgNodeSettingsDto.NewProgramToken"/> null keeps the stored token, empty removes it.
    /// </param>
    /// <returns>
    /// The settings as saved, or why they were refused.
    /// </returns>
    [HttpPut("settings")]
    public ActionResult<ApiResponse<XmsgNodeSettingsDto>> PutSettings([FromBody] XmsgNodeSettingsDto request)
    {
        if (request == null)
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("No settings were sent."));
        }

        // A system number is 16 bits on the wire (the high half of a magic number).
        if (request.SystemNumber < 0 || request.SystemNumber > 65535 || request.PeerSystemNumber < 0 || request.PeerSystemNumber > 65535)
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("A system number is 0 to 65535."));
        }

        // Only the node's own number is needed (Ronny, 2026-12-25, RetroServer BUGS B1): a machine on an HDLC line says
        // its own number in its link start, and one on the Ethernet hub is learned when it addresses the node.
        if (request.Enabled && request.SystemNumber == 0)
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("The node needs its own system number before it can be switched on."));
        }

        if (request.Enabled && request.PeerSystemNumber != 0 && request.SystemNumber == request.PeerSystemNumber)
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("The node's system number and the peer's must differ."));
        }

        if (request.ProgramPort < 1 || request.ProgramPort > 65535)
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("The program port must be 1 to 65535."));
        }

        if (string.IsNullOrWhiteSpace(request.ProgramBindAddress) || !IPAddress.TryParse(request.ProgramBindAddress.Trim(), out _))
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("'" + request.ProgramBindAddress + "' is not an IP address."));
        }

        if (request.ConsolePort != null && (request.ConsolePort < 0 || request.ConsolePort > 65535))
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("The console port must be 0 (no console) to 65535."));
        }

        if (request.ConsoleBindAddress != null && !IPAddress.TryParse(request.ConsoleBindAddress.Trim(), out _))
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("'" + request.ConsoleBindAddress + "' is not an IP address."));
        }

        if (request.ConsoleMaxUsers != null && (request.ConsoleMaxUsers < 1 || request.ConsoleMaxUsers > 64))
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("The console's user limit must be 1 to 64."));
        }

        // A link field that is not sent (null, or 0 for a number) keeps the stored value, so a client
        // written before these fields existed cannot switch a link on or off by saving.
        XmsgNodeServerConfiguration stored = Read();
        bool ethernetOn = request.EthernetEnabled ?? stored.EthernetEnabled == true;
        bool hdlcTcpOn = request.HdlcTcpEnabled ?? stored.HdlcTcpEnabled == true;
        bool hdlcSerialOn = request.HdlcSerialEnabled ?? stored.HdlcSerialEnabled == true;
        string hdlcTcpMode = (request.HdlcTcpMode == null ? stored.HdlcTcpMode : request.HdlcTcpMode).Trim().ToLowerInvariant();
        string hdlcHost = (request.HdlcHost == null ? stored.HdlcHost : request.HdlcHost).Trim();
        int hdlcPort = request.HdlcPort == 0 ? stored.HdlcPort : request.HdlcPort;
        int hdlcMaxLines = request.HdlcMaxLines == 0 ? stored.HdlcMaxLines : request.HdlcMaxLines;
        int hdlcIdleSeconds = request.HdlcIdleSeconds == 0 ? stored.HdlcIdleSeconds : request.HdlcIdleSeconds;
        if (hdlcMaxLines < 1 || hdlcMaxLines > 256)
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("The number of HDLC lines that may call at once must be 1 to 256."));
        }

        if (hdlcIdleSeconds < 1 || hdlcIdleSeconds > 3600)
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("The seconds a calling HDLC line has to bring LAPB up must be 1 to 3600."));
        }

        string reachedThrough = (request.ReachedThrough == null ? stored.ReachedThrough ?? string.Empty : request.ReachedThrough).Trim();
        if (!XmsgReachedThrough.TryParse(reachedThrough, (ushort)request.SystemNumber, out _, out string? reachedThroughError))
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("Machines reached through a neighbour: " + reachedThroughError));
        }

        string remoteNames = (request.RemoteNames == null ? stored.RemoteNames ?? string.Empty : request.RemoteNames).Trim();
        if (!XmsgRemoteNames.TryParse(remoteNames, out _, out string? remoteNamesError))
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("Names of far machines: " + remoteNamesError));
        }

        string hdlcLinks = (request.HdlcLinks == null ? stored.HdlcLinks ?? string.Empty : request.HdlcLinks).Trim();
        if (!XmsgHdlcLinks.TryParse(hdlcLinks, out _, out string? hdlcLinksError))
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("The list of HDLC lines: " + hdlcLinksError));
        }
        string? serialPort = request.SerialPort == null ? stored.SerialPort : request.SerialPort.Trim();
        if (string.IsNullOrEmpty(serialPort))
        {
            serialPort = null;
        }

        int serialSpeed = request.SerialSpeed == 0 ? stored.SerialSpeed : request.SerialSpeed;
        string ethernet = string.IsNullOrWhiteSpace(request.Ethernet) ? stored.Ethernet : request.Ethernet.Trim();

        // NONE ON: refused for a node that is switched on, because the node would not start.
        if (request.Enabled && !ethernetOn && !hdlcTcpOn && !hdlcSerialOn)
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail(
                "Switch on at least one link: Ethernet, HDLC over TCP or HDLC on a serial port. With none on, the node does not start."));
        }

        if (ethernetOn && string.IsNullOrWhiteSpace(ethernet))
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("The Ethernet segment is needed, for example tcp:127.0.0.1:5010."));
        }

        string? refused = CheckHdlc(hdlcTcpOn, hdlcTcpMode, hdlcHost, hdlcPort, hdlcSerialOn, serialPort, serialSpeed);
        if (refused != null)
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail(refused));
        }

        if (request.FileServerEnabled)
        {
            // A mounts.json entry, or an inline kind and place - never both. Neither is a fresh install: the file
            // server then serves the "cosmos" folder in the data folder, or the shared folder layout when it is used
            // (RetroServerComposition.BuildCosmosPacks). It was refused until 2026-12-26, so a file server switched on
            // in RetroAdmin on a fresh install did not start. Checked here so a bad setting is refused when it is
            // saved, not found at the next start.
            bool hasMount = !string.IsNullOrWhiteSpace(request.FileServerMountRef);
            bool hasInline = !string.IsNullOrWhiteSpace(request.FileServerProvider) || !string.IsNullOrWhiteSpace(request.FileServerUri);
            if (hasMount && hasInline)
            {
                return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail(
                    "The file server takes either a mount from mounts.json, or a kind of storage and where it is - not both."));
            }

            if (hasInline)
            {
                string provider = (request.FileServerProvider ?? string.Empty).Trim().ToLowerInvariant();
                if (provider != "native" && provider != "tnfs")
                {
                    return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("The file server's storage must be native (a folder) or tnfs."));
                }

                if (string.IsNullOrWhiteSpace(request.FileServerUri))
                {
                    return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("The file server needs to know where its files are (a folder, or tnfs://host:port/path)."));
                }
            }
        }

        // The frame log: a field not sent (null, or 0 for a number) keeps the stored value.
        bool frameLogOn = request.FrameLogEnabled ?? stored.FrameLogEnabled;
        bool hdlcAnnounce = request.HdlcAnnounceRestart ?? stored.HdlcAnnounceRestart;
        string? frameLogPath = request.FrameLogPath == null ? stored.FrameLogPath : request.FrameLogPath.Trim();
        if (string.IsNullOrEmpty(frameLogPath))
        {
            frameLogPath = null;
        }

        long frameLogMaxBytes = request.FrameLogMaxBytes == 0 ? stored.FrameLogMaxBytes : request.FrameLogMaxBytes;
        int frameLogFiles = request.FrameLogFiles == 0 ? stored.FrameLogFiles : request.FrameLogFiles;
        if (frameLogMaxBytes < 4096)
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("The frame log size limit must be at least 4096 bytes."));
        }

        if (frameLogFiles < 1 || frameLogFiles > 100)
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("The number of old frame log files kept must be 1 to 100."));
        }

        if (frameLogPath != null && frameLogPath.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("'" + frameLogPath + "' is not a file path."));
        }

        string? level = null;
        for (int i = 0; i < LogLevels.Length; i++)
        {
            if (string.Equals(LogLevels[i], request.ProgramLogMinimum, StringComparison.OrdinalIgnoreCase))
            {
                level = LogLevels[i];
            }
        }

        if (level == null)
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail("The program log level must be one of: " + string.Join(", ", LogLevels) + "."));
        }

        XmsgNodeServerConfiguration config = new XmsgNodeServerConfiguration
        {
            Enabled = request.Enabled,
            SystemNumber = request.SystemNumber,
            PeerSystemNumber = request.PeerSystemNumber,
            // The Ethernet setting is kept while Ethernet is off, so switching it on again finds it.
            EthernetEnabled = ethernetOn,
            Ethernet = ethernet,
            HdlcTcpEnabled = hdlcTcpOn,
            HdlcTcpMode = hdlcTcpMode,
            HdlcSerialEnabled = hdlcSerialOn,
            HdlcHost = hdlcHost,
            HdlcPort = hdlcPort,
            HdlcMaxLines = hdlcMaxLines,
            HdlcIdleSeconds = hdlcIdleSeconds,
            HdlcAnnounceRestart = hdlcAnnounce,
            ReachedThrough = reachedThrough,
            RemoteNames = remoteNames,
            HdlcLinks = hdlcLinks,

            // TLS and the login: a field left out (null) keeps the stored value; the node checks the whole set at start.
            HdlcBindAddress = string.IsNullOrWhiteSpace(request.HdlcBindAddress) ? stored.HdlcBindAddress : request.HdlcBindAddress.Trim(),
            HdlcLoginUser = request.HdlcLoginUser == null ? stored.HdlcLoginUser : (request.HdlcLoginUser.Trim().Length == 0 ? null : request.HdlcLoginUser.Trim()),
            HdlcLoginPassword = request.NewHdlcLoginPassword == null
                ? stored.HdlcLoginPassword
                : (request.NewHdlcLoginPassword.Length == 0 ? null : request.NewHdlcLoginPassword),
            TlsCertificatePath = request.TlsCertificatePath == null ? stored.TlsCertificatePath : (request.TlsCertificatePath.Trim().Length == 0 ? null : request.TlsCertificatePath.Trim()),
            TlsCertificatePassword = request.NewTlsCertificatePassword == null
                ? stored.TlsCertificatePassword
                : (request.NewTlsCertificatePassword.Length == 0 ? null : request.NewTlsCertificatePassword),
            ProgramTlsEnabled = request.ProgramTlsEnabled ?? stored.ProgramTlsEnabled,
            SerialPort = serialPort,
            SerialSpeed = serialSpeed,
            FrameLogEnabled = frameLogOn,
            FrameLogPath = frameLogPath,
            FrameLogMaxBytes = frameLogMaxBytes,
            FrameLogFiles = frameLogFiles,
            ProgramBindAddress = request.ProgramBindAddress.Trim(),
            ProgramPort = request.ProgramPort,
            ConsolePort = request.ConsolePort ?? stored.ConsolePort,
            ConsoleBindAddress = request.ConsoleBindAddress != null ? request.ConsoleBindAddress.Trim() : stored.ConsoleBindAddress,
            ConsoleMaxUsers = request.ConsoleMaxUsers ?? stored.ConsoleMaxUsers,
            ProgramToken = request.NewProgramToken == null
                ? stored.ProgramToken
                : (request.NewProgramToken.Length == 0 ? null : request.NewProgramToken),
            ProgramLogMinimum = level,
            Motd = string.IsNullOrWhiteSpace(request.Motd) ? null : request.Motd,
            FileServerEnabled = request.FileServerEnabled,
            FileServerProvider = string.IsNullOrWhiteSpace(request.FileServerProvider) ? null : request.FileServerProvider.Trim().ToLowerInvariant(),
            FileServerUri = string.IsNullOrWhiteSpace(request.FileServerUri) ? null : request.FileServerUri.Trim(),
            FileServerMountRef = string.IsNullOrWhiteSpace(request.FileServerMountRef) ? null : request.FileServerMountRef.Trim(),

            ImageCacheFolder = string.IsNullOrWhiteSpace(request.ImageCacheFolder) ? null : request.ImageCacheFolder.Trim(),

            // The packs are set through api/v1/cosmos-packs, not here; keep them.
            Packs = stored.Packs,
        };

        ProtocolConfigurationLoader.SaveSettingsFile(_retroFsPath, ProtocolConfigurationLoader.XmsgNodeConfigurationFileName, config);
        // Enabled is the server's on/off switch: the running server is started or stopped to match, at once.
        string? notStarted = ProtocolServerSwitches.ApplySaved(HttpContext, ProtocolServerSwitches.XmsgNode, config.Enabled);
        if (notStarted != null)
        {
            return BadRequest(ApiResponse<XmsgNodeSettingsDto>.Fail(ProtocolServerSwitches.DidNotStart("The XMSG node", notStarted)));
        }

        return Ok(ApiResponse<XmsgNodeSettingsDto>.Ok(ToDto(config)));
    }

    /// <summary>
    /// Checks the fields of the HDLC lines that are switched on, the same rules the node applies when it starts.
    /// </summary>
    /// <param name="tcpOn">
    /// Whether the HDLC line over TCP is on.
    /// </param>
    /// <param name="mode">
    /// The way of the line over TCP, in lower case.
    /// </param>
    /// <param name="host">
    /// The computer to connect to, for tcp_client.
    /// </param>
    /// <param name="port">
    /// The TCP port, for tcp_client and tcp_server.
    /// </param>
    /// <param name="serialOn">
    /// Whether the HDLC line on a serial port is on.
    /// </param>
    /// <param name="serialPort">
    /// The serial port, or null.
    /// </param>
    /// <param name="speed">
    /// The serial speed.
    /// </param>
    /// <returns>
    /// Null when they are usable, or why not in plain words.
    /// </returns>
    private static string? CheckHdlc(bool tcpOn, string mode, string host, int port, bool serialOn, string? serialPort, int speed)
    {
        if (serialOn)
        {
            if (serialPort == null)
            {
                return "The HDLC line on a serial port is switched on: name the port, such as COM3 or /dev/ttyUSB0.";
            }

            if (Array.IndexOf(XmsgNodeServerConfiguration.SerialSpeeds, speed) < 0)
            {
                return "The serial speed must be one of " + string.Join(", ", XmsgNodeServerConfiguration.SerialSpeeds) + ".";
            }
        }

        if (!tcpOn)
        {
            return null;
        }

        if (mode != XmsgNodeServerConfiguration.HdlcTcpConnect && mode != XmsgNodeServerConfiguration.HdlcTcpWait)
        {
            return "The way of the HDLC line over TCP must be tcp_client or tcp_server.";
        }

        if (port < 1 || port > 65535)
        {
            return "The HDLC TCP port must be 1 to 65535.";
        }

        if (mode == XmsgNodeServerConfiguration.HdlcTcpConnect && host.Length == 0)
        {
            return "The HDLC line is reached over TCP: name the computer to connect to, for example 127.0.0.1.";
        }

        return null;
    }

    private XmsgNodeServerConfiguration Read()
    {
        XmsgNodeServerConfiguration config = ProtocolConfigurationLoader.ReadSettingsFile(
            _retroFsPath, ProtocolConfigurationLoader.XmsgNodeConfigurationFileName, XmsgNodeServerConfiguration.GetDefault);

        // A file from before the three link switches keeps its one link.
        config.ResolveLinks();
        return config;
    }

    private static XmsgNodeSettingsDto ToDto(XmsgNodeServerConfiguration config)
    {
        return new XmsgNodeSettingsDto
        {
            Enabled = config.Enabled,
            SystemNumber = config.SystemNumber,
            PeerSystemNumber = config.PeerSystemNumber,
            Ethernet = config.Ethernet,
            EthernetEnabled = config.EthernetEnabled == true,
            HdlcTcpEnabled = config.HdlcTcpEnabled == true,
            HdlcTcpMode = config.HdlcTcpMode,
            HdlcSerialEnabled = config.HdlcSerialEnabled == true,
            HdlcHost = config.HdlcHost,
            HdlcPort = config.HdlcPort,
            HdlcMaxLines = config.HdlcMaxLines,
            HdlcIdleSeconds = config.HdlcIdleSeconds,
            HdlcAnnounceRestart = config.HdlcAnnounceRestart,
            ReachedThrough = config.ReachedThrough ?? string.Empty,
            RemoteNames = config.RemoteNames ?? string.Empty,
            HdlcLinks = config.HdlcLinks ?? string.Empty,
            HdlcBindAddress = config.HdlcBindAddress,
            HdlcLoginUser = config.HdlcLoginUser,
            HdlcLoginPasswordSet = !string.IsNullOrEmpty(config.HdlcLoginPassword),
            TlsCertificatePath = config.TlsCertificatePath,
            TlsCertificatePasswordSet = !string.IsNullOrEmpty(config.TlsCertificatePassword),
            ProgramTlsEnabled = config.ProgramTlsEnabled,
            SerialPort = config.SerialPort,
            SerialSpeed = config.SerialSpeed,
            FrameLogEnabled = config.FrameLogEnabled,
            FrameLogPath = config.FrameLogPath,
            FrameLogMaxBytes = config.FrameLogMaxBytes,
            FrameLogFiles = config.FrameLogFiles,
            ProgramBindAddress = config.ProgramBindAddress,
            ProgramPort = config.ProgramPort,
            ConsolePort = config.ConsolePort,
            ConsoleBindAddress = config.ConsoleBindAddress,
            ConsoleMaxUsers = config.ConsoleMaxUsers,
            ProgramTokenSet = !string.IsNullOrEmpty(config.ProgramToken),
            ProgramLogMinimum = config.ProgramLogMinimum,
            Motd = config.Motd,
            FileServerEnabled = config.FileServerEnabled,
            FileServerProvider = config.FileServerProvider,
            FileServerUri = config.FileServerUri,
            FileServerMountRef = config.FileServerMountRef,
            ImageCacheFolder = config.ImageCacheFolder,
        };
    }
}
