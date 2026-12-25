//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using RetroIO.Identity;
using RetroIO.Management.Contracts;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Storage.Core;
using RetroIO.Storage.Ndfs.PropertyBags;
using RetroIO.Storage.Providers;
using RetroIO.Storage.Utilities;

namespace RetroIO.Management.Api.Controllers;

/// <summary>
/// The rights of the files and folders on every storage: list a folder with the owner and rights of each
/// entry, and read or change the owner and rights of one entry. Admin only, like every controller here
/// (the fallback policy in ManagementApiExtensions); a change also checks the caller itself.
/// </summary>
/// <remarks>
/// The storages are the ones GET api/v1/storage-folders lists: "shared" (the storage FileSystem:Backend
/// sets up; its top shows the TNFS served folder and the Econet root, as "tnfs" and "econet" when both are
/// set and differ), "mount:" and a mounts.json volume id, and "econet-disc:" and an Econet disc number.
/// A volume or a disc is opened for the call and closed after it.
///
/// Every read and every change goes through the rights layer (RightsCheckingFileSystemBackend), so what
/// is shown is what the servers check, and a change is a property write made as the administrator.
/// </remarks>
[ApiController]
[Route("api/v1/rights")]
public class RightsController : ControllerBase
{
    /// <summary>
    /// The name of the TNFS served folder at the top of the shared storage, when it has two folders.
    /// </summary>
    public const string SharedTnfsName = "tnfs";

    /// <summary>
    /// The name of the Econet root at the top of the shared storage, when it has two folders.
    /// </summary>
    public const string SharedEconetName = "econet";

    // The root a volume or a disc opened for one call is served under; only used inside this controller.
    private const string OpenedRoot = "/storage";

    private readonly IFileSystemBackend? _shared;
    private readonly StorageFolderSettings? _sharedSettings;
    private readonly IRetroIDP? _idp;
    private readonly string _dataPath;
    private readonly StorageFolderRegistry? _registry;
    private readonly ServedStorages? _served;
    private readonly CosmosPackHost? _packs;

    /// <summary>
    /// Creates the controller.
    /// </summary>
    /// <param name="shared">
    /// The shared storage, as the servers use it (with the rights check in front).
    /// </param>
    /// <param name="sharedSettings">
    /// The folder settings of the shared storage.
    /// </param>
    /// <param name="idp">
    /// The user store: owners are checked against it, and the friend lists come from it.
    /// </param>
    /// <param name="dataPath">
    /// RetroServer's data folder, where tnfs-config.json, econet-config.json and mounts.json are. Null means
    /// the real one; tests pass a temp folder.
    /// </param>
    /// <param name="registry">
    /// The folder settings the running servers hold for the volumes and the Econet discs.
    /// </param>
    /// <param name="served">
    /// The storages the running servers have open. A storage found here is used as the server uses it,
    /// never opened a second time, so a change is seen by the server at once.
    /// </param>
    /// <param name="packs">
    /// The COSMOS file server's packs. A pack is named <c>cosmos-pack:</c> and its name, or by its bare
    /// name, and is used as the file server uses it, so a change is seen by the server at once.
    /// Asked for the packs as they are now each time a request makes the controller, so a file server switched on or off
    /// while RetroServer runs is seen at once.
    /// </param>
    public RightsController(
        IFileSystemBackend? shared = null,
        StorageFolderSettings? sharedSettings = null,
        IRetroIDP? idp = null,
        string? dataPath = null,
        StorageFolderRegistry? registry = null,
        ServedStorages? served = null,
        CosmosPackHostSlot? packs = null)
    {
        _served = served;
        _packs = packs?.Current;
        _shared = shared;
        _sharedSettings = sharedSettings;
        _idp = idp;
        _dataPath = dataPath ?? PathHelper.GetRetroFSPath();
        _registry = registry;
    }

