//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

using RetroIO.Storage.Core;

namespace RetroIO.Protocols.Xmsg.Ndfs
{
    /// <summary>
    /// One pack (a SINTRAN directory) the COSMOS file server offers: its name, its user folders, and
    /// whether it may be changed and whether it checks who asks.
    /// </summary>
    public sealed class FaPack
    {
        /// <summary>
        /// Initialises a pack.
        /// </summary>
        /// <param name="name">
        /// The pack name a client writes in <c>(PACK:USER)</c>, for example <c>PACK-TWO</c>.
        /// </param>
        /// <param name="folders">
        /// The pack's user folders.
        /// </param>
        /// <param name="readOnly">
        /// True to refuse every change to the pack.
        /// </param>
        /// <param name="security">
        /// True to let in only users the shared user store knows; false lets everyone in.
        /// </param>
        /// <exception cref="ArgumentException">
        /// Thrown when the name is empty.
        /// </exception>
        /// <exception cref="ArgumentNullException">
        /// Thrown when the folders are null.
        /// </exception>
        public FaPack(string name, FaUserFolders folders, bool readOnly, bool security)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("A pack needs a name.", nameof(name));
            }

            Name = name.Trim().ToUpperInvariant();
            Folders = folders ?? throw new ArgumentNullException(nameof(folders));
            ReadOnly = readOnly;
            Security = security;

