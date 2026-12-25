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
using RetroIO.Protocols.Xmsg.Api;
using RetroIO.Protocols.Xmsg.Fa;
using RetroIO.Protocols.Xmsg.ListNames;
using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Protocols.Xmsg.Servers.Fa;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Ndfs.Elements;

namespace RetroIO.Protocols.Xmsg.Hosting.FileSources
{
    /// <summary>
    /// The SINTRAN machines on a COSMOS link as one <see cref="IFileSource"/>: <c>/</c> holds the
    /// machines, <c>/D100</c> the files of the user logged in on D100.
    /// </summary>
    /// <remarks>
    /// <para><b>What each operation sends</b></para>
    ///  - <c>/</c>: the nearest machine's name table, walked as SINTRAN <c>LIST-NAMES</c> does
    ///    (<see cref="ListNamesClient"/>); the rows with port word 1 are the systems.
    ///  - a machine folder: one file-access directory walk (<see cref="FaCommandDriver"/>) for
    ///    <c>(USER)</c>, each reply one 64-byte SINTRAN object entry, read with
    ///    <see cref="ObjectEntry.FromBytes"/>.
    ///  - read, write, delete: one file-access conversation each (<see cref="FaReadDriver"/>,
    ///    <see cref="FaWriteDriver"/>, <see cref="FaCommandDriver"/>).
    /// <para><b>Logging in</b></para>
    /// <para>
    /// There is no separate login message in COSMOS file access: every conversation starts with a
    /// reserve request naming the user and the folded password, and the server refuses it when
    /// either is wrong. So a login is checked by the first operation on a machine. SINTRAN errors
    /// 39 (no such user) and 48 (wrong password) on the reserve step fail with
    /// <see cref="FileSourceError.LoginRefused"/>.
    /// </para>
    /// <para><b>Write</b></para>
    /// <para>
    /// A new file is created with the name in quotes, which is how SINTRAN creates; when the server
    /// answers 62 (file already exists) the file is written again without quotes, which replaces
    /// its contents. File properties are not sent: the write ladder carries none.
    /// </para>
    /// </remarks>
    public sealed class CosmosFileSource : FileSourceBase, IFileSource, IUserLogin
    {
        private const ushort NoSuchUser = 39;
        private const ushort NoSuchFile = 46;
        private const ushort WrongPassword = 48;
        private const ushort FileAlreadyExists = 62;

        private readonly CosmosLink _link;
        private readonly Action _release;
        private readonly SemaphoreSlim _one = new SemaphoreSlim(1, 1);
        private readonly Dictionary<string, Login> _logins = new Dictionary<string, Login>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ushort> _machines = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
        private readonly Login _defaultLogin;
        private bool _disposed;

        internal CosmosFileSource(CosmosLink link, string user, string password, Action release)
        {
            _link = link;
            _release = release;
            _defaultLogin = new Login(user.Length == 0 ? "SYSTEM" : user.ToUpperInvariant(), password);
        }

        /// <summary>
        /// Sets the user to log in as on one machine, from the next operation on it.
        /// </summary>
        /// <param name="machine">
        /// The machine's name, as listed under <c>/</c>, for example <c>D100</c>.
        /// </param>
        /// <param name="user">
        /// The SINTRAN user.
        /// </param>
        /// <param name="password">
        /// Its password, or null or empty for none.
        /// </param>
        /// <exception cref="FileSourceException">
        /// Thrown with <see cref="FileSourceError.InvalidValue"/> for an empty machine or user.
        /// </exception>
        public void SetLogin(string machine, string user, string? password)
        {
            if (string.IsNullOrWhiteSpace(machine) || string.IsNullOrWhiteSpace(user))
            {
                throw new FileSourceException(FileSourceError.InvalidValue, "/", "A login needs a machine and a user.");
            }

            lock (_logins)
            {
                _logins[machine.Trim()] = new Login(user.Trim().ToUpperInvariant(), password ?? string.Empty);
            }
        }

        /// <summary>
        /// Gets the user that is used on a machine.
        /// </summary>
        /// <param name="machine">
        /// The machine's name.
        /// </param>
        /// <returns>
        /// The user.
        /// </returns>
        public string UserOn(string machine)
        {
            return LoginFor(machine).User;
        }

