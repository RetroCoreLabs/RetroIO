//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using RetroIO.Management.Contracts;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;

namespace RetroIO.Management.Api.Controllers;

/// <summary>
/// Management API controller for the volume files (disk images) in the volumes directory.
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
public class VolumesController : ControllerBase
{
    private readonly IFileSystemBackend _fileSystem;
    private readonly ILogger<VolumesController> _logger;
    private readonly string _volumesPath;

    /// <summary>
    /// Creates the controller and works out the volumes directory.
    /// </summary>
    /// <param name="fileSystem">
    /// The file system backend used to list and read the volume files.
    /// </param>
    /// <param name="logger">
    /// The logger for error messages.
    /// </param>
    public VolumesController(IFileSystemBackend fileSystem, ILogger<VolumesController> logger)
    {
        _fileSystem = fileSystem;
        _logger = logger;

        // Get volumes path from RetroFS directory
        _volumesPath = GetVolumesPath();
    }

    /// <summary>
    /// Makes the context that says who is asking, from the signed-in user of this request: the user
    /// ID, the user name and whether the user is an administrator. The management API lets only
    /// administrators in, and its token carries no groups. A request with no signed-in user (only a
    /// test that calls the controller directly) gets the anonymous context.
    /// </summary>
    /// <returns>
    /// The context for this request.
    /// </returns>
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

    /// <summary>
    /// List all volumes (disk images) in the volumes directory
    /// </summary>
    [HttpGet]
    public ActionResult<ApiResponse<VolumeListResponse>> GetVolumes()
    {
        // Who is asking: the signed-in administrator, made once for this request.
        ISecurityContext caller = RequestCaller();
        try
        {
            if (!_fileSystem.DirectoryExists(caller, _volumesPath))
            {
                Directory.CreateDirectory(_volumesPath);
            }

            var volumes = new List<VolumeDto>();
            var entries = _fileSystem.EnumerateFileSystemEntries(caller, _volumesPath);

            foreach (var entry in entries)
            {
                if (_fileSystem.IsDirectory(caller, entry))
                {
                    continue; // Skip directories
                }

                var fileInfo = _fileSystem.GetFileInfo(caller, entry);
                if (fileInfo == null)
                {
                    continue;
                }

                var fileName = _fileSystem.GetFileName(entry);
                var fileType = GetFileType(fileName);

                volumes.Add(new VolumeDto
                {
                    Path = entry,
                    Name = fileName,
                    Type = fileType,
                    Size = fileInfo.Length,
                    SizeFormatted = FormatBytes(fileInfo.Length),
                    LastModified = fileInfo.LastWriteTimeUtc?.ToLocalTime(),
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
        // Who is asking: the signed-in administrator, made once for this request.
        ISecurityContext caller = RequestCaller();
        try
        {
            var path = request.Path;

            // Security: Ensure path is within volumes directory
            var fullPath = _fileSystem.GetFullPath(path);
            // With a separator after the folder, so a sibling such as "volumes-x" is not inside,
            // and after following links when the backend is the host disk.
            if (!BackendPathContainment.IsInside(_fileSystem, _volumesPath, fullPath))
            {
                return BadRequest(ApiResponse<VolumeContentsResponse>.Fail("Invalid path", "INVALID_PATH"));
            }

            if (!_fileSystem.DirectoryExists(caller, fullPath))
            {
                return NotFound(ApiResponse<VolumeContentsResponse>.Fail("Directory not found", "DIRECTORY_NOT_FOUND"));
            }

            var entries = new List<VolumeEntryDto>();
            var fileSystemEntries = _fileSystem.EnumerateFileSystemEntries(caller, fullPath);

            foreach (var entry in fileSystemEntries)
            {
                var fileName = _fileSystem.GetFileName(entry);
                var isDirectory = _fileSystem.IsDirectory(caller, entry);
                var fileInfo = _fileSystem.GetFileInfo(caller, entry);

                entries.Add(new VolumeEntryDto
                {
                    Name = fileName,
                    FullPath = entry,
                    IsDirectory = isDirectory,
                    Size = fileInfo?.Length ?? 0,
                    SizeFormatted = FormatBytes(fileInfo?.Length ?? 0),
                    LastModified = fileInfo?.LastWriteTimeUtc?.ToLocalTime()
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
        // Who is asking: the signed-in administrator, made once for this request.
        ISecurityContext caller = RequestCaller();
        try
        {
            var fullPath = _fileSystem.GetFullPath(path);

            // Security: Ensure path is within volumes directory
            // With a separator after the folder, so a sibling such as "volumes-x" is not inside,
            // and after following links when the backend is the host disk.
            if (!BackendPathContainment.IsInside(_fileSystem, _volumesPath, fullPath))
            {
                return BadRequest(ApiResponse<VolumeDto>.Fail("Invalid path", "INVALID_PATH"));
            }

            if (!_fileSystem.FileExists(caller, fullPath))
            {
                return NotFound(ApiResponse<VolumeDto>.Fail("Volume not found", "VOLUME_NOT_FOUND"));
            }

            var fileInfo = _fileSystem.GetFileInfo(caller, fullPath);
            if (fileInfo == null)
            {
                return NotFound(ApiResponse<VolumeDto>.Fail("Volume not found", "VOLUME_NOT_FOUND"));
            }

            var fileName = _fileSystem.GetFileName(fullPath);
            var volumeDto = new VolumeDto
            {
                Path = fullPath,
                Name = fileName,
                Type = GetFileType(fileName),
                Size = fileInfo.Length,
                SizeFormatted = FormatBytes(fileInfo.Length),
                LastModified = fileInfo.LastWriteTimeUtc?.ToLocalTime(),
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