    /// <summary>
    /// Lists one folder of a storage, with the owner and a rights summary of each entry.
    /// </summary>
    /// <param name="storageId">
    /// The storage id from GET api/v1/storage-folders.
    /// </param>
    /// <param name="path">
    /// The folder, relative to the top of the storage; empty for the top.
    /// </param>
    /// <returns>
    /// The entries; 404 for an unknown storage or folder; 400 for a path that leaves the storage.
    /// </returns>
    [HttpGet("{storageId}")]
    public ActionResult<ApiResponse<RightsFolderDto>> GetFolder(string storageId, [FromQuery] string? path = null)
    {
        string? problem = CleanPath(path, out string relative);
        if (problem != null)
        {
            return BadRequest(ApiResponse<RightsFolderDto>.Fail(problem, "INVALID_PATH"));
        }

        using Opened? opened = Open(storageId, false, out string? openProblem);
        if (opened == null)
        {
            return StorageMissing<RightsFolderDto>(storageId, openProblem);
        }

        ISecurityContext caller = RequestCaller();
        RightsFolderDto folder = new RightsFolderDto
        {
            StorageId = storageId,
            Path = relative,
            CheckingRights = opened.Rights.IsChecking,
            Model = opened.Rights.IsNorskDataStorage ? RightsModelNames.NorskData : RightsModelNames.OwnerOtherGrants,
        };

        // The shared storage with two served folders: its top is those two folders.
        if (relative.Length == 0 && opened.Roots.Count > 1)
        {
            for (int i = 0; i < opened.Roots.Count; i++)
            {
                folder.Entries.Add(EntryOf(opened, opened.Roots[i].Path, opened.Roots[i].Name, opened.Roots[i].Name, true));
            }

            return Ok(ApiResponse<RightsFolderDto>.Ok(folder));
        }

        string? full = opened.FullPath(relative);
        if (full == null || !opened.Rights.DirectoryExists(caller, full))
        {
            return NotFound(ApiResponse<RightsFolderDto>.Fail("There is no folder '" + relative + "' on storage '" + storageId + "'.", "DIRECTORY_NOT_FOUND"));
        }

        List<string> entries = new List<string>(opened.Rights.EnumerateFileSystemEntries(caller, full));
        for (int i = 0; i < entries.Count; i++)
        {
            string name = opened.Rights.GetFileName(entries[i]);
            string entryPath = relative.Length == 0 ? name : relative + "/" + name;
            folder.Entries.Add(EntryOf(opened, entries[i], name, entryPath, opened.Rights.IsDirectory(caller, entries[i])));
        }

        return Ok(ApiResponse<RightsFolderDto>.Ok(folder));
    }

    /// <summary>
    /// Gets the owner and the rights of one file or folder.
    /// </summary>
    /// <param name="storageId">
    /// The storage id from GET api/v1/storage-folders.
    /// </param>
    /// <param name="path">
    /// The entry, relative to the top of the storage.
    /// </param>
    /// <returns>
    /// The owner, the three levels and the lock; 404 for an unknown storage or entry.
    /// </returns>
    [HttpGet("{storageId}/entry")]
    public ActionResult<ApiResponse<FileRightsDto>> GetEntry(string storageId, [FromQuery] string? path = null)
    {
        string? problem = CleanPath(path, out string relative);
        if (problem != null)
        {
            return BadRequest(ApiResponse<FileRightsDto>.Fail(problem, "INVALID_PATH"));
        }

        using Opened? opened = Open(storageId, false, out string? openProblem);
        if (opened == null)
        {
            return StorageMissing<FileRightsDto>(storageId, openProblem);
        }

        string? full = opened.FullPath(relative);
        if (full == null || !Exists(opened, full))
        {
            return NotFound(ApiResponse<FileRightsDto>.Fail("There is no file or folder '" + relative + "' on storage '" + storageId + "'.", "ENTRY_NOT_FOUND"));
        }

        return Ok(ApiResponse<FileRightsDto>.Ok(Read(opened, full)));
    }

