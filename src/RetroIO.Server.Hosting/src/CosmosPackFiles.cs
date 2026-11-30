//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers;

namespace RetroIO.Server.Hosting;

/// <summary>
/// One file of a COSMOS pack, as the management tool lists it.
/// </summary>
public sealed class CosmosPackFile
{
    /// <summary>
    /// Gets or sets the user folder the file is in.
    /// </summary>
    public string User { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the file name with its type, for example <c>HELLO:SYMB</c>.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the file type, or null when the file has none.
    /// </summary>
    public string? Type { get; set; }

    /// <summary>
    /// Gets or sets the file length in bytes.
    /// </summary>
    public long Bytes { get; set; }

    /// <summary>
    /// Gets or sets the last write time, UTC, as the storage gives it.
    /// </summary>
    public DateTime ModifiedUtc { get; set; }
}

/// <summary>
/// How reading one file of a pack went.
/// </summary>
public enum CosmosFileReadResult
{
    /// <summary>
    /// The bytes were read.
    /// </summary>
    Done,

    /// <summary>
    /// There is no such pack, user or file.
    /// </summary>
    NotFound,

    /// <summary>
    /// The file is larger than the limit; nothing was read.
    /// </summary>
    TooBig,

    /// <summary>
    /// The storage refused or failed the read; the message says why.
    /// </summary>
    Failed,
}

/// <summary>
/// Lists and reads the files of a COSMOS pack for the management tool, and opens an archive image
/// read-only for one read without mounting it.
/// </summary>
/// <remarks>
/// Everything goes through the same file store the COSMOS file server uses (<see cref="FaUserFolders"/>),
/// so the management tool sees exactly the names and bytes a SINTRAN client would get.
/// </remarks>
public static class CosmosPackFiles
{
    // The path the image is seen at by the store; any fixed path works, the store is rooted there.
    private const string MountPath = "/fa-server";

    // Bytes read from the store per call.
    private const int ChunkSize = 64 * 1024;

    /// <summary>
    /// Lists every file of every user of a pack.
    /// </summary>
    /// <param name="folders">
    /// The pack's user folders.
    /// </param>
    /// <returns>
    /// The files, user by user, each user's files in the order the store gives them.
    /// </returns>
    public static List<CosmosPackFile> List(FaUserFolders folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        List<CosmosPackFile> list = new List<CosmosPackFile>();
        IReadOnlyList<string> users = folders.ListUsers();
        for (int u = 0; u < users.Count; u++)
        {
            // The management tool reads as the server itself, which passes every rights check.
                IFaFileStore? store = folders.ForUser(users[u], SystemSecurityContext.Instance);
            if (store == null)
            {
                continue;
            }

            IReadOnlyList<FaFileInfo> files = store.ListFiles();
            for (int i = 0; i < files.Count; i++)
            {
                FaFileInfo f = files[i];
                string full = FullName(f.Name);
                int colon = full.LastIndexOf(':');
                list.Add(new CosmosPackFile
                {
                    User = users[u],
                    Name = full,
                    Type = colon >= 0 && colon < full.Length - 1 ? full.Substring(colon + 1) : null,
                    Bytes = f.ByteLength,
                    ModifiedUtc = f.ModifiedUtc,
                });
            }
        }

        return list;
    }

