//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;

using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Protocols.Xmsg.Ndfs
{
    /// <summary>
    /// The outcome of a file-store operation.
    /// </summary>
    public enum FaStoreStatus
    {
        /// <summary>
        /// The operation succeeded.
        /// </summary>
        Ok = 0,

        /// <summary>
        /// No file of that name exists.
        /// </summary>
        NoSuchFile,

        /// <summary>
        /// A file of that name already exists.
        /// </summary>
        AlreadyExists,

        /// <summary>
        /// The name could not be parsed, or resolved outside the served folder.
        /// </summary>
        BadName,

        /// <summary>
        /// The file handle is not open.
        /// </summary>
        NotOpen,

        /// <summary>
        /// The file is open for reading and the operation writes (or the reverse).
        /// </summary>
        WrongAccess,

        /// <summary>
        /// The host filesystem refused the operation.
        /// </summary>
        IoError,

        /// <summary>
        /// The caller's rights do not allow reading the file. The file server answers SINTRAN error 73,
        /// NOT READ ACCESS.
        /// </summary>
        NoReadAccess,

        /// <summary>
        /// The caller's rights do not allow writing the file. The file server answers SINTRAN error 70,
        /// NOT WRITE ACCESS.
        /// </summary>
        NoWriteAccess,

        /// <summary>
        /// An open for writing is refused because the caller's rights do not allow reading the file. The
        /// file server answers SINTRAN error 75, NOT READ AND WRITE ACCESS (measured 2026-12-12 on a D100
        /// copy).
        /// </summary>
        NoReadAndWriteAccess,

        /// <summary>
        /// The caller's rights do not allow creating, deleting or renaming in the user's folder. The file
        /// server answers SINTRAN error 56, NOT DIRECTORY ACCESS.
        /// </summary>
        NoDirectoryAccess
    }

    /// <summary>
    /// One file as the store reports it.
    /// </summary>
    public sealed class FaFileInfo
    {
        /// <summary>
        /// Initialises the entry.
        /// </summary>
        /// <param name="fileNumber">
        /// The stable file number.
        /// </param>
        /// <param name="name">
        /// The SINTRAN name.
        /// </param>
        /// <param name="byteLength">
        /// The file length in bytes.
        /// </param>
        /// <param name="modifiedUtc">
        /// Last write time, UTC.
        /// </param>
        public FaFileInfo(ushort fileNumber, FaFileName name, long byteLength, DateTime modifiedUtc)
            : this(fileNumber, name, byteLength, modifiedUtc, FaFolderEntry.DefaultAccessWord)
        {
        }

        /// <summary>
        /// Initialises the entry with the file's own access word.
        /// </summary>
        /// <param name="fileNumber">
        /// The stable file number.
        /// </param>
        /// <param name="name">
        /// The SINTRAN name.
        /// </param>
        /// <param name="byteLength">
        /// The file length in bytes.
        /// </param>
        /// <param name="modifiedUtc">
        /// Last write time, UTC.
        /// </param>
        /// <param name="accessWord">
        /// The SINTRAN access word a listing sends for the file (own bits 0-4, friend 5-9, public 10-14).
        /// </param>
        public FaFileInfo(ushort fileNumber, FaFileName name, long byteLength, DateTime modifiedUtc, ushort accessWord)
        {
            FileNumber = fileNumber;
            Name = name;
            ByteLength = byteLength;
            ModifiedUtc = modifiedUtc;
            AccessWord = accessWord;
        }

        /// <summary>
        /// Gets the stable file number.
        /// </summary>
        public ushort FileNumber { get; }

        /// <summary>
        /// Gets the SINTRAN name.
        /// </summary>
        public FaFileName Name { get; }

        /// <summary>
        /// Gets the file length in bytes.
        /// </summary>
        public long ByteLength { get; }

        /// <summary>
        /// Gets the last write time, UTC.
        /// </summary>
        public DateTime ModifiedUtc { get; }

        /// <summary>
        /// Gets the access word a listing sends for the file: its own rights, or
        /// <see cref="FaFolderEntry.DefaultAccessWord"/> when the storage keeps none.
        /// </summary>
        public ushort AccessWord { get; }
    }

    /// <summary>
    /// Serves the files in one Windows folder to remote SINTRAN clients.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the store behind the FA protocol: the codec in <c>RetroIO.Protocols.Xmsg.Fa</c> already knows
    /// how a <c>*FA-SERVER</c> conversation is framed, but nothing was holding actual files. This
    /// holds them, and knows nothing about the wire.
    /// </para>
    /// <para><b>File numbers are stable, and holes are never reused</b></para>
    /// <para>
    /// A file number is handed out once and stays with that file for as long as it exists; deleting
    /// a file leaves a hole that is never filled. A sync tool may therefore cache them. This mirrors
    /// SINTRAN, where the number is the ordinal RANK of the entry's index-block group among the
    /// groups that user occupies - NOT the physical group, because SINTRAN relocates a user's
    /// overflow object block when another user needs that group. We do not have to imitate that
    /// relocation, but we DO have to keep the promise that the number is stable.
    /// </para>
    /// <para><b>Names are the identifier on the wire</b></para>
    /// <para>
    /// Requests arrive BY NAME. File numbers exist for reporting and for a client that caches them;
    /// they are never how a file is asked for. Note also that a file number is 16-bit (4096 files
    /// per user as 16 object blocks of 256) - anything that narrows one to 8 bits is a bug.
    /// </para>
    /// <para><b>SINTRAN text parity</b></para>
    /// <para>
    /// SINTRAN III keeps text with even parity in bit 7 of every byte. A host copy of such a file may
    /// have that bit taken off, and then its .xat side file holds the SINTRAN parity key
    /// (<see cref="FileSystemCapabilities.TextParityKey"/> of NDFS, <c>ndfs.parity</c>) as true. Every
    /// client of this store is a SINTRAN machine, so for such a file the bit is put back on every byte
    /// read (<see cref="TextParity.Add"/>) and taken off every byte written
    /// (<see cref="TextParity.Strip"/>); the key stays. A file that is new (missing or empty when
    /// opened for writing) and has no key gets the same test a copy off a SINTRAN pack gets
    /// (<see cref="TextParity.IsEvenThroughout"/>): when every byte it holds at close has even parity,
    /// the bit is taken off and the key is set to true. Otherwise its bytes stay as written.
    /// </para>
    /// <para>
    /// A store whose storage declares the parity key itself (a SINTRAN disk image served through
    /// its file source) already holds the bytes exactly as SINTRAN does, so nothing is added or taken
    /// off there: doing it would put the parity on twice.
    /// </para>
    /// </remarks>
    public sealed class FolderFileStore : IFaFileStore
    {
        // The side-file key that says "this host copy is SINTRAN text with its even-parity bit 7 taken
        // off". It is not named here: SINTRAN's own storage (NDFS) declares it, as
        // FileSystemCapabilities.TextParityKey, and FileCopy writes it on a copy out of a SINTRAN pack.
        // The driver's capabilities need no mounted image.
        private static readonly string SintranParityKey = new RetroIO.Storage.Ndfs.Drivers.NdfsDriver().GetCapabilities().TextParityKey;

        // The .xat files of a local folder served straight from disk (no backend) are read and written
        // through the local backend, the same code every other local .xat goes through.
        private static readonly LocalFileSystemBackend LocalSideFiles = new LocalFileSystemBackend();

        private readonly string _root;

        // Null for a local folder, which keeps the exact FileStream sharing it always had (a file being
        // written can still be read). Set for any other storage (TNFS, a mounts.json volume), reached
        // through the same backend Econet discs use. IFileSystemBackend.OpenFile takes no share mode, so
        // routing the local case through it as well would change that behaviour.
        private readonly IFileSystemBackend? _backend;

        // Who is asking, passed with every storage call: the user logged in on the conversation, which
        // need not be the user whose files these are (A reading (BOB)FILE asks as A). A store made
        // without a user carries the anonymous context.
        private readonly ISecurityContext _caller = AnonymousSecurityContext.Instance;
        private readonly string _location;

        // The file numbers, the open files and the lock belong to the folder, not to the caller: every
        // view made by ForCaller shares them, so a file has one number whoever asks.
        private readonly Dictionary<string, ushort> _fileNumbers =
            new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<ushort, OpenFile> _open = new Dictionary<ushort, OpenFile>();
        private readonly object _gate = new object();
        private readonly Counters _counters = new Counters();

        /// <summary>
        /// Opens a store over a folder, creating the folder when it does not exist.
        /// </summary>
        /// <param name="rootFolder">
        /// The Windows folder whose files are served.
        /// </param>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="rootFolder"/> is null or blank.
        /// </exception>
        public FolderFileStore(string rootFolder)
        {
            if (string.IsNullOrWhiteSpace(rootFolder))
            {
                throw new ArgumentException("A root folder is required.", nameof(rootFolder));
            }

            _root = Path.GetFullPath(rootFolder);
            _location = _root;
            Directory.CreateDirectory(_root);
        }

        /// <summary>
        /// Opens a store over a folder on any storage backend - a TNFS endpoint, a <c>mounts.json</c>
        /// volume - creating the folder when it does not exist.
        /// </summary>
        /// <param name="backend">
        /// The storage, as Econet discs reach it.
        /// </param>
        /// <param name="rootFolder">
        /// The folder on that storage whose files are served, in the backend's own path form.
        /// </param>
        /// <param name="location">
        /// How the storage is shown in log lines and status pages, for example the mount's URI.
        /// </param>
        /// <remarks>
        /// <para>
        /// Verified by reading the code, 2026-11-22: a non-local backend (<c>VfsFileSystemBackend</c>)
        /// copies the file into a local temporary file on open, so reads and writes by byte offset work
        /// on TNFS as on a local folder. A file larger than the backend's copy limit cannot be opened.
        /// </para>
        /// </remarks>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="backend"/> is null.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="rootFolder"/> is null or blank.
        /// </exception>
        public FolderFileStore(IFileSystemBackend backend, string rootFolder, string location)
            : this(backend, rootFolder, location, AnonymousSecurityContext.Instance)
        {
        }

        /// <summary>
        /// Serves the files of one folder on a storage backend, for one user.
        /// </summary>
        /// <param name="backend">
        /// The storage, as Econet discs reach it.
        /// </param>
        /// <param name="rootFolder">
        /// The folder on that storage whose files are served, in the backend's own path form.
        /// </param>
        /// <param name="location">
        /// How the storage is shown in log lines and status pages, for example the mount's URI.
        /// </param>
        /// <param name="caller">
        /// Who is asking: the user whose files these are. Made once and passed with every storage call.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="backend"/> or <paramref name="caller"/> is null.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="rootFolder"/> is null or blank.
        /// </exception>
        public FolderFileStore(IFileSystemBackend backend, string rootFolder, string location, ISecurityContext caller)
        {
            _caller = caller ?? throw new ArgumentNullException(nameof(caller));
            if (string.IsNullOrWhiteSpace(rootFolder))
            {
                throw new ArgumentException("A root folder is required.", nameof(rootFolder));
            }

            _backend = backend ?? throw new ArgumentNullException(nameof(backend));
            _root = backend.GetFullPath(rootFolder);
            _location = string.IsNullOrEmpty(location) ? _root : location;
            if (!backend.DirectoryExists(_caller, _root))
            {
                backend.CreateDirectory(_caller, _root);
            }
        }

        /// <summary>
        /// Makes a view of the same folder for another caller: the same files, numbers and open files,
        /// with every storage call made as that caller, so the rights check in front of the storage
        /// judges the logged-in user and not the owner of the folder.
        /// </summary>
        /// <param name="original">
        /// The store whose folder, numbers and open files are shared.
        /// </param>
        /// <param name="caller">
        /// Who is asking.
        /// </param>
        private FolderFileStore(FolderFileStore original, ISecurityContext caller)
        {
            _root = original._root;
            _backend = original._backend;
            _location = original._location;
            _fileNumbers = original._fileNumbers;
            _open = original._open;
            _gate = original._gate;
            _counters = original._counters;
            _caller = caller;
        }

        /// <summary>
        /// Gets a view of these files for another caller: the same folder, file numbers and open files,
        /// with every storage call made as that caller.
        /// </summary>
        /// <param name="caller">
        /// Who is asking: the user logged in on the conversation.
        /// </param>
        /// <returns>
        /// The view; this store itself when the caller is the same object.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="caller"/> is null.
        /// </exception>
        public FolderFileStore ForCaller(ISecurityContext caller)
        {
            ArgumentNullException.ThrowIfNull(caller);
            return ReferenceEquals(caller, _caller) ? this : new FolderFileStore(this, caller);
        }

        /// <summary>
        /// Gets who every storage call of this store is made as.
        /// </summary>
        public ISecurityContext Caller
        {
            get { return _caller; }
        }

        /// <summary>
        /// Gets the folder being served.
        /// </summary>
        public string RootFolder
        {
            get { return _root; }
        }

        /// <summary>
        /// Gets where the files are, for log lines: the folder, or the text given for another backend.
        /// </summary>
        public string Location
        {
            get { return _location; }
        }

        /// <summary>
        /// Lists the files in the served folder.
        /// </summary>
        /// <returns>
        /// The files, in name order.
        /// </returns>
        public IReadOnlyList<FaFileInfo> ListFiles()
        {
            List<FaFileInfo> results = new List<FaFileInfo>();

            lock (_gate)
            {
                string[] paths = ListHostFiles();
                Array.Sort(paths, StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < paths.Length; i++)
                {
                    FaFileName? name = FromHostPath(paths[i]);
                    if (name == null)
                    {
                        continue;
                    }

                    GetHostInfo(paths[i], out long length, out DateTime modifiedUtc);
                    results.Add(new FaFileInfo(
                        FileNumberFor(name), name, length, modifiedUtc, AccessWordOf(paths[i])));
                }
            }

            return results;
        }

        /// <summary>
        /// Creates an empty file.
        /// </summary>
        /// <param name="specification">
        /// The SINTRAN file specification.
        /// </param>
        /// <param name="fileNumber">
        /// Receives the new file's stable number.
        /// </param>
        /// <returns>
        /// The outcome.
        /// </returns>
        public FaStoreStatus Create(string specification, out ushort fileNumber)
        {
            fileNumber = 0;
            if (!TryResolve(specification, out FaFileName? name, out string? path))
            {
                return FaStoreStatus.BadName;
            }

            lock (_gate)
            {
                if (HostFileExists(path!))
                {
                    return FaStoreStatus.AlreadyExists;
                }

                try
                {
                    CreateEmptyHostFile(path!);
                }
                catch (UnauthorizedAccessException refused) when (RightsCheckingFileSystemBackend.TryGetRefusedOperation(refused, out FileOperation operation))
                {
                    return StatusFor(operation);
                }
                catch (StorageNameRuleException)
                {
                    // A name in a folder every protocol sees that breaks the name rule (docfx storage/name-rules.md).
                    return FaStoreStatus.BadName;
                }
                catch (IOException)
                {
                    return FaStoreStatus.IoError;
                }
                catch (UnauthorizedAccessException)
                {
                    return FaStoreStatus.IoError;
                }

                fileNumber = FileNumberFor(name!);
                return FaStoreStatus.Ok;
            }
        }

        /// <summary>
        /// Deletes a file.
        /// </summary>
        /// <param name="specification">
        /// The SINTRAN file specification.
        /// </param>
        /// <returns>
        /// The outcome.
        /// </returns>
        /// <remarks>
        /// The file's number is deliberately NOT released. A number identifies a file for the life of
        /// that file and a deletion leaves a hole that is never compacted; handing the number to a
        /// later file would break any client that cached it.
        /// </remarks>
        public FaStoreStatus Delete(string specification)
        {
            if (!TryResolve(specification, out FaFileName? _, out string? path))
            {
                return FaStoreStatus.BadName;
            }

            lock (_gate)
            {
                if (!HostFileExists(path!))
                {
                    return FaStoreStatus.NoSuchFile;
                }

                try
                {
                    DeleteHostFile(path!);
                }
                catch (UnauthorizedAccessException refused) when (RightsCheckingFileSystemBackend.TryGetRefusedOperation(refused, out FileOperation operation))
                {
                    return StatusFor(operation);
                }
                catch (IOException)
                {
                    return FaStoreStatus.IoError;
                }
                catch (UnauthorizedAccessException)
                {
                    return FaStoreStatus.IoError;
                }

                return FaStoreStatus.Ok;
            }
        }

        /// <summary>
        /// Opens a file for reading or writing.
        /// </summary>
        /// <param name="specification">
        /// The SINTRAN file specification.
        /// </param>
        /// <param name="forWrite">
        /// True to open for writing, false for reading.
        /// </param>
        /// <param name="handle">
        /// Receives the open-file handle.
        /// </param>
        /// <returns>
        /// The outcome.
        /// </returns>
        public FaStoreStatus Open(string specification, bool forWrite, out ushort handle)
        {
            handle = 0;
            if (!TryResolve(specification, out FaFileName? name, out string? path))
            {
                return FaStoreStatus.BadName;
            }

            lock (_gate)
            {
                if (!forWrite && !HostFileExists(path!))
                {
                    return FaStoreStatus.NoSuchFile;
                }

                FileStream stream;
                bool parity;
                bool newFile;
                try
                {
                    // A file that is missing or empty now is new: at close it gets the parity test.
                    newFile = forWrite && (!HostFileExists(path!) || HostFileLength(path!) == 0);
                    parity = KeepsTextWithoutParity(path!);
                    stream = OpenHostFile(path!, forWrite);
                }
                catch (ArgumentException)
                {
                    // The side file holds the parity key with a value that is not true or false: the
                    // file cannot be served right either way, so the client is told it failed.
                    return FaStoreStatus.IoError;
                }
                catch (UnauthorizedAccessException refused) when (RightsCheckingFileSystemBackend.TryGetRefusedOperation(refused, out FileOperation operation))
                {
                    // An open for writing asks for read and write (OpenHostFile), and the rights check
                    // asks for read first. Refused there, SINTRAN's answer is 75, NOT READ AND WRITE
                    // ACCESS: MEASURED 2026-12-12 on a private D100 copy (RetroIO 543dab0d), SYSTEM
                    // replacing another user's file with public access NONE. MEASURED 2026-12-13 on a
                    // private D100 copy for a user who is not SYSTEM (RONNY, not a friend of the owner):
                    // 75 for a file with public access NONE and 75 for a file with public access WRITE
                    // only, so *FA-SERVER opens for read and write. (At the terminal the same user's
                    // OPEN-FILE name,W on the WRITE-only file is accepted; OPEN-FILE name,WX answers NOT
                    // READ AND WRITE ACCESS.)
                    if (forWrite && operation == FileOperation.Read)
                    {
                        return FaStoreStatus.NoReadAndWriteAccess;
                    }

                    return StatusFor(operation);
                }
                catch (StorageNameRuleException)
                {
                    // A name in a folder every protocol sees that breaks the name rule (docfx storage/name-rules.md).
                    return FaStoreStatus.BadName;
                }
                catch (IOException)
                {
                    return FaStoreStatus.IoError;
                }
                catch (UnauthorizedAccessException)
                {
                    return FaStoreStatus.IoError;
                }

                handle = _counters.NextHandle++;
                _open[handle] = new OpenFile(stream, forWrite, FileNumberFor(name!), path!, parity, newFile && !parity);
                return FaStoreStatus.Ok;
            }
        }

        /// <summary>
        /// Closes an open file.
        /// </summary>
        /// <param name="handle">
        /// The handle from <see cref="Open"/>.
        /// </param>
        /// <returns>
        /// The outcome.
        /// </returns>
        public FaStoreStatus Close(ushort handle)
        {
            lock (_gate)
            {
                if (!_open.TryGetValue(handle, out OpenFile? file))
                {
                    return FaStoreStatus.NotOpen;
                }

                _open.Remove(handle);
                if (!file!.TestParityAtClose)
                {
                    file.Stream.Dispose();
                    return FaStoreStatus.Ok;
                }

                // A new file: when every byte it now holds has even parity, it is SINTRAN text. The
                // bit is taken off before the stream closes (a file source sends the file on close),
                // and the side file says so once the file is there.
                bool stripped;
                try
                {
                    try
                    {
                        stripped = StripWhenEvenThroughout(file.Stream);
                    }
                    finally
                    {
                        file.Stream.Dispose();
                    }

                    if (stripped)
                    {
                        MarkKeptWithoutParity(file.Path);
                    }
                }
                catch (UnauthorizedAccessException refused) when (RightsCheckingFileSystemBackend.TryGetRefusedOperation(refused, out FileOperation operation))
                {
                    return StatusFor(operation);
                }
                catch (IOException)
                {
                    return FaStoreStatus.IoError;
                }
                catch (UnauthorizedAccessException)
                {
                    return FaStoreStatus.IoError;
                }

                return FaStoreStatus.Ok;
            }
        }

        /// <summary>
        /// Reads bytes from an open file at a byte offset.
        /// </summary>
        /// <param name="handle">
        /// The handle from <see cref="Open"/>.
        /// </param>
        /// <param name="offset">
        /// The byte offset to read from.
        /// </param>
        /// <param name="destination">
        /// The buffer to fill.
        /// </param>
        /// <param name="bytesRead">
        /// Receives how many bytes were read; 0 at end of file.
        /// </param>
        /// <returns>
        /// The outcome.
        /// </returns>
        public FaStoreStatus Read(ushort handle, long offset, Span<byte> destination, out int bytesRead)
        {
            bytesRead = 0;

            lock (_gate)
            {
                if (!_open.TryGetValue(handle, out OpenFile? file))
                {
                    return FaStoreStatus.NotOpen;
                }

                try
                {
                    if (offset >= file!.Stream.Length)
                    {
                        return FaStoreStatus.Ok;   // end of file: zero bytes, not an error
                    }

                    file.Stream.Position = offset;

                    // Read repeatedly: one Read is not obliged to fill the buffer even mid-file.
                    int total = 0;
                    while (total < destination.Length)
                    {
                        int n = file.Stream.Read(destination.Slice(total));
                        if (n <= 0)
                        {
                            break;
                        }

                        total += n;
                    }

                    bytesRead = total;

                    // SINTRAN text kept here without its parity bit: the SINTRAN client gets it back.
                    if (file.Parity)
                    {
                        TextParity.Add(destination.Slice(0, total));
                    }

                    return FaStoreStatus.Ok;
                }
                catch (IOException)
                {
                    return FaStoreStatus.IoError;
                }
            }
        }

        /// <summary>
        /// Writes bytes to an open file at a byte offset.
        /// </summary>
        /// <param name="handle">
        /// The handle from <see cref="Open"/>.
        /// </param>
        /// <param name="offset">
        /// The byte offset to write at.
        /// </param>
        /// <param name="source">
        /// The bytes to write.
        /// </param>
        /// <returns>
        /// The outcome.
        /// </returns>
        public FaStoreStatus Write(ushort handle, long offset, ReadOnlySpan<byte> source)
        {
            lock (_gate)
            {
                if (!_open.TryGetValue(handle, out OpenFile? file))
                {
                    return FaStoreStatus.NotOpen;
                }

                if (!file!.ForWrite)
                {
                    return FaStoreStatus.WrongAccess;
                }

                try
                {
                    file.Stream.Position = offset;
                    if (file.Parity)
                    {
                        // SINTRAN text kept here without its parity bit: the bit is taken off a copy
                        // of the client's bytes before they are stored.
                        byte[] rented = System.Buffers.ArrayPool<byte>.Shared.Rent(source.Length);
                        try
                        {
                            Span<byte> plain = rented.AsSpan(0, source.Length);
                            source.CopyTo(plain);
                            TextParity.Strip(plain);
                            file.Stream.Write(plain);
                        }
                        finally
                        {
                            System.Buffers.ArrayPool<byte>.Shared.Return(rented);
                        }
                    }
                    else
                    {
                        file.Stream.Write(source);
                    }

                    file.Stream.Flush();
                    return FaStoreStatus.Ok;
                }
                catch (IOException)
                {
                    return FaStoreStatus.IoError;
                }
            }
        }

        /// <summary>
        /// Truncates or extends an open file to a byte length.
        /// </summary>
        /// <param name="handle">
        /// The handle from <see cref="Open"/>.
        /// </param>
        /// <param name="byteLength">
        /// The length the file is to have.
        /// </param>
        /// <returns>
        /// The outcome.
        /// </returns>
        /// <remarks>
        /// <para><b>Why a writer needs this</b></para>
        /// A COSMOS write ships WHOLE 2048-byte blocks, so the final block is padded and the file
        /// would otherwise be rounded up to a block boundary. The writer states the true length
        /// afterwards, through <c>FaSpecialFunction.SetEndOfFile</c>: the captured write says
        /// <c>0x45F0</c> = 17904 bytes for a file that arrived as nine 2048-byte blocks.
        /// <para>
        /// Extending is allowed as well as truncating, because nothing on the wire says the length
        /// can only shrink and refusing would be inventing a rule.
        /// </para>
        /// </remarks>
        public FaStoreStatus SetLength(ushort handle, long byteLength)
        {
            if (byteLength < 0)
            {
                return FaStoreStatus.BadName;
            }

            lock (_gate)
            {
                if (!_open.TryGetValue(handle, out OpenFile? file))
                {
                    return FaStoreStatus.NotOpen;
                }

                if (!file!.ForWrite)
                {
                    return FaStoreStatus.WrongAccess;
                }

                try
                {
                    file.Stream.SetLength(byteLength);
                    file.Stream.Flush();
                    return FaStoreStatus.Ok;
                }
                catch (IOException)
                {
                    return FaStoreStatus.IoError;
                }
            }
        }

        /// <summary>
        /// Gets the stable file number of a named file, assigning one if the name is new.
        /// </summary>
        /// <param name="name">
        /// The parsed name.
        /// </param>
        /// <returns>
        /// The file number.
        /// </returns>
        private ushort FileNumberFor(FaFileName name)
        {
            string key = name.ToString();
            if (_fileNumbers.TryGetValue(key, out ushort existing))
            {
                return existing;
            }

            ushort assigned = _counters.NextFileNumber++;
            _fileNumbers[key] = assigned;
            return assigned;
        }

        /// <summary>
        /// Parses a specification and maps it to a path inside the served folder.
        /// </summary>
        /// <param name="specification">
        /// The SINTRAN file specification.
        /// </param>
        /// <param name="name">
        /// Receives the parsed name.
        /// </param>
        /// <param name="path">
        /// Receives the host path.
        /// </param>
        /// <returns>
        /// True when the name parsed AND resolved inside the served folder.
        /// </returns>
        private bool TryResolve(string? specification, out FaFileName? name, out string? path)
        {
            path = null;
            if (!FaFileName.TryParse(specification, out name) || name == null)
            {
                return false;
            }

            // A file name is a single flat name here - no directories. Anything carrying a separator
            // is refused outright rather than sanitised, because a "cleaned" traversal attempt is
            // still an attempt and should be visible as a refusal.
            if (name.Name.IndexOf('/') >= 0 || name.Name.IndexOf('\\') >= 0
                || name.Name.IndexOf("..", StringComparison.Ordinal) >= 0)
            {
                return false;
            }

            string hostName = name.Type == null ? name.Name : name.Name + "." + name.Type;

            // A client must not reach a metadata file by naming it, for example as NAME:XAT.
            if (XatSidecar.IsHiddenName(hostName))
            {
                return false;
            }
            string candidate = _backend == null
                ? Path.GetFullPath(Path.Combine(_root, hostName))
                : _backend.GetFullPath(_backend.CombinePath(_root, hostName));

            // Belt and braces: whatever the name looked like, the result must sit inside the root.
            char separator = _backend == null ? Path.DirectorySeparatorChar : SeparatorOf(_root);
            string rootWithSeparator = _root.EndsWith(separator)
                ? _root
                : _root + separator;

            if (!candidate.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // The name may be a link on the host disk that points outside the served folder.
            // It is refused the same way as a name with "..", so the client sees a bad name.
            if (!BackendPathContainment.IsInside(_backend, _root, candidate))
            {
                return false;
            }

            path = candidate;
            return true;
        }

        /// <summary>
        /// The separator a backend path uses: '/' when the path has one, else the local one.
        /// </summary>
        /// <param name="path">
        /// A path in the backend's form.
        /// </param>
        /// <returns>
        /// The separator.
        /// </returns>
        private static char SeparatorOf(string path)
        {
            return path.IndexOf('/') >= 0 ? '/' : Path.DirectorySeparatorChar;
        }

        /// <summary>
        /// The files (not folders) directly in the served folder, as host paths.
        /// </summary>
        /// <returns>
        /// The paths.
        /// </returns>
        private string[] ListHostFiles()
        {
            if (_backend == null)
            {
                return Directory.GetFiles(_root);
            }

            List<string> files = new List<string>();
            using (IEnumerator<string> entries = _backend.EnumerateFileSystemEntries(_caller, _root).GetEnumerator())
            {
                while (entries.MoveNext())
                {
                    if (!_backend.IsDirectory(_caller, entries.Current))
                    {
                        files.Add(entries.Current);
                    }
                }
            }

            return files.ToArray();
        }

        /// <summary>
        /// Reads a file's length and last write time.
        /// </summary>
        /// <param name="path">
        /// The host path.
        /// </param>
        /// <param name="length">
        /// Receives the length in bytes.
        /// </param>
        /// <param name="modifiedUtc">
        /// Receives the last write time; <see cref="DateTime.MinValue"/> when the backend has none.
        /// </param>
        private void GetHostInfo(string path, out long length, out DateTime modifiedUtc)
        {
            if (_backend == null)
            {
                FileInfo info = new FileInfo(path);
                length = info.Length;
                modifiedUtc = info.LastWriteTimeUtc;
                return;
            }

            BackendFileInfo? backendInfo = _backend.GetFileInfo(_caller, path);
            length = backendInfo == null ? 0 : backendInfo.Length;
            modifiedUtc = backendInfo == null || backendInfo.LastWriteTimeUtc == null
                ? DateTime.MinValue
                : backendInfo.LastWriteTimeUtc.Value;
        }

        /// <summary>
        /// The access word a listing sends for a file: the rights the rights check applies when the
        /// storage has one in front, else a rights word or SINTRAN access word kept with the file, else
        /// the ordinary default.
        /// </summary>
        /// <param name="path">
        /// The host path.
        /// </param>
        /// <returns>
        /// The access word.
        /// </returns>
        private ushort AccessWordOf(string path)
        {
            if (_backend == null)
            {
                return FaFolderEntry.DefaultAccessWord;
            }

            if (_backend is RightsCheckingFileSystemBackend rights)
            {
                return FaFolderEntry.AccessWordOf(rights.GetEffectiveRights(path, out _));
            }

            IDictionary<string, object>? properties = _backend.GetObjectProperties(_caller, path);
            if (properties != null)
            {
                if (properties.TryGetValue(FileRights.PropertyKey, out object? word) && FileRights.TryReadWord(word, out ushort value))
                {
                    return FaFolderEntry.AccessWordOf(new FileRights(value));
                }

                if (properties.TryGetValue(FileRights.SintranAccessPropertyKey, out object? sintran) && FileRights.TryReadWord(sintran, out ushort access))
                {
                    return FaFolderEntry.AccessWordOf(FileRights.FromSintranAccess(access));
                }
            }

            return FaFolderEntry.DefaultAccessWord;
        }

        /// <summary>
        /// Gets a value indicating whether a file exists.
        /// </summary>
        /// <param name="path">
        /// The host path.
        /// </param>
        /// <returns>
        /// True when it exists.
        /// </returns>
        private bool HostFileExists(string path)
        {
            return _backend == null ? File.Exists(path) : _backend.FileExists(_caller, path);
        }

        /// <summary>
        /// Creates an empty file.
        /// </summary>
        /// <param name="path">
        /// The host path.
        /// </param>
        private void CreateEmptyHostFile(string path)
        {
            if (_backend == null)
            {
                using (File.Create(path))
                {
                }

                return;
            }

            using (_backend.OpenFile(_caller, path, FileMode.CreateNew, FileAccess.Write))
            {
            }
        }

        /// <summary>
        /// Deletes a file.
        /// </summary>
        /// <param name="path">
        /// The host path.
        /// </param>
        private void DeleteHostFile(string path)
        {
            if (_backend == null)
            {
                File.Delete(path);
            }
            else
            {
                _backend.DeleteFile(_caller, path);
            }
        }

        /// <summary>
        /// Opens a file for reading or writing.
        /// </summary>
        /// <param name="path">
        /// The host path.
        /// </param>
        /// <param name="forWrite">
        /// True to open for writing (created when missing).
        /// </param>
        /// <returns>
        /// The stream.
        /// </returns>
        private FileStream OpenHostFile(string path, bool forWrite)
        {
            if (_backend == null)
            {
                // A local file being written can still be read, and the other way round.
                return forWrite
                    ? new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read)
                    : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            }

            return forWrite
                ? _backend.OpenFile(_caller, path, FileMode.OpenOrCreate, FileAccess.ReadWrite)
                : _backend.OpenFile(_caller, path, FileMode.Open, FileAccess.Read);
        }

        /// <summary>
        /// Maps a host path back to a SINTRAN name.
        /// </summary>
        /// <param name="path">
        /// The host path.
        /// </param>
        /// <returns>
        /// The name, or null when the host file name cannot be represented.
        /// </returns>
        private static FaFileName? FromHostPath(string path)
        {
            string fileName = Path.GetFileName(path);

            // A .xat file holds the metadata of the file beside it, a .xat.bad one is a damaged copy kept for a
            // person to look at, and a .xat.tmp one is the new content of a .xat file while it is written. None of them is a SINTRAN file, so none is ever listed
            // (Ronny, 2026-11-22: metadata files that do "not show in the listing").
            if (XatSidecar.IsHiddenName(fileName))
            {
                return null;
            }
            int dot = fileName.LastIndexOf('.');

            if (dot < 0)
            {
                return new FaFileName(null, fileName, null);
            }

            string bare = fileName.Substring(0, dot);
            string type = fileName.Substring(dot + 1);

            // A host extension longer than SINTRAN's 4-character type cannot be represented, so the
            // file is reported with its whole name and no type rather than being silently truncated
            // into a different file.
            if (bare.Length == 0 || type.Length > FaFileName.MaxTypeLength)
            {
                return new FaFileName(null, fileName, null);
            }

            return new FaFileName(null, bare, type);
        }

        /// <summary>
        /// Gets a value indicating whether the storage keeps text as SINTRAN does, with the parity bit in
        /// the bytes: it declares the parity key itself (a SINTRAN disk image). Nothing is added or
        /// taken off there.
        /// </summary>
        private bool StorageHoldsSintranBytes
        {
            get { return _backend != null && _backend.GetAttributeCapabilities().TextParityKey.Length > 0; }
        }

        /// <summary>
        /// Tells whether a file is SINTRAN text kept here without its parity bit: its side file holds the
        /// SINTRAN parity key as true.
        /// </summary>
        /// <param name="path">
        /// The host path.
        /// </param>
        /// <returns>
        /// True when the bit is to be put back on reads and taken off writes.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown when the key is there with a value that is not true or false.
        /// </exception>
        private bool KeepsTextWithoutParity(string path)
        {
            if (SintranParityKey.Length == 0 || StorageHoldsSintranBytes)
            {
                return false;
            }

            IDictionary<string, object>? properties = _backend == null
                ? XatSidecar.Read(LocalSideFiles, _caller, path)
                : _backend.GetObjectProperties(_caller, path);
            return ExtendedAttributeValues.TryGetBool(properties, SintranParityKey, out bool value) && value;
        }

        /// <summary>
        /// Sets the SINTRAN parity key to true in a file's side file, keeping every other property.
        /// </summary>
        /// <param name="path">
        /// The host path.
        /// </param>
        private void MarkKeptWithoutParity(string path)
        {
            IDictionary<string, object>? old = _backend == null
                ? XatSidecar.Read(LocalSideFiles, _caller, path)
                : _backend.GetObjectProperties(_caller, path);
            Dictionary<string, object> properties = old == null
                ? new Dictionary<string, object>(StringComparer.Ordinal)
                : new Dictionary<string, object>(old, StringComparer.Ordinal);
            properties[SintranParityKey] = true;
            if (_backend == null)
            {
                XatSidecar.Write(LocalSideFiles, _caller, path, properties);
            }
            else
            {
                _backend.SetObjectProperties(_caller, path, properties);
            }
        }

        /// <summary>
        /// Takes the parity bit off a new file's bytes when every byte has even parity, the rule a copy
        /// off a SINTRAN pack uses (<see cref="TextParity.IsEvenThroughout"/>).
        /// </summary>
        /// <param name="stream">
        /// The open file, readable and writable.
        /// </param>
        /// <returns>
        /// True when the bit was taken off; false when the file is empty, or a byte has odd parity
        /// (it is not SINTRAN text and stays as written).
        /// </returns>
        private bool StripWhenEvenThroughout(FileStream stream)
        {
            if (StorageHoldsSintranBytes || SintranParityKey.Length == 0)
            {
                return false;
            }

            long length = stream.Length;
            if (length == 0 || length > Array.MaxLength)
            {
                return false;
            }

            byte[] bytes = new byte[length];
            stream.Position = 0;
            stream.ReadExactly(bytes);
            if (!TextParity.IsEvenThroughout(bytes))
            {
                return false;
            }

            TextParity.Strip(bytes);
            stream.Position = 0;
            stream.Write(bytes);
            stream.Flush();
            return true;
        }

        /// <summary>
        /// Reads a file's length.
        /// </summary>
        /// <param name="path">
        /// The host path.
        /// </param>
        /// <returns>
        /// The length in bytes.
        /// </returns>
        private long HostFileLength(string path)
        {
            GetHostInfo(path, out long length, out DateTime _);
            return length;
        }

        /// <summary>
        /// Says which refusal a rights check gave, as the file server reports it: reading refused is
        /// not read access; writing, appending or replacing refused is not write access; creating,
        /// deleting, renaming or changing rights refused is not directory access (the folder's D right,
        /// which SINTRAN calls directory access).
        /// </summary>
        /// <param name="operation">
        /// The work the rights check refused.
        /// </param>
        /// <returns>
        /// The store's status for it.
        /// </returns>
        private static FaStoreStatus StatusFor(FileOperation operation)
        {
            switch (operation)
            {
                case FileOperation.Read:
                    return FaStoreStatus.NoReadAccess;
                case FileOperation.Write:
                case FileOperation.Append:
                case FileOperation.Overwrite:
                    return FaStoreStatus.NoWriteAccess;
                default:
                    return FaStoreStatus.NoDirectoryAccess;
            }
        }

        /// <summary>
        /// The next file number and the next open-file handle, shared by every caller's view of a folder.
        /// </summary>
        private sealed class Counters
        {
            /// <summary>
            /// The number the next new file name gets.
            /// </summary>
            public ushort NextFileNumber = 1;

            /// <summary>
            /// The handle the next open file gets.
            /// </summary>
            public ushort NextHandle = 1;
        }

        /// <summary>
        /// One open file.
        /// </summary>
        private sealed class OpenFile
        {
            /// <summary>
            /// Initialises the open file.
            /// </summary>
            /// <param name="stream">
            /// The underlying stream.
            /// </param>
            /// <param name="forWrite">
            /// Whether it was opened for writing.
            /// </param>
            /// <param name="fileNumber">
            /// The file's stable number.
            /// </param>
            /// <param name="path">
            /// The host path.
            /// </param>
            /// <param name="parity">
            /// Whether the file is SINTRAN text kept without its parity bit.
            /// </param>
            /// <param name="testParityAtClose">
            /// Whether the file is new and gets the parity test when it is closed.
            /// </param>
            public OpenFile(FileStream stream, bool forWrite, ushort fileNumber, string path, bool parity, bool testParityAtClose)
            {
                Stream = stream;
                ForWrite = forWrite;
                FileNumber = fileNumber;
                Path = path;
                Parity = parity;
                TestParityAtClose = testParityAtClose;
            }

            /// <summary>
            /// Gets the host path.
            /// </summary>
            public string Path { get; }

            /// <summary>
            /// Gets a value indicating whether the file is SINTRAN text kept without its parity bit:
            /// the bit is put back on reads and taken off writes.
            /// </summary>
            public bool Parity { get; }

            /// <summary>
            /// Gets a value indicating whether the file was new when opened for writing and gets the
            /// parity test when it is closed.
            /// </summary>
            public bool TestParityAtClose { get; }

            /// <summary>
            /// Gets the underlying stream.
            /// </summary>
            public FileStream Stream { get; }

            /// <summary>
            /// Gets a value indicating whether the file was opened for writing.
            /// </summary>
            public bool ForWrite { get; }

            /// <summary>
            /// Gets the file's stable number.
            /// </summary>
            public ushort FileNumber { get; }
        }
    }
}