        /// <inheritdoc/>
        /// <remarks>
        /// A login is per machine: the first part of the path. The top, which lists the machines,
        /// has none.
        /// </remarks>
        public string? LoginFolder(string path)
        {
            string? machine = MachineOf(path);
            return machine == null ? null : "/" + machine;
        }

        /// <inheritdoc/>
        public string? LoginUser(string path)
        {
            string? machine = MachineOf(path);
            return machine == null ? null : UserOn(machine);
        }

        /// <inheritdoc/>
        public Task LogInAsync(string path, string user, string? password, CancellationToken cancellationToken = default)
        {
            string? machine = MachineOf(path);
            if (machine == null)
            {
                return Task.FromException(new FileSourceException(FileSourceError.InvalidValue, path ?? string.Empty, "A login is for one machine; the top that lists them has none."));
            }

            try
            {
                SetLogin(machine, user, password);
            }
            catch (FileSourceException e)
            {
                return Task.FromException(e);
            }

            return Task.CompletedTask;
        }

        // The machine a path is under, or null for the top.
        private static string? MachineOf(string? path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return null;
            }

            string rest = path.Replace('\\', '/').TrimStart('/');
            int slash = rest.IndexOf('/');
            string machine = slash < 0 ? rest : rest.Substring(0, slash);
            return machine.Length == 0 ? null : machine;
        }

        /// <inheritdoc/>
        public FileSourceDescription Describe()
        {
            return new FileSourceDescription
            {
                Kind = "cosmos",
                Name = "COSMOS " + _link.Config.Kind + " " + _link.Config.Host + ":" + _link.Config.Port + " as system " + _link.Config.System,
                Abilities = DriverCapabilities.Read | DriverCapabilities.ListDirectory | DriverCapabilities.Subdirectories
                    | DriverCapabilities.Write | DriverCapabilities.Delete,
            };
        }

        /// <inheritdoc/>
        public async Task<IReadOnlyList<FileMetadata>> ListAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            if (p == "/")
            {
                return await ListMachinesAsync(cancellationToken).ConfigureAwait(false);
            }

            Split(p, out string machine, out string file);
            if (file.Length != 0)
            {
                throw new FileSourceException(FileSourceError.NotFound, p, "A machine holds files only; '" + file + "' is not a folder.");
            }

            ushort node = await NodeOfAsync(machine, p, cancellationToken).ConfigureAwait(false);
            Login login = LoginFor(machine);
            FaReadSource endpoint = Endpoint(node, machine, "*", login);
            FaCommandDriver driver = FaCommandDriver.ForListing(endpoint, FaListSpecBlock.Build("(" + login.User + ")"));
            await RunAsync(Calls(driver), "list " + machine + " (" + login.User + ")", p, () => driver.SintranError, () => driver.RefusedOperation, cancellationToken).ConfigureAwait(false);

            List<FileMetadata> list = new List<FileMetadata>(driver.Records.Count);
            for (int i = 0; i < driver.Records.Count; i++)
            {
                ObjectEntry? entry = FaDirectoryListing.ParseRecord(driver.Records[i]);
                if (entry == null)
                {
                    throw new FileSourceException(FileSourceError.Protocol, p, "Entry " + i + " of the walk is not a SINTRAN object entry: " + Convert.ToHexString(driver.Records[i]));
                }

                list.Add(ToMetadata(machine, entry));
            }

            // A file kept in more than one version is one object entry per version, all with the
            // same name (measured 2026-11-29: PHILIPS-S three times, versions 3, 2, 1). Those get
            // the SINTRAN version suffix ";N" so every name in the folder is different.
            bool[] repeated = new bool[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                for (int j = i + 1; j < list.Count; j++)
                {
                    if (list[j].Name == list[i].Name)
                    {
                        repeated[i] = true;
                        repeated[j] = true;
                    }
                }
            }

            for (int i = 0; i < list.Count; i++)
            {
                if (repeated[i])
                {
                    string named = list[i].Name + ";" + driver.Versions[i];
                    list[i].Name = named;
                    list[i].Path = "/" + machine + "/" + named;
                }
            }