    /// <summary>
    /// Changes the owner and the rights of one file or folder, through the rights layer, as the administrator.
    /// </summary>
    /// <param name="storageId">
    /// The storage id from GET api/v1/storage-folders.
    /// </param>
    /// <param name="path">
    /// The entry, relative to the top of the storage.
    /// </param>
    /// <param name="request">
    /// The owner, the three levels as letters, and the lock.
    /// </param>
    /// <returns>
    /// The rights as stored; 403 when the caller is not an administrator; 400 for bad letters or an unknown
    /// owner; 404 for an unknown storage or entry; 409 when the storage cannot store rights, or for another owner on a SINTRAN disk image.
    /// </returns>
    [HttpPut("{storageId}/entry")]
    public async Task<ActionResult<ApiResponse<FileRightsDto>>> PutEntry(string storageId, [FromQuery] string? path, [FromBody] FileRightsDto request)
    {
        ISecurityContext caller = RequestCaller();
        if (!caller.IsAdministrator)
        {
            return StatusCode(403, ApiResponse<FileRightsDto>.Fail("Only an administrator may change rights.", "FORBIDDEN"));
        }

        if (request == null)
        {
            return BadRequest(ApiResponse<FileRightsDto>.Fail("No rights were sent."));
        }

        string? problem = CleanPath(path, out string relative);
        string? ownerProblem = RightsLetters.Parse(request.OwnerRights, out FileRightBits owner);
        string? friendProblem = RightsLetters.Parse(request.FriendRights, out FileRightBits friend);
        string? otherProblem = RightsLetters.Parse(request.OtherRights, out FileRightBits other);
        problem = problem ?? ownerProblem ?? friendProblem ?? otherProblem;
        if (problem != null)
        {
            return BadRequest(ApiResponse<FileRightsDto>.Fail(problem, "INVALID_FORMAT"));
        }

        string ownerName = (request.Owner ?? string.Empty).Trim();
        if (ownerName.Length > 0 && _idp != null && await _idp.GetUserByUsernameAsync(ownerName) == null)
        {
            return BadRequest(ApiResponse<FileRightsDto>.Fail("There is no user '" + ownerName + "' to be the owner.", "UNKNOWN_USER"));
        }

        (FileRightsGrant[]? grants, string? grantProblem) = await ParseGrants(request.Grants);
        if (grantProblem != null)
        {
            return BadRequest(ApiResponse<FileRightsDto>.Fail(grantProblem, "INVALID_GRANT"));
        }

        using Opened? opened = Open(storageId, true, out string? openProblem);
        if (opened == null)
        {
            return StorageMissing<FileRightsDto>(storageId, openProblem);
        }

        string? full = opened.FullPath(relative);
        if (full == null || !Exists(opened, full))
        {
            return NotFound(ApiResponse<FileRightsDto>.Fail("There is no file or folder '" + relative + "' on storage '" + storageId + "'.", "ENTRY_NOT_FOUND"));
        }

        IDictionary<string, object>? stored = opened.Rights.GetObjectProperties(SystemSecurityContext.Instance, full);
        bool norskData = opened.Rights.IsNorskDataStorage || (stored != null && stored.ContainsKey(FileRights.SintranAccessPropertyKey));
        if (norskData && grants != null && grants.Length > 0)
        {
            // The Norsk Data model has owner, friend and other only; a SINTRAN disk image has no place
            // for anything more, so grants are refused before anything is written.
            return Conflict(ApiResponse<FileRightsDto>.Fail(
                "This entry is on a Norsk Data storage (a SINTRAN disk image or a COSMOS pack). Rights there are owner, friend and other only, as on SINTRAN, and grants to other users or groups cannot be stored. Use the friend list of the owner instead. Nothing was changed.",
                "GRANTS_NOT_STORABLE"));
        }

        if (stored != null && stored.ContainsKey(FileRights.SintranAccessPropertyKey))
        {
            // A file on a SINTRAN disk image: the rights layer writes the rights into the file's access
            // word in the image (the lock has no place there and is dropped). The image has no owner
            // field: the owner is the user whose folder holds the file, so another owner is refused here,
            // in plain words, before anything is written.
            string folderOwner = stored.TryGetValue(NdfsPropertyBagKeys.UserName, out object? folderUser) ? folderUser as string ?? string.Empty : string.Empty;
            if (ownerName.Length > 0 && !string.Equals(ownerName, folderOwner, StringComparison.OrdinalIgnoreCase))
            {
                return Conflict(ApiResponse<FileRightsDto>.Fail(
                    "This file is on a SINTRAN disk image. Its owner is the user whose folder holds it (" + folderOwner + "), because the image keeps no owner for a file, so it cannot be changed to '" + ownerName + "'. Leave the owner empty or give " + folderOwner + ". Nothing was changed.",
                    "OWNER_NOT_STORABLE"));
            }
        }

        FileRights rights = FileRights.Pack(owner, friend, other, request.Locked);
        Dictionary<string, object> bag = stored == null
            ? new Dictionary<string, object>(StringComparer.Ordinal)
            : new Dictionary<string, object>(stored, StringComparer.Ordinal);
        bag[FileRights.PropertyKey] = (int)rights.Word;

        // Empty means no stored owner; the rights layer then takes the owner of the home folder.
        bag[FileRights.OwnerPropertyKey] = ownerName;

        // Grants are stored beside the rights word, as one line; none sent keeps the stored line.
        if (grants != null && !norskData)
        {
            bag[FileRightsGrants.PropertyKey] = FileRightsGrants.Format(grants);
        }

        // An entry the Econet server has set an access byte on keeps that byte in step, so an Acorn
        // shows the same rights: owner R 0x01, owner W 0x02, L 0x04, public r 0x10, public w 0x20.
        if (bag.ContainsKey(FileRights.AcornAccessPropertyKey))
        {
            bag[FileRights.AcornAccessPropertyKey] = (int)AcornAccessOf(rights);
        }

        try
        {
            opened.Rights.SetObjectProperties(caller, full, bag);
        }
        catch (Exception e) when (e is NotSupportedException || e is ArgumentException || e is InvalidOperationException || e is IOException || e is UnauthorizedAccessException)
        {
            return Conflict(ApiResponse<FileRightsDto>.Fail(
                "The storage did not store the rights: " + e.Message + " Nothing was changed.",
                "RIGHTS_NOT_STORABLE"));
        }

        // The rights are stored once, on the storage, but every server serving it (the XMSG file server and
        // an Econet disc made from the same volume) keeps its own copy in its rights cache. The write above
        // cleared only the cache of the opening it went through; every other server forgets the entry too.
        if (_served != null)
        {
            _served.Forget(storageId.Trim(), relative);
        }

        return Ok(ApiResponse<FileRightsDto>.Ok(Read(opened, full), "Saved. The servers use the new rights from the next call."));
    }

