//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;

namespace RetroIO.Storage.Core.FileSources
{
    /// <summary>
    /// What every <see cref="IFileSource"/> repeats, written once: path rules, the ability check and
    /// turning the exceptions of the code underneath into <see cref="FileSourceException"/>.
    /// </summary>
    public abstract class FileSourceBase
    {
        /// <summary>
        /// Gives a path in the one form every source uses: <c>/</c>-separated, starting with
        /// <c>/</c>, no doubled or trailing separator, no <c>.</c> or <c>..</c> parts.
        /// </summary>
        /// <param name="path">
        /// The path as given; a backslash counts as a separator, and null or empty is the root.
        /// </param>
        /// <returns>
        /// The path.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown with <see cref="FileSourceError.InvalidValue"/> when the path holds a <c>.</c> or
        /// <c>..</c> part.
        /// </exception>
        public static string NormalizePath(string? path) => NormalizePath(path, backslashIsLetter: false);

        /// <summary>
        /// Puts a path in the one form as <see cref="NormalizePath(string?)"/> does, for a source
        /// whose names may hold a backslash.
        /// </summary>
        /// <param name="path">
        /// The path as given; null or empty is the root.
        /// </param>
        /// <param name="backslashIsLetter">
        /// Whether a backslash stays as a letter of the name
        /// (<see cref="FileSystemCapabilities.BackslashInNames"/>). Only for the inside of a disk or
        /// an archive: on a folder of a Windows computer a backslash always separates, and a path
        /// with <c>..\</c> in it must be refused there.
        /// </param>
        /// <returns>
        /// The path.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown with <see cref="FileSourceError.InvalidValue"/> when the path holds a <c>.</c> or
        /// <c>..</c> part.
        /// </exception>
        public static string NormalizePath(string? path, bool backslashIsLetter)
        {
            if (string.IsNullOrEmpty(path))
            {
                return "/";
            }

            string[] parts = (backslashIsLetter ? path : path.Replace('\\', '/')).Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i] == "." || parts[i] == "..")
                {
                    throw new FileSourceException(FileSourceError.InvalidValue, path, "A path inside a source has no . or .. parts: " + path);
                }
            }

            return parts.Length == 0 ? "/" : "/" + string.Join('/', parts);
        }

        /// <summary>
        /// Fails with <see cref="FileSourceError.NotSupported"/> unless the source can do something.
        /// </summary>
        /// <param name="abilities">
        /// What the source can do.
        /// </param>
        /// <param name="needed">
        /// What the operation needs.
        /// </param>
        /// <param name="path">
        /// The path, for the message.
        /// </param>
        /// <exception cref="FileSourceException">
        /// Thrown when <paramref name="abilities"/> lacks any of <paramref name="needed"/>.
        /// </exception>
        protected static void Require(DriverCapabilities abilities, DriverCapabilities needed, string path)
        {
            if ((abilities & needed) != needed)
            {
                throw new FileSourceException(FileSourceError.NotSupported, path, "This source cannot do this: " + (needed & ~abilities) + ".");
            }
        }

        /// <summary>
        /// Turns an exception from the code underneath into a <see cref="FileSourceException"/>,
        /// keeping it as the inner exception.
        /// </summary>
        /// <param name="error">
        /// What was thrown.
        /// </param>
        /// <param name="path">
        /// The path the operation was on.
        /// </param>
        /// <param name="readOnly">
        /// Whether the source is open read-only, which decides what an access refusal means.
        /// </param>
        /// <returns>
        /// The exception to throw; the same one when it already is a <see cref="FileSourceException"/>.
        /// </returns>
        protected static FileSourceException Translate(Exception error, string path, bool readOnly)
        {
            switch (error)
            {
                case FileSourceException same:
                    return same;
                case FileNotFoundException:
                case DirectoryNotFoundException:
                    return new FileSourceException(FileSourceError.NotFound, path, error.Message, null, error);
                case UnauthorizedAccessException:
                    return new FileSourceException(readOnly ? FileSourceError.ReadOnly : FileSourceError.AccessDenied, path, error.Message, null, error);
                case NotSupportedException:
                case NotImplementedException:
                    return new FileSourceException(FileSourceError.NotSupported, path, error.Message, null, error);
                case ArgumentException:
                    return new FileSourceException(FileSourceError.InvalidValue, path, error.Message, null, error);
                default:
                    return new FileSourceException(FileSourceError.Other, path, error.Message, null, error);
            }
        }
    }
}
