//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Local.Partitions;

namespace RetroIO.Storage.Local
{
    /// <summary>
    /// Opens a disk image file on this computer as a file source: finds its format (or takes the one
    /// given), picks a partition, and mounts the driver.
    /// </summary>
    /// <remarks>
    /// <para><b>Where this came from</b></para>
    /// This is the opening rule of the old disk image volume provider, moved here when that provider
    /// was removed (FILE-SOURCES.md step 6), so no part of it was lost:
    ///  - the format named, else detection by the driver factory;
    ///  - a partition: <c>raw</c> for the whole image, a letter <c>a</c> to <c>h</c> for a BSD or Sun
    ///    label, a number <c>0</c> to <c>3</c> for an MBR entry; no partition means the whole image;
    ///  - a fixed VHD opened without its footer, so no write can reach it;
    ///  - a driver that wants it (<see cref="IImagePathReceiver"/>) told the image path: the FFS driver knows some fixed disk
    ///    shapes by it, and the Amiga Unix tape finds its files with it.
    /// <para><b>Closing</b></para>
    /// Closing the source disposes the driver and then the image streams, because not every driver
    /// closes the stream it was mounted on.
    /// </remarks>
    public static class DiskImageFileSource
    {
        /// <summary>
        /// Opens a disk image.
        /// </summary>
        /// <param name="factory">
        /// The drivers to detect with and to create from.
        /// </param>
        /// <param name="imagePath">
        /// The image file.
        /// </param>
        /// <param name="readOnly">
        /// True to refuse every change.
        /// </param>
        /// <param name="fileSystemType">
        /// The format to open it as, by a type the factory knows, or null or empty to detect it.
        /// </param>
        /// <param name="partition">
        /// The partition, as described above, or null or empty for the whole image.
        /// </param>
        /// <returns>
        /// The open source.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown with <see cref="FileSourceError.NotFound"/> when the file or the partition is not
        /// there, <see cref="FileSourceError.InvalidValue"/> for an unknown format or a partition
        /// that cannot be read, and <see cref="FileSourceError.NotSupported"/> when no driver knows
        /// the image.
        /// </exception>
        public static IFileSource Open(IFileSystemDriverFactory factory, string imagePath, bool readOnly, string? fileSystemType = null, string? partition = null)
        {
            ArgumentNullException.ThrowIfNull(factory);
            if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            {
                throw new FileSourceException(FileSourceError.NotFound, "/", "The disk image " + imagePath + " is not there.");
            }

            IFileSystemDriver? driver;
            if (!string.IsNullOrEmpty(fileSystemType))
            {
                driver = factory.Create(fileSystemType)
                    ?? throw new FileSourceException(FileSourceError.InvalidValue, "/", "There is no driver for the format " + fileSystemType + ".");
            }
            else
            {
                driver = factory.Detect(imagePath)
                    ?? throw new FileSourceException(FileSourceError.NotSupported, "/", "No driver knows the format of " + imagePath + ". Name the format to open it as.");
            }

            PartitionMetadata? mbrPartition = null;
            try
            {
                mbrPartition = SelectPartition(driver, imagePath, partition);
            }
            catch
            {
                driver.Dispose();
                throw;
            }

            Stream baseStream;
            try
            {
                // A fixed VHD is opened without its footer, found by the footer at the end of the
                // file and not by its name, so every driver sees only the disk bytes.
                baseStream = Images.DiskImageFile.Open(imagePath, readOnly ? FileAccess.Read : FileAccess.ReadWrite, FileShare.Read);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidDataException || e is NotSupportedException)
            {
                driver.Dispose();
                throw new FileSourceException(
                    e is UnauthorizedAccessException ? FileSourceError.AccessDenied : FileSourceError.Other,
                    "/", "The disk image " + imagePath + " cannot be opened: " + e.Message, null, e);
            }

            Stream imageStream = mbrPartition != null
                ? new PartitionStream(baseStream, mbrPartition.OffsetSectors, mbrPartition.SizeSectors)
                : baseStream;
            try
            {
                if (driver is IImagePathReceiver receiver)
                {
                    receiver.SetImagePath(imagePath);
                }

                driver.Mount(imageStream, readOnly);
            }
            catch (Exception e)
            {
                driver.Dispose();
                imageStream.Dispose();
                baseStream.Dispose();
                throw new FileSourceException(FileSourceError.InvalidValue, "/", "The disk image " + imagePath + " cannot be read as " + driver.FileSystemType + ": " + e.Message, null, e);
            }

            return new DriverFileSource(driver, Path.GetFileName(imagePath), imagePath, readOnly, new Streams(imageStream, baseStream));
        }

