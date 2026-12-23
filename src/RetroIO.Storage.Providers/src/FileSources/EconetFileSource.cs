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
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using RetroIO.Protocols.Econet.Client;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Storage.Providers.FileSources
{
    /// <summary>
    /// An Acorn Econet file server, reached over AUN (Econet over UDP), as an
    /// <see cref="IFileSource"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The AUN client logs in, examines a folder, loads and saves a file, deletes, renames and makes
    /// folders. A file is saved with load and execute address 0.
    /// </para>
    /// <para>
    /// The Acorn access of a file or folder is offered as five flag properties (owner read, owner
    /// write, locked, public read, public write), read from the Examine access byte and changed
    /// with the server's <c>*ACCESS</c> command. A locked object cannot be deleted (Level 3 answers
    /// C3h, "Entry locked"), and a delete never unlocks it first: the user clears
    /// <see cref="LockedKey"/> through the properties, then deletes.
    /// </para>
    /// </remarks>
    public sealed class EconetFileSource : FileSourceBase, IFileSource
    {
        /// <summary>
        /// The property key of the owner's read access (access byte b2): true or false.
        /// </summary>
        public const string OwnerReadKey = "econet.owner_read";

        /// <summary>
        /// The property key of the owner's write access (access byte b3): true or false.
        /// </summary>
        public const string OwnerWriteKey = "econet.owner_write";

        /// <summary>
        /// The property key of the lock (access byte b4): true or false. A locked file or folder
        /// cannot be deleted.
        /// </summary>
        public const string LockedKey = "econet.locked";

        /// <summary>
        /// The property key of read access for other users (access byte b0): true or false.
        /// </summary>
        public const string PublicReadKey = "econet.public_read";

        /// <summary>
        /// The property key of write access for other users (access byte b1): true or false.
        /// </summary>
        public const string PublicWriteKey = "econet.public_write";

        // The access byte as Examine gives it, measured on Acorn's Level 3 file server 1.25 under
        // BeebEm (2026-11-30, fixtures level3-1.25-examine.bin and level3-1.25-examine-root.bin):
        // b0 public read, b1 public write, b2 owner read, b3 owner write, b4 locked, b5 directory.
        private const byte PublicReadBit = 0x01;
        private const byte PublicWriteBit = 0x02;
        private const byte OwnerReadBit = 0x04;
        private const byte OwnerWriteBit = 0x08;
        private const byte LockedBit = 0x10;
        private const byte AccessBits = 0x1F;

        private static readonly string[] AccessKeys = { OwnerReadKey, OwnerWriteKey, LockedKey, PublicReadKey, PublicWriteKey };

        private static readonly byte[] AccessKeyBits = { OwnerReadBit, OwnerWriteBit, LockedBit, PublicReadBit, PublicWriteBit };

        // The five access flags. What each does on Level 3 is from its 1.33 source: SETACC reads the
        // letters, DRSACC refuses owner write without owner read (CFh, "Bad attribute") and keeps
        // only the lock on a folder.
        private static readonly OptionDescription[] AccessDescriptions =
        {
            new OptionDescription
            {
                Id = OwnerReadKey,
                Label = "Owner read",
                Description = "The owner may read the file (R before the slash in *ACCESS). A folder on a Level 3 server has no read or write flags: it keeps only the lock.",
                Kind = OptionKind.Flag,
                Default = "true",
            },
            new OptionDescription
            {
                Id = OwnerWriteKey,
                Label = "Owner write",
                Description = "The owner may change the file (W before the slash in *ACCESS). A Level 3 server refuses write without read (Bad attribute).",
                Kind = OptionKind.Flag,
                Default = "true",
            },
            new OptionDescription
            {
                Id = LockedKey,
                Label = "Locked",
                Description = "The file or folder cannot be deleted (L in *ACCESS). A Level 3 server makes every new folder locked; clear this to delete one.",
                Kind = OptionKind.Flag,
                Default = "false",
            },
            new OptionDescription
            {
                Id = PublicReadKey,
                Label = "Public read",
                Description = "Other users may read the file (R after the slash in *ACCESS).",
                Kind = OptionKind.Flag,
                Default = "false",
            },
            new OptionDescription
            {
                Id = PublicWriteKey,
                Label = "Public write",
                Description = "Other users may change the file (W after the slash in *ACCESS).",
                Kind = OptionKind.Flag,
                Default = "false",
            },
        };

        private readonly AunFileServerClient _client;
        private readonly SemaphoreSlim _one = new SemaphoreSlim(1, 1);
        private readonly string _name;
        private bool _disposed;

        private EconetFileSource(AunFileServerClient client, string name)
        {
            _client = client;
            _name = name;
        }

        /// <summary>
        /// Connects to an Econet file server over AUN and logs in.
        /// </summary>
        /// <param name="host">
        /// The server.
        /// </param>
        /// <param name="port">
        /// The AUN UDP port.
        /// </param>
        /// <param name="user">
        /// The user name.
        /// </param>
        /// <param name="password">
        /// The password, or empty.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// The logged-in source.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown when the server cannot be reached or the login is refused.
        /// </exception>
        public static Task<EconetFileSource> OpenAsync(string host, int port, string user, string password, CancellationToken cancellationToken = default)
        {
            return OpenAsync(host, port, user, password, 1, 1, EconetClientConstants.DefaultClientPort, cancellationToken);
        }

        /// <summary>
        /// Connects to an Econet file server over AUN from a given station and local UDP port, and
        /// logs in.
        /// </summary>
        /// <param name="host">
        /// The server.
        /// </param>
        /// <param name="port">
        /// The AUN UDP port.
        /// </param>
        /// <param name="user">
        /// The user name.
        /// </param>
        /// <param name="password">
        /// The password, or empty.
        /// </param>
        /// <param name="localNet">
        /// Our own net number. AUN does not send it; the server knows us by IP address and UDP port.
        /// </param>
        /// <param name="localStation">
        /// Our own station number. AUN does not send it; the server knows us by IP address and UDP port.
        /// </param>
        /// <param name="localPort">
        /// The local UDP port to send from and listen on.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// The logged-in source.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown when the server cannot be reached, the local port cannot be taken, or the login is refused.
        /// </exception>
        public static Task<EconetFileSource> OpenAsync(string host, int port, string user, string password, byte localNet, byte localStation, int localPort, CancellationToken cancellationToken = default)
        {
            return Task.Run(
                () =>
                {
                    AunFileServerClient client;
                    try
                    {
                        client = new AunFileServerClient(host, port, localNet, localStation, localPort);
                    }
                    catch (SocketException e) when (e.SocketErrorCode == SocketError.AccessDenied || e.SocketErrorCode == SocketError.AddressAlreadyInUse)
                    {
                        // The local port, not the server: another program holds it, or Windows keeps it in one of
                        // its reserved ranges (Hyper-V and WinNAT add ranges that change at each start; RetroCommander
                        // BUGS.md B16, the default 50000 refused once on GitHub's machine).
                        string port = localPort.ToString(CultureInfo.InvariantCulture);
                        throw new FileSourceException(FileSourceError.Protocol, "/",
                            "Cannot use local UDP port " + port + " to reach the Econet server " + host + ": " + e.Message
                            + " Another program may hold it, or Windows may keep it for itself (netsh interface ipv4 show excludedportrange protocol=udp lists those)."
                            + " In the connection's settings, set another local port.", null, e);
                    }
                    catch (Exception e) when (e is SocketException || e is ArgumentException)
                    {
                        throw new FileSourceException(FileSourceError.Protocol, "/", "Cannot reach the Econet server " + host + ": " + e.Message, null, e);
                    }

                    return LogIn(client, user, password, host + ":" + port.ToString(CultureInfo.InvariantCulture));
                },
                cancellationToken);
        }

        /// <summary>
        /// Logs in over a client that is already made (for example one on an in-memory transport).
        /// </summary>
        /// <param name="client">
        /// The client; the source owns it from now on.
        /// </param>
        /// <param name="user">
        /// The user name.
        /// </param>
        /// <param name="password">
        /// The password, or empty.
        /// </param>
        /// <param name="name">
        /// The name the source shows.
        /// </param>
        /// <returns>
        /// The logged-in source.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown when the login is refused or the server does not answer.
        /// </exception>
        public static EconetFileSource LogIn(AunFileServerClient client, string user, string password, string name)
        {
            try
            {
                client.Login(user, string.IsNullOrEmpty(password) ? null : password);
            }
            catch (Exception e) when (e is IOException || e is SocketException)
            {
                client.Dispose();
                FileSourceError error = e is SocketException ? FileSourceError.Protocol : FileSourceError.AccessDenied;
                throw new FileSourceException(error, "/", "The Econet server refused the login: " + e.Message, null, e);
            }

            return new EconetFileSource(client, name);
        }

        /// <inheritdoc/>
        public FileSourceDescription Describe()
        {
            return new FileSourceDescription
            {
                Kind = "econet",
                Name = _name,
                IsReadOnly = false,
                Abilities = DriverCapabilities.Read | DriverCapabilities.ListDirectory | DriverCapabilities.Subdirectories
                    | DriverCapabilities.Write | DriverCapabilities.Delete | DriverCapabilities.Rename | DriverCapabilities.RenameDirectory
                    | DriverCapabilities.CreateDirectory | DriverCapabilities.DeleteDirectory,
                Properties = AccessCapabilities(),
            };
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<FileMetadata>> ListAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return RunAsync(
                p,
                () =>
                {
                    AunDirectoryEntry[] entries = _client.ListDirectory(p);
                    List<FileMetadata> list = new List<FileMetadata>(entries.Length);
                    for (int i = 0; i < entries.Length; i++)
                    {
                        list.Add(new FileMetadata
                        {
                            Name = entries[i].Name,
                            Path = p == "/" ? "/" + entries[i].Name : p + "/" + entries[i].Name,
                            Size = entries[i].Size,
                            IsDirectory = entries[i].IsDirectory,
                        });
                    }

                    return (IReadOnlyList<FileMetadata>)list;
                },
                cancellationToken);
        }

        /// <inheritdoc/>
        public async Task<FileMetadata?> GetEntryAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            if (p == "/")
            {
                return new FileMetadata { Name = "/", Path = "/", IsDirectory = true };
            }

            // The client has no single-entry examine, so the entry is found in its folder's list.
            int cut = p.LastIndexOf('/');
            string folder = cut == 0 ? "/" : p.Substring(0, cut);
            string name = p.Substring(cut + 1);
            IReadOnlyList<FileMetadata> list;
            try
            {
                list = await ListAsync(folder, cancellationToken).ConfigureAwait(false);
            }
            catch (FileSourceException e) when (e.Error == FileSourceError.NotFound)
            {
                return null;
            }

            for (int i = 0; i < list.Count; i++)
            {
                // Acorn file names are matched without regard to case.
                if (string.Equals(list[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return list[i];
                }
            }

            return null;
        }

        /// <inheritdoc/>
        public Task<IReadOnlyDictionary<string, string>> GetPropertiesAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);            if (p == "/")
            {
                // The user's root folder is not an entry of a folder this client can examine.
                return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
            }

            return RunAsync(
                p,
                () =>
                {
                    AunDirectoryEntry entry = FindEntry(p);
                    Dictionary<string, string> values = new Dictionary<string, string>(AccessKeys.Length, StringComparer.Ordinal);
                    for (int i = 0; i < AccessKeys.Length; i++)
                    {
                        values[AccessKeys[i]] = (entry.Access & AccessKeyBits[i]) != 0 ? "true" : "false";
                    }

                    return (IReadOnlyDictionary<string, string>)values;
                },
                cancellationToken);
        }

        /// <inheritdoc/>
        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return RunAsync(p, () => (Stream)new MemoryStream(_client.ReadFile(p), writable: false), cancellationToken);
        }

        /// <inheritdoc/>
        public async Task WriteAsync(string path, Stream content, IReadOnlyDictionary<string, string>? properties = null, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(content);
            string p = NormalizePath(path);
            using MemoryStream all = new MemoryStream();
            await content.CopyToAsync(all, cancellationToken).ConfigureAwait(false);
            byte[] data = all.ToArray();
            await RunAsync(p, () => { _client.WriteFile(p, data); return true; }, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        public Task DeleteAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return RunAsync(p, () => { _client.Delete(p); return true; }, cancellationToken);
        }

        /// <inheritdoc/>
        public Task RenameAsync(string fromPath, string toPath, CancellationToken cancellationToken = default)
        {
            string from = NormalizePath(fromPath);
            string to = NormalizePath(toPath);
            return RunAsync(from, () => { _client.Rename(from, to); return true; }, cancellationToken);
        }

        /// <inheritdoc/>
        public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return RunAsync(p, () => { _client.CreateDirectory(p); return true; }, cancellationToken);
        }

        /// <inheritdoc/>
        public Task DeleteFolderAsync(string path, CancellationToken cancellationToken = default)
        {
            // Delete object (function 20) takes a directory as well as a file.
            string p = NormalizePath(path);
            return RunAsync(p, () => { _client.Delete(p); return true; }, cancellationToken);
        }

        /// <inheritdoc/>
        public Task SetPropertiesAsync(string path, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(changes);
            string p = NormalizePath(path);            if (p == "/")
            {
                return Task.FromException(new FileSourceException(FileSourceError.NotSupported, p, "The access of the user's root folder cannot be changed here."));
            }

            // Every key and value is checked before anything is sent, so nothing changes when one is refused.
            Dictionary<string, object> asked = new Dictionary<string, object>(changes.Count, StringComparer.Ordinal);
            using (IEnumerator<KeyValuePair<string, string>> e = changes.GetEnumerator())
            {
                while (e.MoveNext())
                {
                    asked[e.Current.Key] = e.Current.Value;
                }
            }

            try
            {
                ExtendedAttributeValues.CheckChanges(AccessCapabilities(), asked);
            }
            catch (Exception e) when (e is NotSupportedException || e is ArgumentException)
            {
                return Task.FromException(new FileSourceException(FileSourceError.InvalidValue, p, e.Message, null, e));
            }

            return RunAsync(
                p,
                () =>
                {
                    // A key not given keeps the value it has now, so the access is read first.
                    AunDirectoryEntry before = FindEntry(p);
                    byte access = (byte)(before.Access & AccessBits);
                    for (int i = 0; i < AccessKeys.Length; i++)
                    {
                        if (ExtendedAttributeValues.TryGetBool(asked, AccessKeys[i], out bool on))
                        {
                            access = on ? (byte)(access | AccessKeyBits[i]) : (byte)(access & ~AccessKeyBits[i]);
                        }
                    }

                    _client.SetAccess(p, access);

                    // Read it back: a server can keep less than it was sent. Level 3 keeps only the
                    // lock on a folder (1.33 source, DRSACC), so for a folder only the lock is compared.
                    AunDirectoryEntry after = FindEntry(p);
                    byte compared = after.IsDirectory ? LockedBit : AccessBits;
                    if ((after.Access & compared) != (access & compared))
                    {
                        throw new FileSourceException(
                            FileSourceError.Other,
                            p,
                            "The server took *ACCESS " + AunFileServerClient.FormatAccess(access) + " but reads back " + AunFileServerClient.FormatAccess(after.Access) + ".");
                    }

                    return true;
                },
                cancellationToken);
        }

        /// <summary>
        /// Logs out (BYE) and closes the connection.
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _one.Wait();
            try
            {
                _client.Logout();
            }
            finally
            {
                _client.Dispose();
                _one.Release();
                _one.Dispose();
            }
        }

        // The five access flags, all changeable in place.
        private static FileSystemCapabilities AccessCapabilities()
        {
            return new FileSystemCapabilities
            {
                SupportsExtendedAttributes = true,
                SupportedPropertyKeys = (string[])AccessKeys.Clone(),
                WritablePropertyKeys = (string[])AccessKeys.Clone(),
                PropertyDescriptions = AccessDescriptions,
            };
        }

        // The client has no single-entry examine, so the entry is found in its folder's list. Acorn
        // file names are matched without regard to case. Called inside RunAsync.
        private AunDirectoryEntry FindEntry(string path)
        {
            int cut = path.LastIndexOf('/');
            string folder = cut == 0 ? "/" : path.Substring(0, cut);
            string name = path.Substring(cut + 1);
            AunDirectoryEntry[] entries = _client.ListDirectory(folder);
            for (int i = 0; i < entries.Length; i++)
            {
                if (string.Equals(entries[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return entries[i];
                }
            }

            throw new FileSourceException(FileSourceError.NotFound, path, "No " + path + " on the Econet server.");
        }

        // The server's return codes (FileServerErrors) as file source errors.
        private static FileSourceError FromServer(byte code)
        {
            switch (code)
            {
                case FileServerErrors.NotFound:
                    return FileSourceError.NotFound;
                case FileServerErrors.InsufficientAccess:
                case FileServerErrors.WrongPassword:
                case FileServerErrors.WhoAreYou:
                // C3h, "Entry locked": Level 3's answer to deleting a locked object (measured under
                // BeebEm, 2026-11-30, deleting a folder the file source had made).
                case FileServerErrors.EntryLocked:
                    return FileSourceError.AccessDenied;
                case FileServerErrors.BadPath:
                case FileServerErrors.BadAttribute:
                    return FileSourceError.InvalidValue;
                default:
                    return FileSourceError.Other;
            }
        }

        private Task<T> RunAsync<T>(string path, Func<T> work, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return Task.Run(
                async () =>
                {
                    await _one.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        return work();
                    }
                    catch (Exception e) when (e is SocketException || e is TimeoutException)
                    {
                        throw new FileSourceException(FileSourceError.Protocol, path, e.Message, null, e);
                    }
                    catch (AunFileServerException e)
                    {
                        throw new FileSourceException(FromServer(e.Code), path, e.Message, null, e);
                    }
                    catch (Exception e) when (e is not OperationCanceledException && e is not FileSourceException)
                    {
                        throw Translate(e, path, true);
                    }
                    finally
                    {
                        _one.Release();
                    }
                },
                cancellationToken);
        }
    }
}