    /// <summary>
    /// Reads one whole file of a pack, if it is not larger than the limit.
    /// </summary>
    /// <param name="folders">
    /// The pack's user folders.
    /// </param>
    /// <param name="user">
    /// The user folder.
    /// </param>
    /// <param name="name">
    /// The file name with its type, for example <c>HELLO:SYMB</c>.
    /// </param>
    /// <param name="maxBytes">
    /// The largest file that is read.
    /// </param>
    /// <param name="bytes">
    /// Receives the bytes when it worked; null otherwise.
    /// </param>
    /// <param name="message">
    /// Receives what went wrong, in plain words; empty when it worked.
    /// </param>
    /// <returns>
    /// How it went.
    /// </returns>
    public static CosmosFileReadResult Read(FaUserFolders folders, string user, string name, long maxBytes, out byte[]? bytes, out string message)
    {
        ArgumentNullException.ThrowIfNull(folders);
        bytes = null;
        message = string.Empty;
        // The management tool reads as the server itself, which passes every rights check.
            IFaFileStore? store = string.IsNullOrWhiteSpace(user) ? null : folders.ForUser(user.Trim(), SystemSecurityContext.Instance);
        if (store == null)
        {
            message = "There is no user " + user + " here.";
            return CosmosFileReadResult.NotFound;
        }

        FaFileInfo? found = Find(store, name);
        if (found == null)
        {
            message = "User " + user + " has no file " + name + ".";
            return CosmosFileReadResult.NotFound;
        }

        if (found.ByteLength > maxBytes)
        {
            message = "The file " + name + " is " + found.ByteLength + " bytes; the most that can be read here is " + maxBytes + " bytes.";
            return CosmosFileReadResult.TooBig;
        }

        FaStoreStatus status = store.Open(name.Trim(), false, out ushort handle);
        if (status != FaStoreStatus.Ok)
        {
            message = "The file " + name + " could not be opened: " + status + ".";
            return status == FaStoreStatus.NoSuchFile ? CosmosFileReadResult.NotFound : CosmosFileReadResult.Failed;
        }

        try
        {
            byte[] buffer = new byte[found.ByteLength];
            long offset = 0;
            while (offset < buffer.Length)
            {
                int want = (int)Math.Min(ChunkSize, buffer.Length - offset);
                status = store.Read(handle, offset, buffer.AsSpan((int)offset, want), out int got);
                if (status != FaStoreStatus.Ok)
                {
                    message = "The file " + name + " could not be read: " + status + ".";
                    return CosmosFileReadResult.Failed;
                }

                if (got == 0)
                {
                    // The file ended before the length the listing gave; keep what is there.
                    Array.Resize(ref buffer, (int)offset);
                    break;
                }

                offset += got;
            }

            bytes = buffer;
            return CosmosFileReadResult.Done;
        }
        finally
        {
            store.Close(handle);
        }
    }

    /// <summary>
    /// Opens a SINTRAN disk image read-only as user folders, the way the file server opens a pack, so
    /// one file can be read without mounting it.
    /// </summary>
    /// <param name="imagePath">
    /// The unpacked image on this computer.
    /// </param>
    /// <param name="tempCacheDir">
    /// The folder for temporary copies of open files.
    /// </param>
    /// <param name="location">
    /// Where the files are, as text for messages.
    /// </param>
    /// <param name="owned">
    /// Collects what must be closed when the caller is done.
    /// </param>
    /// <returns>
    /// The image's user folders.
    /// </returns>
    public static FaUserFolders OpenImage(string imagePath, string tempCacheDir, string location, XmsgFileServerStore.DisposeAll owned)
    {
        ArgumentNullException.ThrowIfNull(owned);
        ServedSources sources = new ServedSources();
        owned.Add(sources);
        IFileSource source = sources.Open("ndfs", imagePath, true);
        FileSourceFileSystemBackend backend = new FileSourceFileSystemBackend(source, MountPath, tempCacheDir);
        return new FaUserFolders(backend, MountPath, location);
    }

    private static FaFileInfo? Find(IFaFileStore store, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        // Compared as whole names: a folder store keeps the type apart, while an image store keeps
        // "NAME:TYPE" in the name itself (measured on FLOPPY-360KB.img).
        string wanted = name.Trim();
        IReadOnlyList<FaFileInfo> files = store.ListFiles();
        for (int i = 0; i < files.Count; i++)
        {
            if (string.Equals(FullName(files[i].Name), wanted, StringComparison.OrdinalIgnoreCase))
            {
                return files[i];
            }
        }

        return null;
    }

    // The name with its type, as a client writes it after the user: NAME:TYPE.
    private static string FullName(FaFileName n)
    {
        return n.Type == null ? n.Name : n.Name + ":" + n.Type;
    }
}
