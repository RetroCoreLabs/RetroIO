//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using RetroIO.Management.Contracts;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Management.Api.Controllers;

/// <summary>
/// Management API controller for the volume files (disk images) in the volumes directory.
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
public class VolumesController : ControllerBase
{
    private readonly VolumeFolder _volumes;
    private readonly IFileSource _source;
    private readonly ILogger<VolumesController> _logger;
    private readonly string _volumesPath;

    /// <summary>
    /// Creates the controller on the volumes folder.
    /// </summary>
    /// <param name="volumes">
    /// The volumes folder and the file source it is read from.
    /// </param>
    /// <param name="logger">
    /// The logger for error messages.
    /// </param>
    public VolumesController(VolumeFolder volumes, ILogger<VolumesController> logger)
    {
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        _source = volumes.Source;
        _logger = logger;
        _volumesPath = volumes.HostFolder;
    }

    /// <summary>
    /// Gets the volumes folder in the RetroFS data folder of this user.
    /// </summary>
    /// <returns>
    /// The folder path on this computer.
    /// </returns>
    public static string DefaultVolumesPath() => GetVolumesPath();

    /// <summary>
    /// List all volumes (disk images) in the volumes directory
    /// </summary>
    [HttpGet]
    public ActionResult<ApiResponse<VolumeListResponse>> GetVolumes()
    {
        try
        {
            // The folder is made when the source is opened (see VolumeFolder), so it is there.
            var volumes = new List<VolumeDto>();
            IReadOnlyList<FileMetadata> entries = ServedFile.Run(_source.ListAsync(_volumes.Root));

            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].IsDirectory)
                {
                    continue; // Skip directories
                }

                // Asked again for each file, as the listing was before.
                FileMetadata? fileInfo = ServedFile.Entry(_source, ServedFile.Combine(_volumes.Root, entries[i].Name));
                if (fileInfo == null || fileInfo.IsDirectory)
                {
                    continue;
                }

                string fileName = entries[i].Name;
                var fileType = GetFileType(fileName);

