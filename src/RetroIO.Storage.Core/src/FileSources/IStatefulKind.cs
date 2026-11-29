//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Storage.Core.FileSources
{
    /// <summary>
    /// A kind that keeps state of its own between runs in a folder on this computer, such as the
    /// datagram count a COSMOS link must carry on from.
    /// </summary>
    /// <remarks>
    /// A program sets <see cref="StateFolder"/> before <see cref="IFileSourceKind.OpenAsync"/> to
    /// keep that state where it keeps its own settings, or a test to a temporary folder, without
    /// naming the kind. Left null, the kind picks a folder in the user's local application data and
    /// says which in its own documentation.
    /// </remarks>
    public interface IStatefulKind : IFileSourceKind
    {
        /// <summary>
        /// Gets or sets the folder the kind keeps its state in, or null for its own default.
        /// </summary>
        string? StateFolder { get; set; }
    }
}
