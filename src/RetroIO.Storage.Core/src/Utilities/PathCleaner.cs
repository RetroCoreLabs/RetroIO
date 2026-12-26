//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;

namespace RetroIO.Storage.Core.Utilities
{
    /// <summary>
    /// Utility class for cleaning and normalizing file paths.
    /// </summary>
    public static class PathCleaner
    {
        /// <summary>
        /// Extracts a clean file path from a URN by removing scheme and fragment.
        /// </summary>
        /// <param name="uri">
        /// URN (e.g., "bsd:///images/disk.img#a", "file:///images/test.txt"; a Windows drive letter may follow the third slash)
        /// </param>
        /// <returns>
        /// Clean file path (e.g., "/images/disk.img", "/images/test.txt"; on Windows a drive letter keeps no leading slash)
        /// </returns>
        public static string ExtractFilePathFromUri(string uri)
        {
            SplitPartition(uri, out string path, out _);
            return path;
        }

        /// <summary>
        /// Splits a URN into the file path and the partition named after it.
        /// </summary>
        /// <remarks>
        /// A file name may hold a <c>#</c> too, so only the last one can start a partition, and only when
        /// letters, digits, <c>-</c> and <c>_</c> follow it: "Game #1.d64" and "Game #1.d64#a" both give the
        /// file "Game #1.d64". What is left in doubt, such as a folder "Disk #1", is a path when it exists.
        /// </remarks>
        /// <param name="uri">
        /// URN, with or without a partition
        /// </param>
        /// <param name="path">
        /// Clean file path, as <see cref="ExtractFilePathFromUri"/> gives it
        /// </param>
        /// <param name="partition">
        /// The partition without the <c>#</c>, or <c>null</c> when none is named
        /// </param>
        public static void SplitPartition(string uri, out string path, out string? partition)
        {
            partition = null;
            path = string.Empty;
            if (string.IsNullOrEmpty(uri))
                return;

            path = uri;

            // Remove scheme prefix if present (e.g., "bsd://", "file://")
            int schemeEnd = uri.IndexOf("://");
            if (schemeEnd > 0)
            {
                path = uri.Substring(schemeEnd + 3);
            }

            // The partition, when one is named (e.g., "#a", "#0", "#DH0")
            int mark = path.LastIndexOf('#');
            string whole = NormalizePath(path);
            if (mark < 0 || !IsPartitionName(path.AsSpan(mark + 1)) || File.Exists(whole) || Directory.Exists(whole))
            {
                path = whole;
                return;
            }

            partition = path.Substring(mark + 1);
            path = NormalizePath(path.Substring(0, mark));
        }

        private static bool IsPartitionName(ReadOnlySpan<char> name)
        {
            for (int i = 0; i < name.Length; i++)
            {
                if (!char.IsLetterOrDigit(name[i]) && name[i] != '-' && name[i] != '_')
                {
                    return false;
                }
            }

            return name.Length > 0;
        }

        /// <summary>
        /// Normalizes a file path by converting separators and removing invalid prefixes.
        /// </summary>
        /// <param name="path">
        /// Input path: a slash, a drive letter and a colon, then the rest; or a plain rooted path such as "/images/file"
        /// </param>
        /// <returns>
        /// Normalized path: on Windows the slash in front of a drive letter is removed; a plain rooted path such as "/images/file" is returned as it is
        /// </returns>
        public static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return string.Empty;

            // Windows-specific: Remove leading slash for Windows drive letters only
            if (OperatingSystem.IsWindows())
            {
                // A slash, a drive letter and a colon: drop the slash
                if (path.Length >= 3 && path[0] == '/' && char.IsLetter(path[1]) && path[2] == ':')
                {
                    path = path.Substring(1);
                }

                // Handle double leading slash for custom schemes on Windows
                // Two slashes, a drive letter and a colon (left by a URN with three slashes): drop both slashes
                if (path.Length >= 4 && path[0] == '/' && path[1] == '/' && char.IsLetter(path[2]) && path[3] == ':')
                {
                    path = path.Substring(2);
                }
            }

            // Convert forward slashes to platform-appropriate separators
            // On Windows: / -> \, On Unix: / stays /
            path = path.Replace('/', Path.DirectorySeparatorChar);

            return path;
        }

        /// <summary>
        /// Validates that a file path exists and is accessible.
        /// </summary>
        /// <param name="path">
        /// File path to validate
        /// </param>
        /// <param name="errorMessage">
        /// Error message if validation fails
        /// </param>
        /// <returns>
        /// True if <paramref name="path"/> is valid, false otherwise
        /// </returns>
        public static bool ValidateFilePath(string path, out string? errorMessage)
        {
            errorMessage = null;

            if (string.IsNullOrEmpty(path))
            {
                errorMessage = "File path is null or empty";
                return false;
            }

            try
            {
                if (!File.Exists(path))
                {
                    errorMessage = $"File not found: {path}";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                errorMessage = $"Error accessing file '{path}': {ex.Message}";
                return false;
            }
        }

        /// <summary>
        /// Creates a URN from components.
        /// </summary>
        /// <param name="scheme">
        /// Scheme (e.g., "bsd", "file")
        /// </param>
        /// <param name="path">
        /// File path
        /// </param>
        /// <param name="fragment">
        /// Optional fragment (e.g., "a", "partition1")
        /// </param>
        /// <returns>
        /// Complete URN (e.g., "bsd:///images/disk.img#a")
        /// </returns>
        public static string CreateUri(string scheme, string path, string? fragment = null)
        {
            if (string.IsNullOrEmpty(scheme) || string.IsNullOrEmpty(path))
                return string.Empty;

            // Normalize the path
            path = NormalizePath(path);

            // Convert backslashes to forward slashes for URI format
            path = path.Replace('\\', '/');

            // Ensure path starts with /
            if (!path.StartsWith("/"))
                path = "/" + path;

            string uri = $"{scheme}://{path}";

            if (!string.IsNullOrEmpty(fragment))
            {
                uri += $"#{fragment}";
            }

            return uri;
        }
    }
}
