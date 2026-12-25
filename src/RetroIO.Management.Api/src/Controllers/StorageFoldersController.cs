//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using RetroIO.Management.Contracts;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Storage.Core;
using RetroIO.Storage.Utilities;

namespace RetroIO.Management.Api.Controllers;

/// <summary>
/// The folder settings of every storage: the home folder pattern, the public folder, the mapped folders and
/// the default user. Admin only, like every controller here (the fallback policy in ManagementApiExtensions).
/// </summary>
/// <remarks>
/// The storages: the shared storage (id "shared", the one FileSystem:Backend sets up, kept in
/// FileSystem:Folders in appsettings.json in the program's folder); each mounts.json volume (id "mount:"
/// and the volume id, kept with the volume in mounts.json); and each Econet disc of econet-config.json
/// Discs (id "econet-disc:" and the disc number, kept with the disc there); and each COSMOS file server
/// pack (id "cosmos-pack:" and the pack name, the same id the rights endpoints take). A save keeps every other key
/// of its file, and is copied into the settings object the running servers hold, so every new TNFS mount
/// and every new Econet login uses it straight away. A client already connected keeps the folders it got.
/// </remarks>
[ApiController]
[Route("api/v1/storage-folders")]
public class StorageFoldersController : ControllerBase
{
    /// <summary>
    /// The id of the shared storage.
    /// </summary>
    public const string SharedStorageId = "shared";

    // Two saves at once must not mix their values in the file or in the live settings.
    private static readonly object SaveLock = new object();

    private readonly string _filePath;
    private readonly string _dataPath;
    private readonly StorageFolderSettings? _live;
    private readonly IFileSystemBackend? _backend;
    private readonly StorageFolderRegistry? _registry;
    private readonly CosmosPackHost? _packs;

    /// <summary>
    /// Creates the controller.
    /// </summary>
    /// <param name="environment">
    /// The host, whose content folder holds appsettings.json (the same folder the host reads it from).
    /// </param>
    /// <param name="live">
    /// The settings object the running servers hold for the shared storage, or null when the host registered none.
    /// </param>
    /// <param name="backend">
    /// The shared storage, used to check that a path stays inside a served folder; null checks on the host disk.
    /// </param>
    /// <param name="folder">
    /// Tests pass a temp folder for appsettings.json here; it wins over <paramref name="environment"/>.
    /// </param>
    /// <param name="dataPath">
    /// RetroServer's data folder, where tnfs-config.json, econet-config.json and mounts.json are.
    /// Null means the real one; tests pass a temp folder.
    /// </param>
    /// <param name="registry">
    /// The settings objects the running servers hold for the volumes and the Econet discs, or null when
    /// no running server uses one.
    /// </param>
    /// <param name="packs">
    /// The packs the COSMOS file server serves, or null when it serves none.
    /// Asked for the packs as they are now each time a request makes the controller, so a file server switched on or off
    /// while RetroServer runs is seen at once.
    /// </param>
    public StorageFoldersController(
        IHostEnvironment? environment = null,
        StorageFolderSettings? live = null,
        IFileSystemBackend? backend = null,
        string? folder = null,
        string? dataPath = null,
        StorageFolderRegistry? registry = null,
        CosmosPackHostSlot? packs = null)
    {
        string root = folder ?? environment?.ContentRootPath ?? AppContext.BaseDirectory;
        _filePath = Path.Combine(root, "appsettings.json");
        _dataPath = dataPath ?? PathHelper.GetRetroFSPath();
        _live = live;
        _backend = backend;
        _registry = registry;
        _packs = packs?.Current;
    }

    /// <summary>
    /// Lists every storage that can have folder settings.
    /// </summary>
    /// <returns>
    /// The shared storage first, then each mounts.json volume, then each Econet disc, then each COSMOS pack.
    /// </returns>
    [HttpGet]
    public ActionResult<ApiResponse<List<StorageFolderStorageDto>>> GetStorages()
    {
        List<Target> targets = AllTargets();
        List<StorageFolderStorageDto> list = new List<StorageFolderStorageDto>(targets.Count);
        for (int i = 0; i < targets.Count; i++)
        {
            Target target = targets[i];
            list.Add(new StorageFolderStorageDto
            {
                Id = target.Id,
                Name = target.Name,
                Backend = target.Backend,
                UsedBy = target.UsedBy,
                HasFolders = ToSettings(Current(target)).HasFolders(),
            });
        }

        return Ok(ApiResponse<List<StorageFolderStorageDto>>.Ok(list));
    }

