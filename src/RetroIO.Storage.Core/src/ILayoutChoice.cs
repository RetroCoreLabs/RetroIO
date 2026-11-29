//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// How sure a driver is that a layout is the one an image was written with.
    /// </summary>
    public enum LayoutCertainty
    {
        /// <summary>
        /// The image carries a mark that names this layout, or it is the only layout of this size
        /// whose directory holds files.
        /// </summary>
        Sure,

        /// <summary>
        /// The directory is where this layout puts it and holds files, but another layout fits too.
        /// </summary>
        Likely,

        /// <summary>
        /// The size fits and the directory is not wrong, but it holds no files to prove it.
        /// </summary>
        Possible,
    }

    /// <summary>
    /// One layout that fits an image.
    /// </summary>
    public sealed class LayoutCandidate
    {
        /// <summary>
        /// Gets the layout id, given back to <see cref="ILayoutChoice.MountWithLayout"/>.
        /// </summary>
        public required string Id { get; init; }

        /// <summary>
        /// Gets the machine the layout belongs to, for example "Kaypro II".
        /// </summary>
        public required string Machine { get; init; }

        /// <summary>
        /// Gets the layout's name, for example "200 KB floppy - 40 tracks, 1 side".
        /// </summary>
        public required string Name { get; init; }

        /// <summary>
        /// Gets how sure detection is.
        /// </summary>
        public required LayoutCertainty Certainty { get; init; }

        /// <summary>
        /// Gets why, in words for the user, for example "the directory holds 12 files".
        /// </summary>
        public string Reason { get; init; } = string.Empty;
    }

    /// <summary>
    /// A driver provider whose images can be read with more than one layout, so a program can let
    /// the user choose.
    /// </summary>
    /// <remarks>
    /// A program lists <see cref="FindLayouts"/>, opens with the chosen id, or, when none is right,
    /// builds an "advanced" panel from <see cref="CustomLayoutOptions"/> and opens with the values
    /// typed in. Remembering the choice for an image is the program's job.
    /// </remarks>
    public interface ILayoutChoice
    {
        /// <summary>
        /// Gets the settings of a layout typed in by hand, each with its kind, limits, default and check.
        /// </summary>
        IReadOnlyList<OptionDescription> CustomLayoutOptions { get; }

        /// <summary>
        /// Lists every layout that fits the image, the surest first.
        /// </summary>
        /// <param name="image">
        /// The image; it is read, not changed.
        /// </param>
        /// <returns>
        /// The layouts, or an empty list when none fits.
        /// </returns>
        IReadOnlyList<LayoutCandidate> FindLayouts(Stream image);

        /// <summary>
        /// Opens the image with a layout from <see cref="FindLayouts"/>.
        /// </summary>
        /// <param name="image">
        /// The image.
        /// </param>
        /// <param name="readOnly">
        /// True to refuse every change.
        /// </param>
        /// <param name="layoutId">
        /// The <see cref="LayoutCandidate.Id"/>.
        /// </param>
        /// <returns>
        /// The mounted driver.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown when the id is not a layout of this provider or does not fit the image's size.
        /// </exception>
        IFileSystemDriver MountWithLayout(Stream image, bool readOnly, string layoutId);

        /// <summary>
        /// Opens the image with a layout typed in by hand.
        /// </summary>
        /// <param name="image">
        /// The image.
        /// </param>
        /// <param name="readOnly">
        /// True to refuse every change.
        /// </param>
        /// <param name="options">
        /// Values for <see cref="CustomLayoutOptions"/>; a missing one takes its default.
        /// </param>
        /// <returns>
        /// The mounted driver.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown when a value fails its check, or the values do not describe a layout that fits.
        /// </exception>
        IFileSystemDriver MountWithCustomLayout(Stream image, bool readOnly, IReadOnlyDictionary<string, string> options);
    }
}
