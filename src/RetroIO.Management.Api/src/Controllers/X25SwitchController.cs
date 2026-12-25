//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using RetroIO.Management.Api.Services;
using RetroIO.Management.Contracts;
using RetroIO.Protocols.X25.Common;
using RetroIO.Protocols.X25.Switch;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Storage.Utilities;

namespace RetroIO.Management.Api.Controllers;

/// <summary>
/// Sets up and watches RetroServer's X.25 switch: its settings (x25switch-config.json), its own configuration file
/// (ports, routes, users), a restart of the switch alone, and what it is doing now.
/// </summary>
/// <remarks>
/// Like every controller here it is for administrators only (the fallback policy in ManagementApiExtensions).
/// <para>
/// The configuration file is edited key by key (<see cref="IniConfig.SetValue"/>), never written out whole, so the
/// comments in it and any key or section the switch does not read stay as they are. Every save is first loaded by the
/// switch's own reader (<see cref="SwitchConfigLoader"/>): a file the switch would refuse is not written, and the
/// reader's message, which names the section and key, is the answer.
/// </para>
/// </remarks>
[ApiController]
[Route("api/v1/[controller]")]
public class X25SwitchController : ControllerBase
{
    /// <summary>
    /// The configuration file the switch is given when it is switched on with none set; taken from the data folder.
    /// </summary>
    public const string DefaultConfigFile = "x25switch.conf";

    // The same limit the switch's own reader uses (SwitchConfigLoader.LoadFile).
    private const int MaxIniSettings = 16384;

    // The starter file: a switch with no ports yet. The keys are the switch's own defaults (SwitchConfigLoader), written
    // out so the person sees where the console listens; ports, routes and users are added on the Settings page.
    private static readonly string[] StarterFileLines =
    {
        "# X.25 switch configuration, made by RetroServer when the switch was first switched on.",
        "# It has no ports yet: add ports, routes and users on the X.25 switch Settings page in RetroAdmin.",
        "[switch]",
        "name = RetroServer",
        "mgmt_port = 9000",
    };

    private readonly string _retroFsPath;
    private readonly IX25SwitchControl? _control;

    /// <summary>
    /// Creates the controller.
    /// </summary>
    /// <param name="retroFsPath">
    /// The data folder holding x25switch-config.json; null (what DI does) means the real one. Tests pass a temp folder.
    /// </param>
    /// <param name="control">
    /// The running switch; null (what DI does) means the one behind the x25switch on/off switch, if any. Tests pass
    /// their own.
    /// </param>
    public X25SwitchController(string? retroFsPath = null, IX25SwitchControl? control = null)
    {
        _retroFsPath = retroFsPath ?? PathHelper.GetRetroFSPath();
        _control = control;
    }

    /// <summary>
    /// Gets the switch settings as stored in x25switch-config.json, with whether the switch runs.
    /// </summary>
    /// <returns>
    /// The settings.
    /// </returns>
    [HttpGet("settings")]
    public ActionResult<ApiResponse<X25SwitchSettingsDto>> GetSettings()
    {
        return Ok(ApiResponse<X25SwitchSettingsDto>.Ok(ToDto(ReadSettings())));
    }

