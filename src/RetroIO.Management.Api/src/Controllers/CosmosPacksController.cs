//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using RetroIO.Management.Contracts;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Storage.Utilities;

namespace RetroIO.Management.Api.Controllers;

/// <summary>
/// The packs of the COSMOS file server (*FA-SERVER on RetroServer's XMSG node): list, add, remove,
/// rename, read-only and security. Admin only, like every controller here (the fallback policy in
/// ManagementApiExtensions).
/// </summary>
/// <remarks>
/// Every change reaches the running file server at once: a client's next request sees it. Every pack
/// but the one made from the file server's own storage setting is also saved in the Packs list of
/// xmsgnode-config.json, so it comes back after a restart. When the file server is off there is no
/// pack list, and every call answers 404 saying so.
/// </remarks>
[ApiController]
[Route("api/v1/cosmos-packs")]
public class CosmosPacksController : ControllerBase
{
    /// <summary>
    /// The answer when the file server is not running.
    /// </summary>
    internal const string FileServerOff = "The COSMOS file server is not running, so there are no packs. Switch it on in the XMSG node settings and restart.";

    // Two saves at once must not mix their lists in the file.
    private static readonly object SaveLock = new object();

    private readonly CosmosPackHost? _host;
    private readonly string _dataPath;

    /// <summary>
    /// Creates the controller.
    /// </summary>
    /// <param name="host">
    /// The live packs; null, or no packs, when the file server is off.
    /// Asked for the packs as they are now each time a request makes the controller, so a file server switched on or off
    /// while RetroServer runs is seen at once.
    /// </param>
    /// <param name="dataPath">
    /// The data folder holding xmsgnode-config.json; null means the real one. Tests pass a temp folder.
    /// </param>
    public CosmosPacksController(CosmosPackHostSlot? host = null, string? dataPath = null)
    {
        _host = host?.Current;
        _dataPath = dataPath ?? PathHelper.GetRetroFSPath();
    }

    /// <summary>
    /// Lists the packs.
    /// </summary>
    /// <returns>
    /// The packs in the order the file server holds them; the first is the default.
    /// </returns>
    [HttpGet]
    public ActionResult<ApiResponse<List<CosmosPackDto>>> GetPacks()
    {
        if (_host == null)
        {
            return NotFound(ApiResponse<List<CosmosPackDto>>.Fail(FileServerOff));
        }

        return Ok(ApiResponse<List<CosmosPackDto>>.Ok(ToDtos(_host.List())));
    }

    /// <summary>
    /// Adds a pack: a folder, a SINTRAN image or a Norsk Data archive image.
    /// </summary>
    /// <param name="request">
    /// The pack setting.
    /// </param>
    /// <returns>
    /// The packs after the change; 409 when the name is taken, 404 for an unknown archive MD5, 400 when
    /// it cannot be opened.
    /// </returns>
    [HttpPost]
    public ActionResult<ApiResponse<List<CosmosPackDto>>> AddPack([FromBody] CosmosPackAddRequest request)
    {
        if (_host == null)
        {
            return NotFound(ApiResponse<List<CosmosPackDto>>.Fail(FileServerOff));
        }

        if (request == null)
        {
            return BadRequest(ApiResponse<List<CosmosPackDto>>.Fail("No pack was sent."));
        }

        XmsgPackSetting setting = new XmsgPackSetting
        {
            Folder = Clean(request.Folder),
            Image = Clean(request.Image),
            ArchiveMd5 = Clean(request.ArchiveMd5),
            ReadOnly = request.ReadOnly,
            NameOverride = Clean(request.NameOverride),
            Security = request.Security,
        };
        return Answer(this, _host, _dataPath, _host.Add(setting, out string message), message, "Added.");
    }

    /// <summary>
    /// Removes a pack and closes its folder or image.
    /// </summary>
    /// <param name="name">
    /// The pack name.
    /// </param>
    /// <returns>
    /// The packs after the change, or 404 for an unknown pack.
    /// </returns>
    [HttpDelete("{name}")]
    public ActionResult<ApiResponse<List<CosmosPackDto>>> RemovePack(string name)
    {
        if (_host == null)
        {
            return NotFound(ApiResponse<List<CosmosPackDto>>.Fail(FileServerOff));
        }

        return Answer(this, _host, _dataPath, _host.Remove(name), "There is no pack named " + name + ".", "Removed.");
    }

