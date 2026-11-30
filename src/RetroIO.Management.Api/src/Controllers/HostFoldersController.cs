//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using RetroIO.Management.Contracts;
using RetroIO.Storage.Core;
using RetroIO.Storage.Utilities;

namespace RetroIO.Management.Api.Controllers;

/// <summary>
/// The admin tool's folder picker: a list of top folders kept in the server's settings, and a browse
/// call that shows only what is inside them. Admin only, like every controller here (the fallback
/// policy in ManagementApiExtensions).
/// </summary>
/// <remarks>
/// <para>
/// Ronny's decision: the picker sees chosen folders only, never the whole disk. The list is kept in
/// host-folders.json in the data folder. When that file is not there, the list holds the data folder
/// alone.
/// </para>
/// <para>
/// Every path is checked with <see cref="HostPathContainment"/>, which follows every link on every part
/// of the path before comparing, so a link inside a top folder that points outside is refused, and is
/// left out of a listing.
/// </para>
/// </remarks>
[ApiController]
[Route("api/v1/host-folders")]
public class HostFoldersController : ControllerBase
{
    /// <summary>
    /// The settings file that holds the top folders, in the data folder.
    /// </summary>
    public const string SettingsFileName = "host-folders.json";

    // Two changes at once must not mix their lists in the file.
    private static readonly object SaveLock = new object();

    private readonly string _dataPath;

    /// <summary>
    /// Creates the controller.
    /// </summary>
    /// <param name="dataPath">
    /// The data folder holding host-folders.json; null means the real one. Tests pass a temp folder.
    /// </param>
    public HostFoldersController(string? dataPath = null)
    {
        _dataPath = dataPath ?? PathHelper.GetRetroFSPath();
    }

    /// <summary>
    /// Lists the top folders.
    /// </summary>
    /// <returns>
    /// The top folders and whether each is on the disk.
    /// </returns>
    [HttpGet("roots")]
    public ActionResult<ApiResponse<List<HostFolderRootDto>>> GetRoots()
    {
        return Ok(ApiResponse<List<HostFolderRootDto>>.Ok(ToDtos(ReadRoots())));
    }

