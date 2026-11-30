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
/// The folder settings of a storage (the FileSystem:Folders keys): the home folder pattern, the public
/// folder, the mapped folders and the default user. Admin only, like every controller here (the fallback
/// policy in ManagementApiExtensions).
/// </summary>
/// <remarks>
/// Today only the shared storage (the one FileSystem:Backend sets up) has these settings, so the list has
/// one entry, with the id "shared". A save is written to appsettings.json in the program's folder, the
/// file the host reads them from at start, keeping every other key; and it is copied into the settings
/// object the running servers hold, so every new TNFS mount and every new Econet login uses it straight
/// away. A client already connected keeps the folders it got.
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

    /// <summary>
    /// Creates the controller.
    /// </summary>
    /// <param name="environment">
    /// The host, whose content folder holds appsettings.json (the same folder the host reads it from).
    /// </param>
    /// <param name="live">
    /// The settings object the running servers hold, or null when the host registered none.
    /// </param>
    /// <param name="backend">
    /// The shared storage, used to check that a path stays inside a served folder; null checks on the host disk.
    /// </param>
    /// <param name="folder">
    /// Tests pass a temp folder for appsettings.json here; it wins over <paramref name="environment"/>.
    /// </param>
    /// <param name="dataPath">
    /// RetroServer's data folder, where tnfs-config.json and econet-config.json name the served folders.
    /// Null means the real one; tests pass a temp folder.
    /// </param>
    public StorageFoldersController(
        IHostEnvironment? environment = null,
        StorageFolderSettings? live = null,
        IFileSystemBackend? backend = null,
        string? folder = null,
        string? dataPath = null)
    {
        string root = folder ?? environment?.ContentRootPath ?? AppContext.BaseDirectory;
        _filePath = Path.Combine(root, "appsettings.json");
        _dataPath = dataPath ?? PathHelper.GetRetroFSPath();
        _live = live;
        _backend = backend;
    }

    /// <summary>
    /// Lists the storages that have folder settings.
    /// </summary>
    /// <returns>
    /// One entry per storage; today only the shared storage.
    /// </returns>
    [HttpGet]
    public ActionResult<ApiResponse<List<StorageFolderStorageDto>>> GetStorages()
    {
        JsonObject root = Load();
        StorageFolderStorageDto shared = new StorageFolderStorageDto
        {
            Id = SharedStorageId,
            Name = "Shared storage",
            Backend = Text(root["FileSystem"] as JsonObject, "Backend", "Local"),
            UsedBy = "TNFS, and Econet when it serves the shared storage rather than a disc of its own",
            HasFolders = ToSettings(Current(root)).HasFolders(),
        };

        List<StorageFolderStorageDto> list = new List<StorageFolderStorageDto> { shared };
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
        if (!IsKnown(id))
        {
            return NotFound(ApiResponse<StorageFolderSettingsDto>.Fail("There is no storage '" + id + "'."));
        }

        return Ok(ApiResponse<StorageFolderSettingsDto>.Ok(Current(Load())));
    }

    /// <summary>
    /// Saves the folder settings of a storage, into appsettings.json and into the running servers.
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
        if (!IsKnown(id))
        {
            return NotFound(ApiResponse<StorageFolderSettingsDto>.Fail("There is no storage '" + id + "'."));
        }

        if (request == null)
        {
            return BadRequest(ApiResponse<StorageFolderSettingsDto>.Fail("No settings were sent."));
        }

        StorageFolderSettingsDto clean = Clean(request);
        string? problem = Check(clean);
        if (problem != null)
        {
            return BadRequest(ApiResponse<StorageFolderSettingsDto>.Fail(problem));
        }

        lock (SaveLock)
        {
            JsonObject root = Load();
            Child(root, "FileSystem")["Folders"] = ToJson(clean);
            System.IO.File.WriteAllText(_filePath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

            if (_live != null)
            {
                StorageFolderSettings fresh = ToSettings(clean);

                // Each value is replaced whole (the lists are new lists), so a server reading at the same
                // time sees the old value or the new one, never half of one.
                _live.HomeFolderPattern = fresh.HomeFolderPattern;
                _live.PublicFolder = fresh.PublicFolder;
                _live.MappedFolders = fresh.MappedFolders;
                _live.DefaultUserGroups = fresh.DefaultUserGroups;
                _live.DefaultUser = fresh.DefaultUser;
            }
        }

        return Ok(ApiResponse<StorageFolderSettingsDto>.Ok(clean, "Saved. New TNFS mounts and Econet logins use it now; connected clients keep their folders until they connect again."));
    }

    private static bool IsKnown(string id)
    {
        return string.Equals(id, SharedStorageId, StringComparison.OrdinalIgnoreCase);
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
    private string? Check(StorageFolderSettingsDto settings)
    {
        if (settings.HomeFolderPattern.Length > 0
            && settings.HomeFolderPattern.IndexOf(StorageFolderSettings.UserToken, StringComparison.OrdinalIgnoreCase) < 0)
        {
            return "The home folder pattern must contain " + StorageFolderSettings.UserToken + ", which stands for the user name.";
        }

        // The pattern is checked with a user name put in, the way the servers use it.
        string? problem = CheckPath("The home folder pattern", settings.HomeFolderPattern.Replace(StorageFolderSettings.UserToken, "user", StringComparison.OrdinalIgnoreCase));
        if (problem != null)
        {
            return problem;
        }

        problem = CheckPath("The public folder", settings.PublicFolder);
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
            problem = CheckPath("The mapped folder '" + mapped.Name + "'", mapped.Path);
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

    // A path must be relative and stay inside every folder a server serves from this storage: the TNFS
    // served folder and the Econet root, as their settings files name them. The check is the one the
    // servers use themselves (PathValidator: by text, then following links on the host disk).
    private string? CheckPath(string what, string path)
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

        List<string> served = ServedFolders();
        for (int i = 0; i < served.Count; i++)
        {
            if (!PathValidator.IsPathSafe(path, served[i], _backend))
            {
                return what + " leads outside the served folder " + served[i] + ".";
            }
        }

        return null;
    }

    private List<string> ServedFolders()
    {
        List<string> served = new List<string>();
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
    private StorageFolderSettingsDto Current(JsonObject root)
    {
        if (_live != null)
        {
            return ToDto(_live);
        }

        IConfiguration read = new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(root.ToJsonString())))
            .Build();
        return ToDto(RetroServerHostingExtensions.ReadFolderSettings(read));
    }

    private static StorageFolderSettingsDto ToDto(StorageFolderSettings settings)
    {
        StorageFolderSettingsDto dto = new StorageFolderSettingsDto
        {
            HomeFolderPattern = settings.HomeFolderPattern ?? string.Empty,
            PublicFolder = settings.PublicFolder ?? string.Empty,
            DefaultUser = settings.DefaultUser ?? string.Empty,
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
}