    /// <summary>
    /// Renames a pack (sets its name override).
    /// </summary>
    /// <param name="name">
    /// The pack's current name.
    /// </param>
    /// <param name="request">
    /// The new name.
    /// </param>
    /// <returns>
    /// The packs after the change; 409 when the name is taken, 404 for an unknown pack.
    /// </returns>
    [HttpPut("{name}/name")]
    public ActionResult<ApiResponse<List<CosmosPackDto>>> RenamePack(string name, [FromBody] CosmosPackRenameRequest request)
    {
        if (_host == null)
        {
            return NotFound(ApiResponse<List<CosmosPackDto>>.Fail(FileServerOff));
        }

        if (request == null || string.IsNullOrWhiteSpace(request.NewName))
        {
            return BadRequest(ApiResponse<List<CosmosPackDto>>.Fail("A pack needs a name."));
        }

        return Answer(this, _host, _dataPath, _host.Change(name, request.NewName, null, null, out string message), message, "Renamed.");
    }

    /// <summary>
    /// Makes a pack read-only or writable.
    /// </summary>
    /// <param name="name">
    /// The pack name.
    /// </param>
    /// <param name="request">
    /// The new setting.
    /// </param>
    /// <returns>
    /// The packs after the change; 400 for a packed or archive image made writable, 404 for an unknown pack.
    /// </returns>
    [HttpPut("{name}/read-only")]
    public ActionResult<ApiResponse<List<CosmosPackDto>>> SetReadOnly(string name, [FromBody] CosmosPackReadOnlyRequest request)
    {
        if (_host == null)
        {
            return NotFound(ApiResponse<List<CosmosPackDto>>.Fail(FileServerOff));
        }

        if (request == null)
        {
            return BadRequest(ApiResponse<List<CosmosPackDto>>.Fail("No setting was sent."));
        }

        return Answer(this, _host, _dataPath, _host.Change(name, null, request.ReadOnly, null, out string message), message, "Changed.");
    }

    /// <summary>
    /// Turns a pack's security on or off.
    /// </summary>
    /// <param name="name">
    /// The pack name.
    /// </param>
    /// <param name="request">
    /// The new setting.
    /// </param>
    /// <returns>
    /// The packs after the change, or 404 for an unknown pack.
    /// </returns>
    [HttpPut("{name}/security")]
    public ActionResult<ApiResponse<List<CosmosPackDto>>> SetSecurity(string name, [FromBody] CosmosPackSecurityRequest request)
    {
        if (_host == null)
        {
            return NotFound(ApiResponse<List<CosmosPackDto>>.Fail(FileServerOff));
        }

        if (request == null)
        {
            return BadRequest(ApiResponse<List<CosmosPackDto>>.Fail("No setting was sent."));
        }

        return Answer(this, _host, _dataPath, _host.Change(name, null, null, request.Security, out string message), message, "Changed.");
    }

    /// <summary>
    /// Lists every file of every user of a pack, in the same shape as the files of an archive record.
    /// </summary>
    /// <param name="name">
    /// The pack name.
    /// </param>
    /// <returns>
    /// The files; 404 for an unknown pack. Created and last-read times and the checksum are empty: the
    /// pack's storage does not give them. Pages are worked out from the size (2048 bytes a page).
    /// </returns>
    [HttpGet("{name}/listing")]
    public ActionResult<ApiResponse<List<NdfsFileDto>>> ListFiles(string name)
    {
        if (_host == null)
        {
            return NotFound(ApiResponse<List<NdfsFileDto>>.Fail(FileServerOff));
        }

        List<CosmosPackFile>? files = _host.ListFiles(name);
        if (files == null)
        {
            return NotFound(ApiResponse<List<NdfsFileDto>>.Fail("There is no pack named " + name + "."));
        }

        List<NdfsFileDto> list = new List<NdfsFileDto>(files.Count);
        for (int i = 0; i < files.Count; i++)
        {
            CosmosPackFile f = files[i];
            list.Add(new NdfsFileDto
            {
                Name = f.Name,
                Type = f.Type,
                Pages = (int)((f.Bytes + 2047) / 2048),
                Bytes = f.Bytes,
                User = f.User,
                LastWritten = f.ModifiedUtc.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
            });
        }

        return Ok(ApiResponse<List<NdfsFileDto>>.Ok(list));
    }