    // The Acorn access byte for a rights word: the owner's and other's read and write, and the lock.
    private static byte AcornAccessOf(FileRights rights)
    {
        int access = 0;
        if ((rights.Owner & FileRightBits.Read) != 0)
        {
            access |= 0x01;
        }

        if ((rights.Owner & FileRightBits.Write) != 0)
        {
            access |= 0x02;
        }

        if (rights.IsLocked)
        {
            access |= 0x04;
        }

        if ((rights.Other & FileRightBits.Read) != 0)
        {
            access |= 0x10;
        }

        if ((rights.Other & FileRightBits.Write) != 0)
        {
            access |= 0x20;
        }

        return (byte)access;
    }

    private static bool Exists(Opened opened, string full)
    {
        return opened.Rights.FileExists(SystemSecurityContext.Instance, full)
            || opened.Rights.DirectoryExists(SystemSecurityContext.Instance, full);
    }

    private static RightsEntryDto EntryOf(Opened opened, string full, string name, string path, bool isDirectory)
    {
        FileRights rights = opened.Rights.GetEffectiveRights(full, out string? owner);
        return new RightsEntryDto
        {
            Name = name,
            Path = path,
            IsDirectory = isDirectory,
            Owner = owner ?? string.Empty,
            Summary = RightsLetters.Summary(rights),
        };
    }

    private static FileRightsDto Read(Opened opened, string full)
    {
        FileRights rights = opened.Rights.GetEffectiveRights(full, out string? owner);
        bool norskData = opened.Rights.UsesNorskDataModel(full) || opened.Rights.IsNorskDataStorage;
        FileRightsGrant[] grants = opened.Rights.GetGrants(full);
        List<RightsGrantDto> grantList = new List<RightsGrantDto>(grants.Length);
        for (int i = 0; i < grants.Length; i++)
        {
            grantList.Add(new RightsGrantDto
            {
                Kind = grants[i].IsGroup ? FileRightsGrants.GroupKind : FileRightsGrants.UserKind,
                Name = grants[i].Name,
                Rights = RightsLetters.Format(grants[i].Rights),
            });
        }

        return new FileRightsDto
        {
            Owner = owner ?? string.Empty,
            OwnerRights = RightsLetters.Format(rights.Owner),
            FriendRights = RightsLetters.Format(rights.Friend),
            OtherRights = RightsLetters.Format(rights.Other),
            Locked = rights.IsLocked,
            Source = SourceOf(opened.Rights.GetObjectProperties(SystemSecurityContext.Instance, full)),
            Model = norskData ? RightsModelNames.NorskData : RightsModelNames.OwnerOtherGrants,
            Grants = grantList,
        };
    }