    /// <summary>
    /// Writes the switch settings. Enabled applies at once (the switch is started or stopped); a changed file name or
    /// listen address applies at the next start of the switch (see the restart call).
    /// </summary>
    /// <param name="request">
    /// The settings; Enabled, ConfigFile and BindAddress are written.
    /// </param>
    /// <returns>
    /// The settings as saved, or why they were refused.
    /// </returns>
    [HttpPut("settings")]
    public ActionResult<ApiResponse<X25SwitchSettingsDto>> PutSettings([FromBody] X25SwitchSettingsDto request)
    {
        if (request == null)
        {
            return BadRequest(ApiResponse<X25SwitchSettingsDto>.Fail("No settings were sent."));
        }

        string bind = (request.BindAddress ?? string.Empty).Trim();
        if (bind.Length == 0 || !System.Net.IPAddress.TryParse(bind, out _))
        {
            return BadRequest(ApiResponse<X25SwitchSettingsDto>.Fail("'" + request.BindAddress + "' is not an IP address."));
        }

        // Switched on with no configuration file: the switch gets its own file in the data folder, and a starter switch
        // with no ports when that file is not there yet, so it starts at once like every other module. Before
        // 2026-12-25 this was refused ("set one first"), but RetroAdmin shows the page where the file is set only
        // while the switch is on, so from a fresh install the switch could never be switched on at all (Ronny,
        // 2026-12-25). A file that is set but missing gets the same starter file.
        string file = (request.ConfigFile ?? string.Empty).Trim();
        if (request.Enabled && file.Length == 0)
        {
            file = DefaultConfigFile;
        }

        if (request.Enabled)
        {
            string? notMade = MakeStarterFileIfMissing(Path.GetFullPath(file, _retroFsPath));
            if (notMade != null)
            {
                return BadRequest(ApiResponse<X25SwitchSettingsDto>.Fail(notMade));
            }
        }

        X25SwitchServerConfiguration config = new X25SwitchServerConfiguration
        {
            Enabled = request.Enabled,
            ConfigFile = file,
            BindAddress = bind,
        };

        ProtocolConfigurationLoader.SaveSettingsFile(_retroFsPath, ProtocolConfigurationLoader.X25SwitchConfigurationFileName, config);
        string? notStarted = ProtocolServerSwitches.ApplySaved(HttpContext, ProtocolServerSwitches.X25Switch, config.Enabled);
        if (notStarted != null)
        {
            return BadRequest(ApiResponse<X25SwitchSettingsDto>.Fail(ProtocolServerSwitches.DidNotStart("The X.25 switch", notStarted)));
        }

        return Ok(ApiResponse<X25SwitchSettingsDto>.Ok(ToDto(config)));
    }

    /// <summary>
    /// Gets the description of the switch configuration file: every section and key the switch reads, in plain words.
    /// </summary>
    /// <returns>
    /// The description.
    /// </returns>
    [HttpGet("schema")]
    public ActionResult<ApiResponse<X25ConfigSchemaDto>> GetSchema()
    {
        X25ConfigSchemaDto dto = new X25ConfigSchemaDto();
        IReadOnlyList<SwitchConfigSectionKind> sections = SwitchConfigSchema.Sections;
        for (int i = 0; i < sections.Count; i++)
        {
            SwitchConfigSectionKind s = sections[i];
            X25ConfigSectionKindDto kind = new X25ConfigSectionKindDto
            {
                Kind = s.Kind,
                Title = s.Title,
                Description = s.Description,
                MaxCount = s.MaxCount,
            };
            for (int k = 0; k < s.Keys.Length; k++)
            {
                SwitchConfigKey key = s.Keys[k];
                kind.Keys.Add(new X25ConfigKeyDto
                {
                    Key = key.Key,
                    Title = key.Title,
                    Description = key.Description,
                    Kind = key.Kind.ToString(),
                    DefaultValue = key.DefaultValue,
                    Choices = new List<string>(key.Choices),
                    Secret = key.Secret,
                });
            }

            dto.Sections.Add(kind);
        }

        return Ok(ApiResponse<X25ConfigSchemaDto>.Ok(dto));
    }

    /// <summary>
    /// Gets the sections and values of the switch's configuration file. Passwords are never sent.
    /// </summary>
    /// <returns>
    /// The file's sections, or why it cannot be read.
    /// </returns>
    [HttpGet("config")]
    public ActionResult<ApiResponse<X25SwitchConfigDto>> GetConfig()
    {
        X25SwitchServerConfiguration settings = ReadSettings();
        string path = ResolvePath(settings);
        if (path.Length == 0)
        {
            return BadRequest(ApiResponse<X25SwitchConfigDto>.Fail("No configuration file is set for the switch."));
        }

        List<string> lines;
        try
        {
            lines = ReadLines(path);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return BadRequest(ApiResponse<X25SwitchConfigDto>.Fail("Cannot read " + path + ": " + ex.Message));
        }

        return Ok(ApiResponse<X25SwitchConfigDto>.Ok(ToConfigDto(path, lines)));
    }