    /// <summary>
    /// Gets the folder settings of a storage.
    /// </summary>
    /// <param name="id">
    /// The storage id from the list.
    /// </param>
    /// <returns>
    /// The settings the servers use, or 404 for an unknown storage.
    /// </returns>
    [HttpGet("{id}")]
    public ActionResult<ApiResponse<StorageFolderSettingsDto>> GetSettings(string id)
    {
        Target? target = FindTarget(id);
        if (target == null)
        {
            return NotFound(ApiResponse<StorageFolderSettingsDto>.Fail("There is no storage '" + id + "'."));
        }

        return Ok(ApiResponse<StorageFolderSettingsDto>.Ok(Current(target)));
    }

    /// <summary>
    /// Saves the folder settings of a storage, into its file and into the running servers.
    /// </summary>
    /// <param name="id">
    /// The storage id from the list.
    /// </param>
    /// <param name="request">
    /// Every setting; an empty value means the setting is not used.
    /// </param>
    /// <returns>
    /// The settings as saved, 400 with the reason when they are refused, or 404 for an unknown storage.
    /// </returns>
    [HttpPut("{id}")]
    public ActionResult<ApiResponse<StorageFolderSettingsDto>> PutSettings(string id, [FromBody] StorageFolderSettingsDto request)
    {
        Target? target = FindTarget(id);
        if (target == null)
        {
            return NotFound(ApiResponse<StorageFolderSettingsDto>.Fail("There is no storage '" + id + "'."));
        }

        if (request == null)
        {
            return BadRequest(ApiResponse<StorageFolderSettingsDto>.Fail("No settings were sent."));
        }

        StorageFolderSettingsDto clean = Clean(request);

        // A pack's folders are fixed by the file server (its home pattern names the pack's own folder,
        // a full path), so only the rights check is looked at, not the folder checks below.
        if (target.Kind == TargetKind.CosmosPack)
        {
            return PutPack(target, clean);
        }

        if (clean.Root.Length > 0 && target.Kind != TargetKind.Shared)
        {
            return BadRequest(ApiResponse<StorageFolderSettingsDto>.Fail(
                "Only the shared storage has one root folder for every server; leave Root empty for this storage."));
        }

        string? problem = Check(clean, target);
        if (problem != null)
        {
            return BadRequest(ApiResponse<StorageFolderSettingsDto>.Fail(problem));
        }

        lock (SaveLock)
        {
            StorageFolderSettings fresh = ToSettings(clean);
            if (target.Kind == TargetKind.Shared)
            {
                JsonObject root = Load();
                JsonObject fileSystem = Child(root, "FileSystem");
                fileSystem["Folders"] = ToJson(clean);
                // The root is beside Folders (FileSystem:Root). It is read at start-up, so the running
                // servers keep the root they started with, and so do the live settings.
                if (clean.Root.Length > 0)
                {
                    fileSystem["Root"] = clean.Root;
                }
                else
                {
                    fileSystem.Remove("Root");
                }

                System.IO.File.WriteAllText(_filePath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                if (_live != null)
                {
                    StorageFolderRegistry.CopyInto(_live, fresh);
                }
            }
            else
            {
                // Kept with the record; nothing set is written as no settings, as a record from before has.
                StorageFolderSettings? kept = StorageFolderRegistry.HasAnySetting(fresh) || !fresh.CheckRights ? fresh : null;
                if (!SaveWithRecord(target, kept))
                {
                    return NotFound(ApiResponse<StorageFolderSettingsDto>.Fail("There is no storage '" + id + "'."));
                }

                StorageFolderSettings? running = _registry?.Find(target.Id);
                if (running != null)
                {
                    StorageFolderRegistry.CopyInto(running, fresh);
                }
            }
        }

        return Ok(ApiResponse<StorageFolderSettingsDto>.Ok(clean, "Saved. New TNFS mounts and Econet logins use it now; connected clients keep their folders until they connect again."));
    }

    // A COSMOS pack: the file server gives every user the folder of the user's name, so the folders are
    // fixed and only the rights check can change. It is the pack's security setting (on: rights are
    // checked and only known users get in), changed and saved the way the COSMOS packs page does it.
    private ActionResult<ApiResponse<StorageFolderSettingsDto>> PutPack(Target target, StorageFolderSettingsDto clean)
    {
        StorageFolderSettingsDto now = Current(target);
        bool sameFolders = string.Equals(clean.HomeFolderPattern, CleanPath(now.HomeFolderPattern), StringComparison.OrdinalIgnoreCase)
            && clean.PublicFolder.Length == 0
            && clean.MappedFolders.Count == 0
            && clean.DefaultUser.Length == 0
            && clean.DefaultUserGroups.Count == 0;
        if (!sameFolders)
        {
            return BadRequest(ApiResponse<StorageFolderSettingsDto>.Fail(
                "A COSMOS pack has one folder per user, named after the user, and nothing else; only the rights check can be changed here."));
        }

        CosmosPackResult result = _packs!.Change(target.PackName, null, null, clean.CheckRights, out string message);
        if (result != CosmosPackResult.Done)
        {
            return result == CosmosPackResult.NotFound
                ? NotFound(ApiResponse<StorageFolderSettingsDto>.Fail(message))
                : BadRequest(ApiResponse<StorageFolderSettingsDto>.Fail(message));
        }

        CosmosPacksController.Save(_packs, _dataPath);
        return Ok(ApiResponse<StorageFolderSettingsDto>.Ok(Current(target), clean.CheckRights
            ? "Saved. The file server checks rights on this pack now, and only users it knows get in."
            : "Saved. The file server no longer checks rights on this pack; everyone sees everything."));
    }

    // Writes the settings into the volume's entry in mounts.json or the disc's entry in econet-config.json,
    // keeping every other field. False when the record is gone.
    private bool SaveWithRecord(Target target, StorageFolderSettings? kept)
    {
        if (target.Kind == TargetKind.Mount)
        {
            UnifiedMountConfig mounts = UnifiedMountConfigStore.Load(MountsPath());
            for (int i = 0; i < mounts.Mounts.Count; i++)
            {
                if (string.Equals(StorageFolderRegistry.MountId(mounts.Mounts[i].VolumeId), target.Id, StringComparison.OrdinalIgnoreCase))
                {
                    mounts.Mounts[i].Folders = kept;
                    UnifiedMountConfigStore.Save(mounts, MountsPath());
                    return true;
                }
            }

            return false;
        }

        EconetServerConfiguration econet = ReadEconet();
        List<EconetDiscConfiguration>? discs = econet.Discs;
        if (discs != null)
        {
            for (int i = 0; i < discs.Count; i++)
            {
                if (string.Equals(StorageFolderRegistry.EconetDiscId(discs[i].Index), target.Id, StringComparison.OrdinalIgnoreCase))
                {
                    discs[i].Folders = kept;
                    ProtocolConfigurationLoader.SaveSettingsFile(_dataPath, ProtocolConfigurationLoader.EconetConfigurationFileName, econet);
                    return true;
                }
            }
        }

        return false;
    }

    private string MountsPath()
    {
        return Path.Combine(_dataPath, "mounts.json");
    }

    private EconetServerConfiguration ReadEconet()
    {
        return ProtocolConfigurationLoader.ReadSettingsFile(
            _dataPath, ProtocolConfigurationLoader.EconetConfigurationFileName, EconetServerConfiguration.GetDefault);
    }

    private Target? FindTarget(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        List<Target> targets = AllTargets();
        for (int i = 0; i < targets.Count; i++)
        {
            if (string.Equals(targets[i].Id, id.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return targets[i];
            }
        }

        // A pack by its bare name too, as the rights endpoints take it.
        string packId = CosmosPackHost.StorageIdPrefix + CosmosPackHost.PackNameOf(id);
        for (int i = 0; i < targets.Count; i++)
        {
            if (targets[i].Kind == TargetKind.CosmosPack
                && string.Equals(targets[i].Id, packId, StringComparison.OrdinalIgnoreCase))
            {
                return targets[i];
            }
        }

        return null;
    }

    // Every storage, read from the files: the shared storage, the mounts.json volumes, the Econet discs.
    private List<Target> AllTargets()
    {
        List<Target> targets = new List<Target>();
        JsonObject root = Load();
        IConfiguration read = new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(root.ToJsonString())))
            .Build();
        targets.Add(new Target
        {
            Kind = TargetKind.Shared,
            Id = SharedStorageId,
            Name = "Shared storage",
            Backend = Text(root["FileSystem"] as JsonObject, "Backend", "Local"),
            UsedBy = "TNFS, and Econet when it serves the shared storage rather than discs of its own",
            Stored = RetroServerHostingExtensions.ReadFolderSettings(read),
            Served = SharedServedFolders(),
            PathBackend = _backend,
        });

        List<UnifiedMountEntry> mounts = UnifiedMountConfigStore.Load(MountsPath()).Mounts;
        List<EconetDiscConfiguration> discs = ReadEconet().Discs ?? new List<EconetDiscConfiguration>();

        for (int i = 0; i < mounts.Count; i++)
        {
            UnifiedMountEntry mount = mounts[i];
            if (string.IsNullOrWhiteSpace(mount.VolumeId))
            {
                continue;
            }

            // The discs made from this volume, which use its settings when they have none of their own.
            System.Text.StringBuilder users = new System.Text.StringBuilder();
            for (int j = 0; j < discs.Count; j++)
            {
                if (string.Equals(discs[j].MountRef, mount.VolumeId, StringComparison.OrdinalIgnoreCase))
                {
                    users.Append(users.Length == 0 ? string.Empty : ", ");
                    users.Append(DiscName(discs[j]));
                }
            }

            targets.Add(new Target
            {
                Kind = TargetKind.Mount,
                Id = StorageFolderRegistry.MountId(mount.VolumeId),
                Name = "Volume " + mount.VolumeId + " (" + mount.SourceUri + ")",
                Backend = mount.ProviderType,
                UsedBy = users.Length == 0
                    ? "No server uses this volume yet; an Econet disc made from it would"
                    : users.ToString() + ", when the disc has no folder settings of its own",
                Stored = mount.Folders,
                Served = HostFolderOf(mount.ProviderType, mount.SourceUri),
            });
        }

        for (int i = 0; i < discs.Count; i++)
        {
            EconetDiscConfiguration disc = discs[i];
            // The disc's storage: its own provider and address, or those of the volume it is made from. A
            // disc whose volume is not in mounts.json still has settings to edit; its paths are then checked
            // by their text only.
            string provider = disc.Provider ?? string.Empty;
            string uri = disc.Uri ?? string.Empty;
            if (!string.IsNullOrEmpty(disc.MountRef))
            {
                provider = string.Empty;
                uri = string.Empty;
                for (int j = 0; j < mounts.Count; j++)
                {
                    if (string.Equals(mounts[j].VolumeId, disc.MountRef, StringComparison.OrdinalIgnoreCase))
                    {
                        provider = mounts[j].ProviderType;
                        uri = mounts[j].SourceUri;
                        break;
                    }
                }
            }

            targets.Add(new Target
            {
                Kind = TargetKind.EconetDisc,
                Id = StorageFolderRegistry.EconetDiscId(disc.Index),
                Name = DiscName(disc),
                Backend = string.IsNullOrEmpty(disc.MountRef) ? provider : "volume " + disc.MountRef + " (" + provider + ")",
                UsedBy = "Econet logins on this disc",
                Stored = disc.Folders,
                Served = HostFolderOf(provider, uri),
            });
        }

        if (_packs != null)
        {
            List<CosmosPackInfo> packs = _packs.List();
            for (int i = 0; i < packs.Count; i++)
            {
                CosmosPackInfo pack = packs[i];
                string packId = CosmosPackHost.StorageIdPrefix + pack.Name;
                targets.Add(new Target
                {
                    Kind = TargetKind.CosmosPack,
                    Id = packId,
                    Name = "COSMOS pack " + pack.Name + " (" + pack.Kind + " " + pack.Source + ")",
                    Backend = pack.Kind,
                    UsedBy = "The COSMOS file server: one folder per user, (USER)FILE; rights are checked when the pack's security is on",
                    Stored = _packs.FolderSettings(packId),
                    PackName = pack.Name,
                });
            }
        }

        return targets;
    }

