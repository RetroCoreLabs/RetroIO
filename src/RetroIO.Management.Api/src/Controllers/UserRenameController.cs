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
using RetroIO.Server.Core.FileSystem;
using RetroIO.Server.Hosting;
using RetroIO.Storage.Core;

namespace RetroIO.Management.Api.Controllers;

/// <summary>
/// Gives a user a new name: in the user store, as the owner of every file and folder on every storage, and
/// as the name of the user's own folder <c>users/NAME</c>. Admin only, like every controller here.
/// Asked for by Ronny on 2026-12-01.
/// </summary>
/// <remarks>
/// <para>
/// Why it is needed: the owner of a file is stored as the user's name, not as a number, so a user whose
/// name changes in the store alone would lose every file they own, and their folders would stay under the
/// old name.
/// </para>
/// <para>
/// What it does, in order:
/// </para>
/// <list type="number">
/// <item>
/// <description>Refuses the new name when any user already has it, in any case (the user's own name included), or when it is empty.</description>
/// </item>
/// <item>
/// <description>Renames the user in the user store, changes each element of the saved Econet home and library paths that is the old name to the new name, and saves the store.</description>
/// </item>
/// <item>
/// <description>On every storage GET api/v1/storage-folders lists (the shared storage, each volume, each Econet disc, each COSMOS pack): moves <c>users/OLD</c> to <c>users/NEW</c> under each served root, unless <c>users/NEW</c> is already there. In a COSMOS folder pack the top folder <c>OLD</c> moves to <c>NEW</c> as well; a disk-image pack keeps its layout.</description>
/// </item>
/// <item>
/// <description>On the same storages: gives every file and folder whose owner is the old name the new name. Each file is one write, so each file is either changed or left as it was.</description>
/// </item>
/// </list>
/// <para>
/// Nothing stops at a problem after the store is changed: the answer lists every file, folder or storage
/// that could not be changed, with the reason, so an administrator can fix it by hand.
/// </para>
/// </remarks>
[ApiController]
[Route("api/v1/users")]
public class UserRenameController : ControllerBase
{
    // Two renames at once could both take the same new name, or walk the same files.
    private static readonly SemaphoreSlim RenameLock = new SemaphoreSlim(1, 1);

    private readonly IRetroIDP _idp;
    private readonly StorageFoldersController _storages;
    private readonly RightsController _rights;
    private readonly CosmosPackHost? _packs;

    /// <summary>
    /// Creates the controller.
    /// </summary>
    /// <param name="idp">
    /// The user store.
    /// </param>
    /// <param name="environment">
    /// The host, whose content folder holds appsettings.json.
    /// </param>
    /// <param name="sharedSettings">
    /// The folder settings of the shared storage.
    /// </param>
    /// <param name="shared">
    /// The shared storage, as the servers use it.
    /// </param>
    /// <param name="registry">
    /// The folder settings the running servers hold for the volumes and the Econet discs.
    /// </param>
    /// <param name="served">
    /// The storages the running servers have open; a storage found here is changed as the server uses it.
    /// </param>
    /// <param name="packs">
    /// The COSMOS file server's packs.
    /// Asked for the packs as they are now each time a request makes the controller, so a file server switched on or off
    /// while RetroServer runs is seen at once.
    /// </param>
    /// <param name="folder">
    /// Tests pass a temp folder for appsettings.json here; it wins over <paramref name="environment"/>.
    /// </param>
    /// <param name="dataPath">
    /// RetroServer's data folder, where tnfs-config.json, econet-config.json and mounts.json are. Null means
    /// the real one; tests pass a temp folder.
    /// </param>
    public UserRenameController(
        IRetroIDP idp,
        IHostEnvironment? environment = null,
        StorageFolderSettings? sharedSettings = null,
        IFileSystemBackend? shared = null,
        StorageFolderRegistry? registry = null,
        ServedStorages? served = null,
        CosmosPackHostSlot? packs = null,
        string? folder = null,
        string? dataPath = null)
    {
        _idp = idp;
        _packs = packs?.Current;
        _storages = new StorageFoldersController(environment, sharedSettings, shared, folder, dataPath, registry, packs);
        _rights = new RightsController(shared, sharedSettings, idp, dataPath, registry, served, packs);
    }