    // Reads the grants sent with a change. Null with no problem when none were sent (keep the stored
    // ones). Every name must be a user or a group in the user store, when there is one.
    private async Task<(FileRightsGrant[]? Grants, string? Problem)> ParseGrants(List<RightsGrantDto>? sent)
    {
        if (sent == null)
        {
            return (null, null);
        }

        FileRightsGrant[] grants = new FileRightsGrant[sent.Count];
        for (int i = 0; i < sent.Count; i++)
        {
            RightsGrantDto dto = sent[i];
            if (dto == null)
            {
                return (null, "Grant " + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + " is empty.");
            }

            string kind = (dto.Kind ?? string.Empty).Trim();
            bool isGroup;
            if (string.Equals(kind, FileRightsGrants.GroupKind, StringComparison.OrdinalIgnoreCase))
            {
                isGroup = true;
            }
            else if (kind.Length == 0 || string.Equals(kind, FileRightsGrants.UserKind, StringComparison.OrdinalIgnoreCase))
            {
                isGroup = false;
            }
            else
            {
                return (null, "A grant is for a user or a group; '" + kind + "' is neither.");
            }

            string name = (dto.Name ?? string.Empty).Trim();
            string? nameProblem = FileRightsGrants.CheckName(name);
            string? lettersProblem = RightsLetters.Parse(dto.Rights, out FileRightBits bits);
            if (nameProblem != null || lettersProblem != null)
            {
                return (null, nameProblem ?? lettersProblem);
            }

            if (_idp != null)
            {
                bool known = isGroup
                    ? await _idp.GetGroupByNameAsync(name) != null
                    : await _idp.GetUserByUsernameAsync(name) != null;
                if (!known)
                {
                    return (null, "There is no " + (isGroup ? "group" : "user") + " '" + name + "' to give rights to.");
                }
            }

            grants[i] = new FileRightsGrant(isGroup, name, bits);
        }

        return (grants, null);
    }

    // Where the rights come from, in the order the rights layer looks.
    private static string SourceOf(IDictionary<string, object>? properties)
    {
        if (properties != null)
        {
            if (properties.ContainsKey(FileRights.PropertyKey))
            {
                return "stored";
            }

            if (properties.ContainsKey(FileRights.AcornAccessPropertyKey))
            {
                return "acorn";
            }

            if (properties.ContainsKey(FileRights.SintranAccessPropertyKey))
            {
                return "sintran";
            }
        }

        return "default";
    }

    private ActionResult StorageMissing<T>(string storageId, string? problem)
    {
        if (problem != null)
        {
            return Conflict(ApiResponse<T>.Fail(problem, "STORAGE_NOT_OPEN"));
        }

        return NotFound(ApiResponse<T>.Fail("There is no storage '" + storageId + "'.", "STORAGE_NOT_FOUND"));
    }

