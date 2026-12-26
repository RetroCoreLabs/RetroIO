//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using RetroIO.Management.Api.Services;
using RetroIO.Management.Contracts;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Storage.Utilities;

namespace RetroIO.Management.Api.Controllers;

/// <summary>
/// Management API controller for the server settings.
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
public class SettingsController : ControllerBase
{
    private readonly ILogger<SettingsController> _logger;
    private readonly string _configPath;

    // RetroServer's data folder, where the protocol loaders read their *-config.json files. The
    // Econet settings are read from and written to the SAME file the server reads, in this folder.
    private readonly string _dataPath;

    // The in-memory log buffer the Logs page reads. A change to the server settings' LogLevel or
    // MaxLogEntries is applied to it at once. Null when the controller is made without one (some tests).
    private readonly InMemoryLogProvider? _logProvider;
    private readonly RetroIO.Protocols.Econet.Server.EconetDiscStates? _discStates;
    private readonly RetroIO.Server.Hosting.MountRegistry? _mounts;

    /// <summary>
    /// Creates the controller. ASP.NET's DI calls this with only the logger, so settings land in
    /// the per-user config directory (see <see cref="GetConfigPath"/>).
    /// </summary>
    /// <param name="logger">
    /// Log sink.
    /// </param>
    /// <param name="configPath">
    /// Directory the settings JSON files are read from and written to. Pass null (the default, and
    /// what DI does) for the real per-user directory. Tests MUST pass a temp directory here --
    /// without it the tests overwrite the developer's own live settings under Documents\RetroFS.
    /// </param>
    /// <param name="dataPath">
    /// RetroServer's data folder, where econet-config.json lives. Null (what DI does) means the
    /// real one (<see cref="PathHelper.GetRetroFSPath"/>). Tests MUST pass a temp directory, for the
    /// same reason as above.
    /// </param>
    /// <param name="logProvider">
    /// The in-memory log buffer, so a change to LogLevel or MaxLogEntries takes effect at once. DI passes
    /// the one <see cref="ManagementApiExtensions.AddRetroManagementApi"/> registered. Null means a change
    /// is saved only.
    /// </param>
    /// <param name="discStates">
    /// How the running Econet server fared with each of its discs, for the state and problem on each disc's row;
    /// null when Econet is not in this RetroServer.
    /// </param>
    /// <param name="mounts">
    /// The mounted volumes list, to check that a disc's volume exists; null reads mounts.json in the data folder.
    /// </param>
    public SettingsController(ILogger<SettingsController> logger, string? configPath = null, string? dataPath = null,
        InMemoryLogProvider? logProvider = null,
        RetroIO.Protocols.Econet.Server.EconetDiscStates? discStates = null,
        RetroIO.Server.Hosting.MountRegistry? mounts = null)
    {
        _discStates = discStates;
        _mounts = mounts;
        _logProvider = logProvider;
        _logger = logger;
        _configPath = configPath ?? GetConfigPath();
        _dataPath = dataPath ?? PathHelper.GetRetroFSPath();
    }

    /// <summary>
    /// Get TNFS settings
    /// </summary>
    [HttpGet("tnfs")]
    public ActionResult<ApiResponse<TnfsSettingsDto>> GetTnfsSettings()
    {
        try
        {
            var settings = LoadTnfsSettings();
            return Ok(ApiResponse<TnfsSettingsDto>.Ok(settings));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting TNFS settings");
            return StatusCode(500, ApiResponse<TnfsSettingsDto>.Fail("Failed to get TNFS settings"));
        }
    }

