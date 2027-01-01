//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using RetroIO.Identity;
using RetroIO.Management.Contracts;
using RetroIO.Protocols.Econet.FileServer.Users;

namespace RetroIO.Management.Api.Controllers;

/// <summary>
/// Management API controller for users.
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
public class UsersController : ControllerBase
{
    private readonly IRetroIDP _idp;
    private readonly ILogger<UsersController> _logger;

    /// <summary>
    /// Creates the controller.
    /// </summary>
    /// <param name="idp">
    /// The identity provider that holds the users and groups.
    /// </param>
    /// <param name="logger">
    /// The logger for error messages.
    /// </param>
    public UsersController(IRetroIDP idp, ILogger<UsersController> logger)
    {
        _idp = idp;
        _logger = logger;
    }

    /// <summary>
    /// List all users
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<UserListResponse>>> GetUsers()
    {
        try
        {
            var users = await _idp.ListUsersAsync();
            var groups = await _idp.ListGroupsAsync();

            var userDtos = new List<UserDto>();
            for (int i = 0; i < users.Length; i++)
            {
                var user = users[i];
                userDtos.Add(ToDto(user, groups));
            }

            var response = new UserListResponse
            {
                Users = userDtos,
                Total = userDtos.Count
            };

            return Ok(ApiResponse<UserListResponse>.Ok(response));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error listing users");
            return StatusCode(500, ApiResponse<UserListResponse>.Fail("Internal server error"));
        }
    }

