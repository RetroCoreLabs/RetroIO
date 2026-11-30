//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Storage.Core;

namespace RetroIO.Server.Core.FileSystem;

/// <summary>
/// The "is this path inside the served folder?" check for any server that works through an
/// <see cref="IFileSystemBackend"/>.
/// </summary>
/// <remarks>
/// When the backend is the host disk, links are real and can point anywhere, so the check is
/// <see cref="HostPathContainment.IsInside(string, string)"/>, which follows every link before it
/// compares. Any other backend has no links of the host disk: its paths are compared as text,
/// after the backend's own GetFullPath, with a separator after the folder so a sibling folder
/// such as "volumes-x" is not inside "volumes". A backend over a host folder file source gets
/// the link check inside that source.
/// </remarks>
public static class BackendPathContainment
{
    /// <summary>
    /// Tells whether a path is the served folder itself or lies inside it.
    /// </summary>
    /// <param name="backend">
    /// The backend the paths belong to, or null for the host disk.
    /// </param>
    /// <param name="rootFolder">
    /// The served folder.
    /// </param>
    /// <param name="path">
    /// The path to check. It does not have to exist.
    /// </param>
    /// <returns>
    /// True when the path is inside the folder; false when it is outside or cannot be checked.
    /// </returns>
    public static bool IsInside(IFileSystemBackend? backend, string rootFolder, string path)
    {
        // The rights check in front of a storage does not change where its paths lead: look at the
        // storage behind it, so a host folder still gets the link-following host check.
        while (backend is RightsCheckingFileSystemBackend checkedBackend)
        {
            backend = checkedBackend.Inner;
        }

        if (backend == null || backend is LocalFileSystemBackend)
        {
            return HostPathContainment.IsInside(rootFolder, path);
        }

        try
        {
            string root = backend.GetFullPath(rootFolder).Replace('\\', '/');
            string full = backend.GetFullPath(path).Replace('\\', '/');
            return HostPathContainment.IsSameOrBelow(root, full, '/', StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException || e is ArgumentException || e is NotSupportedException || e is UnauthorizedAccessException)
        {
            // A path the backend cannot make sense of cannot be proved inside.
            return false;
        }
    }
}
