//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Storage.Core.FileSources
{
    /// <summary>
    /// What an open <see cref="IFileSource"/> is and what it can do, for a program to build its
    /// windows from.
    /// </summary>
    public sealed class FileSourceDescription
    {
        /// <summary>
        /// Gets the id of the kind of source, such as a file system type ("CPM", "NDFS") or a server
        /// kind ("sftp").
        /// </summary>
        public required string Kind { get; init; }

        /// <summary>
        /// Gets the name to show for this open source: a volume label, an image file name or a
        /// server address.
        /// </summary>
        public required string Name { get; init; }

        /// <summary>
        /// Gets a value indicating whether the source is open read-only.
        /// </summary>
        public bool IsReadOnly { get; init; }

        /// <summary>
        /// Gets what the source can do. A program greys out what is missing instead of trying it.
        /// </summary>
        /// <remarks>
        /// The same flags the disk drivers use (<see cref="DriverCapabilities"/>). A read-only source
        /// has no write, delete or rename flags.
        /// </remarks>
        public DriverCapabilities Abilities { get; init; }

        /// <summary>
        /// Gets the size of the source in bytes, or null when it cannot tell.
        /// </summary>
        public long? TotalBytes { get; init; }

        /// <summary>
        /// Gets the free space in bytes, or null when it cannot tell.
        /// </summary>
        public long? FreeBytes { get; init; }

        /// <summary>
        /// Gets the file properties the source has, each with its description
        /// (<see cref="FileSystemCapabilities.PropertyDescriptions"/>).
        /// </summary>
        public FileSystemCapabilities Properties { get; init; } = FileSystemCapabilities.Basic;

        /// <summary>
        /// Gets a value indicating whether the server may put a side file (.xat) on the source for what
        /// the source itself has no place for, such as the owner of a file. False for a disk image: a
        /// file nobody on the old machine made is not written into it.
        /// </summary>
        public bool KeepsSideFiles { get; init; } = true;

        /// <summary>
        /// Gets read-only information about the source as titled groups of label and value pairs
        /// (directory name, users and quotas, whether it can boot, the disk layout ...), to be shown
        /// as they are; null when there is nothing beyond the above.
        /// </summary>
        public VolumeInfo? Information { get; init; }
    }
}