    /// <summary>
    /// Writes the switch's configuration file. Only the sections and keys the switch reads are changed; comments and
    /// anything else in the file stay. The file is checked by the switch's own reader first.
    /// </summary>
    /// <param name="request">
    /// Every section the file should hold. A section the switch reads that is left out is removed; within a section a
    /// key left out is removed, and a password sent as null keeps its stored value.
    /// </param>
    /// <returns>
    /// The file as saved, or why it was refused.
    /// </returns>
    [HttpPut("config")]
    public ActionResult<ApiResponse<X25SwitchConfigDto>> PutConfig([FromBody] X25SwitchConfigDto request)
    {
        if (request == null || request.Sections == null)
        {
            return BadRequest(ApiResponse<X25SwitchConfigDto>.Fail("No configuration was sent."));
        }

        X25SwitchServerConfiguration settings = ReadSettings();
        string path = ResolvePath(settings);
        if (path.Length == 0)
        {
            return BadRequest(ApiResponse<X25SwitchConfigDto>.Fail(
                "No configuration file is set for the switch: set one in the switch settings first."));
        }

        List<string> lines;
        try
        {
            lines = ReadLines(path);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return BadRequest(ApiResponse<X25SwitchConfigDto>.Fail("Cannot read " + path + ": " + ex.Message));
        }

        string? refused = ApplyRequest(lines, request.Sections);
        if (refused != null)
        {
            return BadRequest(ApiResponse<X25SwitchConfigDto>.Fail(refused));
        }

        // The switch's own reader decides whether the file is good, so a save never leaves a file the switch refuses.
        try
        {
            SwitchConfigLoader.Load(IniConfig.Parse(lines, MaxIniSettings));
        }
        catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException || ex is FormatException)
        {
            return BadRequest(ApiResponse<X25SwitchConfigDto>.Fail("The switch would refuse this file: " + ex.Message));
        }

        try
        {
            string? folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            System.IO.File.WriteAllLines(path, lines);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return BadRequest(ApiResponse<X25SwitchConfigDto>.Fail("Cannot write " + path + ": " + ex.Message));
        }