    private static string DiscName(EconetDiscConfiguration disc)
    {
        return "Econet disc " + disc.Index.ToString(System.Globalization.CultureInfo.InvariantCulture) + " (" + disc.AcornName + ")";
    }

    // A folder on this computer that the storage serves, when it is one: the paths are then also checked
    // against it, following links. Other kinds of storage get the text checks only.
    private static List<string> HostFolderOf(string provider, string uri)
    {
        List<string> served = new List<string>();
        if (string.Equals(provider, "native", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(uri))
        {
            served.Add(uri);
        }

        return served;
    }

    // Trims every value, turns backslashes into slashes and drops slashes at either end of a path, and
    // leaves out mapped folders and groups that are wholly empty.
    private static StorageFolderSettingsDto Clean(StorageFolderSettingsDto request)
    {
        StorageFolderSettingsDto clean = new StorageFolderSettingsDto
        {
            HomeFolderPattern = CleanPath(request.HomeFolderPattern),
            PublicFolder = CleanPath(request.PublicFolder),
            DefaultUser = (request.DefaultUser ?? string.Empty).Trim(),
            CheckRights = request.CheckRights,
            // A full path in the storage's own form, so only the spaces at either end are taken off.
            Root = (request.Root ?? string.Empty).Trim(),
        };

        List<StorageMappedFolderDto>? mapped = request.MappedFolders;
        if (mapped != null)
        {
            for (int i = 0; i < mapped.Count; i++)
            {
                if (mapped[i] == null)
                {
                    continue;
                }

                string name = (mapped[i].Name ?? string.Empty).Trim();
                string path = CleanPath(mapped[i].Path);
                if (name.Length == 0 && path.Length == 0)
                {
                    continue;
                }

                clean.MappedFolders.Add(new StorageMappedFolderDto { Name = name, Path = path });
            }
        }

        List<string>? groups = request.DefaultUserGroups;
        if (groups != null)
        {
            for (int i = 0; i < groups.Count; i++)
            {
                string group = (groups[i] ?? string.Empty).Trim();
                if (group.Length > 0)
                {
                    clean.DefaultUserGroups.Add(group);
                }
            }
        }

        return clean;
    }

    private static string CleanPath(string? path)
    {
        return (path ?? string.Empty).Trim().Replace('\\', '/').Trim('/');
    }

    // Null when the settings are good, else what is wrong, in words the admin page can show.
    private static string? Check(StorageFolderSettingsDto settings, Target target)
    {
        if (settings.HomeFolderPattern.Length > 0
            && settings.HomeFolderPattern.IndexOf(StorageFolderSettings.UserToken, StringComparison.OrdinalIgnoreCase) < 0)
        {
            return "The home folder pattern must contain " + StorageFolderSettings.UserToken + ", which stands for the user name.";
        }

        // The pattern is checked with a user name put in, the way the servers use it.
        string? problem = CheckPath("The home folder pattern", settings.HomeFolderPattern.Replace(StorageFolderSettings.UserToken, "user", StringComparison.OrdinalIgnoreCase), target);
        if (problem != null)
        {
            return problem;
        }

        problem = CheckPath("The public folder", settings.PublicFolder, target);
        if (problem != null)
        {
            return problem;
        }

        // The names a TNFS client sees at the top: home and public when set, then each mapped folder.
        List<string> shown = new List<string>();
        if (settings.HomeFolderPattern.Length > 0)
        {
            shown.Add("home");
        }

        if (settings.PublicFolder.Length > 0)
        {
            shown.Add("public");
        }

        for (int i = 0; i < settings.MappedFolders.Count; i++)
        {
            StorageMappedFolderDto mapped = settings.MappedFolders[i];
            if (mapped.Name.Length == 0)
            {
                return "The mapped folder for '" + mapped.Path + "' has no name.";
            }

            if (mapped.Name.IndexOf('/') >= 0 || mapped.Name.IndexOf('\\') >= 0 || mapped.Name == "." || mapped.Name == "..")
            {
                return "The mapped folder name '" + mapped.Name + "' must be one folder name, with no slashes.";
            }

            if (mapped.Path.Length == 0)
            {
                return "The mapped folder '" + mapped.Name + "' has no folder.";
            }

            for (int j = 0; j < shown.Count; j++)
            {
                if (string.Equals(shown[j], mapped.Name, StringComparison.OrdinalIgnoreCase))
                {
                    return "The name '" + mapped.Name + "' is used twice; every shown folder needs its own name (home and public included).";
                }
            }

            shown.Add(mapped.Name);
            problem = CheckPath("The mapped folder '" + mapped.Name + "'", mapped.Path, target);
            if (problem != null)
            {
                return problem;
            }
        }

        for (int i = 0; i < settings.DefaultUserGroups.Count; i++)
        {
            for (int j = 0; j < i; j++)
            {
                if (string.Equals(settings.DefaultUserGroups[i], settings.DefaultUserGroups[j], StringComparison.OrdinalIgnoreCase))
                {
                    return "The group '" + settings.DefaultUserGroups[i] + "' is listed twice.";
                }
            }
        }

        return null;
    }

    // A path must be relative and stay inside every folder a server serves from this storage: for the shared
    // storage the TNFS served folder and the Econet root, as their settings files name them; for a volume or
    // a disc on a folder of this computer, that folder. The check is the one the servers use themselves
    // (PathValidator: by text, then following links on the host disk).
    private static string? CheckPath(string what, string path, Target target)
    {
        if (path.Length == 0)
        {
            return null;
        }

        if (Path.IsPathRooted(path) || path.IndexOf(':') >= 0)
        {
            return what + " must be a folder inside the served folder, not a full path.";
        }

        string[] parts = path.Split('/');
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] == "..")
            {
                return what + " must stay inside the served folder; '..' is not allowed.";
            }
        }

        List<string> served = target.Served;
        for (int i = 0; i < served.Count; i++)
        {
            if (!PathValidator.IsPathSafe(path, served[i], target.PathBackend))
            {
                return what + " leads outside the served folder " + served[i] + ".";
            }
        }

        return null;
    }

    private List<string> SharedServedFolders()
    {
        List<string> served = new List<string>();
        if (_live != null && _live.UsesLayout())
        {
            // The storage's one root (FileSystem:Root) is the folder every server serves.
            served.Add(_live.Root!.Trim());
            return served;
        }

        TnfsServerConfiguration tnfs = ProtocolConfigurationLoader.ReadSettingsFile(
            _dataPath, ProtocolConfigurationLoader.TnfsConfigurationFileName, TnfsServerConfiguration.GetDefault);
        if (!string.IsNullOrWhiteSpace(tnfs.RootDirectory))
        {
            served.Add(tnfs.RootDirectory);
        }

        EconetServerConfiguration econet = ProtocolConfigurationLoader.ReadSettingsFile(
            _dataPath, ProtocolConfigurationLoader.EconetConfigurationFileName, EconetServerConfiguration.GetDefault);
        if (!string.IsNullOrWhiteSpace(econet.RootDirectory))
        {
            served.Add(econet.RootDirectory);
        }

        return served;
    }

    // The settings in use: the running servers' object when there is one, otherwise the file.
    private StorageFolderSettingsDto Current(Target target)
    {
        StorageFolderSettings? running = target.Kind == TargetKind.Shared
            ? _live
            : target.Kind == TargetKind.CosmosPack ? _packs?.FolderSettings(target.Id) : _registry?.Find(target.Id);
        if (running != null)
        {
            return ToDto(running);
        }

        return ToDto(target.Stored ?? new StorageFolderSettings());
    }

    private static StorageFolderSettingsDto ToDto(StorageFolderSettings settings)
    {
        StorageFolderSettingsDto dto = new StorageFolderSettingsDto
        {
            HomeFolderPattern = settings.HomeFolderPattern ?? string.Empty,
            PublicFolder = settings.PublicFolder ?? string.Empty,
            DefaultUser = settings.DefaultUser ?? string.Empty,
            CheckRights = settings.CheckRights,
            Root = settings.Root ?? string.Empty,
        };

        List<StorageMappedFolder>? mapped = settings.MappedFolders;
        if (mapped != null)
        {
            for (int i = 0; i < mapped.Count; i++)
            {
                dto.MappedFolders.Add(new StorageMappedFolderDto { Name = mapped[i].Name, Path = mapped[i].Path });
            }
        }

        List<string>? groups = settings.DefaultUserGroups;
        if (groups != null)
        {
            for (int i = 0; i < groups.Count; i++)
            {
                dto.DefaultUserGroups.Add(groups[i]);
            }
        }

        return dto;
    }

    // Empty values become null and empty lists become null, the same as the host reading a file without them.
    private static StorageFolderSettings ToSettings(StorageFolderSettingsDto dto)
    {
        StorageFolderSettings settings = new StorageFolderSettings
        {
            HomeFolderPattern = dto.HomeFolderPattern.Length > 0 ? dto.HomeFolderPattern : null,
            PublicFolder = dto.PublicFolder.Length > 0 ? dto.PublicFolder : null,
            DefaultUser = dto.DefaultUser.Length > 0 ? dto.DefaultUser : null,
            CheckRights = dto.CheckRights,

            // Saved by an admin after the 2026-12-01 update, so an off stays off when read back.
            CheckRightsChosen = true,
            Root = dto.Root.Length > 0 ? dto.Root : null,
        };

        if (dto.MappedFolders.Count > 0)
        {
            List<StorageMappedFolder> mapped = new List<StorageMappedFolder>(dto.MappedFolders.Count);
            for (int i = 0; i < dto.MappedFolders.Count; i++)
            {
                mapped.Add(new StorageMappedFolder { Name = dto.MappedFolders[i].Name, Path = dto.MappedFolders[i].Path });
            }

            settings.MappedFolders = mapped;
        }

        if (dto.DefaultUserGroups.Count > 0)
        {
            settings.DefaultUserGroups = new List<string>(dto.DefaultUserGroups);
        }

        return settings;
    }

    // The FileSystem:Folders object as the host reads it; an empty value is left out.
    private static JsonObject ToJson(StorageFolderSettingsDto settings)
    {
        JsonObject folders = new JsonObject();
        if (settings.HomeFolderPattern.Length > 0)
        {
            folders["HomeFolderPattern"] = settings.HomeFolderPattern;
        }

        if (settings.PublicFolder.Length > 0)
        {
            folders["PublicFolder"] = settings.PublicFolder;
        }

        if (settings.MappedFolders.Count > 0)
        {
            JsonArray mapped = new JsonArray();
            for (int i = 0; i < settings.MappedFolders.Count; i++)
            {
                mapped.Add(new JsonObject { ["Name"] = settings.MappedFolders[i].Name, ["Path"] = settings.MappedFolders[i].Path });
            }

            folders["MappedFolders"] = mapped;
        }

        if (settings.DefaultUser.Length > 0)
        {
            folders["DefaultUser"] = settings.DefaultUser;
        }

        if (settings.DefaultUserGroups.Count > 0)
        {
            JsonArray groups = new JsonArray();
            for (int i = 0; i < settings.DefaultUserGroups.Count; i++)
            {
                groups.Add(settings.DefaultUserGroups[i]);
            }

            folders["DefaultUserGroups"] = groups;
        }

        // On is the default (since 2026-12-01), so only off is written, with the mark that an admin chose
        // it after the update (a false without the mark is from an earlier version and is ignored).
        if (!settings.CheckRights)
        {
            folders["CheckRights"] = false;
            folders["CheckRightsChosen"] = true;
        }

        return folders;
    }

    private JsonObject Load()
    {
        if (!System.IO.File.Exists(_filePath))
        {
            return new JsonObject();
        }

        JsonNode? node = JsonNode.Parse(System.IO.File.ReadAllText(_filePath),
            documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return node as JsonObject ?? new JsonObject();
    }

    private static JsonObject Child(JsonObject parent, string name)
    {
        if (parent[name] is JsonObject existing)
        {
            return existing;
        }

        JsonObject made = new JsonObject();
        parent[name] = made;
        return made;
    }

    private static string Text(JsonObject? parent, string name, string fallback)
    {
        JsonNode? node = parent?[name];
        return node is JsonValue value && value.TryGetValue(out string? text) && text != null ? text : fallback;
    }

    private enum TargetKind
    {
        Shared,
        Mount,
        EconetDisc,
        CosmosPack,
    }

    // One storage as the list shows it, with what a save needs: where its settings are kept, what they
    // are in the file, and the folders of this computer its paths must stay inside.
    private sealed class Target
    {
        public TargetKind Kind { get; set; }

        public string Id { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public string Backend { get; set; } = string.Empty;

        public string UsedBy { get; set; } = string.Empty;

        public StorageFolderSettings? Stored { get; set; }

        public List<string> Served { get; set; } = new List<string>();

        public IFileSystemBackend? PathBackend { get; set; }

        public string PackName { get; set; } = string.Empty;
    }
}