        private static PartitionMetadata? SelectPartition(IFileSystemDriver driver, string imagePath, string? partition)
        {
            if (string.IsNullOrEmpty(partition) || partition.Equals("raw", StringComparison.OrdinalIgnoreCase))
            {
                // No partition named: the whole image, for a driver that knows partitions.
                if (driver is IPartitionProvider whole)
                {
                    whole.SetRawMode();
                }

                return null;
            }

            if (partition.Length == 1 && partition[0] >= 'a' && partition[0] <= 'h')
            {
                if (driver is not IPartitionProvider label)
                {
                    throw new FileSourceException(FileSourceError.InvalidValue, "/", "The format " + driver.FileSystemType + " has no lettered partitions.");
                }

                if (!label.SelectPartition(partition))
                {
                    throw new FileSourceException(FileSourceError.NotFound, "/", "There is no partition " + partition + " in " + imagePath + ".");
                }

                return null;
            }

            if (int.TryParse(partition, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number <= 3)
            {
                List<PartitionMetadata> entries = PartitionDetectionService.DetectMbrPartitions(imagePath);
                string id = number.ToString(CultureInfo.InvariantCulture);
                for (int i = 0; i < entries.Count; i++)
                {
                    if (entries[i].Id == id)
                    {
                        return entries[i];
                    }
                }

                throw new FileSourceException(FileSourceError.NotFound, "/", "There is no MBR partition " + number + " in " + imagePath + ".");
            }

            throw new FileSourceException(FileSourceError.InvalidValue, "/", "The partition " + partition + " is not raw, a letter a to h, or a number 0 to 3.");
        }

        /// <summary>
        /// Closes the image streams, the partition window first.
        /// </summary>
        private sealed class Streams : IDisposable
        {
            private readonly Stream _image;
            private readonly Stream _file;

            public Streams(Stream image, Stream file)
            {
                _image = image;
                _file = file;
            }

            public void Dispose()
            {
                _image.Dispose();
                _file.Dispose();
            }
        }
    }

    /// <summary>
    /// The disk image kind: an image file on this computer, its format found or named, a partition
    /// chosen (<see cref="DiskImageFileSource"/>).
    /// </summary>
    /// <remarks>
    /// The format choice lists the formats the factory has, so a program builds its window from it
    /// and names no format itself.
    /// </remarks>
    public sealed class DiskImageFileSourceKind : IFileSourceKind
    {
        /// <summary>
        /// The id of the format setting.
        /// </summary>
        public const string FileSystemId = "file_system";

        /// <summary>
        /// The id of the partition setting.
        /// </summary>
        public const string PartitionId = "partition";

        private readonly IFileSystemDriverFactory _factory;
        private readonly OptionDescription[] _options;

        /// <summary>
        /// Creates the kind over a set of drivers.
        /// </summary>
        /// <param name="factory">
        /// The drivers that open images.
        /// </param>
        public DiskImageFileSourceKind(DriverFactory factory)
        {
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
            string[] types = factory.GetRegisteredTypes();
            string[] choices = new string[types.Length + 1];
            choices[0] = string.Empty;
            Array.Copy(types, 0, choices, 1, types.Length);
            _options = new[]
            {
                new OptionDescription
                {
                    Id = ConnectionSettings.PathId,
                    Label = "Disk image",
                    Description = "The disk image file on this computer.",
                    Kind = OptionKind.Text,
                    Default = string.Empty,
                },
                new OptionDescription
                {
                    Id = FileSystemId,
                    Label = "Format",
                    Description = "The format to open it as. Leave it empty to have it found from the image.",
                    Kind = OptionKind.Choice,
                    Choices = choices,
                    Default = string.Empty,
                },
                new OptionDescription
                {
                    Id = PartitionId,
                    Label = "Partition",
                    Description = "Empty or raw for the whole image, a letter a to h for a BSD or Sun label, a number 0 to 3 for an MBR entry.",
                    Kind = OptionKind.Text,
                    Default = string.Empty,
                },
                ConnectionSettings.ReadOnly(),
            };
        }

        /// <inheritdoc/>
        public string Id => "diskimage";

        /// <inheritdoc/>
        public string Name => "Disk image";

        /// <inheritdoc/>
        public string Description => "A disk image file on this computer, opened with the driver for its format.";

        /// <inheritdoc/>
        public FileSourceGroup Group => FileSourceGroup.Local;

        /// <inheritdoc/>
        public bool OfferInFileManager => true;

        /// <inheritdoc/>
        public IReadOnlyList<OptionDescription> ConnectionOptions => _options;

        /// <inheritdoc/>
        public Task<IFileSource> OpenAsync(IReadOnlyDictionary<string, string> options, CancellationToken cancellationToken = default)
        {
            try
            {
                Dictionary<string, string> v = ConnectionSettings.Resolve(_options, options);
                return Task.FromResult(DiskImageFileSource.Open(_factory, v[ConnectionSettings.PathId], v[ConnectionSettings.ReadOnlyId] == "true", v[FileSystemId], v[PartitionId]));
            }
            catch (FileSourceException e)
            {
                return Task.FromException<IFileSource>(e);
            }
        }
    }
}