    /// <summary>
    /// Reads one file of a mounted pack.
    /// </summary>
    /// <param name="name">
    /// The pack name.
    /// </param>
    /// <param name="user">
    /// The SINTRAN user the file belongs to.
    /// </param>
    /// <param name="file">
    /// The file name with its type, for example HELLO:SYMB (query name "name").
    /// </param>
    /// <returns>
    /// The bytes; 400 when user or name is missing; 404 for an unknown pack, user or file; 413 for a
    /// file over <see cref="FileContentDto.MaxBytes"/>.
    /// </returns>
    [HttpGet("{name}/files")]
    public ActionResult<ApiResponse<FileContentDto>> ReadFile([FromRoute] string name, [FromQuery] string? user, [FromQuery(Name = "name")] string? file)
    {
        if (_host == null)
        {
            return NotFound(ApiResponse<FileContentDto>.Fail(FileServerOff));
        }

        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(file))
        {
            return BadRequest(ApiResponse<FileContentDto>.Fail("Say which file to read: both user and name are needed."));
        }

        CosmosFileReadResult result = _host.ReadFile(name, user, file, FileContentDto.MaxBytes, out byte[]? bytes, out string message);
        return ArchiveController.FileAnswer(this, result, bytes, user, file, message);
    }

    /// <summary>
    /// Turns a pack change into an answer, and saves the packs when it worked.
    /// </summary>
    /// <param name="controller">
    /// The controller answering.
    /// </param>
    /// <param name="host">
    /// The live packs.
    /// </param>
    /// <param name="dataPath">
    /// The data folder holding xmsgnode-config.json.
    /// </param>
    /// <param name="result">
    /// How the change went.
    /// </param>
    /// <param name="message">
    /// What went wrong, in plain words.
    /// </param>
    /// <param name="done">
    /// The message when it worked.
    /// </param>
    /// <returns>
    /// 200 with the packs, 404, 409 or 400.
    /// </returns>
    internal static ActionResult<ApiResponse<List<CosmosPackDto>>> Answer(
        ControllerBase controller, CosmosPackHost host, string dataPath, CosmosPackResult result, string message, string done)
    {
        if (result == CosmosPackResult.NotFound)
        {
            return controller.NotFound(ApiResponse<List<CosmosPackDto>>.Fail(message));
        }

        if (result == CosmosPackResult.Clash)
        {
            return controller.Conflict(ApiResponse<List<CosmosPackDto>>.Fail(message));
        }

        if (result == CosmosPackResult.Refused)
        {
            // A failed reopen takes the pack off, so the file is saved for that case too.
            Save(host, dataPath);
            return controller.BadRequest(ApiResponse<List<CosmosPackDto>>.Fail(message));
        }

        Save(host, dataPath);
        return controller.Ok(ApiResponse<List<CosmosPackDto>>.Ok(ToDtos(host.List()), done));
    }

    /// <summary>
    /// Writes the saved packs into the Packs list of xmsgnode-config.json, keeping every other setting.
    /// </summary>
    /// <param name="host">
    /// The live packs.
    /// </param>
    /// <param name="dataPath">
    /// The data folder holding the file.
    /// </param>
    internal static void Save(CosmosPackHost host, string dataPath)
    {
        lock (SaveLock)
        {
            XmsgNodeServerConfiguration config = ProtocolConfigurationLoader.ReadSettingsFile(
                dataPath, ProtocolConfigurationLoader.XmsgNodeConfigurationFileName, XmsgNodeServerConfiguration.GetDefault);
            config.Packs = host.Settings();
            ProtocolConfigurationLoader.SaveSettingsFile(dataPath, ProtocolConfigurationLoader.XmsgNodeConfigurationFileName, config);
        }
    }

    private static List<CosmosPackDto> ToDtos(List<CosmosPackInfo> packs)
    {
        List<CosmosPackDto> list = new List<CosmosPackDto>(packs.Count);
        for (int i = 0; i < packs.Count; i++)
        {
            CosmosPackInfo p = packs[i];
            list.Add(new CosmosPackDto
            {
                Name = p.Name,
                Kind = p.Kind,
                Source = p.Source,
                ReadOnly = p.ReadOnly,
                AlwaysReadOnly = p.AlwaysReadOnly,
                Security = p.Security,
                IsDefault = p.IsDefault,
                Saved = p.Saved,
            });
        }

        return list;
    }

    private static string? Clean(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