            for (int i = 0; i < list.Count; i++)
            {
                for (int j = i + 1; j < list.Count; j++)
                {
                    if (list[j].Name == list[i].Name)
                    {
                        throw new FileSourceException(FileSourceError.Protocol, p, "The walk gave '" + list[i].Name + "' twice, version number and all.");
                    }
                }
            }

            return list;
        }

        /// <inheritdoc/>
        public async Task<FileMetadata?> GetEntryAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            if (p == "/")
            {
                return new FileMetadata { Name = "/", Path = "/", IsDirectory = true };
            }

            Split(p, out string machine, out string file);
            int cut = p.LastIndexOf('/');
            string parent = cut == 0 ? "/" : p.Substring(0, cut);
            IReadOnlyList<FileMetadata> list;
            try
            {
                list = await ListAsync(parent, cancellationToken).ConfigureAwait(false);
            }
            catch (FileSourceException e) when (e.Error == FileSourceError.NotFound)
            {
                return null;
            }

            string name = file.Length == 0 ? machine : file;
            for (int i = 0; i < list.Count; i++)
            {
                // SINTRAN names are matched without regard to case.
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
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }

        /// <inheritdoc/>
        public async Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            (ushort node, string machine, string file) = await FileOfAsync(p, cancellationToken).ConfigureAwait(false);
            FaReadDriver driver = new FaReadDriver(Endpoint(node, machine, file, LoginFor(machine)));
            await RunAsync(ReadCalls(driver), "read " + machine + " " + file, p, () => driver.SintranError, () => driver.CurrentOperationOrNone(), cancellationToken).ConfigureAwait(false);
            return new MemoryStream(driver.Content(), writable: false);
        }

        /// <inheritdoc/>
        public async Task WriteAsync(string path, Stream content, IReadOnlyDictionary<string, string>? properties = null, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(content);
            string p = NormalizePath(path);
            (ushort node, string machine, string file) = await FileOfAsync(p, cancellationToken).ConfigureAwait(false);
            using MemoryStream all = new MemoryStream();
            await content.CopyToAsync(all, cancellationToken).ConfigureAwait(false);
            byte[] data = all.ToArray();

            try
            {
                await WriteOnceAsync(node, machine, "\"" + file + "\"", data, p, cancellationToken).ConfigureAwait(false);
            }
            catch (FileSourceException e) when (e.Error == FileSourceError.AlreadyExists)
            {
                // Created already: write it again without quotes, which replaces the contents.
                await WriteOnceAsync(node, machine, file, data, p, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <inheritdoc/>
        public async Task DeleteAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            (ushort node, string machine, string file) = await FileOfAsync(p, cancellationToken).ConfigureAwait(false);
            FaCommandDriver driver = FaCommandDriver.ForDelete(Endpoint(node, machine, file, LoginFor(machine)));
            await RunAsync(Calls(driver), "delete " + machine + " " + file, p, () => driver.SintranError, () => driver.RefusedOperation, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        public Task RenameAsync(string fromPath, string toPath, CancellationToken cancellationToken = default) => Refuse(fromPath, "renaming");

        /// <inheritdoc/>
        public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default) => Refuse(path, "making folders");

        /// <inheritdoc/>
        public Task DeleteFolderAsync(string path, CancellationToken cancellationToken = default) => Refuse(path, "deleting folders");

        /// <inheritdoc/>
        public Task SetPropertiesAsync(string path, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken = default) => Refuse(path, "changing properties");

        /// <summary>
        /// Gives the source back; the shared link closes with its last source.
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _release();
            _one.Dispose();
        }

        private static Task Refuse(string path, string what)
        {
            return Task.FromException(new FileSourceException(FileSourceError.NotSupported, path ?? string.Empty, "The COSMOS client does not do " + what + "."));
        }

        private static void Split(string p, out string machine, out string file)
        {
            string rest = p.Substring(1);
            int slash = rest.IndexOf('/');
            if (slash < 0)
            {
                machine = rest;
                file = string.Empty;
                return;
            }

            machine = rest.Substring(0, slash);
            file = rest.Substring(slash + 1);
            if (file.IndexOf('/') >= 0)
            {
                throw new FileSourceException(FileSourceError.NotFound, p, "A machine holds files only, no deeper folders.");
            }
        }

        private static FileMetadata ToMetadata(string machine, ObjectEntry entry)
        {
            string name = entry.Type.Length == 0 ? entry.ObjectName : entry.ObjectName + ":" + entry.Type;
            return new FileMetadata
            {
                Name = name,
                Path = "/" + machine + "/" + name,
                Size = (long)entry.BytesInFile,
                CreatedTime = NdDateTime.FromNdDate(entry.DateCreated),
                ModifiedTime = NdDateTime.FromNdDate(entry.LastDateOpenedForWrite),
                AccessedTime = NdDateTime.FromNdDate(entry.LastDateOpenedForRead),
                FileType = entry.Type,
            };
        }

        private static FaDriverCalls Calls(FaCommandDriver d)
        {
            return new FaDriverCalls
            {
                NextAction = d.NextAction,
                BuildNext = d.BuildNext,
                OnFrame = d.OnFrame,
                Failure = () => d.Failure,
                Done = () => d.Done,
                ReleasePending = () => d.ReleasePending,
                OurPort = () => d.OurPort,
                Abandon = d.Abandon,
                GiveUp = d.GiveUp,
                FileOpen = () => false,
                CloseOpenFile = () => false,
            };
        }

        private static FaDriverCalls ReadCalls(FaReadDriver d)
        {
            return new FaDriverCalls
            {
                NextAction = d.NextAction,
                BuildNext = d.BuildNext,
                OnFrame = d.OnFrame,
                Failure = () => d.Failure,
                Done = () => d.Done,
                ReleasePending = () => d.ReleasePending,
                OurPort = () => d.OurPort,
                Abandon = d.Abandon,
                GiveUp = d.GiveUp,
                FileOpen = () => false,
                CloseOpenFile = () => false,
            };
        }

        private static FaDriverCalls WriteCalls(FaWriteDriver d)
        {
            return new FaDriverCalls
            {
                NextAction = d.NextAction,
                BuildNext = d.BuildNext,
                OnFrame = d.OnFrame,
                Failure = () => d.Failure,
                Done = () => d.Done,
                ReleasePending = () => d.ReleasePending,
                OurPort = () => d.OurPort,
                Abandon = d.Abandon,
                GiveUp = d.GiveUp,
                FileOpen = () => d.FileOpenOnPeer,
                CloseOpenFile = d.AbandonButCloseFile,
            };
        }

        private async Task WriteOnceAsync(ushort node, string machine, string spec, byte[] data, string p, CancellationToken cancellationToken)
        {
            Login login = LoginFor(machine);
            FaWriteTarget target = new FaWriteTarget(node, machine, spec)
            {
                User = login.User,
                LocalUser = login.User,
                PasswordWord = login.PasswordWord,
            };
            FaWriteDriver driver = new FaWriteDriver(target, data);
            await RunAsync(WriteCalls(driver), "write " + machine + " " + spec, p, () => driver.SintranError, () => driver.CurrentOperationOrNone(), cancellationToken).ConfigureAwait(false);
        }

        private FaReadSource Endpoint(ushort node, string machine, string file, Login login)
        {
            return new FaReadSource(node, machine, file)
            {
                User = login.User,
                LocalUser = login.User,
                PasswordWord = login.PasswordWord,
            };
        }

        private Login LoginFor(string machine)
        {
            lock (_logins)
            {
                return _logins.TryGetValue(machine, out Login? login) ? login : _defaultLogin;
            }
        }

        private async Task<(ushort Node, string Machine, string File)> FileOfAsync(string p, CancellationToken cancellationToken)
        {
            Split(p, out string machine, out string file);
            if (machine.Length == 0 || file.Length == 0)
            {
                throw new FileSourceException(FileSourceError.InvalidValue, p, "A file is /MACHINE/NAME:TYPE.");
            }

            ushort node = await NodeOfAsync(machine, p, cancellationToken).ConfigureAwait(false);
            return (node, machine, file);
        }

        /// <summary>
        /// Gets the link this source runs its jobs on, for a live measurement that runs a job of its own.
        /// </summary>
        internal CosmosLink Link => _link;

        /// <summary>
        /// Finds a machine's system number in the name table, walking it the first time.
        /// </summary>
        /// <param name="machine">
        /// The machine name, such as <c>D100</c>.
        /// </param>
        /// <param name="p">
        /// The path the caller asked for, for the error text.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the wait.
        /// </param>
        /// <returns>
        /// The system number.
        /// </returns>
        internal async Task<ushort> NodeOfAsync(string machine, string p, CancellationToken cancellationToken)
        {
            lock (_machines)
            {
                if (_machines.TryGetValue(machine, out ushort known))
                {
                    return known;
                }
            }

            await ListMachinesAsync(cancellationToken).ConfigureAwait(false);
            lock (_machines)
            {
                if (_machines.TryGetValue(machine, out ushort found))
                {
                    return found;
                }
            }

            throw new FileSourceException(FileSourceError.NotFound, p, "No machine '" + machine + "' in the name table of node " + _link.PeerSystem + ".");
        }

        private async Task<IReadOnlyList<FileMetadata>> ListMachinesAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await _one.WaitAsync(cancellationToken).ConfigureAwait(false);
            ListNamesWalkResult walk;
            try
            {
                walk = await _link.ListNamesAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _one.Release();
            }

            if (walk.Status != ListNamesWalkStatus.Complete)
            {
                throw new FileSourceException(FileSourceError.Protocol, "/", "The name-table walk of node " + _link.PeerSystem + " ended " + walk.Status + " after " + walk.Entries.Count + " rows.");
            }

            List<FileMetadata> list = new List<FileMetadata>();
            lock (_machines)
            {
                for (int i = 0; i < walk.Entries.Count; i++)
                {
                    NameTableEntry row = walk.Entries[i];
                    if (!row.IsSystemName || row.System == _link.Config.System)
                    {
                        continue;
                    }

                    _machines[row.Name] = row.System;
                    list.Add(new FileMetadata { Name = row.Name, Path = "/" + row.Name, IsDirectory = true });
                }
            }

            return list;
        }

        private async Task RunAsync(FaDriverCalls calls, string what, string p, Func<ushort> sintranError, Func<FaOperation?> refusedOn, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await _one.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                FaJob job = new FaJob(calls, what);
                await _link.RunAsync(job, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                string failure = calls.Failure();
                if (failure.Length == 0)
                {
                    return;
                }

                ushort code = sintranError();
                throw new FileSourceException(ErrorFor(code, refusedOn()), p, failure, code == 0 ? null : code);
            }
            finally
            {
                _one.Release();
            }
        }

        private static FileSourceError ErrorFor(ushort code, FaOperation? step)
        {
            if (code == 0)
            {
                return FileSourceError.Protocol;
            }

            if (step == FaOperation.ReserveFileEntry && (code == NoSuchUser || code == WrongPassword))
            {
                return FileSourceError.LoginRefused;
            }

            switch (code)
            {
                case NoSuchFile:
                    return FileSourceError.NotFound;
                case FileAlreadyExists:
                    return FileSourceError.AlreadyExists;
                default:
                    return FileSourceError.Other;
            }
        }

        private sealed class Login
        {
            public Login(string user, string password)
            {
                User = user;
                PasswordWord = password.Length == 0 ? (ushort)0 : SintranPassword.Encode(password);
            }

            public string User { get; }

            public ushort PasswordWord { get; }
        }
    }

    /// <summary>
    /// The step a read or write driver is on, for telling which step a refusal came on.
    /// </summary>
    /// <remarks>
    /// A refused ladder stops on the refused step; only a finished one has no step, and that is
    /// asked first, so <c>CurrentOperation</c> is never read past the end.
    /// </remarks>
    internal static class FaDriverSteps
    {
        public static FaOperation? CurrentOperationOrNone(this FaReadDriver driver)
        {
            return driver.Done ? null : driver.CurrentOperation;
        }

        public static FaOperation? CurrentOperationOrNone(this FaWriteDriver driver)
        {
            return driver.Done ? null : driver.CurrentOperation;
        }
    }
}
