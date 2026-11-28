//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// Provider interface for filesystem driver creation and detection.
    /// Each filesystem format implements a provider for registration with the factory.
    /// </summary>
    public interface IFileSystemDriverProvider
    {
        /// <summary>
        /// Gets the filesystem type identifier (e.g., "D64", "NDFS", "HFS").
        /// </summary>
        string FileSystemType { get; }

        /// <summary>
        /// Gets a human-readable description of the filesystem format.
        /// </summary>
        string Description { get; }

        /// <summary>
        /// Gets the number of header bytes required for detection.
        /// Factory will read at least this many bytes and provide them in DetectionHints.HeaderBytes.
        /// Default is 512 bytes (one sector).
        /// </summary>
        int RequiredHeaderBytes => 512;

        /// <summary>
        /// Gets the file extensions this format is normally stored under, lower case with the
        /// leading dot (for example ".d64").
        /// </summary>
        /// <remarks>
        /// This is the ONE list for the format: the provider's own detection uses it as its
        /// extension signal, and programs use it to know which files to offer or to link to
        /// themselves in the operating system. An extension is only a hint - detection still
        /// reads the file. Empty when the format has no usual extension. The default is empty so
        /// providers written outside this library keep compiling.
        /// </remarks>
        IReadOnlyList<string> FileExtensions => Array.Empty<string>();

        /// <summary>
        /// Gets whether this provider's driver can write files to a mounted image.
        /// </summary>
        /// <remarks>
        /// A provider that says <c>true</c> must also implement <see cref="IBlankImageProvider"/>
        /// with at least one layout, so a blank disk of its format can be created; one test over
        /// every provider checks it. The default is <c>false</c>.
        /// </remarks>
        bool SupportsWrite => false;

        /// <summary>
        /// Gets the machines or systems whose disks this format covers, for example
        /// <c>Kaypro II</c> or <c>IBM PC</c>.
        /// </summary>
        /// <remarks>
        /// Shown to users, for example in a list of supported formats. Empty by default.
        /// </remarks>
        IReadOnlyList<string> Machines => Array.Empty<string>();

        /// <summary>
        /// Analyzes detection hints to determine confidence that the file matches this filesystem format.
        /// Factory reads the file ONCE and provides the same hints to all drivers for efficiency.
        /// HeaderBytes will contain at least RequiredHeaderBytes bytes (or entire file if smaller).
        /// </summary>
        /// <param name="hints">
        /// Detection hints containing filename, size, and header bytes
        /// </param>
        /// <returns>
        /// Confidence score from 0.0 (definitely not) to 1.0 (definitely is)
        /// </returns>
        float DetectConfidence(DetectionHints hints);

        /// <summary>
        /// Creates a new driver instance.
        /// </summary>
        /// <returns>
        /// New filesystem driver instance
        /// </returns>
        IFileSystemDriver CreateDriver();
    }

    /// <summary>
    /// Detection hints provided to drivers for format identification.
    /// Factory reads file once and provides same data to all drivers.
    /// </summary>
    public sealed class DetectionHints
    {
        /// <summary>
        /// Full path to the image file.
        /// </summary>
        public string FilePath { get; set; } = string.Empty;

        /// <summary>
        /// Filename (without directory path).
        /// </summary>
        public string FileName { get; set; } = string.Empty;

        /// <summary>
        /// File extension (including dot, e.g., ".d64").
        /// Empty string if no extension.
        /// </summary>
        public string FileExtension { get; set; } = string.Empty;

        /// <summary>
        /// Total file size in bytes.
        /// </summary>
        public long FileSize { get; set; }

        /// <summary>
        /// Header bytes from the file (size determined by maximum RequiredHeaderBytes of all registered providers).
        /// Contains at least RequiredHeaderBytes bytes (or entire file if smaller).
        /// Used for header/signature detection.
        /// </summary>
        public byte[] HeaderBytes { get; set; } = System.Array.Empty<byte>();

        /// <summary>
        /// Reads bytes from anywhere in the image, for a format whose mark lies beyond
        /// <see cref="HeaderBytes"/>; null when the hints were made by hand with no image behind them.
        /// </summary>
        public DetectionReader? Reader { get; set; }

        /// <summary>
        /// Fills a buffer with image bytes from an offset, through <see cref="Reader"/>.
        /// </summary>
        /// <param name="offset">
        /// Byte offset in the image (the same origin as <see cref="HeaderBytes"/>).
        /// </param>
        /// <param name="buffer">
        /// The buffer to fill completely.
        /// </param>
        /// <returns>
        /// True when the whole buffer was read; false when there is no reader or the range lies
        /// outside the image.
        /// </returns>
        public bool TryReadAt(long offset, byte[] buffer)
        {
            if (Reader == null || offset < 0 || offset + buffer.Length > FileSize)
            {
                return false;
            }

            return Reader(offset, buffer);
        }
    }

    /// <summary>
    /// Reads image bytes for detection.
    /// </summary>
    /// <param name="offset">
    /// Byte offset in the image.
    /// </param>
    /// <param name="buffer">
    /// The buffer to fill completely.
    /// </param>
    /// <returns>
    /// True when the whole buffer was read.
    /// </returns>
    public delegate bool DetectionReader(long offset, byte[] buffer);
}