                volumes.Add(new VolumeDto
                {
                    Path = Path.Combine(_volumesPath, fileName),
                    Name = fileName,
                    Type = fileType,
                    Size = fileInfo.Size,
                    SizeFormatted = FormatBytes(fileInfo.Size),
                    LastModified = LocalTime(fileInfo.ModifiedTime),
                    IsDirectory = false
                });
            }

            var response = new VolumeListResponse
            {
                Volumes = volumes,
                Total = volumes.Count
            };

            return Ok(ApiResponse<VolumeListResponse>.Ok(response));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error listing volumes");
            return StatusCode(500, ApiResponse<VolumeListResponse>.Fail("Failed to list volumes"));
        }
    }

    /// <summary>
    /// Get contents of a specific directory or volume
    /// </summary>
    [HttpPost("browse")]
    public ActionResult<ApiResponse<VolumeContentsResponse>> BrowseVolume([FromBody] VolumeContentsRequest request)
    {
        try
        {
            var path = request.Path;

            // Security: Ensure path is within volumes directory
            var fullPath = Path.GetFullPath(path);
            string? sourcePath = ToSource(fullPath);
            if (sourcePath == null)
            {
                return BadRequest(ApiResponse<VolumeContentsResponse>.Fail("Invalid path", "INVALID_PATH"));
            }

            if (!ServedFile.IsFolder(_source, sourcePath))
            {
                return NotFound(ApiResponse<VolumeContentsResponse>.Fail("Directory not found", "DIRECTORY_NOT_FOUND"));
            }

            var entries = new List<VolumeEntryDto>();
            IReadOnlyList<FileMetadata> listed = ServedFile.Run(_source.ListAsync(sourcePath));

            for (int i = 0; i < listed.Count; i++)
            {
                string fileName = listed[i].Name;
                FileMetadata? entry = ServedFile.Entry(_source, ServedFile.Combine(sourcePath, fileName));
                bool isDirectory = entry != null && entry.IsDirectory;
                FileMetadata? fileInfo = isDirectory ? null : entry;

                entries.Add(new VolumeEntryDto
                {
                    Name = fileName,
                    FullPath = Path.Combine(fullPath, fileName),
                    IsDirectory = isDirectory,
                    Size = fileInfo?.Size ?? 0,
                    SizeFormatted = FormatBytes(fileInfo?.Size ?? 0),
                    LastModified = LocalTime(fileInfo?.ModifiedTime)
                });
            }

            var response = new VolumeContentsResponse
            {
                Path = fullPath,
                Entries = entries,
                Total = entries.Count
            };

            return Ok(ApiResponse<VolumeContentsResponse>.Ok(response));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error browsing volume {Path}", request.Path);
            return StatusCode(500, ApiResponse<VolumeContentsResponse>.Fail("Failed to browse volume"));
        }
    }

    /// <summary>
    /// Get volume information by path
    /// </summary>
    [HttpGet("info")]
    public ActionResult<ApiResponse<VolumeDto>> GetVolumeInfo([FromQuery] string path)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);

            // Security: Ensure path is within volumes directory
            string? sourcePath = ToSource(fullPath);
            if (sourcePath == null)
            {
                return BadRequest(ApiResponse<VolumeDto>.Fail("Invalid path", "INVALID_PATH"));
            }

            FileMetadata? fileInfo = ServedFile.Entry(_source, sourcePath);
            if (fileInfo == null || fileInfo.IsDirectory)
            {
                return NotFound(ApiResponse<VolumeDto>.Fail("Volume not found", "VOLUME_NOT_FOUND"));
            }

            var fileName = Path.GetFileName(fullPath);
            var volumeDto = new VolumeDto
            {
                Path = fullPath,
                Name = fileName,
                Type = GetFileType(fileName),
                Size = fileInfo.Size,
                SizeFormatted = FormatBytes(fileInfo.Size),
                LastModified = LocalTime(fileInfo.ModifiedTime),
                IsDirectory = false
            };

            return Ok(ApiResponse<VolumeDto>.Ok(volumeDto));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting volume info for {Path}", path);
            return StatusCode(500, ApiResponse<VolumeDto>.Fail("Failed to get volume info"));
        }
    }

    // A time from the source, in local time as the API shows it, or null when the source has none.
    private static DateTime? LocalTime(DateTime? time) => time.HasValue ? time.Value.ToUniversalTime().ToLocalTime() : null;

    // The source path of a path on this computer under the volumes folder, or null when it is not
    // under it (the same prefix check as before) or climbs out of it.
    private string? ToSource(string fullPath)
    {
        if (!fullPath.StartsWith(_volumesPath, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return ServedFile.Inside(_volumes.Root, fullPath.Substring(_volumesPath.Length));
    }

    private static string GetVolumesPath()
    {
        string basePath;

        if (OperatingSystem.IsWindows())
        {
            string documentsPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            basePath = Path.Combine(documentsPath, "RetroFS", "volumes");
        }
        else
        {
            string homeDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string? xdgDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");

            if (string.IsNullOrEmpty(xdgDataHome))
            {
                xdgDataHome = Path.Combine(homeDir, ".local", "share");
            }

            basePath = Path.Combine(xdgDataHome, "retrofs", "volumes");
        }

        return basePath;
    }

    private static string GetFileType(string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".d64" => "D64 Disk Image (1541)",
            ".d71" => "D71 Disk Image (1571)",
            ".d81" => "D81 Disk Image (1581)",
            ".t64" => "T64 Tape Image",
            ".vdk" => "VDK Disk Image (CoCo)",
            ".dmk" => "DMK Disk Image (CoCo/Dragon)",
            ".ndfs" => "NDFS Disk Image",
            ".dsk" => "Generic Disk Image",
            ".img" => "Raw Disk Image",
            ".iso" => "ISO Disk Image",
            _ => "Unknown"
        };
    }

    private static string FormatBytes(long bytes)
    {
        string[] sizes = { "B", "KB", "MB", "GB", "TB" };
        double len = bytes;
        int order = 0;

        while (len >= 1024 && order < sizes.Length - 1)
        {
            order++;
            len = len / 1024;
        }

        return $"{len:0.##} {sizes[order]}";
    }
}
