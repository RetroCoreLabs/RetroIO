//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using RetroIO.Management.Api.Services;
using RetroIO.Management.Contracts;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Storage.Utilities;

namespace RetroIO.Management.Api.Controllers;

/// <summary>
/// Reads and writes the settings of RetroServer's dial-up service.
/// </summary>
/// <remarks>
/// The settings can be read and written whether or not the service runs. They apply at the next start.
/// </remarks>
[ApiController]
[Route("api/v1/[controller]")]
public class DialUpController : ControllerBase
{
    private readonly string _retroFsPath;

    /// <summary>
    /// Creates the controller.
    /// </summary>
    /// <param name="retroFsPath">
    /// The data folder holding dialup-config.json; null (what DI does) means the real one. Tests pass a temp folder.
    /// </param>
    public DialUpController(string? retroFsPath = null)
    {
        _retroFsPath = retroFsPath ?? PathHelper.GetRetroFSPath();
    }

    /// <summary>
    /// Gets the dial-up settings as stored in dialup-config.json (what applies at the next start).
    /// </summary>
    /// <returns>
    /// The settings.
    /// </returns>
    [HttpGet("settings")]
    public ActionResult<ApiResponse<DialUpSettingsDto>> GetSettings()
    {
        DialUpServerConfiguration config = ProtocolConfigurationLoader.ReadSettingsFile(
            _retroFsPath, ProtocolConfigurationLoader.DialUpConfigurationFileName, DialUpServerConfiguration.GetDefault);
        return Ok(ApiResponse<DialUpSettingsDto>.Ok(ToDto(config)));
    }

    /// <summary>
    /// Writes the dial-up settings to dialup-config.json. Enabled applies at once (the service is started or stopped);
    /// the others apply after RetroServer restarts.
    /// </summary>
    /// <param name="request">
    /// The settings; every field is written.
    /// </param>
    /// <returns>
    /// The settings as saved, or why they were refused.
    /// </returns>
    [HttpPut("settings")]
    public ActionResult<ApiResponse<DialUpSettingsDto>> PutSettings([FromBody] DialUpSettingsDto request)
    {
        if (request == null)
        {
            return BadRequest(ApiResponse<DialUpSettingsDto>.Fail("No settings were sent."));
        }

        if (request.Port < 1 || request.Port > 65535)
        {
            return BadRequest(ApiResponse<DialUpSettingsDto>.Fail("Port must be 1 to 65535."));
        }

        if (string.IsNullOrWhiteSpace(request.BindAddress) || !System.Net.IPAddress.TryParse(request.BindAddress.Trim(), out _))
        {
            return BadRequest(ApiResponse<DialUpSettingsDto>.Fail("'" + request.BindAddress + "' is not an IP address."));
        }

        if (request.MaxCalls < 1)
        {
            return BadRequest(ApiResponse<DialUpSettingsDto>.Fail("The most calls at once must be at least 1."));
        }

        if (string.IsNullOrWhiteSpace(request.Network) || !UsersController.IsDottedIpv4(request.Network.Trim()))
        {
            return BadRequest(ApiResponse<DialUpSettingsDto>.Fail("The network '" + request.Network + "' is not an IPv4 address such as 10.42.0.0."));
        }

        // The same limit as DialUpServer.Start: callers' addresses begin at 15 in the subnet, so a /28 or /29
        // has none, and the service would not start.
        if (request.PrefixLength < 8 || request.PrefixLength > 27)
        {
            return BadRequest(ApiResponse<DialUpSettingsDto>.Fail("The prefix length must be 8 to 27."));
        }

        DialUpServerConfiguration config = new DialUpServerConfiguration
        {
            Enabled = request.Enabled,
            Port = request.Port,
            BindAddress = request.BindAddress.Trim(),
            MaxCalls = request.MaxCalls,
            Network = request.Network.Trim(),
            PrefixLength = request.PrefixLength,
            Greeting = request.Greeting ?? string.Empty,
        };

        ProtocolConfigurationLoader.SaveSettingsFile(_retroFsPath, ProtocolConfigurationLoader.DialUpConfigurationFileName, config);
        // Enabled is the server's on/off switch: the running server is started or stopped to match, at once.
        string? notStarted = ProtocolServerSwitches.ApplySaved(HttpContext, ProtocolServerSwitches.DialUp, config.Enabled);
        if (notStarted != null)
        {
            return BadRequest(ApiResponse<DialUpSettingsDto>.Fail(ProtocolServerSwitches.DidNotStart("The dial-up server", notStarted)));
        }

        return Ok(ApiResponse<DialUpSettingsDto>.Ok(ToDto(config)));
    }

    private static DialUpSettingsDto ToDto(DialUpServerConfiguration config)
    {
        return new DialUpSettingsDto
        {
            Enabled = config.Enabled,
            Port = config.Port,
            BindAddress = config.BindAddress,
            MaxCalls = config.MaxCalls,
            Network = config.Network,
            PrefixLength = config.PrefixLength,
            Greeting = config.Greeting,
        };
    }
}