    /// <summary>
    /// Adds a top folder.
    /// </summary>
    /// <param name="request">
    /// The folder's full path.
    /// </param>
    /// <returns>
    /// The top folders after the change; 400 when the path is not a full path to a folder that is
    /// there; 409 when it is in the list already.
    /// </returns>
    [HttpPost("roots")]
    public ActionResult<ApiResponse<List<HostFolderRootDto>>> AddRoot([FromBody] HostFolderRootRequest request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Path) || !Path.IsPathFullyQualified(request.Path.Trim()))
        {
            return BadRequest(ApiResponse<List<HostFolderRootDto>>.Fail("Give the full path of a folder on the server computer."));
        }

        string path = Path.GetFullPath(request.Path.Trim());
        if (!Directory.Exists(path))
        {
            return BadRequest(ApiResponse<List<HostFolderRootDto>>.Fail("There is no folder " + path + " on the server computer."));
        }

        lock (SaveLock)
        {
            List<string> roots = ReadRoots();
            if (IndexOf(roots, path) >= 0)
            {
                return Conflict(ApiResponse<List<HostFolderRootDto>>.Fail("The folder " + path + " is in the list already."));
            }

            roots.Add(path);
            SaveRoots(roots);
            return Ok(ApiResponse<List<HostFolderRootDto>>.Ok(ToDtos(roots), "Added."));
        }
    }

    /// <summary>
    /// Removes a top folder from the list. Nothing on the disk is touched.
    /// </summary>
    /// <param name="path">
    /// The folder's path as the list gives it.
    /// </param>
    /// <returns>
    /// The top folders after the change; 404 when it is not in the list.
    /// </returns>
    [HttpDelete("roots")]
    public ActionResult<ApiResponse<List<HostFolderRootDto>>> RemoveRoot([FromQuery] string? path)
    {
        lock (SaveLock)
        {
            List<string> roots = ReadRoots();
            int at = string.IsNullOrWhiteSpace(path) ? -1 : IndexOf(roots, path.Trim());
            if (at < 0)
            {
                return NotFound(ApiResponse<List<HostFolderRootDto>>.Fail("The folder " + path + " is not in the list."));
            }

            roots.RemoveAt(at);
            SaveRoots(roots);
            return Ok(ApiResponse<List<HostFolderRootDto>>.Ok(ToDtos(roots), "Removed."));
        }
    }

    /// <summary>
    /// Lists what is inside a folder: its folders, and its files when no extension filter is given or
    /// when the name ends with one of the extensions.
    /// </summary>
    /// <param name="path">
    /// A top folder or a folder inside one. Empty lists the top folders themselves.
    /// </param>
    /// <param name="extensions">
    /// File endings to show, separated by commas, for example ".img,.img.gz"; matched on the end of the
    /// name without regard to case, so ".img.gz" matches a double ending. Empty shows every file.
    /// </param>
    /// <returns>
    /// Folders first, then files, each in name order; 403 when the path is outside every top folder
    /// (links followed); 404 when the folder is not there.
    /// </returns>
    [HttpGet("browse")]
    public ActionResult<ApiResponse<List<HostFolderEntryDto>>> Browse([FromQuery] string? path, [FromQuery] string? extensions)
    {
        List<string> roots = ReadRoots();
        List<HostFolderEntryDto> list = new List<HostFolderEntryDto>();
        if (string.IsNullOrWhiteSpace(path))
        {
            for (int i = 0; i < roots.Count; i++)
            {
                DirectoryInfo dir = new DirectoryInfo(roots[i]);
                if (dir.Exists)
                {
                    list.Add(new HostFolderEntryDto { Name = dir.Name, FullPath = dir.FullName, IsFolder = true, ModifiedUtc = dir.LastWriteTimeUtc });
                }
            }

            return Ok(ApiResponse<List<HostFolderEntryDto>>.Ok(list));
        }

        string wanted;
        try
        {
            wanted = Path.GetFullPath(path.Trim());
        }
        catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
        {
            return BadRequest(ApiResponse<List<HostFolderEntryDto>>.Fail("The path " + path + " cannot be read: " + e.Message));
        }

        if (!Path.IsPathFullyQualified(path.Trim()) || !IsInsideARoot(roots, wanted))
        {
            return StatusCode(403, ApiResponse<List<HostFolderEntryDto>>.Fail(
                "The folder " + wanted + " is not inside any folder the picker may show. Add a top folder first."));
        }

        DirectoryInfo folder = new DirectoryInfo(wanted);
        if (!folder.Exists)
        {
            return NotFound(ApiResponse<List<HostFolderEntryDto>>.Fail("There is no folder " + wanted + "."));
        }

        string[] endings = SplitEndings(extensions);
        List<HostFolderEntryDto> files = new List<HostFolderEntryDto>();
        try
        {
            DirectoryInfo[] dirs = folder.GetDirectories();
            for (int i = 0; i < dirs.Length; i++)
            {
                // A link that leads outside every top folder is not shown.
                if (IsInsideARoot(roots, dirs[i].FullName))
                {
                    list.Add(new HostFolderEntryDto { Name = dirs[i].Name, FullPath = dirs[i].FullName, IsFolder = true, ModifiedUtc = dirs[i].LastWriteTimeUtc });
                }
            }

            FileInfo[] found = folder.GetFiles();
            for (int i = 0; i < found.Length; i++)
            {
                if (Matches(found[i].Name, endings) && IsInsideARoot(roots, found[i].FullName))
                {
                    files.Add(new HostFolderEntryDto { Name = found[i].Name, FullPath = found[i].FullName, IsFolder = false, Size = found[i].Length, ModifiedUtc = found[i].LastWriteTimeUtc });
                }
            }
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return BadRequest(ApiResponse<List<HostFolderEntryDto>>.Fail("The folder " + wanted + " cannot be read: " + e.Message));
        }

        list.Sort(ByName);
        files.Sort(ByName);
        list.AddRange(files);
        return Ok(ApiResponse<List<HostFolderEntryDto>>.Ok(list));
    }

    private static int ByName(HostFolderEntryDto a, HostFolderEntryDto b)
    {
        return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsInsideARoot(List<string> roots, string path)
    {
        for (int i = 0; i < roots.Count; i++)
        {
            if (HostPathContainment.IsInside(roots[i], path))
            {
                return true;
            }
        }

        return false;
    }

    private static string[] SplitEndings(string? extensions)
    {
        if (string.IsNullOrWhiteSpace(extensions))
        {
            return Array.Empty<string>();
        }

        string[] parts = extensions.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            // ".img" and "img" mean the same ending.
            if (parts[i][0] != '.')
            {
                parts[i] = "." + parts[i];
            }
        }

        return parts;
    }

    private static bool Matches(string name, string[] endings)
    {
        if (endings.Length == 0)
        {
            return true;
        }

        for (int i = 0; i < endings.Length; i++)
        {
            if (name.EndsWith(endings[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static int IndexOf(List<string> roots, string path)
    {
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
        {
            return -1;
        }

        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        for (int i = 0; i < roots.Count; i++)
        {
            if (string.Equals(Path.TrimEndingDirectorySeparator(roots[i]), Path.TrimEndingDirectorySeparator(full), comparison))
            {
                return i;
            }
        }

        return -1;
    }

    private List<HostFolderRootDto> ToDtos(List<string> roots)
    {
        List<HostFolderRootDto> list = new List<HostFolderRootDto>(roots.Count);
        for (int i = 0; i < roots.Count; i++)
        {
            list.Add(new HostFolderRootDto { Path = roots[i], Exists = Directory.Exists(roots[i]) });
        }

        return list;
    }

    private List<string> ReadRoots()
    {
        string file = Path.Combine(_dataPath, SettingsFileName);
        if (!System.IO.File.Exists(file))
        {
            // Not set yet: the server's own data folder alone.
            return new List<string> { Path.GetFullPath(_dataPath) };
        }

        HostFolderSettings? settings = JsonSerializer.Deserialize<HostFolderSettings>(System.IO.File.ReadAllText(file));
        return settings?.Roots ?? new List<string>();
    }

    private void SaveRoots(List<string> roots)
    {
        Directory.CreateDirectory(_dataPath);
        string json = JsonSerializer.Serialize(new HostFolderSettings { Roots = roots }, new JsonSerializerOptions { WriteIndented = true });
        System.IO.File.WriteAllText(Path.Combine(_dataPath, SettingsFileName), json);
    }

    /// <summary>
    /// What host-folders.json holds.
    /// </summary>
    private sealed class HostFolderSettings
    {
        /// <summary>
        /// Gets or sets the top folders.
        /// </summary>
        public List<string> Roots { get; set; } = new List<string>();
    }
}