    /// <summary>
    /// Gives a user a new name everywhere: in the user store, as the owner of their files on every storage,
    /// and as the name of their folder <c>users/NAME</c>.
    /// </summary>
    /// <param name="userId">
    /// The user's id.
    /// </param>
    /// <param name="request">
    /// The new name.
    /// </param>
    /// <returns>
    /// What was changed and everything that could not be; 400 for an empty name or a bad id, 404 for an
    /// unknown user, 409 when the name is taken.
    /// </returns>
    [HttpPost("{userId}/rename")]
    public async Task<ActionResult<ApiResponse<RenameUserResultDto>>> Rename(string userId, [FromBody] RenameUserRequest? request)
    {
        if (!Guid.TryParse(userId, out Guid id))
        {
            return BadRequest(ApiResponse<RenameUserResultDto>.Fail("Invalid user ID format", "INVALID_FORMAT"));
        }

        string newName = (request?.NewName ?? string.Empty).Trim();
        if (newName.Length == 0 || newName.IndexOf('/') >= 0 || newName.IndexOf('\\') >= 0)
        {
            return BadRequest(ApiResponse<RenameUserResultDto>.Fail("The new name is empty or holds a / or \\.", "INVALID_NAME"));
        }

        await RenameLock.WaitAsync();
        try
        {
            RetroUser? user = await _idp.GetUserAsync(id);
            if (user == null)
            {
                return NotFound(ApiResponse<RenameUserResultDto>.Fail("User not found", "USER_NOT_FOUND"));
            }

            if (await _idp.GetUserByUsernameAsync(newName) != null)
            {
                return Conflict(ApiResponse<RenameUserResultDto>.Fail("A user called '" + newName + "' already exists.", "USER_EXISTS"));
            }

            string oldName = user.Username;
            user.Username = newName;
            if (string.Equals(user.DisplayName, oldName, StringComparison.Ordinal))
            {
                // A display name that was just the user name follows it.
                user.DisplayName = newName;
            }

            // A saved Econet home or library path names the user's folder: the path element that is the old
            // name becomes the new one (Ronny, 2026-12-01).
            RenameInPath(user, EconetMetadataKeys.Home, oldName, newName);
            RenameInPath(user, EconetMetadataKeys.Lib, oldName, newName);

            await _idp.UpdateUserAsync(user);
            await _idp.SaveAsync();

            RenameUserResultDto result = new RenameUserResultDto { OldName = oldName, NewName = newName };
            ActionResult<ApiResponse<List<StorageFolderStorageDto>>> listed = _storages.GetStorages();
            List<StorageFolderStorageDto>? storages = ((listed.Result as ObjectResult)?.Value as ApiResponse<List<StorageFolderStorageDto>>)?.Data;
            if (storages == null)
            {
                result.NotChanged.Add(new RenameUserProblemDto { Reason = "The list of storages could not be read, so no file was changed." });
            }
            else
            {
                // The COSMOS folder packs: their users are the folders at the top, so the top folder moves too.
                // Disc-image packs keep their own layout.
                List<string> folderPacks = new List<string>();
                if (_packs != null)
                {
                    List<CosmosPackInfo> packs = _packs.List();
                    for (int i = 0; i < packs.Count; i++)
                    {
                        if (string.Equals(packs[i].Kind, "folder", StringComparison.OrdinalIgnoreCase))
                        {
                            folderPacks.Add(CosmosPackHost.StorageIdPrefix + packs[i].Name);
                        }
                    }
                }

                for (int i = 0; i < storages.Count; i++)
                {
                    bool isFolderPack = folderPacks.Contains(storages[i].Id);
                    _rights.RenameOwner(storages[i].Id, oldName, newName, isFolderPack, result);
                }
            }

            return Ok(ApiResponse<RenameUserResultDto>.Ok(result, result.NotChanged.Count == 0
                ? "User renamed"
                : "User renamed; " + result.NotChanged.Count + " thing(s) could not be changed, see NotChanged"));
        }
        finally
        {
            RenameLock.Release();
        }
    }

    // Replaces each element of a saved Econet path (split by ".") that is the old name, in any case, by the
    // new name: ":RetroFS.$.users.bob.econet" becomes ":RetroFS.$.users.robert.econet".
    private static void RenameInPath(RetroUser user, string key, string oldName, string newName)
    {
        if (!user.Metadata.TryGetValue(key, out string? path) || string.IsNullOrEmpty(path))
        {
            return;
        }

        string[] parts = path.Split('.');
        bool changed = false;
        for (int i = 0; i < parts.Length; i++)
        {
            if (string.Equals(parts[i], oldName, StringComparison.OrdinalIgnoreCase))
            {
                parts[i] = newName;
                changed = true;
            }
        }

        if (changed)
        {
            user.Metadata[key] = string.Join(".", parts);
        }
    }
}