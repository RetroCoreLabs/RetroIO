//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace RetroIO.Storage.Core.FileSources
{
    /// <summary>
    /// What a copy with properties did with them.
    /// </summary>
    public sealed class FileCopyResult
    {
        /// <summary>
        /// Gets the properties that reached the copy, set on the file or kept in its side file.
        /// </summary>
        public IReadOnlyList<string> Carried { get; init; } = Array.Empty<string>();

        /// <summary>
        /// Gets the properties the target could not take: it has no such property, or the disk
        /// decides it and it cannot be changed (for example a date the disk sets on writing).
        /// </summary>
        public IReadOnlyList<string> NotCarried { get; init; } = Array.Empty<string>();

        /// <summary>
        /// Gets the path of the side file written beside the copy, or empty when none was.
        /// </summary>
        public string SideFilePath { get; init; } = string.Empty;
    }

    /// <summary>
    /// Copies a file between any two sources and keeps its properties: on the file when the target
    /// holds properties, in a side file beside it when it does not.
    /// </summary>
    /// <remarks>
    /// <para><b>The rule (agreed with RetroCommander, FILE-SOURCES.md part 5)</b></para>
    /// Whether a source holds properties is its own declaration (<see cref="FileSourceDescription.Properties"/>:
    /// <see cref="FileSystemCapabilities.SupportsExtendedAttributes"/> with keys named). No format is named here.
    ///  - From a source that holds properties, they are read from the file; from one that does not,
    ///    from the side file beside it (<see cref="SideFile"/>), when there is one.
    ///  - Into a source that holds properties, the ones it names and lets change are set on the copy
    ///    with <see cref="IFileSource.SetPropertiesAsync"/>, which checks each value first.
    ///  - Into a source that does not, they are written to a side file beside the copy, so a later
    ///    copy back onto a disk gets them again.
    /// </remarks>
    public static class FileCopy
    {
        /// <summary>
        /// Copies one file and its properties.
        /// </summary>
        /// <param name="from">
        /// The source to copy from.
        /// </param>
        /// <param name="fromPath">
        /// The file's path there.
        /// </param>
        /// <param name="to">
        /// The source to copy to.
        /// </param>
        /// <param name="toPath">
        /// The copy's path there.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// What happened to the properties.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown when reading, writing or a property change fails, or a side file is there but
        /// cannot be read. A property refused by the target's check fails the copy after the file is
        /// written, with the reason, rather than leaving it without saying so.
        /// </exception>
        public static async Task<FileCopyResult> CopyWithPropertiesAsync(IFileSource from, string fromPath, IFileSource to, string toPath, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(from);
            ArgumentNullException.ThrowIfNull(to);
            Stream content = await from.OpenReadAsync(fromPath, cancellationToken).ConfigureAwait(false);
            await using (content.ConfigureAwait(false))
            {
                await to.WriteAsync(toPath, content, null, cancellationToken).ConfigureAwait(false);
            }

            return await CarryPropertiesAsync(from, fromPath, to, toPath, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Carries a file's properties onto a copy that is already written, by the same rule as
        /// <see cref="CopyWithPropertiesAsync"/>.
        /// </summary>
        /// <param name="from">
        /// The source the file came from.
        /// </param>
        /// <param name="fromPath">
        /// The file's path there.
        /// </param>
        /// <param name="to">
        /// The source the copy is on.
        /// </param>
        /// <param name="toPath">
        /// The path the copy is stored under there (the path the target really used, which can
        /// differ from the name asked for).
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// What happened to the properties.
        /// </returns>
        /// <remarks>
        /// For a caller that writes the content itself (to report progress, convert text, or pick a
        /// name), so the property rule is still written once, here.
        /// </remarks>
        /// <exception cref="FileSourceException">
        /// Thrown when reading or setting a property fails, or a side file is there but cannot be read.
        /// </exception>
        public static async Task<FileCopyResult> CarryPropertiesAsync(IFileSource from, string fromPath, IFileSource to, string toPath, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(from);
            ArgumentNullException.ThrowIfNull(to);
            FileSystemCapabilities fromCaps = from.Describe().Properties;
            FileSystemCapabilities toCaps = to.Describe().Properties;

            IReadOnlyDictionary<string, string>? properties = Holds(fromCaps)
                ? await from.GetPropertiesAsync(fromPath, cancellationToken).ConfigureAwait(false)
                : await SideFile.ReadAsync(from, fromPath, cancellationToken).ConfigureAwait(false);

            if (properties == null || properties.Count == 0)
            {
                return new FileCopyResult();
            }

            List<string> carried = new List<string>();
            List<string> notCarried = new List<string>();
            if (!Holds(toCaps))
            {
                // A place without properties keeps them all beside the copy, in the source's own
                // kinds, so nothing is lost on the way back.
                await SideFile.WriteAsync(to, toPath, properties, Holds(fromCaps) ? fromCaps : null, cancellationToken).ConfigureAwait(false);
                using IEnumerator<KeyValuePair<string, string>> all = properties.GetEnumerator();
                while (all.MoveNext())
                {
                    carried.Add(all.Current.Key);
                }

                SideFile.Split(toPath, out string folder, out string name);
                return new FileCopyResult { Carried = carried, SideFilePath = SideFile.Join(folder, SideFile.NameFor(name)) };
            }

            Dictionary<string, string> changes = new Dictionary<string, string>(StringComparer.Ordinal);
            using (IEnumerator<KeyValuePair<string, string>> e = properties.GetEnumerator())
            {
                while (e.MoveNext())
                {
                    OptionDescription? description = toCaps.Describe(e.Current.Key);
                    if (toCaps.SupportsProperty(e.Current.Key) && description != null && description.CanChange)
                    {
                        changes[e.Current.Key] = e.Current.Value;
                        carried.Add(e.Current.Key);
                    }
                    else
                    {
                        notCarried.Add(e.Current.Key);
                    }
                }
            }

            if (changes.Count > 0)
            {
                await to.SetPropertiesAsync(toPath, changes, cancellationToken).ConfigureAwait(false);
            }

            return new FileCopyResult { Carried = carried, NotCarried = notCarried };
        }

        private static bool Holds(FileSystemCapabilities caps) => caps.SupportsExtendedAttributes && caps.SupportedPropertyKeys.Length > 0;
    }
}