        return Ok(ApiResponse<X25SwitchConfigDto>.Ok(ToConfigDto(path, lines)));
    }

    /// <summary>
    /// Stops the running switch and starts it again, so it uses the saved settings and configuration file. RetroServer
    /// and its other protocols keep running. Calls that are up are cleared.
    /// </summary>
    /// <returns>
    /// The settings with whether the switch runs again, or why it could not restart.
    /// </returns>
    [HttpPost("restart")]
    public async Task<ActionResult<ApiResponse<X25SwitchSettingsDto>>> Restart()
    {
        ProtocolServerSwitch? found = FindSwitch();
        if (found == null)
        {
            return BadRequest(ApiResponse<X25SwitchSettingsDto>.Fail("This server does not host the X.25 switch."));
        }

        if (!found.IsRunning)
        {
            return BadRequest(ApiResponse<X25SwitchSettingsDto>.Fail("The switch is not running; switch it on instead."));
        }

        await found.ApplyAsync(false, CancellationToken.None);
        await found.ApplyAsync(true, CancellationToken.None);
        X25SwitchSettingsDto dto = ToDto(ReadSettings());
        if (!found.IsRunning)
        {
            return BadRequest(ApiResponse<X25SwitchSettingsDto>.Fail("The switch did not start again: " + found.FailureReason));
        }

        return Ok(ApiResponse<X25SwitchSettingsDto>.Ok(dto));
    }

    /// <summary>
    /// Gets what the running switch is doing now: its ports and counters, the calls that are up, and its log lines.
    /// </summary>
    /// <param name="logAfter">
    /// Only log lines numbered higher than this; 0 for every line kept.
    /// </param>
    /// <returns>
    /// The live state; Running is false when the switch is not running.
    /// </returns>
    [HttpGet("live")]
    public ActionResult<ApiResponse<X25SwitchLiveDto>> GetLive([FromQuery] long logAfter = 0)
    {
        IX25SwitchControl? control = FindControl();
        X25SwitchLiveDto dto = control == null ? new X25SwitchLiveDto() : control.GetLive(logAfter);
        return Ok(ApiResponse<X25SwitchLiveDto>.Ok(dto));
    }

    /// <summary>
    /// Changes the file's lines to hold exactly the requested sections the switch reads.
    /// </summary>
    /// <param name="lines">
    /// The file's lines; changed in place.
    /// </param>
    /// <param name="requested">
    /// The requested sections.
    /// </param>
    /// <returns>
    /// Null when done, or why the request is refused (nothing should be written then).
    /// </returns>
    private static string? ApplyRequest(List<string> lines, List<X25ConfigSectionDto> requested)
    {
        // Check the whole request before changing anything.
        List<string> names = new List<string>(requested.Count);
        for (int i = 0; i < requested.Count; i++)
        {
            X25ConfigSectionDto section = requested[i];
            if (section == null || string.IsNullOrWhiteSpace(section.Name))
            {
                return "A section has no name.";
            }

            string name = section.Name.Trim();
            SwitchConfigSectionKind? kind = SwitchConfigSchema.FindSection(name, out _);
            if (kind == null)
            {
                return "[" + name + "] is not a section the switch reads.";
            }

            if (names.Contains(name))
            {
                return "[" + name + "] is sent twice.";
            }

            names.Add(name);
            List<X25ConfigValueDto> values = section.Values ?? new List<X25ConfigValueDto>();
            for (int v = 0; v < values.Count; v++)
            {
                X25ConfigValueDto value = values[v];
                if (value == null || kind.Find(value.Key ?? string.Empty) == null)
                {
                    return "[" + name + "] " + (value?.Key ?? "(no key)") + " is not a key the switch reads in this section.";
                }

                if (value.Value != null && (value.Value.IndexOf('\n') >= 0 || value.Value.IndexOf('\r') >= 0))
                {
                    return "[" + name + "] " + value.Key + " holds a line break.";
                }
            }
        }

        // Sections the switch reads that the request leaves out go.
        List<string> existing = SectionNames(lines);
        for (int i = 0; i < existing.Count; i++)
        {
            if (SwitchConfigSchema.FindSection(existing[i], out _) != null && !names.Contains(existing[i]))
            {
                IniConfig.RemoveSection(lines, existing[i]);
            }
        }

        // Each requested section: every key the switch reads is set from the request, or removed when left out.
        for (int i = 0; i < requested.Count; i++)
        {
            string name = names[i];
            SwitchConfigSectionKind kind = SwitchConfigSchema.FindSection(name, out _)!;
            List<X25ConfigValueDto> values = requested[i].Values ?? new List<X25ConfigValueDto>();
            if (!SectionNames(lines).Contains(name))
            {
                lines.Add("[" + name + "]");
            }

            for (int k = 0; k < kind.Keys.Length; k++)
            {
                SwitchConfigKey key = kind.Keys[k];
                X25ConfigValueDto? sent = FindValue(values, key.Key);
                if (sent == null)
                {
                    IniConfig.SetValue(lines, name, key.Key, null);
                }
                else if (sent.Value == null)
                {
                    // A secret sent as null keeps what is stored; any other key sent as null is removed.
                    if (!key.Secret)
                    {
                        IniConfig.SetValue(lines, name, key.Key, null);
                    }
                }
                else
                {
                    IniConfig.SetValue(lines, name, key.Key, sent.Value.Trim());
                }
            }
        }

        return null;
    }

    private static X25ConfigValueDto? FindValue(List<X25ConfigValueDto> values, string key)
    {
        for (int i = 0; i < values.Count; i++)
        {
            if (values[i].Key == key)
            {
                return values[i];
            }
        }

        return null;
    }

    /// <summary>
    /// Lists the section names in a file's lines, in file order.
    /// </summary>
    private static List<string> SectionNames(List<string> lines)
    {
        List<string> names = new List<string>();
        for (int i = 0; i < lines.Count; i++)
        {
            string p = lines[i].Trim();
            if (p.Length < 2 || p[0] != '[')
            {
                continue;
            }

            int end = p.IndexOf(']');
            string name = end >= 0 ? p.Substring(1, end - 1) : p.Substring(1);
            if (!names.Contains(name))
            {
                names.Add(name);
            }
        }

        return names;
    }

    /// <summary>
    /// Writes the starter configuration file when there is no file at the path yet; a file that is there is never
    /// touched.
    /// </summary>
    /// <param name="path">
    /// The full path of the switch's configuration file.
    /// </param>
    /// <returns>
    /// Null when the file is there (already, or now); otherwise why it could not be written.
    /// </returns>
    private static string? MakeStarterFileIfMissing(string path)
    {
        if (System.IO.File.Exists(path))
        {
            return null;
        }

        try
        {
            string? folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            System.IO.File.WriteAllLines(path, StarterFileLines);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return "The switch has no configuration file at " + path + " and one cannot be made there: " + ex.Message;
        }

        return null;
    }

    private static List<string> ReadLines(string path)
    {
        return System.IO.File.Exists(path) ? new List<string>(System.IO.File.ReadAllLines(path)) : new List<string>();
    }

    private X25SwitchConfigDto ToConfigDto(string path, List<string> lines)
    {
        IniConfig ini = IniConfig.Parse(lines, MaxIniSettings);
        X25SwitchConfigDto dto = new X25SwitchConfigDto { FilePath = path, Exists = System.IO.File.Exists(path) };
        List<string> names = SectionNames(lines);
        for (int i = 0; i < names.Count; i++)
        {
            SwitchConfigSectionKind? kind = SwitchConfigSchema.FindSection(names[i], out _);
            if (kind == null)
            {
                continue;
            }

            X25ConfigSectionDto section = new X25ConfigSectionDto { Name = names[i] };
            for (int k = 0; k < kind.Keys.Length; k++)
            {
                SwitchConfigKey key = kind.Keys[k];
                string? value = ini.Get(names[i], key.Key);
                if (value == null)
                {
                    continue;
                }

                section.Values.Add(key.Secret
                    ? new X25ConfigValueDto { Key = key.Key, Value = null, SecretSet = value.Length > 0 }
                    : new X25ConfigValueDto { Key = key.Key, Value = value });
            }

            dto.Sections.Add(section);
        }

        IX25SwitchControl? control = FindControl();
        DateTime? running = control?.RunningFileWriteTimeUtc;
        dto.RestartRequired = running.HasValue && dto.Exists && System.IO.File.GetLastWriteTimeUtc(path) != running.Value;
        return dto;
    }

    private X25SwitchSettingsDto ToDto(X25SwitchServerConfiguration config)
    {
        X25SwitchSettingsDto dto = new X25SwitchSettingsDto
        {
            Enabled = config.Enabled,
            ConfigFile = config.ConfigFile,
            BindAddress = config.BindAddress,
        };

        ProtocolServerSwitch? found = FindSwitch();
        if (found != null)
        {
            dto.Running = found.IsRunning;
            dto.FailureReason = found.FailureReason ?? string.Empty;
        }

        IX25SwitchControl? control = FindControl();
        X25SwitchServerConfiguration? running = control?.RunningSettings;
        if (running != null)
        {
            dto.Running = true;
            string path = ResolvePath(config);
            DateTime? fileTime = control!.RunningFileWriteTimeUtc;
            dto.RestartRequired =
                !string.Equals(running.ConfigFile, config.ConfigFile, StringComparison.Ordinal)
                || !string.Equals(running.BindAddress, config.BindAddress, StringComparison.Ordinal)
                || (path.Length > 0 && System.IO.File.Exists(path) && fileTime.HasValue && System.IO.File.GetLastWriteTimeUtc(path) != fileTime.Value);
        }

        return dto;
    }

    private X25SwitchServerConfiguration ReadSettings()
    {
        return ProtocolConfigurationLoader.ReadSettingsFile(
            _retroFsPath, ProtocolConfigurationLoader.X25SwitchConfigurationFileName, X25SwitchServerConfiguration.GetDefault);
    }

    private string ResolvePath(X25SwitchServerConfiguration settings)
    {
        string file = settings.ConfigFile ?? string.Empty;
        return file.Length == 0 ? string.Empty : Path.GetFullPath(file, _retroFsPath);
    }

    private ProtocolServerSwitch? FindSwitch()
    {
        ProtocolServerSwitches? switches = HttpContext?.RequestServices?.GetService(typeof(ProtocolServerSwitches)) as ProtocolServerSwitches;
        return switches?.Find(ProtocolServerSwitches.X25Switch);
    }

    private IX25SwitchControl? FindControl()
    {
        return _control ?? FindSwitch()?.Server as IX25SwitchControl;
    }
}