    /// <summary>
    /// Update TNFS settings
    /// </summary>
    [HttpPut("tnfs")]
    public ActionResult<ApiResponse<TnfsSettingsDto>> UpdateTnfsSettings([FromBody] UpdateTnfsSettingsRequest request)
    {
        try
        {
            var settings = LoadTnfsSettings();

            if (request.Enabled.HasValue) settings.Enabled = request.Enabled.Value;
            if (request.UdpPort.HasValue) settings.UdpPort = request.UdpPort.Value;
            if (request.TcpPort.HasValue) settings.TcpPort = request.TcpPort.Value;
            if (request.UdpEnabled.HasValue) settings.UdpEnabled = request.UdpEnabled.Value;
            if (request.TcpEnabled.HasValue) settings.TcpEnabled = request.TcpEnabled.Value;
            if (request.MaxConnections.HasValue) settings.MaxConnections = request.MaxConnections.Value;
            if (request.SessionTimeoutSeconds.HasValue) settings.SessionTimeoutSeconds = request.SessionTimeoutSeconds.Value;
            if (request.MaxSessions.HasValue) settings.MaxSessions = request.MaxSessions.Value;
            if (request.MaxSessionsPerIP.HasValue) settings.MaxSessionsPerIP = request.MaxSessionsPerIP.Value;
            if (request.RootPath != null) settings.RootPath = request.RootPath;
            if (request.AllowedAddresses != null) settings.AllowedAddresses = request.AllowedAddresses;
            if (request.UdpBindAddresses != null) settings.UdpBindAddresses = request.UdpBindAddresses;
            if (request.TcpBindAddresses != null) settings.TcpBindAddresses = request.TcpBindAddresses;
            if (request.AllowAnonymous.HasValue) settings.AllowAnonymous = request.AllowAnonymous.Value;

            string? problem = CheckTnfsSettings(settings);
            if (problem != null)
            {
                return BadRequest(ApiResponse<TnfsSettingsDto>.Fail(problem));
            }

            SaveTnfsSettings(settings);
            // Enabled is the server's on/off switch: the running server is started or stopped to match, at once.
            string? notStarted = ProtocolServerSwitches.ApplySaved(HttpContext, ProtocolServerSwitches.Tnfs, settings.Enabled);
            if (notStarted != null)
            {
                return BadRequest(ApiResponse<TnfsSettingsDto>.Fail(ProtocolServerSwitches.DidNotStart("The TNFS server", notStarted)));
            }


            return Ok(ApiResponse<TnfsSettingsDto>.Ok(settings, "TNFS settings updated successfully"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating TNFS settings");
            return StatusCode(500, ApiResponse<TnfsSettingsDto>.Fail("Failed to update TNFS settings"));
        }
    }

    /// <summary>
    /// Get Econet file server settings
    /// </summary>
    [HttpGet("econet")]
    public ActionResult<ApiResponse<EconetSettingsDto>> GetEconetSettings()
    {
        try
        {
            EconetSettingsDto settings = LoadEconetSettings();
            FillDiscStates(settings, false);
            return Ok(ApiResponse<EconetSettingsDto>.Ok(settings));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting Econet settings");
            return StatusCode(500, ApiResponse<EconetSettingsDto>.Fail("Failed to get Econet settings"));
        }
    }

    /// <summary>
    /// Update Econet file server settings
    /// </summary>
    [HttpPut("econet")]
    public ActionResult<ApiResponse<EconetSettingsDto>> UpdateEconetSettings([FromBody] UpdateEconetSettingsRequest request)
    {
        try
        {
            EconetSettingsDto settings = LoadEconetSettings();

            if (request.UdpPort.HasValue) settings.UdpPort = request.UdpPort.Value;
            if (request.UdpEnabled.HasValue) settings.UdpEnabled = request.UdpEnabled.Value;
            if (request.Net.HasValue) settings.Net = request.Net.Value;
            if (request.Station.HasValue) settings.Station = request.Station.Value;
            if (request.RootPath != null) settings.RootPath = request.RootPath;
            if (request.DiscName != null) settings.DiscName = request.DiscName;
            if (request.VersionString != null) settings.VersionString = request.VersionString;
            if (request.Enabled.HasValue) settings.Enabled = request.Enabled.Value;
            if (request.AunStationOctetIndex.HasValue) settings.AunStationOctetIndex = request.AunStationOctetIndex.Value;
            if (request.WireProfile != null) settings.WireProfile = request.WireProfile;
            if (request.RemoteManagement.HasValue) settings.RemoteManagement = request.RemoteManagement.Value;
            if (request.WireProfileOverrides != null) settings.WireProfileOverrides = request.WireProfileOverrides;
            if (request.Discs != null) settings.Discs = request.Discs;

            string? problem = CheckEconetSettings(settings);
            if (problem != null)
            {
                return BadRequest(ApiResponse<EconetSettingsDto>.Fail(problem));
            }

            SaveEconetSettings(settings);
            // Enabled is the server's on/off switch: the running server is started or stopped to match, at once.
            string? notStarted = ProtocolServerSwitches.ApplySaved(HttpContext, ProtocolServerSwitches.Econet, settings.Enabled);
            if (notStarted != null)
            {
                return BadRequest(ApiResponse<EconetSettingsDto>.Fail(ProtocolServerSwitches.DidNotStart("The Econet server", notStarted)));
            }

            // A disc whose volume is missing or whose folder cannot be read is saved, logged, and shown on its row.
            FillDiscStates(settings, true);
            return Ok(ApiResponse<EconetSettingsDto>.Ok(settings, "Econet settings updated successfully"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating Econet settings");
            return StatusCode(500, ApiResponse<EconetSettingsDto>.Fail("Failed to update Econet settings"));
        }
    }

    /// <summary>
    /// Get server settings
    /// </summary>
    [HttpGet("server")]
    public ActionResult<ApiResponse<ServerSettingsDto>> GetServerSettings()
    {
        try
        {
            var settings = LoadServerSettings();

            // With no file yet, report what the log buffer is really doing (the host's count) rather
            // than the file defaults.
            if (_logProvider != null && !ServerSettingsFile.Exists(_configPath))
            {
                settings.LogLevel = _logProvider.MinimumLevel.ToString();
                settings.MaxLogEntries = _logProvider.MaxEntries;
            }

            return Ok(ApiResponse<ServerSettingsDto>.Ok(settings));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting server settings");
            return StatusCode(500, ApiResponse<ServerSettingsDto>.Fail("Failed to get server settings"));
        }
    }

    /// <summary>
    /// Update server settings (server-settings.json).
    /// </summary>
    /// <remarks>
    /// LogLevel (the lowest level the Logs page's in-memory buffer keeps) and MaxLogEntries (how many
    /// entries it keeps) take effect at once, and are read again when the server starts. They do not
    /// change the console or other log outputs.
    /// A LogLevel that is not a level name, or a MaxLogEntries below 1, is refused (400) and nothing is saved.
    /// </remarks>
    [HttpPut("server")]
    public ActionResult<ApiResponse<ServerSettingsDto>> UpdateServerSettings([FromBody] UpdateServerSettingsRequest request)
    {
        try
        {
            // Refused before anything is saved, so the file never holds a value the server cannot use.
            string? problem = ServerSettingsFile.Validate(request.LogLevel, request.MaxLogEntries);
            if (problem != null)
            {
                return BadRequest(ApiResponse<ServerSettingsDto>.Fail(problem));
            }

            var settings = LoadServerSettings();

            if (request.LogLevel != null) settings.LogLevel = request.LogLevel;
            if (request.MaxLogEntries.HasValue) settings.MaxLogEntries = request.MaxLogEntries.Value;

            SaveServerSettings(settings);

            // LogLevel and MaxLogEntries take effect at once in the log buffer the Logs page reads.
            if (_logProvider != null)
            {
                string? notApplied = ServerSettingsFile.Apply(settings, _logProvider);
                if (notApplied != null)
                {
                    _logger.LogWarning("Server settings saved but not all applied: {Problem}", notApplied);
                }
            }

            return Ok(ApiResponse<ServerSettingsDto>.Ok(settings, "Server settings updated successfully"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating server settings");
            return StatusCode(500, ApiResponse<ServerSettingsDto>.Fail("Failed to update server settings"));
        }
    }

    // Until 2026-11-10 the TNFS page read and wrote a file of its own (tnfs-settings.json in the
    // per-user config folder) that the TNFS server never opened, so no change on the page ever took
    // effect. It now reads and writes tnfs-config.json in the data folder, the file the server loads.

    private TnfsServerConfiguration ReadTnfsConfiguration()
    {
        return ProtocolConfigurationLoader.ReadSettingsFile(
            _dataPath, ProtocolConfigurationLoader.TnfsConfigurationFileName, TnfsServerConfiguration.GetDefault);
    }

    private TnfsSettingsDto LoadTnfsSettings()
    {
        TnfsServerConfiguration config = ReadTnfsConfiguration();
        return new TnfsSettingsDto
        {
            Enabled = config.Enabled,
            UdpPort = config.UdpPort,
            TcpPort = config.TcpPort,
            UdpEnabled = config.EnableUdp,
            TcpEnabled = config.EnableTcp,
            MaxConnections = config.MaxTcpConnections,
            MaxSessions = config.MaxSessions,
            MaxSessionsPerIP = config.MaxSessionsPerIP,
            SessionTimeoutSeconds = config.SessionTimeoutSeconds,
            RootPath = config.RootDirectory,
            AllowedAddresses = new List<string>(config.AllowedAddresses),
            UdpBindAddresses = new List<string>(config.UdpBindAddresses),
            TcpBindAddresses = new List<string>(config.TcpBindAddresses),
            AllowAnonymous = config.AllowAnonymous,
        };
    }

    /// <summary>
    /// Writes the page's fields into tnfs-config.json, keeping any field the page does not show.
    /// </summary>
    /// <param name="settings">
    /// The edited settings.
    /// </param>
    private void SaveTnfsSettings(TnfsSettingsDto settings)
    {
        TnfsServerConfiguration config = ReadTnfsConfiguration();
        config.Enabled = settings.Enabled;
        config.UdpPort = settings.UdpPort;
        config.TcpPort = settings.TcpPort;
        config.EnableUdp = settings.UdpEnabled;
        config.EnableTcp = settings.TcpEnabled;
        config.MaxTcpConnections = settings.MaxConnections;
        config.MaxSessions = settings.MaxSessions;
        config.MaxSessionsPerIP = settings.MaxSessionsPerIP;
        config.SessionTimeoutSeconds = settings.SessionTimeoutSeconds;
        config.RootDirectory = settings.RootPath;
        config.AllowedAddresses = new List<string>(settings.AllowedAddresses);
        config.UdpBindAddresses = new List<string>(settings.UdpBindAddresses);
        config.TcpBindAddresses = new List<string>(settings.TcpBindAddresses);
        config.AllowAnonymous = settings.AllowAnonymous;
        ProtocolConfigurationLoader.SaveSettingsFile(_dataPath, ProtocolConfigurationLoader.TnfsConfigurationFileName, config);
    }

    /// <summary>
    /// Checks one list of TNFS listen addresses: at least one, each an IP address.
    /// </summary>
    /// <param name="addresses">
    /// The addresses.
    /// </param>
    /// <param name="transport">
    /// UDP or TCP, for the message.
    /// </param>
    /// <returns>
    /// Null when they are good, else what is wrong.
    /// </returns>
    private static string? CheckListenAddresses(List<string>? addresses, string transport)
    {
        if (addresses == null || addresses.Count == 0)
        {
            return "TNFS over " + transport + " needs at least one address to listen on, for example 0.0.0.0 for every address.";
        }

        for (int i = 0; i < addresses.Count; i++)
        {
            if (!System.Net.IPAddress.TryParse((addresses[i] ?? string.Empty).Trim(), out _))
            {
                return "\"" + addresses[i] + "\" is not an IP address (TNFS over " + transport + "). Use an address such as 127.0.0.1, 0.0.0.0 or ::1.";
            }
        }

        return null;
    }

    /// <summary>
    /// Checks the TNFS settings before they are written.
    /// </summary>
    /// <param name="settings">
    /// The settings.
    /// </param>
    /// <returns>
    /// Null when they are good, else what is wrong.
    /// </returns>
    private static string? CheckTnfsSettings(TnfsSettingsDto settings)
    {
        if (settings.UdpPort < 1 || settings.UdpPort > 65535 || settings.TcpPort < 1 || settings.TcpPort > 65535)
        {
            return "A port must be 1 to 65535.";
        }

        if (settings.MaxConnections < 1 || settings.MaxSessions < 1 || settings.MaxSessionsPerIP < 1)
        {
            return "The connection and session limits must be at least 1.";
        }

        if (settings.SessionTimeoutSeconds < 1)
        {
            return "The session timeout must be at least 1 second.";
        }

        if (string.IsNullOrWhiteSpace(settings.RootPath))
        {
            return "The root folder is needed.";
        }

        string? ranges = RetroIO.Identity.AddressRanges.Check(settings.AllowedAddresses);
        if (ranges != null)
        {
            return ranges;
        }

        // The listen addresses: the same check the server makes when it starts (TnfsServerExtensions
        // .ParseBindAddresses), so a list the server would refuse is never saved.
        string? udp = CheckListenAddresses(settings.UdpBindAddresses, "UDP");
        if (udp != null)
        {
            return udp;
        }

        string? tcp = CheckListenAddresses(settings.TcpBindAddresses, "TCP");
        if (tcp != null)
        {
            return tcp;
        }

        return null;
    }

    private EconetSettingsDto LoadEconetSettings()
    {
        return MapEconetSettings(ReadEconetConfiguration());
    }

    /// <summary>
    /// Reads econet-config.json as the server reads it, or the defaults when it is not there.
    /// </summary>
    /// <returns>
    /// The whole configuration, every field.
    /// </returns>
    private EconetServerConfiguration ReadEconetConfiguration()
    {
        string configPath = Path.Combine(_dataPath, "econet-config.json");
        if (!System.IO.File.Exists(configPath))
        {
            return EconetServerConfiguration.GetDefault();
        }

        string json = System.IO.File.ReadAllText(configPath);
        return JsonSerializer.Deserialize<EconetServerConfiguration>(json) ?? EconetServerConfiguration.GetDefault();
    }

    /// <summary>
    /// Writes the fields this page edits into econet-config.json and KEEPS EVERY OTHER FIELD.
    /// </summary>
    /// <param name="settings">
    /// The edited settings.
    /// </param>
    /// <remarks>
    /// Until 2026-11-10 this built a new configuration from the seven fields alone and wrote it over
    /// the file, so one Save from RetroAdmin deleted the disc list (Discs), the wire profiles and
    /// AunStationOctetIndex. It now changes the file the server reads, field by field.
    /// </remarks>
    private void SaveEconetSettings(EconetSettingsDto settings)
    {
        PathHelper.EnsureDirectory(_dataPath);
        string configPath = Path.Combine(_dataPath, "econet-config.json");

        EconetServerConfiguration config = ReadEconetConfiguration();
        config.RootDirectory = settings.RootPath;
        config.DiscName = settings.DiscName;
        // Empty from the page means none, which the file holds as null.
        config.VersionString = string.IsNullOrEmpty(settings.VersionString) ? null : settings.VersionString;
        config.UdpPort = settings.UdpPort;
        config.Net = settings.Net;
        config.Station = settings.Station;
        config.EnableUdp = settings.UdpEnabled;
        config.Enabled = settings.Enabled;
        config.AunStationOctetIndex = settings.AunStationOctetIndex;
        config.WireProfile = ParseWireProfile(settings.WireProfile);
        config.RemoteManagement = settings.RemoteManagement;

        List<EconetMachineWireProfile> overrides = new List<EconetMachineWireProfile>();
        for (int i = 0; i < settings.WireProfileOverrides.Count; i++)
        {
            EconetWireProfileOverrideDto o = settings.WireProfileOverrides[i];
            overrides.Add(new EconetMachineWireProfile { Net = o.Net, Station = o.Station, Profile = ParseWireProfile(o.Profile) });
        }

        // Null, not an empty list, when there are none: that is what the loader treats as "not set".
        config.WireProfileOverrides = overrides.Count == 0 ? null : overrides;

        // Each disc's folder settings are not on this page; they are kept from the file by the disc number
        // (they are edited through api/v1/storage-folders).
        List<EconetDiscConfiguration>? before = config.Discs;
        List<EconetDiscConfiguration> discs = new List<EconetDiscConfiguration>();
        for (int i = 0; i < settings.Discs.Count; i++)
        {
            EconetDiscDto d = settings.Discs[i];
            RetroIO.Storage.Core.StorageFolderSettings? folders = null;
            if (before != null)
            {
                for (int j = 0; j < before.Count; j++)
                {
                    if (before[j].Index == d.Index)
                    {
                        folders = before[j].Folders;
                        break;
                    }
                }
            }

            discs.Add(new EconetDiscConfiguration
            {
                Index = d.Index,
                AcornName = d.AcornName,
                DirName = string.IsNullOrWhiteSpace(d.DirName) ? null : d.DirName,
                Provider = string.IsNullOrWhiteSpace(d.Provider) ? null : d.Provider,
                Uri = string.IsNullOrWhiteSpace(d.Uri) ? null : d.Uri,
                ReadOnly = d.ReadOnly,
                MountRef = string.IsNullOrWhiteSpace(d.MountRef) ? null : d.MountRef,
                Folders = folders,
            });
        }

        // Null, not empty: no disc list means one folder per disc under the root.
        config.Discs = discs.Count == 0 ? null : discs;

        string json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
        System.IO.File.WriteAllText(configPath, json);
    }

    private static EconetSettingsDto MapEconetSettings(EconetServerConfiguration config)
    {
        return new EconetSettingsDto
        {
            UdpPort = config.UdpPort,
            UdpEnabled = config.EnableUdp,
            Net = config.Net,
            Station = config.Station,
            RootPath = config.RootDirectory,
            DiscName = config.DiscName,
            VersionString = config.VersionString,
            Enabled = config.Enabled,
            AunStationOctetIndex = config.AunStationOctetIndex,
            WireProfile = config.WireProfile.ToString(),
            RemoteManagement = config.RemoteManagement,
            WireProfileOverrides = MapOverrides(config.WireProfileOverrides),
            Discs = MapDiscs(config.Discs),
        };
    }

    private static List<EconetWireProfileOverrideDto> MapOverrides(List<EconetMachineWireProfile>? overrides)
    {
        List<EconetWireProfileOverrideDto> result = new List<EconetWireProfileOverrideDto>();
        if (overrides == null)
        {
            return result;
        }

        for (int i = 0; i < overrides.Count; i++)
        {
            result.Add(new EconetWireProfileOverrideDto
            {
                Net = overrides[i].Net,
                Station = overrides[i].Station,
                Profile = overrides[i].Profile.ToString(),
            });
        }

        return result;
    }

    /// <summary>
    /// Fills in the state and problem of each disc: the problem the running Econet server met when it opened the
    /// disc, else what a check finds now (the volume is not in the mounted volumes list, the folder is missing or
    /// cannot be read).
    /// </summary>
    /// <param name="settings">
    /// The settings whose discs get their state.
    /// </param>
    /// <param name="log">
    /// True logs every problem found (a save); false only fills them in (a read).
    /// </param>
    private void FillDiscStates(EconetSettingsDto settings, bool log)
    {
        RetroIO.Protocols.Econet.Server.EconetDiscState[] opened = _discStates?.Discs() ?? Array.Empty<RetroIO.Protocols.Econet.Server.EconetDiscState>();
        List<RetroIO.Storage.Core.UnifiedMountEntry>? volumes = null;
        for (int i = 0; i < settings.Discs.Count; i++)
        {
            EconetDiscDto disc = settings.Discs[i];
            RetroIO.Protocols.Econet.Server.EconetDiscState? found = null;
            for (int j = 0; j < opened.Length; j++)
            {
                if (opened[j].Index == disc.Index && string.Equals(opened[j].Name, disc.AcornName, StringComparison.OrdinalIgnoreCase))
                {
                    found = opened[j];
                    break;
                }
            }

            string problem = found != null ? found.Problem : string.Empty;
            if (problem.Length == 0)
            {
                if (!string.IsNullOrWhiteSpace(disc.MountRef))
                {
                    volumes ??= (_mounts ?? new RetroIO.Server.Hosting.MountRegistry(Path.Combine(_dataPath, "mounts.json"))).Load().Mounts;
                    bool known = false;
                    for (int j = 0; j < volumes.Count; j++)
                    {
                        if (string.Equals(volumes[j].VolumeId, disc.MountRef, StringComparison.OrdinalIgnoreCase))
                        {
                            known = true;
                            break;
                        }
                    }

                    if (!known)
                    {
                        problem = $"The volume '{disc.MountRef}' is not in the mounted volumes list.";
                    }
                }
                else if (string.Equals(disc.Provider, "native", StringComparison.OrdinalIgnoreCase))
                {
                    problem = FolderProblem(disc.Uri ?? string.Empty);
                }
            }

            disc.Problem = problem;
            disc.State = problem.Length != 0 ? "Problem" : found != null ? "Open" : "Not opened";
            if (log && problem.Length != 0)
            {
                _logger.LogWarning("Econet disc {Disc}: {Problem}", disc.AcornName, problem);
            }
        }
    }

    // Why a disc's folder cannot be served, or an empty text. Reading the folder is the check: it exists and its list
    // can be read.
    private static string FolderProblem(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return $"The folder '{folder}' does not exist.";
        }

        try
        {
            using IEnumerator<string> entries = Directory.EnumerateFileSystemEntries(folder).GetEnumerator();
            entries.MoveNext();
            return string.Empty;
        }
        catch (UnauthorizedAccessException ex)
        {
            return $"The folder '{folder}' cannot be read: {ex.Message}";
        }
        catch (IOException ex)
        {
            return $"The folder '{folder}' cannot be read: {ex.Message}";
        }
    }

    private static List<EconetDiscDto> MapDiscs(List<EconetDiscConfiguration>? discs)
    {
        List<EconetDiscDto> result = new List<EconetDiscDto>();
        if (discs == null)
        {
            return result;
        }

        for (int i = 0; i < discs.Count; i++)
        {
            EconetDiscConfiguration d = discs[i];
            result.Add(new EconetDiscDto
            {
                Index = d.Index,
                AcornName = d.AcornName,
                DirName = d.DirName,
                Provider = d.Provider,
                Uri = d.Uri,
                ReadOnly = d.ReadOnly,
                MountRef = d.MountRef,
            });
        }

        return result;
    }

    private static RetroIO.Protocols.Econet.FileServer.Configuration.WireProfile ParseWireProfile(string name)
    {
        // Checked by CheckEconetSettings before any save, so a bad name never reaches here.
        return Enum.Parse<RetroIO.Protocols.Econet.FileServer.Configuration.WireProfile>(name, true);
    }

    private static bool IsWireProfile(string? name)
    {
        return !string.IsNullOrWhiteSpace(name)
            && !int.TryParse(name, out _)
            && Enum.TryParse<RetroIO.Protocols.Econet.FileServer.Configuration.WireProfile>(name, true, out _);
    }

    /// <summary>
    /// Checks the Econet settings before they are written.
    /// </summary>
    /// <param name="settings">
    /// The settings.
    /// </param>
    /// <returns>
    /// Null when they are good, else what is wrong.
    /// </returns>
    private static string? CheckEconetSettings(EconetSettingsDto settings)
    {
        if (settings.AunStationOctetIndex > 3)
        {
            return "The station byte is 0 to 3 (which of the four bytes of an IP address).";
        }

        if (!IsWireProfile(settings.WireProfile))
        {
            return "The reply format must be LaterFS or Classic1983.";
        }

        for (int i = 0; i < settings.WireProfileOverrides.Count; i++)
        {
            EconetWireProfileOverrideDto o = settings.WireProfileOverrides[i];
            if (!IsWireProfile(o.Profile))
            {
                return "Machine " + o.Net + "." + o.Station + ": the reply format must be LaterFS or Classic1983.";
            }

            for (int j = 0; j < i; j++)
            {
                if (settings.WireProfileOverrides[j].Net == o.Net && settings.WireProfileOverrides[j].Station == o.Station)
                {
                    return "Machine " + o.Net + "." + o.Station + " is listed twice.";
                }
            }
        }

        // With a disc list, the default disc must be one of the discs: otherwise Econet cannot start (it used to stop
        // the whole RetroServer, 2026-12-26).
        if (settings.Discs.Count != 0)
        {
            string names = string.Empty;
            bool listed = false;
            for (int i = 0; i < settings.Discs.Count; i++)
            {
                listed |= string.Equals(settings.Discs[i].AcornName, settings.DiscName, StringComparison.OrdinalIgnoreCase);
                names += (names.Length == 0 ? string.Empty : ", ") + settings.Discs[i].AcornName;
            }

            if (!listed)
            {
                return $"The default disc '{settings.DiscName}' is not one of the Econet discs ({names}). Pick one of them as the default disc.";
            }
        }

        for (int i = 0; i < settings.Discs.Count; i++)
        {
            EconetDiscDto d = settings.Discs[i];
            if (string.IsNullOrWhiteSpace(d.AcornName))
            {
                return "Disc " + d.Index + " has no name.";
            }

            bool inline = !string.IsNullOrWhiteSpace(d.Provider) || !string.IsNullOrWhiteSpace(d.Uri);
            bool reference = !string.IsNullOrWhiteSpace(d.MountRef);
            if (inline == reference)
            {
                return "Disc " + d.Index + " needs either a storage kind and address, or a mounted volume - one of the two.";
            }

            if (inline && (string.IsNullOrWhiteSpace(d.Provider) || string.IsNullOrWhiteSpace(d.Uri)))
            {
                return "Disc " + d.Index + " needs both a storage kind and an address.";
            }

            // EconetVfsDiscs.AddEconetVfsDiscs refuses anything else at start (ftp and sftp are not wired yet).
            if (inline && d.Provider != "native" && d.Provider != "tnfs")
            {
                return "Disc " + d.Index + ": the storage kind must be native or tnfs.";
            }

            for (int j = 0; j < i; j++)
            {
                if (settings.Discs[j].Index == d.Index)
                {
                    return "Disc number " + d.Index + " is used twice.";
                }
            }
        }

        return null;
    }

    private ServerSettingsDto LoadServerSettings()
    {
        return ServerSettingsFile.Load(_configPath);
    }

    private void SaveServerSettings(ServerSettingsDto settings)
    {
        ServerSettingsFile.Save(_configPath, settings);
    }

    private static string GetConfigPath()
    {
        string basePath;

        if (OperatingSystem.IsWindows())
        {
            string documentsPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            basePath = Path.Combine(documentsPath, "RetroFS", "config");
        }
        else
        {
            string homeDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string? xdgDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");

            if (string.IsNullOrEmpty(xdgDataHome))
            {
                xdgDataHome = Path.Combine(homeDir, ".local", "share");
            }

            basePath = Path.Combine(xdgDataHome, "retrofs", "config");
        }

        return basePath;
    }
}