    /// <summary>
    /// Create a new user
    /// </summary>
    [HttpPost]
    public async Task<ActionResult<ApiResponse<UserDto>>> CreateUser([FromBody] CreateUserRequest request)
    {
        try
        {
            RetroGroup[] allGroups = await _idp.ListGroupsAsync();
            string? groupProblem = ParseGroupIds(request.GroupIds, allGroups, out List<Guid> groupIds);
            if (groupProblem != null)
            {
                return BadRequest(ApiResponse<UserDto>.Fail(groupProblem, "UNKNOWN_GROUP"));
            }

            if (!string.IsNullOrEmpty(request.DialUpAddress) && !IsDottedIpv4(request.DialUpAddress))
            {
                return BadRequest(ApiResponse<UserDto>.Fail("DialUpAddress must be an IPv4 address such as 10.42.0.20, or empty to use the pool.", "INVALID_FORMAT"));
            }

            string? rangeProblem = AddressRanges.Check(request.TnfsAllowedAddresses);
            if (rangeProblem != null)
            {
                return BadRequest(ApiResponse<UserDto>.Fail("TnfsAllowedAddresses: " + rangeProblem, "INVALID_FORMAT"));
            }

            var userId = Guid.NewGuid();
            var newUser = new RetroUser
            {
                UserId = userId,
                Username = request.Username,
                DisplayName = request.DisplayName ?? request.Username,
                Email = request.Email,
                Groups = new List<Guid>(),
                IsActive = true,
                IsAdmin = false,
                // The create form's boxes (RetroAdmin) were never sent until 2026-11-10; when a
                // caller still sends nothing, the old defaults stand.
                AllowTnfs = request.AllowTnfs ?? true,
                AllowEconet = request.AllowEconet ?? false,
                AllowDialUp = request.AllowDialUp ?? false,
                DialUpAddress = string.IsNullOrEmpty(request.DialUpAddress) ? null : request.DialUpAddress,
                TnfsAllowedAddresses = request.TnfsAllowedAddresses != null ? new List<string>(request.TnfsAllowedAddresses) : new List<string>(),
                CreatedAt = DateTime.UtcNow
            };
            // The new rights are off until granted: a word left out means groups.
            string? rightProblem = RightWords.Apply(newUser, request.XmsgFileServer, request.XmsgConsole, request.XmsgSync, request.X25Call, request.EthernetHub);
            if (rightProblem != null)
                return BadRequest(ApiResponse<UserDto>.Fail(rightProblem, "INVALID_FORMAT"));
            SetEconetFields(newUser, request.EconetFreeSpace ?? EconetUserDirectory.DefaultFreeSpace, request.EconetLowPrivilege ?? false);
            if (request.EconetLocked == true)
                newUser.Metadata[EconetMetadataKeys.Locked] = "true";
            SetEconetPlaces(newUser, request.EconetHome, request.EconetLibrary, request.EconetHomeDisc, request.EconetDiscs);

            await _idp.CreateUserAsync(newUser);
            await _idp.SetPasswordAsync(userId, request.Password);
            if (!string.IsNullOrEmpty(request.TnfsPassword))
            {
                // Kept apart from the main password: TNFS sends it as plain text.
                await _idp.SetTnfsPasswordAsync(userId, request.TnfsPassword);
            }

            // Through the identity store, so the group's own member list is kept in step with the user's.
            for (int i = 0; i < groupIds.Count; i++)
            {
                await _idp.AddUserToGroupAsync(userId, groupIds[i]);
            }

            await _idp.SaveAsync();
            newUser = await _idp.GetUserAsync(userId) ?? newUser;

            UserDto userDto = ToDto(newUser, allGroups);

            return Ok(ApiResponse<UserDto>.Ok(userDto, "User created successfully"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating user");
            return StatusCode(500, ApiResponse<UserDto>.Fail("Failed to create user"));
        }
    }

    /// <summary>
    /// Delete a user
    /// </summary>
    [HttpDelete("{userId}")]
    public async Task<ActionResult<ApiResponse<object>>> DeleteUser(string userId)
    {
        try
        {
            var guid = Guid.Parse(userId);
            var success = await _idp.DeleteUserAsync(guid);

            if (!success)
            {
                return NotFound(ApiResponse<object>.Fail("User not found", "USER_NOT_FOUND"));
            }

            await _idp.SaveAsync();

            return Ok(ApiResponse<object>.Ok(null, "User deleted successfully"));
        }
        catch (FormatException)
        {
            return BadRequest(ApiResponse<object>.Fail("Invalid user ID format", "INVALID_FORMAT"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting user {UserId}", userId);
            return StatusCode(500, ApiResponse<object>.Fail("Failed to delete user"));
        }
    }

    /// <summary>
    /// Update user settings
    /// </summary>
    [HttpPut("{userId}")]
    public async Task<ActionResult<ApiResponse<UserDto>>> UpdateUser(string userId, [FromBody] UpdateUserRequest request)
    {
        try
        {
            var guid = Guid.Parse(userId);
            var user = await _idp.GetUserAsync(guid);
            if (user == null)
                return NotFound(ApiResponse<UserDto>.Fail("User not found", "USER_NOT_FOUND"));

            if (request.DisplayName != null)
                user.DisplayName = request.DisplayName;
            if (request.Email != null)
                user.Email = request.Email;
            if (request.IsActive.HasValue)
                user.IsActive = request.IsActive.Value;
            if (request.AllowTnfs.HasValue)
                user.AllowTnfs = request.AllowTnfs.Value;
            if (request.AllowEconet.HasValue)
                user.AllowEconet = request.AllowEconet.Value;
            if (request.AllowDialUp.HasValue)
                user.AllowDialUp = request.AllowDialUp.Value;
            string? rightProblem = RightWords.Apply(user, request.XmsgFileServer, request.XmsgConsole, request.XmsgSync, request.X25Call, request.EthernetHub);
            if (rightProblem != null)
                return BadRequest(ApiResponse<UserDto>.Fail(rightProblem, "INVALID_FORMAT"));
            if (request.EconetFreeSpace.HasValue || request.EconetLowPrivilege.HasValue)
                SetEconetFields(user, request.EconetFreeSpace ?? ReadEconetFreeSpace(user), request.EconetLowPrivilege ?? ReadEconetLowPrivilege(user));
            if (request.EconetLocked.HasValue)
                user.Metadata[EconetMetadataKeys.Locked] = request.EconetLocked.Value ? "true" : "false";
            SetEconetPlaces(user, request.EconetHome, request.EconetLibrary, request.EconetHomeDisc, request.EconetDiscs);
            if (request.DialUpAddress != null)
            {
                if (request.DialUpAddress.Length > 0 && !IsDottedIpv4(request.DialUpAddress))
                    return BadRequest(ApiResponse<UserDto>.Fail("DialUpAddress must be an IPv4 address such as 10.42.0.20, or empty to use the pool.", "INVALID_FORMAT"));
                user.DialUpAddress = request.DialUpAddress.Length == 0 ? null : request.DialUpAddress;
            }

            if (request.TnfsAllowedAddresses != null)
            {
                string? rangeProblem = AddressRanges.Check(request.TnfsAllowedAddresses);
                if (rangeProblem != null)
                    return BadRequest(ApiResponse<UserDto>.Fail("TnfsAllowedAddresses: " + rangeProblem, "INVALID_FORMAT"));
                user.TnfsAllowedAddresses = new List<string>(request.TnfsAllowedAddresses);
            }

            if (request.ClearTnfsPassword == true && request.NewTnfsPassword != null)
                return BadRequest(ApiResponse<UserDto>.Fail("Send either a new TNFS password or ClearTnfsPassword, not both.", "INVALID_FORMAT"));
            if (request.NewTnfsPassword != null && string.IsNullOrWhiteSpace(request.NewTnfsPassword))
                return BadRequest(ApiResponse<UserDto>.Fail("A TNFS password cannot be empty; use ClearTnfsPassword to remove it.", "INVALID_FORMAT"));

            RetroGroup[] allGroups = await _idp.ListGroupsAsync();
            List<Guid> wanted = new List<Guid>();
            if (request.GroupIds != null)
            {
                string? groupProblem = ParseGroupIds(request.GroupIds, allGroups, out wanted);
                if (groupProblem != null)
                {
                    return BadRequest(ApiResponse<UserDto>.Fail(groupProblem, "UNKNOWN_GROUP"));
                }
            }

            await _idp.UpdateUserAsync(user);

            // The TNFS password is hashed by the store, like the main password, after the other fields.
            if (request.NewTnfsPassword != null)
                await _idp.SetTnfsPasswordAsync(guid, request.NewTnfsPassword);
            else if (request.ClearTnfsPassword == true)
                await _idp.SetTnfsPasswordAsync(guid, null);

            if (request.GroupIds != null)
            {
                // Out of every group not wanted, then into every wanted one (adding twice is harmless).
                Guid[] current = user.Groups.ToArray();
                for (int i = 0; i < current.Length; i++)
                {
                    if (!wanted.Contains(current[i]))
                    {
                        await _idp.RemoveUserFromGroupAsync(guid, current[i]);
                    }
                }

                for (int i = 0; i < wanted.Count; i++)
                {
                    await _idp.AddUserToGroupAsync(guid, wanted[i]);
                }
            }

            await _idp.SaveAsync();
            user = await _idp.GetUserAsync(guid) ?? user;

            UserDto userDto = ToDto(user, allGroups);

            return Ok(ApiResponse<UserDto>.Ok(userDto, "User updated successfully"));
        }
        catch (FormatException)
        {
            return BadRequest(ApiResponse<UserDto>.Fail("Invalid user ID format", "INVALID_FORMAT"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating user {UserId}", userId);
            return StatusCode(500, ApiResponse<UserDto>.Fail("Failed to update user"));
        }
    }

    /// <summary>
    /// Change user password
    /// </summary>
    [HttpPut("{userId}/password")]
    public async Task<ActionResult<ApiResponse<object>>> ChangePassword(string userId, [FromBody] ChangePasswordRequest request)
    {
        try
        {
            var guid = Guid.Parse(userId);
            var success = await _idp.SetPasswordAsync(guid, request.NewPassword);

            if (!success)
            {
                return NotFound(ApiResponse<object>.Fail("User not found", "USER_NOT_FOUND"));
            }

            await _idp.SaveAsync();

            return Ok(ApiResponse<object>.Ok(null, "Password changed successfully"));
        }
        catch (FormatException)
        {
            return BadRequest(ApiResponse<object>.Fail("Invalid user ID format", "INVALID_FORMAT"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error changing password for user {UserId}", userId);
            return StatusCode(500, ApiResponse<object>.Fail("Failed to change password"));
        }
    }

    /// <summary>
    /// Lists a user's friends, each a user or a group, with the letters it may use in the user's files.
    /// </summary>
    /// <param name="userId">
    /// The user whose friend list is read.
    /// </param>
    /// <returns>
    /// The friends; 404 for an unknown user; 400 for an id that is not one.
    /// </returns>
    [HttpGet("{userId}/friends")]
    public async Task<ActionResult<ApiResponse<List<FriendDto>>>> GetFriends(string userId)
    {
        if (!Guid.TryParse(userId, out Guid ownerId))
        {
            return BadRequest(ApiResponse<List<FriendDto>>.Fail("Invalid user ID format", "INVALID_FORMAT"));
        }

        if (await _idp.GetUserAsync(ownerId) == null)
        {
            return NotFound(ApiResponse<List<FriendDto>>.Fail("User not found", "USER_NOT_FOUND"));
        }

        RetroFriend[] friends = await _idp.GetFriendsAsync(ownerId) ?? Array.Empty<RetroFriend>();
        List<FriendDto> list = new List<FriendDto>(friends.Length);
        for (int i = 0; i < friends.Length; i++)
        {
            RetroIO.Storage.Core.FileRightBits mask = (RetroIO.Storage.Core.FileRightBits)(friends[i].Mask & 0x1F);
            if (friends[i].IsGroup)
            {
                RetroGroup? group = await _idp.GetGroupAsync(friends[i].GroupId);
                list.Add(GroupFriendDto(friends[i].GroupId, group?.GroupName ?? string.Empty, mask));
            }
            else
            {
                RetroUser? friend = await _idp.GetUserAsync(friends[i].UserId);
                list.Add(UserFriendDto(friends[i].UserId, friend?.Username ?? string.Empty, mask));
            }
        }

        return Ok(ApiResponse<List<FriendDto>>.Ok(list));
    }

    /// <summary>
    /// Adds a friend to a user's friend list, or changes the letters of one already there. The friend is
    /// a user, or a group whose members all become friends. A user has at most eight friends, and a group
    /// takes one of the eight places.
    /// </summary>
    /// <param name="userId">
    /// The user whose friend list is changed.
    /// </param>
    /// <param name="friendId">
    /// The user id or the group id to make a friend.
    /// </param>
    /// <param name="request">
    /// The friend's letters; empty gives RWA.
    /// </param>
    /// <returns>
    /// The friend as stored; 400 for bad letters, a ninth friend, the user itself or an id that is
    /// neither a user nor a group; 404 for an unknown user.
    /// </returns>
    [HttpPut("{userId}/friends/{friendId}")]
    public async Task<ActionResult<ApiResponse<FriendDto>>> SetFriend(string userId, string friendId, [FromBody] SetFriendRequest? request)
    {
        if (!Guid.TryParse(userId, out Guid ownerId) || !Guid.TryParse(friendId, out Guid friendGuid))
        {
            return BadRequest(ApiResponse<FriendDto>.Fail("Invalid user ID format", "INVALID_FORMAT"));
        }

        string letters = (request?.Rights ?? string.Empty).Trim();
        string? problem = RightsLetters.Parse(letters, out RetroIO.Storage.Core.FileRightBits mask);
        if (problem != null)
        {
            return BadRequest(ApiResponse<FriendDto>.Fail(problem, "INVALID_FORMAT"));
        }

        if (letters.Length == 0)
        {
            // What SINTRAN's @CREATE-FRIEND gives: read, write and append.
            mask = RetroIO.Storage.Core.FileRightBits.Read | RetroIO.Storage.Core.FileRightBits.Write | RetroIO.Storage.Core.FileRightBits.Append;
        }

        if (await _idp.GetUserAsync(ownerId) == null)
        {
            return NotFound(ApiResponse<FriendDto>.Fail("User not found", "USER_NOT_FOUND"));
        }

        if (ownerId == friendGuid)
        {
            return BadRequest(ApiResponse<FriendDto>.Fail("A user cannot be its own friend.", "INVALID_FRIEND"));
        }

        // The id is a user's or a group's; a user is looked for first.
        RetroUser? friend = await _idp.GetUserAsync(friendGuid);
        RetroGroup? group = friend == null ? await _idp.GetGroupAsync(friendGuid) : null;
        if (friend == null && group == null)
        {
            return BadRequest(ApiResponse<FriendDto>.Fail("There is no user and no group with id " + friendId + "; a friend must be one or the other.", "INVALID_FRIEND"));
        }

        bool isGroup = group != null;
        RetroFriend[] friends = await _idp.GetFriendsAsync(ownerId) ?? Array.Empty<RetroFriend>();
        bool already = false;
        for (int i = 0; i < friends.Length; i++)
        {
            if (friends[i].IsGroup == isGroup && (isGroup ? friends[i].GroupId : friends[i].UserId) == friendGuid)
            {
                already = true;
                break;
            }
        }

        if (!already && friends.Length >= RetroFriend.MaxFriendsPerUser)
        {
            return BadRequest(ApiResponse<FriendDto>.Fail(
                "This user already has " + RetroFriend.MaxFriendsPerUser.ToString(System.Globalization.CultureInfo.InvariantCulture) + " friends, the most SINTRAN allows; a group counts as one of them. Remove one first.",
                "TOO_MANY_FRIENDS"));
        }

        bool stored = isGroup
            ? await _idp.SetGroupFriendAsync(ownerId, friendGuid, (byte)mask)
            : await _idp.SetFriendAsync(ownerId, friendGuid, (byte)mask);
        if (!stored)
        {
            return BadRequest(ApiResponse<FriendDto>.Fail("The user store refused the friend.", "INVALID_FRIEND"));
        }

        await _idp.SaveAsync();
        FriendDto dto = isGroup
            ? GroupFriendDto(friendGuid, group!.GroupName, mask)
            : UserFriendDto(friendGuid, friend!.Username, mask);
        return Ok(ApiResponse<FriendDto>.Ok(dto, "Friend saved."));
    }

    // A friend line for one user.
    private static FriendDto UserFriendDto(Guid id, string name, RetroIO.Storage.Core.FileRightBits mask)
    {
        return new FriendDto
        {
            Kind = "user",
            UserId = id.ToString(),
            Username = name,
            Rights = RightsLetters.Format(mask),
        };
    }

    // A friend line for one group.
    private static FriendDto GroupFriendDto(Guid id, string name, RetroIO.Storage.Core.FileRightBits mask)
    {
        return new FriendDto
        {
            Kind = "group",
            GroupId = id.ToString(),
            GroupName = name,
            Rights = RightsLetters.Format(mask),
        };
    }

    /// <summary>
    /// Takes a friend off a user's friend list.
    /// </summary>
    /// <param name="userId">
    /// The user whose friend list is changed.
    /// </param>
    /// <param name="friendId">
    /// The friend to remove.
    /// </param>
    /// <returns>
    /// 200 when removed; 404 when the user is unknown or the friend was not on the list.
    /// </returns>
    [HttpDelete("{userId}/friends/{friendId}")]
    public async Task<ActionResult<ApiResponse<object>>> RemoveFriend(string userId, string friendId)
    {
        if (!Guid.TryParse(userId, out Guid ownerId) || !Guid.TryParse(friendId, out Guid friendGuid))
        {
            return BadRequest(ApiResponse<object>.Fail("Invalid user ID format", "INVALID_FORMAT"));
        }

        if (!await _idp.RemoveFriendAsync(ownerId, friendGuid))
        {
            return NotFound(ApiResponse<object>.Fail("That user is not on the friend list, or the user does not exist.", "FRIEND_NOT_FOUND"));
        }

        await _idp.SaveAsync();
        return Ok(ApiResponse<object>.Ok(null, "Friend removed."));
    }

    /// <summary>
    /// Reads a list of group ids and checks each one names a group that exists.
    /// </summary>
    /// <param name="ids">
    /// The ids as sent.
    /// </param>
    /// <param name="groups">
    /// Every group.
    /// </param>
    /// <param name="parsed">
    /// Receives the ids, without repeats.
    /// </param>
    /// <returns>
    /// Null when all are good, else what is wrong.
    /// </returns>
    private static string? ParseGroupIds(List<string>? ids, RetroGroup[] groups, out List<Guid> parsed)
    {
        parsed = new List<Guid>();
        if (ids == null)
        {
            return null;
        }

        for (int i = 0; i < ids.Count; i++)
        {
            if (!Guid.TryParse(ids[i], out Guid id))
            {
                return "\"" + ids[i] + "\" is not a group id.";
            }

            bool found = false;
            for (int k = 0; k < groups.Length; k++)
            {
                if (groups[k].GroupId == id)
                {
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                return "There is no group with id " + ids[i] + ".";
            }

            if (!parsed.Contains(id))
            {
                parsed.Add(id);
            }
        }

        return null;
    }

    /// <summary>
    /// Builds the user as the API shows it, with group names and ids.
    /// </summary>
    /// <param name="user">
    /// The user.
    /// </param>
    /// <param name="groups">
    /// Every group, to look the names up in.
    /// </param>
    /// <returns>
    /// The DTO.
    /// </returns>
    /// <remarks>
    /// One builder for list, create and update. Before 2026-11-10 create and update each built their own and sent
    /// an empty group list back.
    /// </remarks>
    private static UserDto ToDto(RetroUser user, RetroGroup[] groups)
    {
        List<string> names = new List<string>();
        List<string> ids = new List<string>();
        for (int j = 0; j < user.Groups.Count; j++)
        {
            Guid groupId = user.Groups[j];
            for (int k = 0; k < groups.Length; k++)
            {
                if (groups[k].GroupId == groupId)
                {
                    names.Add(groups[k].GroupName);
                    ids.Add(groupId.ToString());
                    break;
                }
            }
        }

        EconetUserProfile econet = EconetUserProfile.FromRetroUser(user);
        return new UserDto
        {
            UserId = user.UserId.ToString(),
            Username = user.Username,
            DisplayName = user.DisplayName,
            Email = user.Email,
            IsActive = user.IsActive,
            IsAdmin = user.IsAdmin,
            AllowTnfs = user.EffectiveAllowTnfs,
            TnfsPasswordSet = !string.IsNullOrEmpty(user.TnfsPasswordHash),
            TnfsAllowedAddresses = new List<string>(user.TnfsAllowedAddresses),
            AllowEconet = user.EffectiveAllowEconet,
            AllowDialUp = user.EffectiveAllowDialUp,
            XmsgFileServer = RightWords.Word(user.AllowXmsgFileServer),
            XmsgConsole = RightWords.Word(user.AllowXmsgConsole),
            XmsgSync = RightWords.Word(user.AllowXmsgSync),
            X25Call = RightWords.Word(user.AllowX25Call),
            EthernetHub = RightWords.Word(user.AllowEthernetHub),
            DialUpAddress = user.DialUpAddress,
            Groups = names,
            GroupIds = ids,
            CreatedAt = user.CreatedAt,
            LastLoginAt = user.LastLoginAt,
            LastLoginTnfsAt = user.LastLoginTnfsAt,
            LastLoginEconetAt = user.LastLoginEconetAt,
            LastLoginDialUpAt = user.LastLoginDialUpAt,
            LastFailedLoginAt = user.LastFailedLoginAt,
            CanUseSecuredCosmosPacks = user.SintranPasswordWord.HasValue,
            EconetFreeSpace = ReadEconetFreeSpace(user),
            EconetLowPrivilege = ReadEconetLowPrivilege(user),
            EconetLocked = user.Metadata.TryGetValue(EconetMetadataKeys.Locked, out string? locked)
                && string.Equals(locked, "true", StringComparison.OrdinalIgnoreCase),
            EconetHome = econet.Home,
            EconetLibrary = econet.Lib,
            EconetHomeDisc = econet.HomeDisc,
            EconetDiscs = econet.DiscMask,
        };
    }

    // The Econet home folder, library, home disc and discs are kept in the user's metadata under the
    // keys the file server reads at login (EconetMetadataKeys), the same values *SETHOME, *SETLIB and
    // *DISCMASK change, in the same form: Acorn paths as text, numbers in decimal. Null leaves a
    // value as it is; an empty folder removes the stored one, so the login default applies.
    private static void SetEconetPlaces(RetroUser user, string? home, string? library, byte? homeDisc, ushort? discs)
    {
        SetOrClear(user, EconetMetadataKeys.Home, home);
        SetOrClear(user, EconetMetadataKeys.Lib, library);
        if (homeDisc.HasValue)
            user.Metadata[EconetMetadataKeys.HomeDisc] = homeDisc.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (discs.HasValue)
            user.Metadata[EconetMetadataKeys.DiscMask] = discs.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void SetOrClear(RetroUser user, string key, string? value)
    {
        if (value == null)
            return;

        string trimmed = value.Trim();
        if (trimmed.Length == 0)
            user.Metadata.Remove(key);
        else
            user.Metadata[key] = trimmed;
    }

    // The Econet file server keeps a user's free space and low privilege in the user's metadata,
    // under the same keys it reads (EconetMetadataKeys), so a change here is seen at the next login.
    private static void SetEconetFields(RetroUser user, uint freeSpace, bool lowPrivilege)
    {
        user.Metadata[EconetMetadataKeys.FreeSpace] = freeSpace.ToString(System.Globalization.CultureInfo.InvariantCulture);
        user.Metadata[EconetMetadataKeys.LowPrivilege] = lowPrivilege ? "true" : "false";
    }

    private static uint ReadEconetFreeSpace(RetroUser user)
    {
        if (user.Metadata.TryGetValue(EconetMetadataKeys.FreeSpace, out string? text)
            && uint.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out uint value))
        {
            return value;
        }

        return EconetUserDirectory.DefaultFreeSpace;
    }

    private static bool ReadEconetLowPrivilege(RetroUser user) =>
        user.Metadata.TryGetValue(EconetMetadataKeys.LowPrivilege, out string? text)
        && string.Equals(text, "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Tells whether a text is an IPv4 address in dotted form: four parts of 0 to 255, digits only.
    /// </summary>
    /// <param name="text">
    /// The text.
    /// </param>
    /// <returns>
    /// True for a form such as <c>10.42.0.20</c>.
    /// </returns>
    /// <remarks>
    /// Written out rather than <c>IPAddress.TryParse</c>, which also takes shortened forms such as
    /// <c>10.20</c> and would store something the dial-up service then reads differently.
    /// </remarks>
    internal static bool IsDottedIpv4(string text)
    {
        int parts = 0;
        int value = 0;
        int digits = 0;
        for (int i = 0; i <= text.Length; i++)
        {
            if (i == text.Length || text[i] == '.')
            {
                if (digits == 0 || value > 255)
                    return false;
                parts++;
                value = 0;
                digits = 0;
                continue;
            }

            char c = text[i];
            if (c < '0' || c > '9' || digits == 3)
                return false;
            value = (value * 10) + (c - '0');
            digits++;
        }

        return parts == 4;
    }
}
