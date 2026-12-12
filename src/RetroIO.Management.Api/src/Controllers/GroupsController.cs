//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using RetroIO.Identity;
using RetroIO.Management.Contracts;

namespace RetroIO.Management.Api.Controllers;

/// <summary>
/// Management API controller for groups.
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
public class GroupsController : ControllerBase
{
    private readonly IRetroIDP _idp;
    private readonly ILogger<GroupsController> _logger;

    /// <summary>
    /// Creates the controller.
    /// </summary>
    /// <param name="idp">
    /// The identity provider that holds the groups and users.
    /// </param>
    /// <param name="logger">
    /// The logger for error messages.
    /// </param>
    public GroupsController(IRetroIDP idp, ILogger<GroupsController> logger)
    {
        _idp = idp;
        _logger = logger;
    }

    /// <summary>
    /// List all groups
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<GroupListResponse>>> GetGroups()
    {
        try
        {
            var groups = await _idp.ListGroupsAsync();
            var users = await _idp.ListUsersAsync();

            var groupDtos = new List<GroupDto>();
            for (int i = 0; i < groups.Length; i++)
            {
                var group = groups[i];
                int memberCount = 0;

                for (int j = 0; j < users.Length; j++)
                {
                    if (users[j].Groups.Contains(group.GroupId))
                    {
                        memberCount++;
                    }
                }

                groupDtos.Add(new GroupDto
                {
                    GroupId = group.GroupId.ToString(),
                    GroupName = group.GroupName,
                    MemberCount = memberCount,
                    GrantsXmsgFileServer = group.GrantsXmsgFileServer,
                    GrantsXmsgConsole = group.GrantsXmsgConsole,
                    GrantsXmsgSync = group.GrantsXmsgSync,
                    GrantsX25Call = group.GrantsX25Call,
                    GrantsEthernetHub = group.GrantsEthernetHub,
                    CreatedAt = group.CreatedAt
                });
            }

            var response = new GroupListResponse
            {
                Groups = groupDtos,
                Total = groupDtos.Count
            };

            return Ok(ApiResponse<GroupListResponse>.Ok(response));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error listing groups");
            return StatusCode(500, ApiResponse<GroupListResponse>.Fail("Internal server error"));
        }
    }

    /// <summary>
    /// Create a new group
    /// </summary>
    [HttpPost]
    public async Task<ActionResult<ApiResponse<GroupDto>>> CreateGroup([FromBody] CreateGroupRequest request)
    {
        try
        {
            var newGroup = new RetroGroup
            {
                GroupId = Guid.NewGuid(),
                GroupName = request.GroupName,
                CreatedAt = DateTime.UtcNow
            };

            await _idp.CreateGroupAsync(newGroup);
            await _idp.SaveAsync();

            var groupDto = new GroupDto
            {
                GroupId = newGroup.GroupId.ToString(),
                GroupName = newGroup.GroupName,
                MemberCount = 0,
                CreatedAt = newGroup.CreatedAt
            };

            return Ok(ApiResponse<GroupDto>.Ok(groupDto, "Group created successfully"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating group");
            return StatusCode(500, ApiResponse<GroupDto>.Fail("Failed to create group"));
        }
    }

    /// <summary>
    /// Sets which rights a group grants its members; a group only grants, never refuses (Ronny, 2026-12-08).
    /// </summary>
    /// <param name="groupId">
    /// The group.
    /// </param>
    /// <param name="request">
    /// The four grants.
    /// </param>
    /// <returns>
    /// The group as saved.
    /// </returns>
    [HttpPut("{groupId}/rights")]
    public async Task<ActionResult<ApiResponse<GroupDto>>> SetGroupRights(string groupId, [FromBody] GroupRightsRequest request)
    {
        if (!Guid.TryParse(groupId, out Guid id))
            return BadRequest(ApiResponse<GroupDto>.Fail("Invalid group ID format", "INVALID_FORMAT"));
        if (request == null)
            return BadRequest(ApiResponse<GroupDto>.Fail("No rights were sent.", "INVALID_FORMAT"));

        RetroGroup? group = await _idp.GetGroupAsync(id);
        if (group == null)
            return NotFound(ApiResponse<GroupDto>.Fail("Group not found", "GROUP_NOT_FOUND"));

        group.GrantsXmsgFileServer = request.GrantsXmsgFileServer;
        group.GrantsXmsgConsole = request.GrantsXmsgConsole;
        group.GrantsXmsgSync = request.GrantsXmsgSync;
        group.GrantsX25Call = request.GrantsX25Call;
        group.GrantsEthernetHub = request.GrantsEthernetHub;
        await _idp.UpdateGroupAsync(group);
        await _idp.SaveAsync();
        return Ok(ApiResponse<GroupDto>.Ok(new GroupDto
        {
            GroupId = group.GroupId.ToString(),
            GroupName = group.GroupName,
            MemberCount = group.Members.Count,
            GrantsXmsgFileServer = group.GrantsXmsgFileServer,
            GrantsXmsgConsole = group.GrantsXmsgConsole,
            GrantsXmsgSync = group.GrantsXmsgSync,
            GrantsX25Call = group.GrantsX25Call,
            GrantsEthernetHub = group.GrantsEthernetHub,
            CreatedAt = group.CreatedAt,
        }));
    }

    /// <summary>
    /// Delete a group
    /// </summary>
    [HttpDelete("{groupId}")]
    public async Task<ActionResult<ApiResponse<object>>> DeleteGroup(string groupId)
    {
        try
        {
            var guid = Guid.Parse(groupId);
            var success = await _idp.DeleteGroupAsync(guid);

            if (!success)
            {
                return NotFound(ApiResponse<object>.Fail("Group not found", "GROUP_NOT_FOUND"));
            }

            await _idp.SaveAsync();

            return Ok(ApiResponse<object>.Ok(null, "Group deleted successfully"));
        }
        catch (FormatException)
        {
            return BadRequest(ApiResponse<object>.Fail("Invalid group ID format", "INVALID_FORMAT"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting group {GroupId}", groupId);
            return StatusCode(500, ApiResponse<object>.Fail("Failed to delete group"));
        }
    }
}