            // A pack with its own rights check checks rights exactly when its security is on (Ronny,
            // 2026-11-30: with security off everyone sees everything, and can write unless the pack is
            // read-only). The settings object is shared with the check, so a change of the switch while
            // the server runs reaches it at once.
            if (folders.PackRights != null)
            {
                folders.PackRights.CheckRights = security;
            }
        }

        /// <summary>
        /// Gets the pack name, in capitals as SINTRAN shows it.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Gets the pack's user folders.
        /// </summary>
        public FaUserFolders Folders { get; }

        /// <summary>
        /// Gets a value indicating whether every change to the pack is refused.
        /// </summary>
        public bool ReadOnly { get; }

        /// <summary>
        /// Gets a value indicating whether only users the shared user store knows are let in, their
        /// passwords are checked, and each file's rights decide who may read, write and change it.
        /// </summary>
        public bool Security { get; }

        /// <summary>
        /// Makes a copy of this pack with other settings; the user folders stay the same.
        /// </summary>
        /// <param name="name">
        /// The new name.
        /// </param>
        /// <param name="readOnly">
        /// The new read-only setting.
        /// </param>
        /// <param name="security">
        /// The new security setting.
        /// </param>
        /// <returns>
        /// The copy.
        /// </returns>
        public FaPack With(string name, bool readOnly, bool security)
        {
            return new FaPack(name, Folders, readOnly, security);
        }
    }

    /// <summary>
    /// The packs a COSMOS file server offers, by name, with the one used when a client names none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A client names a pack as <c>(PACK-TWO:BOB)FILE:SYMB</c>; with no pack, <c>(BOB)FILE:SYMB</c>,
    /// the default pack is used. A user is the same user in every pack: BOB on PACK-ONE and BOB on
    /// PACK-TWO is one person, so the security check asks the same question for both.
    /// </para>
    /// <para>
    /// The list can change while the server runs (the management tool adds, removes and renames
    /// packs), so every read and change goes through one lock. A conversation that already holds a
    /// pack's files keeps them until it asks again.
    /// </para>
    /// <para>
    /// Another user's files are reached through rights: <c>(BOB)FILE</c> asked by ALICE is checked as
    /// ALICE, who is BOB's owner, friend or public, by the rights check in front of the pack's storage.
    /// </para>
    /// </remarks>
    public sealed class FaPackSet
    {
        /// <summary>
        /// The pack name a server with one store has always shown.
        /// </summary>
        public const string DefaultPackName = "PACK-ONE";

        private readonly object _gate = new object();
        private readonly List<FaPack> _packs = new List<FaPack>();
        private readonly Func<string, bool>? _userExists;
        private string _defaultName = string.Empty;

        /// <summary>
        /// Initialises an empty pack list.
        /// </summary>
        /// <param name="userExists">
        /// Answers whether the shared user store knows a user; asked only for a pack with security on, and
        /// only about the caller, never about the user whose files are reached.
        /// Null means no user store, so a secure pack lets nobody in.
        /// </param>
        public FaPackSet(Func<string, bool>? userExists = null)
        {
            _userExists = userExists;
        }

        /// <summary>
        /// Makes a pack list holding one pack, <see cref="DefaultPackName"/>, over the given folders,
        /// writable and with security off - what a server with one store has always served.
        /// </summary>
        /// <param name="folders">
        /// The user folders.
        /// </param>
        /// <returns>
        /// The pack list.
        /// </returns>
        public static FaPackSet Single(FaUserFolders folders)
        {
            FaPackSet set = new FaPackSet();
            set.Add(new FaPack(DefaultPackName, folders, false, false));
            return set;
        }

        /// <summary>
        /// Gets or sets how a user's stored SINTRAN password word is found: given a user name, the
        /// word stored beside the password hash, or null when the user has none (the password has not
        /// been set since words were kept) or is unknown. Null means no user store, so a pack with
        /// security on lets nobody in.
        /// </summary>
        public Func<string, ushort?>? PasswordWordOf { get; set; }

        /// <summary>
        /// Gets or sets how the logged-in user of a conversation is made into a caller for the rights
        /// check: given a user name, its context from the shared user store (its groups, and whether it
        /// is an administrator), or null when the store does not know it. Null means no user store; the
        /// caller is then made from the name alone (<see cref="CallerFor"/>).
        /// </summary>
        public Func<string, ISecurityContext?>? CallerOf { get; set; }

        /// <summary>
        /// Makes the caller the rights check judges for a conversation's logged-in user.
        /// </summary>
        /// <param name="user">
        /// The logged-in user's name; null or empty when the conversation has none.
        /// </param>
        /// <returns>
        /// The user's context from the shared user store, with the administrator flag taken off (an
        /// administrator gets only the file's own rights here, as SYSTEM on SINTRAN); when the store does not know the user, a
        /// context with the name only (no groups, not an administrator); the anonymous context when
        /// there is no user.
        /// </returns>
        public ISecurityContext CallerFor(string? user)
        {
            if (string.IsNullOrWhiteSpace(user))
            {
                return AnonymousSecurityContext.Instance;
            }

            string name = user.Trim();
            Func<string, ISecurityContext?>? lookup = CallerOf;
            ISecurityContext? known = lookup == null ? null : lookup(name);
            if (known != null && known.IsAdministrator)
            {
                // SINTRAN's rules on COSMOS (Ronny, 2026-12-13, plan item A4): over this file server an
                // administrator gets only the rights the file itself gives, as SYSTEM does on SINTRAN.
                // MEASURED 2026-12-12 on a private D100 copy (RetroIO 543dab0d): SYSTEM over *FA-SERVER
                // reading another user's file with public access NONE is refused with 73, replacing it
                // with 75. So the caller is the same user, groups and properties, without the
                // administrator flag. Only this server does this: TNFS, FTP, Econet and the management
                // API hand the shared rights check the user's own context, and the administrator keeps
                // full rights there. The rights check and the storage interface are not changed.
                return new UserSecurityContext(
                    known.UserId ?? name.ToUpperInvariant(),
                    known.UserDisplayName,
                    known.Groups,
                    false,
                    new Dictionary<string, object>(known.Properties));
            }

            if (known != null)
            {
                return known;
            }

            string upper = name.ToUpperInvariant();
            return new UserSecurityContext(upper, upper);
        }

        /// <summary>
        /// Checks the password word a client sent for a user on a pack. A pack with security off takes
        /// any word. A pack with security on takes only the word stored for that user; a user with no
        /// stored word is refused, whatever was sent.
        /// </summary>
        /// <param name="pack">
        /// The pack the user is logging in to.
        /// </param>
        /// <param name="user">
        /// The user name as the client sent it.
        /// </param>
        /// <param name="sentWord">
        /// The password word from the request.
        /// </param>
        /// <returns>
        /// True when the login is accepted.
        /// </returns>
        public bool PasswordAccepted(FaPack pack, string user, ushort sentWord)
        {
            ArgumentNullException.ThrowIfNull(pack);
            if (!pack.Security)
            {
                return true;
            }

            Func<string, ushort?>? lookup = PasswordWordOf;
            if (lookup == null || string.IsNullOrWhiteSpace(user))
            {
                return false;
            }

            ushort? stored = lookup(user.Trim());
            if (!stored.HasValue || stored.Value != sentWord)
            {
                return false;
            }

            // Ronny, 2026-12-08: a secured pack also needs the user's "may use the XMSG file server" right.
            // Packs with security off stay open to any name (returned above), as real ND machines use them.
            Func<string, bool>? mayUse = MayUseFileServer;
            return mayUse == null || mayUse(user.Trim());
        }

        /// <summary>
        /// Gets or sets how a user's right to use the XMSG file server is checked on a pack with security on:
        /// given a user name, true when the user has the right. Null means no right check (only the password).
        /// </summary>
        public Func<string, bool>? MayUseFileServer { get; set; }

        /// <summary>
        /// Gets the name of the pack used when a client names none, or empty when there are no packs.
        /// </summary>
        public string DefaultName
        {
            get
            {
                lock (_gate)
                {
                    return _defaultName;
                }
            }
        }

        /// <summary>
        /// Gets a copy of the packs, in the order they were added.
        /// </summary>
        /// <returns>
        /// The packs.
        /// </returns>
        public IReadOnlyList<FaPack> List()
        {
            lock (_gate)
            {
                return _packs.ToArray();
            }
        }

        /// <summary>
        /// Adds a pack. The first pack added becomes the default.
        /// </summary>
        /// <param name="pack">
        /// The pack.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when a pack of that name is already there.
        /// </exception>
        public void Add(FaPack pack)
        {
            ArgumentNullException.ThrowIfNull(pack);
            lock (_gate)
            {
                if (IndexOf(pack.Name) >= 0)
                {
                    throw new InvalidOperationException(
                        "Two packs are both named " + pack.Name + ". Give one of them a name override.");
                }

                _packs.Add(pack);
                if (_defaultName.Length == 0)
                {
                    _defaultName = pack.Name;
                }
            }
        }

        /// <summary>
        /// Removes a pack. When it was the default, the first pack left becomes the default.
        /// </summary>
        /// <param name="name">
        /// The pack name.
        /// </param>
        /// <returns>
        /// The removed pack, or null when there is none of that name.
        /// </returns>
        public FaPack? Remove(string name)
        {
            lock (_gate)
            {
                int index = IndexOf(name);
                if (index < 0)
                {
                    return null;
                }

                FaPack removed = _packs[index];
                _packs.RemoveAt(index);
                if (string.Equals(_defaultName, removed.Name, StringComparison.OrdinalIgnoreCase))
                {
                    _defaultName = _packs.Count > 0 ? _packs[0].Name : string.Empty;
                }

                return removed;
            }
        }

        /// <summary>
        /// Changes a pack's name, read-only setting and security setting in one step.
        /// </summary>
        /// <param name="name">
        /// The pack's current name.
        /// </param>
        /// <param name="newName">
        /// The new name; the same name keeps it.
        /// </param>
        /// <param name="readOnly">
        /// The new read-only setting.
        /// </param>
        /// <param name="security">
        /// The new security setting.
        /// </param>
        /// <returns>
        /// The changed pack, or null when there is none of that name.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the new name is taken by another pack.
        /// </exception>
        public FaPack? Change(string name, string newName, bool readOnly, bool security)
        {
            lock (_gate)
            {
                int index = IndexOf(name);
                if (index < 0)
                {
                    return null;
                }

                int taken = IndexOf(newName);
                if (taken >= 0 && taken != index)
                {
                    throw new InvalidOperationException("A pack named " + newName.Trim().ToUpperInvariant() + " is already there.");
                }

                FaPack old = _packs[index];
                FaPack changed = old.With(newName, readOnly, security);
                _packs[index] = changed;
                if (string.Equals(_defaultName, old.Name, StringComparison.OrdinalIgnoreCase))
                {
                    _defaultName = changed.Name;
                }

                return changed;
            }
        }

        /// <summary>
        /// Puts a newly opened pack in the place of an old one, keeping its place in the list and its
        /// default setting. Used when a pack is opened again with other settings, for example when a
        /// read-only image is made writable.
        /// </summary>
        /// <param name="name">
        /// The old pack's name.
        /// </param>
        /// <param name="pack">
        /// The new pack.
        /// </param>
        /// <returns>
        /// The old pack, or null when there is none of that name (nothing is changed then).
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the new pack's name is taken by another pack.
        /// </exception>
        public FaPack? Replace(string name, FaPack pack)
        {
            ArgumentNullException.ThrowIfNull(pack);
            lock (_gate)
            {
                int index = IndexOf(name);
                if (index < 0)
                {
                    return null;
                }

                int taken = IndexOf(pack.Name);
                if (taken >= 0 && taken != index)
                {
                    throw new InvalidOperationException("A pack named " + pack.Name + " is already there.");
                }

                FaPack old = _packs[index];
                _packs[index] = pack;
                if (string.Equals(_defaultName, old.Name, StringComparison.OrdinalIgnoreCase))
                {
                    _defaultName = pack.Name;
                }

                return old;
            }
        }

        /// <summary>
        /// Finds a pack by name.
        /// </summary>
        /// <param name="name">
        /// The pack name, or null or empty for the default pack.
        /// </param>
        /// <returns>
        /// The pack, or null when there is none of that name.
        /// </returns>
        public FaPack? Find(string? name)
        {
            lock (_gate)
            {
                int index = IndexOf(string.IsNullOrWhiteSpace(name) ? _defaultName : name);
                return index >= 0 ? _packs[index] : null;
            }
        }

        /// <summary>
        /// Gets one user's files on one pack, as that pack allows them to be used.
        /// </summary>
        /// <param name="packName">
        /// The pack name, or null or empty for the default pack.
        /// </param>
        /// <param name="user">
        /// The SINTRAN user name.
        /// </param>
        /// <param name="pack">
        /// Receives the pack, or null when there is none of that name.
        /// </param>
        /// <returns>
        /// The user's files, or null when the pack or the user is not there, or the pack has security
        /// on and the shared user store does not know the caller (the user itself when no caller is
        /// given). On a secure pack every user on the pack is reachable; the rights check decides what
        /// the caller may do with each file. On a read-only pack every change to the files is refused.
        /// </returns>
        public IFaFileStore? ForUser(string? packName, string? user, out FaPack? pack)
        {
            return ForUser(packName, user, null, out pack);
        }

        /// <summary>
        /// Gets one user's files on one pack as a caller reaches them, as that pack allows them to be
        /// used. Every storage call is made as the caller, so the rights check judges the caller.
        /// </summary>
        /// <param name="packName">
        /// The pack name, or null or empty for the default pack.
        /// </param>
        /// <param name="user">
        /// The SINTRAN user whose files are reached.
        /// </param>
        /// <param name="caller">
        /// Who is asking: the conversation's logged-in user. Null means the user itself.
        /// </param>
        /// <param name="pack">
        /// Receives the pack, or null when there is none of that name.
        /// </param>
        /// <returns>
        /// The user's files, or null when the pack or the user is not there, or the pack has security
        /// on and the shared user store does not know the caller (the user itself when no caller is
        /// given). On a secure pack every user on the pack is reachable; the rights check decides what
        /// the caller may do with each file. On a read-only pack every change to the files is refused.
        /// </returns>
        public IFaFileStore? ForUser(string? packName, string? user, ISecurityContext? caller, out FaPack? pack)
        {
            pack = Find(packName);
            if (pack == null || user == null)
            {
                return null;
            }

            // Security on: only a CALLER the shared user store knows is let in. The same question for
            // every pack, because a user is the same user everywhere. Whose files are reached is not
            // asked: a secure pack shows ALL of its users (on a disk image, every user the image
            // holds, whether or not the user store knows them), and the rights check in front of the
            // pack's storage decides what the caller may do with each file (Ronny, 2026-11-30). With
            // no caller given the user itself is the caller. The password word is checked by the file
            // server on every request that reaches the pack (PasswordAccepted), not here.
            if (pack.Security)
            {
                string? callerName = caller == null ? user.Trim() : caller.UserDisplayName?.Trim();
                if (_userExists == null || string.IsNullOrEmpty(callerName) || !_userExists(callerName))
                {
                    return null;
                }
            }

            IFaFileStore? store = caller == null ? pack.Folders.ForUser(user) : pack.Folders.ForUser(user, caller);
            if (store == null || !pack.ReadOnly)
            {
                return store;
            }

            return new ReadOnlyFaFileStore(store);
        }

        private int IndexOf(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return -1;
            }

            string wanted = name.Trim();
            for (int i = 0; i < _packs.Count; i++)
            {
                if (string.Equals(_packs[i].Name, wanted, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            return -1;
        }
    }

    /// <summary>
    /// A user's files on a read-only pack: reading works, and every change is refused before it
    /// reaches the storage, so nothing on disk changes.
    /// </summary>
    /// <remarks>
    /// The refusal is <see cref="FaStoreStatus.WrongAccess"/>, which the server reports with its
    /// general refusal, SINTRAN error 97 (TRANSFER ERROR). MEASURED 2026-12-12 on a private D100
    /// copy: D100's own *FA-SERVER refused a create on a write-protected pack with the same 97 on
    /// the open (test AReadOnlyPack_RefusesACreate_WithError97_AsD100DoesForAWriteProtectedPack).
    /// The write protection there was RetroCore's SMD model (a read-only mount), not a real drive.
    /// </remarks>
    internal sealed class ReadOnlyFaFileStore : IFaFileStore
    {
        private readonly IFaFileStore _inner;

        /// <summary>
        /// Initialises the read-only view.
        /// </summary>
        /// <param name="inner">
        /// The files it reads from.
        /// </param>
        public ReadOnlyFaFileStore(IFaFileStore inner)
        {
            _inner = inner;
        }

        /// <inheritdoc/>
        public string Location
        {
            get { return _inner.Location; }
        }

        /// <inheritdoc/>
        public IReadOnlyList<FaFileInfo> ListFiles()
        {
            return _inner.ListFiles();
        }

        /// <inheritdoc/>
        public FaStoreStatus Create(string specification, out ushort fileNumber)
        {
            fileNumber = 0;
            return FaStoreStatus.WrongAccess;
        }

        /// <inheritdoc/>
        public FaStoreStatus Delete(string specification)
        {
            return FaStoreStatus.WrongAccess;
        }

        /// <inheritdoc/>
        public FaStoreStatus Open(string specification, bool forWrite, out ushort handle)
        {
            if (forWrite)
            {
                handle = 0;
                return FaStoreStatus.WrongAccess;
            }

            return _inner.Open(specification, false, out handle);
        }

        /// <inheritdoc/>
        public FaStoreStatus Close(ushort handle)
        {
            return _inner.Close(handle);
        }

        /// <inheritdoc/>
        public FaStoreStatus Read(ushort handle, long offset, Span<byte> destination, out int bytesRead)
        {
            return _inner.Read(handle, offset, destination, out bytesRead);
        }

        /// <inheritdoc/>
        public FaStoreStatus Write(ushort handle, long offset, ReadOnlySpan<byte> source)
        {
            return FaStoreStatus.WrongAccess;
        }

        /// <inheritdoc/>
        public FaStoreStatus SetLength(ushort handle, long byteLength)
        {
            return FaStoreStatus.WrongAccess;
        }
    }
}
