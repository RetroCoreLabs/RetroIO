//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using RetroIO.Management.Contracts;
using RetroIO.Protocols.Xmsg.Ndfs;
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
    /// The live packs, which hold the archive client; null, or no packs, when the COSMOS file server is off.
    /// Asked for the packs as they are now each time a request makes the controller, so a file server switched on or off
    /// while RetroServer runs is seen at once.
    /// </param>
    /// <param name="dataPath">
    /// The data folder holding xmsgnode-config.json; null means the real one. Tests pass a temp folder.
    /// </param>
    public ArchiveController(CosmosPackHostSlot? host = null, string? dataPath = null)
    {
        _host = host?.Current;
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
    /// Gives everything the catalogue says about one image: names, product, version, disk number,
    /// size, pages, boot format, the SINTRAN users and files, who imaged it, and its label photos.
    /// </summary>
    /// <param name="md5">
    /// The image's MD5 from the search.
    /// </param>
    /// <param name="ct">
    /// Stops the download.
    /// </param>
    /// <returns>
    /// The record; 404 for an unknown MD5; 502 when the archive cannot be read.
    /// </returns>
    [HttpGet("{md5}")]
    public async Task<ActionResult<ApiResponse<ArchiveRecordDto>>> GetRecord(string md5, CancellationToken ct)
    {
        NdArchiveClient? archive = _host?.Archive;
        if (archive == null)
        {
            return NotFound(ApiResponse<ArchiveRecordDto>.Fail(CosmosPacksController.FileServerOff));
        }

        NdArchiveImage? image;
        try
        {
            image = await archive.FindAsync(md5 ?? string.Empty, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException || e is InvalidDataException || e is IOException)
        {
            return StatusCode(502, ApiResponse<ArchiveRecordDto>.Fail("The Norsk Data archive could not be read: " + e.Message));
        }

        if (image == null)
        {
            return NotFound(ApiResponse<ArchiveRecordDto>.Fail("The Norsk Data archive has no image with MD5 " + md5 + "."));
        }

        return Ok(ApiResponse<ArchiveRecordDto>.Ok(ToRecord(archive, image)));
    }

    /// <summary>
    /// Reads one file from an archive image without mounting it. The image is downloaded and cached
    /// the same way a mount does, and checked against its MD5.
    /// </summary>
    /// <param name="md5">
    /// The image's MD5 from the search.
    /// </param>
    /// <param name="user">
    /// The SINTRAN user the file belongs to.
    /// </param>
    /// <param name="name">
    /// The file name with its type, for example HELLO:SYMB.
    /// </param>
    /// <param name="ct">
    /// Stops the download.
    /// </param>
    /// <returns>
    /// The bytes; 400 when user or name is missing; 404 for an unknown image, user or file; 413 for a
    /// file over <see cref="FileContentDto.MaxBytes"/>; 502 when the archive cannot be read.
    /// </returns>
    [HttpGet("{md5}/files")]
    public async Task<ActionResult<ApiResponse<FileContentDto>>> ReadFile(string md5, [FromQuery] string? user, [FromQuery] string? name, CancellationToken ct)
    {
        NdArchiveClient? archive = _host?.Archive;
        if (_host == null || archive == null)
        {
            return NotFound(ApiResponse<FileContentDto>.Fail(CosmosPacksController.FileServerOff));
        }

        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(name))
        {
            return BadRequest(ApiResponse<FileContentDto>.Fail("Say which file to read: both user and name are needed."));
        }

        string path;
        try
        {
            NdArchiveImage? image = await archive.FindAsync(md5 ?? string.Empty, ct).ConfigureAwait(false);
            if (image == null)
            {
                return NotFound(ApiResponse<FileContentDto>.Fail("The Norsk Data archive has no image with MD5 " + md5 + "."));
            }

            path = await archive.FetchAsync(image, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException || e is InvalidDataException || e is IOException)
        {
            return StatusCode(502, ApiResponse<FileContentDto>.Fail("The Norsk Data archive image could not be fetched: " + e.Message));
        }

        using (XmsgFileServerStore.DisposeAll owned = new XmsgFileServerStore.DisposeAll())
        {
            CosmosFileReadResult result;
            byte[]? bytes;
            string message;
            try
            {
                FaUserFolders folders = CosmosPackFiles.OpenImage(path, _host.TempCacheFolder, "archive:" + md5, owned);
                result = CosmosPackFiles.Read(folders, user, name, FileContentDto.MaxBytes, out bytes, out message);
            }
            catch (Exception e) when (e is IOException || e is InvalidOperationException || e is NotSupportedException || e is InvalidDataException)
            {
                return BadRequest(ApiResponse<FileContentDto>.Fail("The archive image could not be opened as a SINTRAN disk: " + e.Message));
            }

            return FileAnswer(this, result, bytes, user, name, message);
        }
    }

    /// <summary>
    /// Turns a file read into an answer.
    /// </summary>
    /// <param name="controller">
    /// The controller answering.
    /// </param>
    /// <param name="result">
    /// How the read went.
    /// </param>
    /// <param name="bytes">
    /// The bytes, when it worked.
    /// </param>
    /// <param name="user">
    /// The user asked for.
    /// </param>
    /// <param name="name">
    /// The file asked for.
    /// </param>
    /// <param name="message">
    /// What went wrong, in plain words.
    /// </param>
    /// <returns>
    /// 200 with the bytes, 404, 413 or 400.
    /// </returns>
    internal static ActionResult<ApiResponse<FileContentDto>> FileAnswer(
        ControllerBase controller, CosmosFileReadResult result, byte[]? bytes, string user, string name, string message)
    {
        if (result == CosmosFileReadResult.NotFound)
        {
            return controller.NotFound(ApiResponse<FileContentDto>.Fail(message));
        }

        if (result == CosmosFileReadResult.TooBig)
        {
            return controller.StatusCode(413, ApiResponse<FileContentDto>.Fail(message));
        }

        if (result != CosmosFileReadResult.Done || bytes == null)
        {
            return controller.BadRequest(ApiResponse<FileContentDto>.Fail(message));
        }

        return controller.Ok(ApiResponse<FileContentDto>.Ok(new FileContentDto
        {
            User = user.Trim(),
            Name = name.Trim(),
            Size = bytes.Length,
            Bytes = bytes,
        }));
    }

    private static ArchiveRecordDto ToRecord(NdArchiveClient archive, NdArchiveImage image)
    {
        ArchiveRecordDto record = new ArchiveRecordDto
        {
            Md5 = image.Md5,
            Id = image.Id,
            VolumeName = image.PackName,
            ImageName = image.ImageName,
            Product = image.Product,
            Version = image.Version,
            DiskNumber = image.DiskNumber,
            DiskTotal = image.DiskTotal,
            SizeBytes = image.SizeBytes,
            TotalPages = image.TotalPages,
            BootFormat = image.BootFormat,
            Kind = image.Kind,
            Contributor = image.Contributor,
            DateImaged = image.DateImaged,
        };

        for (int i = 0; i < image.Users.Count; i++)
        {
            record.Users.Add(new NdfsUserDto { Name = image.Users[i].Name, PagesUsed = image.Users[i].PagesUsed });
        }

        for (int i = 0; i < image.Files.Count; i++)
        {
            NdArchiveFile f = image.Files[i];
            record.Files.Add(new NdfsFileDto
            {
                Name = f.Name,
                Type = f.Type,
                Pages = f.Pages,
                Bytes = f.Bytes,
                User = f.User,
                Created = f.Created,
                LastRead = f.LastRead,
                LastWritten = f.LastWritten,
                ChecksumValid = f.ChecksumValid,
            });
        }

        for (int i = 0; i < image.DiskPhotos.Count; i++)
        {
            record.DiskPhotoUrls.Add(archive.UrlFor(image.DiskPhotos[i]));
        }

        for (int i = 0; i < image.SetPhotos.Count; i++)
        {
            record.SetPhotoUrls.Add(archive.UrlFor(image.SetPhotos[i]));
        }

        return record;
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
