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
    /// The same user as another caller, but one the rights check always treats as other (public),
    /// never as the owner or a friend of a file.
    /// </summary>
    /// <remarks>
    /// An Acorn Level 2/3 file server decides owner or not by the PATH a file is reached through:
    /// through the user's home folder the user is the owner, through a path that starts at <c>$</c>
    /// the user gets only public access, even to the user's own folder (Acorn Econet Level 2/3 user
    /// guide, pages 24-26). A server makes one of these per session, next to the session's own
    /// caller, and picks one of the two for each call, so nothing is allocated per call.
    /// Everything else (who the user is, administrator or not) is the wrapped caller's.
    /// </remarks>
    public sealed class PublicStandingSecurityContext : ISecurityContext
    {
        private readonly ISecurityContext _inner;

        /// <summary>
        /// Makes the public-only twin of a caller.
        /// </summary>
        /// <param name="inner">
        /// The caller it stands for.
        /// </param>
        public PublicStandingSecurityContext(ISecurityContext inner)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        /// <summary>
        /// The caller this one stands for.
        /// </summary>
        public ISecurityContext Inner => _inner;

        /// <inheritdoc/>
        public string? UserId => _inner.UserId;

        /// <inheritdoc/>
        public string? UserDisplayName => _inner.UserDisplayName;

        /// <inheritdoc/>
        public string[] Groups => _inner.Groups;

        /// <inheritdoc/>
        public bool IsAnonymous => _inner.IsAnonymous;

        /// <inheritdoc/>
        public bool IsAdministrator => _inner.IsAdministrator;

        /// <inheritdoc/>
        public IReadOnlyDictionary<string, object> Properties => _inner.Properties;

        /// <inheritdoc/>
        public T? GetProperty<T>(string key)
        {
            return _inner.GetProperty<T>(key);
        }

        /// <inheritdoc/>
        public bool HasPermission(string permission)
        {
            return _inner.HasPermission(permission);
        }
    }
}