    // A path relative to the storage: slashes either way, no "..", not a full path.
    private static string? CleanPath(string? path, out string relative)
    {
        relative = (path ?? string.Empty).Trim().Replace('\\', '/').Trim('/');
        if (relative.Length == 0)
        {
            return null;
        }

        // A colon is allowed further in: a SINTRAN file name carries its type after one (DATA:SYMB).
        // A drive letter (C: at the start) is refused, as is any other rooted path. The entry must also
        // exist on the storage before anything is read or changed.
        if ((relative.Length > 1 && relative[1] == ':') || Path.IsPathRooted(relative))
        {
            return "The path must be relative to the top of the storage, not a full path.";
        }

        string[] parts = relative.Split('/');
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] == ".." || parts[i] == "." || parts[i].Length == 0)
            {
                return "The path must stay inside the storage; '..', '.' and empty names are not allowed.";
            }
        }

        return null;
    }

    // The signed-in user of this request, as VolumesController makes it.
    /// <summary>
    /// The storage part of a user rename: on one storage, moves each <c>users/OLD</c> folder to
    /// <c>users/NEW</c>, then gives every file and folder whose owner is the old name the new name.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The owner is stored as the user's name (<see cref="FileRights.OwnerPropertyKey"/>), in the
    /// <c>.xat</c> side file of a folder on this computer, or in the property store of any other storage.
    /// Each file is one property write, so each file is either changed or left as it was. A file on a
    /// SINTRAN pack belongs to the pack's own user and is not changed here.
    /// </para>
    /// <para>
    /// Nothing here stops at a problem: each file, folder or storage that could not be changed is added to
    /// <see cref="RenameUserResultDto.NotChanged"/> with the reason, and the rest goes on.
    /// </para>
    /// </remarks>
    /// <param name="storageId">
    /// The storage, as GET api/v1/storage-folders lists it.
    /// </param>
    /// <param name="oldName">
    /// The name the user had.
    /// </param>
    /// <param name="newName">
    /// The name the user has now.
    /// </param>
    /// <param name="moveTopFolder">
    /// True for a COSMOS folder pack, whose users are the folders at its top: the top folder OLD is moved to NEW as well.
    /// </param>
    /// <param name="result">
    /// Receives what was changed and what was not.
    /// </param>
    internal void RenameOwner(string storageId, string oldName, string newName, bool moveTopFolder, RenameUserResultDto result)
    {
        using Opened? opened = Open(storageId, true, out string? openProblem);
        if (opened == null)
        {
            if (openProblem != null)
            {
                result.NotChanged.Add(new RenameUserProblemDto { Storage = storageId, Reason = openProblem });
            }

            return;
        }

        ISecurityContext system = SystemSecurityContext.Instance;
        RightsCheckingFileSystemBackend storage = opened.Rights;
        for (int r = 0; r < opened.Roots.Count; r++)
        {
            Root root = opened.Roots[r];
            string shownRoot = root.Name.Length == 0 ? string.Empty : root.Name + "/";

            // The user's folders first, so the walk below sees the files at their new place: users/OLD on
            // every storage, and in a COSMOS folder pack the top folder OLD as well (Ronny, 2026-12-01).
            MoveUserFolder(storage, storageId, storage.CombinePath(root.Path, StorageLayout.UsersFolder), shownRoot + StorageLayout.UsersFolder + "/", oldName, newName, result);
            if (moveTopFolder)
            {
                MoveUserFolder(storage, storageId, root.Path, shownRoot, oldName, newName, result);
            }

            // Every file and folder below the root, one folder at a time.
            List<string> folders = new List<string> { root.Path };
            while (folders.Count > 0)
            {
                string folder = folders[folders.Count - 1];
                folders.RemoveAt(folders.Count - 1);
                List<string> entries = new List<string>();
                try
                {
                    using IEnumerator<string> e = storage.EnumerateFileSystemEntries(system, folder).GetEnumerator();
                    while (e.MoveNext())
                    {
                        entries.Add(e.Current);
                    }
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException)
                {
                    result.NotChanged.Add(new RenameUserProblemDto { Storage = storageId, Path = Shown(storage, root, shownRoot, folder), Reason = "The folder could not be listed: " + e.Message });
                    continue;
                }

                for (int i = 0; i < entries.Count; i++)
                {
                    string entry = entries[i];
                    if (storage.IsDirectory(system, entry))
                    {
                        folders.Add(entry);
                    }

                    RenameOneOwner(storage, entry, oldName, newName, storageId, Shown(storage, root, shownRoot, entry), result);
                }
            }
        }
    }

    // Moves PARENT/OLD to PARENT/NEW when OLD is there; NEW already there leaves OLD and is reported.
    private static void MoveUserFolder(
        RightsCheckingFileSystemBackend storage, string storageId, string parent, string shownParent, string oldName, string newName, RenameUserResultDto result)
    {
        ISecurityContext system = SystemSecurityContext.Instance;
        string from = storage.CombinePath(parent, oldName);
        string to = storage.CombinePath(parent, newName);
        string shownFrom = shownParent + oldName;
        string shownTo = shownParent + newName;
        if (!storage.DirectoryExists(system, from))
        {
            return;
        }

        if (storage.DirectoryExists(system, to) || storage.FileExists(system, to))
        {
            result.NotChanged.Add(new RenameUserProblemDto
            {
                Storage = storageId,
                Path = shownFrom,
                Reason = shownTo + " is already there, so " + shownFrom + " was left where it is.",
            });
            return;
        }

        try
        {
            storage.MoveDirectory(system, from, to);
            result.FoldersMoved.Add(storageId + ": " + shownFrom + " -> " + shownTo);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException)
        {
            result.NotChanged.Add(new RenameUserProblemDto { Storage = storageId, Path = shownFrom, Reason = "The folder could not be moved: " + e.Message });
        }
    }

    // Gives one file or folder the new owner name when its owner is the old one. One property write.
    private static void RenameOneOwner(
        RightsCheckingFileSystemBackend storage, string path, string oldName, string newName, string storageId, string shown, RenameUserResultDto result)
    {
        ISecurityContext system = SystemSecurityContext.Instance;
        try
        {
            IDictionary<string, object>? stored = storage.GetObjectProperties(system, path);
            if (stored == null
                || stored.ContainsKey(FileRights.SintranAccessPropertyKey)
                || !stored.TryGetValue(FileRights.OwnerPropertyKey, out object? owner)
                || !(owner is string ownerName)
                || !string.Equals(ownerName.Trim(), oldName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // The whole stored bag with only the owner changed, written in one go.
            Dictionary<string, object> bag = new Dictionary<string, object>(stored);
            bag[FileRights.OwnerPropertyKey] = newName;
            storage.SetObjectProperties(system, path, bag);
            result.OwnersChanged++;
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is InvalidOperationException)
        {
            result.NotChanged.Add(new RenameUserProblemDto { Storage = storageId, Path = shown, Reason = "The owner could not be changed: " + e.Message });
        }
    }

    // The path of an entry as the report shows it: relative to the top of the storage, with the root's name
    // in front when the storage has more than one root.
    private static string Shown(RightsCheckingFileSystemBackend storage, Root root, string shownRoot, string path)
    {
        string top = storage.GetFullPath(root.Path).Replace('\\', '/').TrimEnd('/');
        string full = storage.GetFullPath(path).Replace('\\', '/');
        string relative = full.StartsWith(top, StringComparison.OrdinalIgnoreCase) ? full.Substring(top.Length).TrimStart('/') : full;
        return shownRoot + relative;
    }

    private ISecurityContext RequestCaller()
    {
        System.Security.Claims.ClaimsPrincipal? user = HttpContext?.User;
        string? userId = user?.FindFirst(ManagementAuth.UserIdClaim)?.Value;
        if (string.IsNullOrEmpty(userId))
        {
            return AnonymousSecurityContext.Instance;
        }

        string? name = user!.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value;
        bool isAdmin = string.Equals(user.FindFirst(ManagementAuth.AdminClaim)?.Value, "true", StringComparison.Ordinal);
        return new UserSecurityContext(userId, name, null, isAdmin);
    }

    // Opens a storage by its id. Null with no problem: no such storage. Null with a problem: the storage
    // is known but could not be opened, and the problem says why.
    private Opened? Open(string storageId, bool forWriting, out string? problem)
    {
        problem = null;
        string id = (storageId ?? string.Empty).Trim();
        IFileFriendDirectory? friends = _idp == null ? null : new RetroIdpFileFriendDirectory(_idp);

        if (string.Equals(id, StorageFoldersController.SharedStorageId, StringComparison.OrdinalIgnoreCase))
        {
            if (_shared == null)
            {
                return null;
            }

            RightsCheckingFileSystemBackend rights = _shared as RightsCheckingFileSystemBackend
                ?? new RightsCheckingFileSystemBackend(_shared, _sharedSettings, friends);
            List<Root> roots = new List<Root>();
            if (_sharedSettings != null && _sharedSettings.UsesLayout())
            {
                // The storage's one root (FileSystem:Root): every server's area is under it, so it is the
                // one folder shown, with no name in front of the paths.
                roots.Add(new Root(string.Empty, _sharedSettings.Root!.Trim()));
                return new Opened(rights, roots, null);
            }

            TnfsServerConfiguration tnfs = ProtocolConfigurationLoader.ReadSettingsFile(
                _dataPath, ProtocolConfigurationLoader.TnfsConfigurationFileName, TnfsServerConfiguration.GetDefault);
            EconetServerConfiguration econet = ProtocolConfigurationLoader.ReadSettingsFile(
                _dataPath, ProtocolConfigurationLoader.EconetConfigurationFileName, EconetServerConfiguration.GetDefault);
            if (!string.IsNullOrWhiteSpace(tnfs.RootDirectory))
            {
                roots.Add(new Root(SharedTnfsName, tnfs.RootDirectory));
            }

            if (!string.IsNullOrWhiteSpace(econet.RootDirectory)
                && (roots.Count == 0 || !string.Equals(rights.GetFullPath(roots[0].Path), rights.GetFullPath(econet.RootDirectory), StringComparison.OrdinalIgnoreCase)))
            {
                roots.Add(new Root(SharedEconetName, econet.RootDirectory));
            }

            if (roots.Count == 0)
            {
                problem = "The shared storage has no served folder: neither TNFS nor Econet names a root folder.";
                return null;
            }

            return new Opened(rights, roots, null);
        }

        // A disc a running server has open: use that opening. A second opening would have its own rights
        // cache, so the server would go on checking with the rights it read before the change.
        if (_served != null && _served.TryGet(id, out RightsCheckingFileSystemBackend? servedRights, out string? servedRoot))
        {
            return new Opened(servedRights!, new List<Root> { new Root(string.Empty, servedRoot!) }, null);
        }

        // A volume or a disc: find its provider, address and read-only flag, as the servers do.
        string provider;
        string address;
        bool readOnly;
        StorageFolderSettings? settings = _registry?.Find(id);
        List<UnifiedMountEntry> mounts = UnifiedMountConfigStore.Load(Path.Combine(_dataPath, "mounts.json")).Mounts;
        if (id.StartsWith(StorageFolderRegistry.MountPrefix, StringComparison.OrdinalIgnoreCase))
        {
            UnifiedMountEntry? mount = null;
            for (int i = 0; i < mounts.Count; i++)
            {
                if (string.Equals(StorageFolderRegistry.MountId(mounts[i].VolumeId), id, StringComparison.OrdinalIgnoreCase))
                {
                    mount = mounts[i];
                    break;
                }
            }

            if (mount == null)
            {
                return null;
            }

            provider = mount.ProviderType;
            address = mount.SourceUri;
            readOnly = mount.IsReadOnly;
            settings ??= mount.Folders;
        }
        else if (id.StartsWith(StorageFolderRegistry.EconetDiscPrefix, StringComparison.OrdinalIgnoreCase))
        {
            EconetServerConfiguration econet = ProtocolConfigurationLoader.ReadSettingsFile(
                _dataPath, ProtocolConfigurationLoader.EconetConfigurationFileName, EconetServerConfiguration.GetDefault);
            List<EconetDiscConfiguration> discs = econet.Discs ?? new List<EconetDiscConfiguration>();
            EconetDiscConfiguration? disc = null;
            for (int i = 0; i < discs.Count; i++)
            {
                if (string.Equals(StorageFolderRegistry.EconetDiscId(discs[i].Index), id, StringComparison.OrdinalIgnoreCase))
                {
                    disc = discs[i];
                    break;
                }
            }

            if (disc == null)
            {
                return null;
            }

            settings ??= disc.Folders;
            try
            {
                (provider, address, readOnly) = StorageMountResolver.Resolve(
                    "Econet disc '" + disc.AcornName + "'", disc.Provider, disc.Uri, disc.MountRef, disc.ReadOnly, mounts);
            }
            catch (Exception e) when (e is InvalidOperationException || e is NotSupportedException)
            {
                problem = e.Message;
                return null;
            }
        }
        else
        {
            // A COSMOS pack, by cosmos-pack: and its name or by its bare name: the file server's own
            // opening, with the rights check it judges with.
            if (_packs != null && _packs.TryGetRights(id, out RightsCheckingFileSystemBackend? packRights, out string? packRoot))
            {
                return new Opened(packRights!, new List<Root> { new Root(string.Empty, packRoot!) }, null);
            }

            return null;
        }

        // Listing never changes anything, so it opens the storage read-only.
        ServedSources sources = new ServedSources();
        try
        {
            RetroIO.Storage.Core.FileSources.IFileSource source = sources.Open(provider, address, readOnly || !forWriting);
            string temp = Path.Combine(Path.GetTempPath(), "retroio-rights");
            FileSourceFileSystemBackend backend = new FileSourceFileSystemBackend(source, OpenedRoot, temp);
            List<Root> roots = new List<Root> { new Root(string.Empty, OpenedRoot) };
            return new Opened(new RightsCheckingFileSystemBackend(backend, settings, friends), roots, sources);
        }
        catch (Exception e) when (e is IOException || e is NotSupportedException || e is UnauthorizedAccessException || e is InvalidOperationException)
        {
            sources.Dispose();
            problem = "The storage '" + id + "' could not be opened: " + e.Message;
            return null;
        }
    }

    // One served folder at the top of a storage.
    private sealed class Root
    {
        public Root(string name, string path)
        {
            Name = name;
            Path = path;
        }

        public string Name { get; }

        public string Path { get; }
    }

    // A storage opened for one call: the rights layer in front of it, its top folders, and what to close.
    private sealed class Opened : IDisposable
    {
        private readonly ServedSources? _sources;

        public Opened(RightsCheckingFileSystemBackend rights, List<Root> roots, ServedSources? sources)
        {
            Rights = rights;
            Roots = roots;
            _sources = sources;
        }

        public RightsCheckingFileSystemBackend Rights { get; }

        public List<Root> Roots { get; }

        // The storage's own path for a relative path, or null when its first name is not a top folder.
        public string? FullPath(string relative)
        {
            if (Roots.Count == 1)
            {
                return relative.Length == 0 ? Roots[0].Path : Rights.CombinePath(Roots[0].Path, relative);
            }

            int slash = relative.IndexOf('/');
            string first = slash < 0 ? relative : relative.Substring(0, slash);
            string rest = slash < 0 ? string.Empty : relative.Substring(slash + 1);
            for (int i = 0; i < Roots.Count; i++)
            {
                if (string.Equals(Roots[i].Name, first, StringComparison.OrdinalIgnoreCase))
                {
                    return rest.Length == 0 ? Roots[i].Path : Rights.CombinePath(Roots[i].Path, rest);
                }
            }

            return null;
        }

        public void Dispose()
        {
            _sources?.Dispose();
        }
    }
}
