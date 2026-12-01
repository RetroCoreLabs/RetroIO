//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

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
/// The one-time move of today's files into the storage's shared layout (users/NAME/econet, cosmos, tnfs,
/// shared, and public). Admin only, like every controller here. Nothing here runs by itself: the move is
/// made only by a request with Apply set, and without it the request is a dry run that changes nothing.
/// </summary>
[ApiController]
[Route("api/v1/storage-layout")]
public class StorageLayoutController : ControllerBase
{
    // Two moves at once would race for the same files.
    private static readonly object MoveLock = new object();

    private readonly string _settingsFile;
    private readonly string _dataPath;
    private readonly StorageFolderSettings? _live;
    private readonly IFileSystemBackend? _backend;

    /// <summary>
    /// Creates the controller.
    /// </summary>
    /// <param name="environment">
    /// The host, whose content folder holds appsettings.json.
    /// </param>
    /// <param name="live">
    /// The settings the running servers hold for the shared storage, or null.
    /// </param>
    /// <param name="backend">
    /// The shared storage, or null when the host registered none.
    /// </param>
    /// <param name="folder">
    /// Tests pass a temp folder for appsettings.json here; it wins over <paramref name="environment"/>.
    /// </param>
    /// <param name="dataPath">
    /// RetroServer's data folder, where tnfs-config.json, econet-config.json and xmsgnode-config.json are.
    /// Null means the real one; tests pass a temp folder.
    /// </param>
    public StorageLayoutController(
        IHostEnvironment? environment = null,
        StorageFolderSettings? live = null,
        IFileSystemBackend? backend = null,
        string? folder = null,
        string? dataPath = null)
    {
        string root = folder ?? environment?.ContentRootPath ?? AppContext.BaseDirectory;
        _settingsFile = Path.Combine(root, "appsettings.json");
        _dataPath = dataPath ?? PathHelper.GetRetroFSPath();
        _live = live;
        _backend = backend;
    }

    /// <summary>
    /// Lists, or makes, the moves of today's files into the shared layout.
    /// </summary>
    /// <param name="request">
    /// Whether to make the moves (false: a dry run) and the root to move into.
    /// </param>
    /// <returns>
    /// Every file and folder looked at, moved or not with the reason; 400 when no root is known or there
    /// is no shared storage.
    /// </returns>
    [HttpPost("move")]
    public ActionResult<ApiResponse<StorageLayoutMoveResultDto>> Move([FromBody] StorageLayoutMoveRequest? request)
    {
        StorageLayoutMoveRequest asked = request ?? new StorageLayoutMoveRequest();
        if (_backend == null)
        {
            return BadRequest(ApiResponse<StorageLayoutMoveResultDto>.Fail("There is no shared storage to move files on."));
        }

        string root = (asked.Root ?? string.Empty).Trim();
        if (root.Length == 0)
        {
            root = SavedRoot();
        }

        if (root.Length == 0)
        {
            return BadRequest(ApiResponse<StorageLayoutMoveResultDto>.Fail(
                "No root is known: set Root in the request, or save the shared storage's Root (FileSystem:Root) first."));
        }

        StorageLayoutSources sources = Sources();
        StorageLayoutMoveResultDto result = new StorageLayoutMoveResultDto { Applied = asked.Apply, Root = root };
        lock (MoveLock)
        {
            List<StorageLayoutMoveItem> plan = StorageLayoutMove.Plan(_backend, root, sources);
            if (asked.Apply)
            {
                StorageLayoutMove.Apply(_backend, plan);
            }

            for (int i = 0; i < plan.Count; i++)
            {
                StorageLayoutMoveItem item = plan[i];
                result.Items.Add(new StorageLayoutMoveItemDto
                {
                    Server = item.Server,
                    From = item.From,
                    To = item.To,
                    NotMovedBecause = item.NotMovedBecause ?? string.Empty,
                    Done = item.Done,
                });
                if (item.NotMovedBecause == null)
                {
                    result.MoveCount++;
                }
                else
                {
                    result.NotMovedCount++;
                }
            }
        }

        string message = asked.Apply
            ? "Moved " + result.MoveCount + "; not moved " + result.NotMovedCount + ". Restart the server so every server uses the root."
            : "Dry run: nothing was changed. " + result.MoveCount + " would be moved, " + result.NotMovedCount + " not.";
        return Ok(ApiResponse<StorageLayoutMoveResultDto>.Ok(result, message));
    }

    // The root saved in appsettings.json (FileSystem:Root), else the one the running servers started with.
    private string SavedRoot()
    {
        if (System.IO.File.Exists(_settingsFile))
        {
            JsonNode? node = JsonNode.Parse(System.IO.File.ReadAllText(_settingsFile),
                documentOptions: new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true });
            string? saved = node?["FileSystem"]?["Root"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(saved))
            {
                return saved.Trim();
            }
        }

        return _live?.Root?.Trim() ?? string.Empty;
    }

    // Where today's files are: the saved TNFS and Econet folders, and the COSMOS folder stores.
    private StorageLayoutSources Sources()
    {
        TnfsServerConfiguration tnfs = ProtocolConfigurationLoader.ReadSettingsFile(
            _dataPath, ProtocolConfigurationLoader.TnfsConfigurationFileName, TnfsServerConfiguration.GetDefault);
        EconetServerConfiguration econet = ProtocolConfigurationLoader.ReadSettingsFile(
            _dataPath, ProtocolConfigurationLoader.EconetConfigurationFileName, EconetServerConfiguration.GetDefault);
        XmsgNodeServerConfiguration node = ProtocolConfigurationLoader.ReadSettingsFile(
            _dataPath, ProtocolConfigurationLoader.XmsgNodeConfigurationFileName, XmsgNodeServerConfiguration.GetDefault);

        StorageLayoutSources sources = new StorageLayoutSources
        {
            TnfsRoot = tnfs.RootDirectory,
            // An Econet server with discs of its own keeps them; its root is not moved.
            EconetRoot = econet.Discs == null || econet.Discs.Count == 0 ? econet.RootDirectory : null,
            Folders = _live,
        };

        // The single store, when it is a writable folder on this computer, and each folder pack.
        if (string.Equals(node.FileServerProvider, "native", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(node.FileServerUri)
            && string.IsNullOrEmpty(node.FileServerMountRef))
        {
            sources.CosmosFolders.Add(node.FileServerUri!);
        }

        for (int i = 0; i < node.Packs.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(node.Packs[i].Folder))
            {
                sources.CosmosFolders.Add(node.Packs[i].Folder!);
            }
        }

        return sources;
    }
}
