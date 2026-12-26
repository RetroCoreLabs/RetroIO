//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using RetroIO.Management.Contracts;
using RetroIO.Server.Hosting;
using RetroIO.Storage.Core;
using RetroIO.Storage.Utilities;

namespace RetroIO.Management.Api.Controllers;

/// <summary>
/// The mounted volumes list, mounts.json in the data folder, which Econet discs and the COSMOS file server name by id.
/// </summary>
/// <remarks>
/// A save goes through <see cref="MountRegistry"/>, which tells every running server made from a volume at once
/// (2026-12-26). Before that the list was read when RetroServer started, and a change needed a restart.
/// </remarks>
[ApiController]
[Route("api/v1/[controller]")]
public class MountsController : ControllerBase
{
    private readonly MountRegistry _registry;

    /// <summary>
    /// Creates the controller.
    /// </summary>
    /// <param name="registry">
    /// The running server's list of volumes (what DI gives); null makes one over the file in
    /// <paramref name="retroFsPath"/>, with no running servers to tell.
    /// </param>
    /// <param name="retroFsPath">
    /// The data folder holding mounts.json, used when no registry is given; null means the real one. Tests pass a
    /// temp folder.
    /// </param>
    public MountsController(MountRegistry? registry = null, string? retroFsPath = null)
    {
        _registry = registry ?? new MountRegistry(Path.Combine(retroFsPath ?? PathHelper.GetRetroFSPath(), "mounts.json"));
    }

    /// <summary>
    /// Gets every mounted volume. Passwords are never sent back.
    /// </summary>
    /// <returns>
    /// The volumes.
    /// </returns>
    [HttpGet]
    public ActionResult<ApiResponse<List<MountDto>>> GetMounts()
    {
        return Ok(ApiResponse<List<MountDto>>.Ok(ToDtos(Load())));
    }

    /// <summary>
    /// Replaces the whole list. A volume keeps its stored password unless a new one (or an empty one, to remove it)
    /// is given. The change applies at once: a running Econet disc or COSMOS file server made from a changed volume
    /// serves the new storage from its next call.
    /// </summary>
    /// <remarks>
    /// Refused, with nothing changed, when a volume a module's settings name is removed or renamed, or when something
    /// running cannot open a volume's new storage.
    /// </remarks>
    /// <param name="mounts">
    /// Every volume.
    /// </param>
    /// <returns>
    /// The list as saved, or why it was refused.
    /// </returns>
    [HttpPut]
    public ActionResult<ApiResponse<List<MountDto>>> PutMounts([FromBody] List<MountDto> mounts)
    {
        if (mounts == null)
        {
            return BadRequest(ApiResponse<List<MountDto>>.Fail("No list was sent."));
        }

        for (int i = 0; i < mounts.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(mounts[i].VolumeId) || string.IsNullOrWhiteSpace(mounts[i].ProviderType)
                || string.IsNullOrWhiteSpace(mounts[i].SourceUri))
            {
                return BadRequest(ApiResponse<List<MountDto>>.Fail("Every volume needs an id, a storage kind and an address."));
            }

            for (int j = 0; j < i; j++)
            {
                if (string.Equals(mounts[j].VolumeId.Trim(), mounts[i].VolumeId.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return BadRequest(ApiResponse<List<MountDto>>.Fail("The volume id '" + mounts[i].VolumeId + "' is used twice."));
                }
            }
        }

        UnifiedMountConfig stored = Load();
        UnifiedMountConfig config = new UnifiedMountConfig { Version = stored.Version };
        for (int i = 0; i < mounts.Count; i++)
        {
            MountDto m = mounts[i];
            string id = m.VolumeId.Trim();

            // A renamed volume takes its stored password and folder settings from its old id.
            string from = string.IsNullOrWhiteSpace(m.PreviousVolumeId) ? id : m.PreviousVolumeId.Trim();
            string? password = m.NewPassword == null
                ? StoredPassword(stored, from)
                : (m.NewPassword.Length == 0 ? null : m.NewPassword);

            config.Mounts.Add(new UnifiedMountEntry
            {
                VolumeId = id,
                ProviderType = m.ProviderType.Trim(),
                SourceUri = m.SourceUri.Trim(),
                IsReadOnly = m.IsReadOnly,
                FileSystemType = string.IsNullOrWhiteSpace(m.FileSystemType) ? null : m.FileSystemType.Trim(),
                Username = string.IsNullOrWhiteSpace(m.Username) ? null : m.Username.Trim(),
                Password = password,

                // The volume's folder settings are not on this page; they are kept from the file
                // (they are edited through api/v1/storage-folders).
                Folders = StoredFolders(stored, from),
            });
        }

        string? refused = _registry.Save(config);
        if (refused != null)
        {
            return Conflict(ApiResponse<List<MountDto>>.Fail(refused));
        }

        return Ok(ApiResponse<List<MountDto>>.Ok(ToDtos(config)));
    }

    private UnifiedMountConfig Load()
    {
        return _registry.Load();
    }

    private static string? StoredPassword(UnifiedMountConfig stored, string id)
    {
        for (int i = 0; i < stored.Mounts.Count; i++)
        {
            if (string.Equals(stored.Mounts[i].VolumeId, id, StringComparison.OrdinalIgnoreCase))
            {
                return stored.Mounts[i].Password;
            }
        }

        return null;
    }

    private static StorageFolderSettings? StoredFolders(UnifiedMountConfig stored, string id)
    {
        for (int i = 0; i < stored.Mounts.Count; i++)
        {
            if (string.Equals(stored.Mounts[i].VolumeId, id, StringComparison.OrdinalIgnoreCase))
            {
                return stored.Mounts[i].Folders;
            }
        }

        return null;
    }

    private List<MountDto> ToDtos(UnifiedMountConfig config)
    {
        List<MountDto> result = new List<MountDto>();
        for (int i = 0; i < config.Mounts.Count; i++)
        {
            UnifiedMountEntry m = config.Mounts[i];
            result.Add(new MountDto
            {
                VolumeId = m.VolumeId,
                ProviderType = m.ProviderType,
                SourceUri = m.SourceUri,
                IsReadOnly = m.IsReadOnly,
                FileSystemType = m.FileSystemType,
                Username = m.Username,
                PasswordSet = !string.IsNullOrEmpty(m.Password),
                UsedBy = _registry.NamedBy(m.VolumeId),
                State = StateOf(_registry.ServedNow(m.VolumeId)),
            });
        }

        return result;
    }

    // What serves a volume right now, in plain words.
    private static string StateOf(List<string> serving)
    {
        return serving.Count == 0 ? "Not served now" : "Served now by " + string.Join(" and ", serving);
    }
}