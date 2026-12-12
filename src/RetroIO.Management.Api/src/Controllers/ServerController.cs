//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using RetroIO.Management.Api.Services;
using RetroIO.Management.Contracts;

namespace RetroIO.Management.Api.Controllers;

/// <summary>
/// Management API controller that reports the server status and starts, stops and restarts the server.
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
public class ServerController : ControllerBase
{
    private readonly IServerManager _serverManager;
    private readonly ILogger<ServerController> _logger;
    private readonly ProtocolServerSwitches? _switches;

    /// <summary>
    /// Creates the controller.
    /// </summary>
    /// <param name="serverManager">
    /// The server manager that does the work.
    /// </param>
    /// <param name="logger">
    /// The logger for error messages.
    /// </param>
    /// <param name="switches">
    /// The on/off switches of the protocol servers hosted in this process, or null when there are none.
    /// </param>
    public ServerController(IServerManager serverManager, ILogger<ServerController> logger, ProtocolServerSwitches? switches = null)
    {
        _serverManager = serverManager;
        _logger = logger;
        _switches = switches;
    }

    /// <summary>
    /// Lists the protocol servers hosted in this process, each with its Enabled switch and whether it runs now.
    /// </summary>
    /// <returns>
    /// One entry per protocol server; empty when the management API runs without them.
    /// </returns>
    [HttpGet("protocols")]
    public ActionResult<ApiResponse<List<ProtocolServerStateDto>>> GetProtocols()
    {
        List<ProtocolServerStateDto> list = new List<ProtocolServerStateDto>();
        ProtocolServerSwitch[] all = _switches?.GetAll() ?? Array.Empty<ProtocolServerSwitch>();
        for (int i = 0; i < all.Length; i++)
        {
            list.Add(ToDto(all[i]));
        }

        return Ok(ApiResponse<List<ProtocolServerStateDto>>.Ok(list));
    }

    /// <summary>
    /// Switches one protocol server on or off: Enabled is saved in its config file and the server is started or stopped
    /// at once, while RetroServer keeps running.
    /// </summary>
    /// <param name="name">
    /// The protocol's short name: tnfs, econet, drivewire, xmsghub, xmsgnode or dialup.
    /// </param>
    /// <param name="request">
    /// The new value.
    /// </param>
    /// <returns>
    /// The protocol's state after the change, or 404 when that protocol is not hosted in this process.
    /// </returns>
    [HttpPut("protocols/{name}/enabled")]
    public async Task<ActionResult<ApiResponse<ProtocolServerStateDto>>> SetProtocolEnabled(
        string name, [FromBody] SetProtocolEnabledRequest request)
    {
        if (request == null)
        {
            return BadRequest(ApiResponse<ProtocolServerStateDto>.Fail("No value was sent."));
        }

        ProtocolServerSwitch? found = _switches?.Find(name);
        if (found == null)
        {
            return NotFound(ApiResponse<ProtocolServerStateDto>.Fail($"No protocol server called '{name}' is hosted here."));
        }

        try
        {
            await found.SetEnabledAsync(request.Enabled, HttpContext?.RequestAborted ?? CancellationToken.None);
            return Ok(ApiResponse<ProtocolServerStateDto>.Ok(
                ToDto(found), $"{found.Name} {(request.Enabled ? "switched on" : "switched off")}"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error switching {Name} {State}", found.Name, request.Enabled ? "on" : "off");
            return StatusCode(500, ApiResponse<ProtocolServerStateDto>.Fail($"Could not switch {found.Name}: {ex.Message}"));
        }
    }

    /// <summary>
    /// Builds the state of one protocol server.
    /// </summary>
    /// <param name="protocolSwitch">
    /// Its switch.
    /// </param>
    /// <returns>
    /// The state.
    /// </returns>
    private static ProtocolServerStateDto ToDto(ProtocolServerSwitch protocolSwitch)
    {
        return new ProtocolServerStateDto
        {
            Name = protocolSwitch.Name,
            Enabled = protocolSwitch.IsEnabled,
            Running = protocolSwitch.IsRunning,
            FailureReason = protocolSwitch.FailureReason,
        };
    }

    /// <summary>
    /// Get server status
    /// </summary>
    [HttpGet("status")]
    public ActionResult<ApiResponse<ServerStatusResponse>> GetStatus()
    {
        try
        {
            var status = _serverManager.GetStatus();
            return Ok(ApiResponse<ServerStatusResponse>.Ok(status));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting server status");
            return StatusCode(500, ApiResponse<ServerStatusResponse>.Fail("Internal server error"));
        }
    }

    /// <summary>
    /// Start the RetroFS server
    /// </summary>
    [HttpPost("start")]
    public async Task<ActionResult<ApiResponse<ServerActionResponse>>> StartServer()
    {
        try
        {
            var result = await _serverManager.StartAsync();
            return Ok(ApiResponse<ServerActionResponse>.Ok(result));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error starting server");
            return StatusCode(500, ApiResponse<ServerActionResponse>.Fail("Failed to start server"));
        }
    }

    /// <summary>
    /// Stop the RetroFS server
    /// </summary>
    [HttpPost("stop")]
    public async Task<ActionResult<ApiResponse<ServerActionResponse>>> StopServer()
    {
        try
        {
            var result = await _serverManager.StopAsync();
            return Ok(ApiResponse<ServerActionResponse>.Ok(result));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error stopping server");
            return StatusCode(500, ApiResponse<ServerActionResponse>.Fail("Failed to stop server"));
        }
    }

    /// <summary>
    /// Restart the RetroFS server
    /// </summary>
    [HttpPost("restart")]
    public async Task<ActionResult<ApiResponse<ServerActionResponse>>> RestartServer()
    {
        try
        {
            var result = await _serverManager.RestartAsync();
            return Ok(ApiResponse<ServerActionResponse>.Ok(result));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error restarting server");
            return StatusCode(500, ApiResponse<ServerActionResponse>.Fail("Failed to restart server"));
        }
    }
}
