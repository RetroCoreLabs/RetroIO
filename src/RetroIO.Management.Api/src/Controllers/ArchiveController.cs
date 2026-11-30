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
/// The Norsk Data software archive: search its catalogue, and mount an image as a COSMOS pack by its
/// MD5. Admin only, like every controller here (the fallback policy in ManagementApiExtensions).
/// </summary>
/// <remarks>
/// The catalogue is read once from the archive and kept. A mounted image is downloaded once into the
/// image cache, checked against its MD5, and served read-only; it is saved in the Packs list of
/// xmsgnode-config.json like any other pack.
/// </remarks>
[ApiController]
[Route("api/v1/archive")]
public class ArchiveController : ControllerBase
{
    private readonly CosmosPackHost? _host;
    private readonly string _dataPath;

    /// <summary>
    /// Creates the controller.
    /// </summary>
    /// <param name="host">
    /// The live packs, which hold the archive client; null when the COSMOS file server is off.
    /// </param>
    /// <param name="dataPath">
    /// The data folder holding xmsgnode-config.json; null means the real one. Tests pass a temp folder.
    /// </param>
    public ArchiveController(CosmosPackHost? host = null, string? dataPath = null)
    {
        _host = host;
        _dataPath = dataPath ?? PathHelper.GetRetroFSPath();
    }

    /// <summary>
    /// Searches the archive: every image whose id, pack name, image name or product holds the text,
    /// without regard to case.
    /// </summary>
    /// <param name="text">
    /// The text to look for; empty gives every image.
    /// </param>
    /// <param name="ct">
    /// Stops the download.
    /// </param>
    /// <returns>
    /// The matching images; 502 when the archive cannot be read.
    /// </returns>
    [HttpGet("search")]
    public async Task<ActionResult<ApiResponse<List<ArchiveImageDto>>>> Search([FromQuery] string? text, CancellationToken ct)
    {
        NdArchiveClient? archive = _host?.Archive;
        if (archive == null)
        {
            return NotFound(ApiResponse<List<ArchiveImageDto>>.Fail(CosmosPacksController.FileServerOff));
        }

        IReadOnlyList<NdArchiveImage> found;
        try
        {
            found = await archive.SearchAsync(text, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException || e is InvalidDataException || e is IOException)
        {
            return StatusCode(502, ApiResponse<List<ArchiveImageDto>>.Fail("The Norsk Data archive could not be read: " + e.Message));
        }

        List<ArchiveImageDto> list = new List<ArchiveImageDto>(found.Count);
        for (int i = 0; i < found.Count; i++)
        {
            NdArchiveImage image = found[i];
            list.Add(new ArchiveImageDto
            {
                Md5 = image.Md5,
                Id = image.Id,
                PackName = image.PackName,
                ImageName = image.ImageName,
                Product = image.Product,
                SizeBytes = image.SizeBytes,
                Kind = image.Kind,
            });
        }

        return Ok(ApiResponse<List<ArchiveImageDto>>.Ok(list));
    }

    /// <summary>
    /// Mounts an archive image as a pack of the COSMOS file server, read-only.
    /// </summary>
    /// <param name="md5">
    /// The image's MD5 from the search.
    /// </param>
    /// <param name="request">
    /// The pack name and security setting; may be left out.
    /// </param>
    /// <returns>
    /// The packs after the change; 404 for an unknown MD5, 409 when the name is taken, 400 when the
    /// image cannot be fetched or opened.
    /// </returns>
    [HttpPost("{md5}/mount")]
    public ActionResult<ApiResponse<List<CosmosPackDto>>> Mount(string md5, [FromBody] ArchiveMountRequest? request)
    {
        if (_host == null)
        {
            return NotFound(ApiResponse<List<CosmosPackDto>>.Fail(CosmosPacksController.FileServerOff));
        }

        if (string.IsNullOrWhiteSpace(md5))
        {
            return BadRequest(ApiResponse<List<CosmosPackDto>>.Fail("No MD5 was sent."));
        }

        XmsgPackSetting setting = new XmsgPackSetting
        {
            ArchiveMd5 = md5.Trim(),
            NameOverride = request == null || string.IsNullOrWhiteSpace(request.NameOverride) ? null : request.NameOverride.Trim(),
            Security = request != null && request.Security,
        };
        CosmosPackResult result = _host.Add(setting, out string message);
        return CosmosPacksController.Answer(this, _host, _dataPath, result, message, "Mounted.");
    }
}
