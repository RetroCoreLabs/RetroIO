//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace RetroIO.Storage.Core.FileSources
{
    /// <summary>
    /// Which group a kind of source belongs to, for a program's "open" or "connect" menu.
    /// </summary>
    public enum FileSourceGroup
    {
        /// <summary>
        /// A folder on this computer.
        /// </summary>
        Local = 0,

        /// <summary>
        /// A file server reached over a network.
        /// </summary>
        Server,

        /// <summary>
        /// A disk image or archive file.
        /// </summary>
        DiskImage,
    }

    /// <summary>
    /// One kind of source: what it is, the settings it needs to connect, and how to open one.
    /// </summary>
    /// <remarks>
    /// A program builds its connect window from <see cref="ConnectionOptions"/> alone, the way it
    /// builds a blank-disk window from the blank layouts. Every option passes its own
    /// <see cref="OptionDescription.Check"/> before <see cref="OpenAsync"/> is called; a secret
    /// option (a password) is never saved by the program.
    /// </remarks>
    public interface IFileSourceKind
    {
        /// <summary>
        /// Gets the stable id, such as <c>ftp</c> or <c>sftp</c>; also the URI scheme where there is one.
        /// </summary>
        string Id { get; }

        /// <summary>
        /// Gets the name to show, such as "SFTP (SSH file transfer)".
        /// </summary>
        string Name { get; }

        /// <summary>
        /// Gets a sentence saying what this kind reaches, for a tooltip.
        /// </summary>
        string Description { get; }

        /// <summary>
        /// Gets the group it is listed under.
        /// </summary>
        FileSourceGroup Group { get; }

        /// <summary>
        /// Gets a value indicating whether a file manager should offer this kind. False for a kind
        /// meant for servers only (Azure blob storage, which RetroServer serves from).
        /// </summary>
        bool OfferInFileManager { get; }

        /// <summary>
        /// Gets the settings needed to open a source of this kind, in the order a window shows them.
        /// </summary>
        IReadOnlyList<OptionDescription> ConnectionOptions { get; }

        /// <summary>
        /// Opens a source of this kind.
        /// </summary>
        /// <param name="options">
        /// The settings by option id, in text form; a setting not given takes its default.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// The open source; the caller disposes it.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown with <see cref="FileSourceError.InvalidValue"/> when a setting is refused, or with
        /// the reason the connection failed.
        /// </exception>
        Task<IFileSource> OpenAsync(IReadOnlyDictionary<string, string> options, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// The list of kinds a program offers. Each package adds its own (see its
    /// <c>FileSourceKinds.AddTo</c>), so a program that references a package gets its kinds.
    /// </summary>
    public sealed class FileSourceKindRegistry
    {
        private readonly List<IFileSourceKind> _kinds = new List<IFileSourceKind>();

        /// <summary>
        /// Gets the kinds, in the order they were added.
        /// </summary>
        public IReadOnlyList<IFileSourceKind> Kinds => _kinds;

        /// <summary>
        /// Adds a kind.
        /// </summary>
        /// <param name="kind">
        /// The kind.
        /// </param>
        /// <exception cref="ArgumentException">
        /// Thrown when a kind with the same id is already there.
        /// </exception>
        public void Add(IFileSourceKind kind)
        {
            ArgumentNullException.ThrowIfNull(kind);
            if (Find(kind.Id) != null)
            {
                throw new ArgumentException("A file source kind '" + kind.Id + "' is already registered.", nameof(kind));
            }

            _kinds.Add(kind);
        }

        /// <summary>
        /// Finds a kind by id, ignoring case.
        /// </summary>
        /// <param name="id">
        /// The id.
        /// </param>
        /// <returns>
        /// The kind, or null.
        /// </returns>
        public IFileSourceKind? Find(string id)
        {
            for (int i = 0; i < _kinds.Count; i++)
            {
                if (string.Equals(_kinds[i].Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    return _kinds[i];
                }
            }

            return null;
        }
    }
}
