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
using System.Text;
using RetroIO.Storage.Core;  // IBlockFileSystem moved to Core to fix circular dependency
using RetroIO.Storage.Ndfs.BlockDevices;
using RetroIO.Storage.Ndfs.Boot;
using RetroIO.Storage.Ndfs.Elements;
using RetroIO.Storage.Ndfs.Structures;

namespace RetroIO.Storage.Ndfs.FileSystems
{
    /// <summary>
    /// NDFS filesystem implementation following existing RetroFS patterns.
    /// Operates on IBlockDevice like CbmDosFileSystem does.
    /// </summary>
    public partial class NdfsFileSystem : IBlockFileSystem, INdfsFileSystem, IDisposable
    {
        // The pages the write in progress may store as holes (see IsHolePage); null for none.
        private bool[]? _requestedHoles;

        private IBlockDevice? _device;
        private MasterBlock? _masterBlock;
        private ObjectFile _objectFile = new ObjectFile();

        // Where a new object block goes; see SetObjectBlockPlacement.
        private NdfsObjectBlockPlacement _blockPlacement = NdfsObjectBlockPlacement.Sintran;
        private UserFile _userFile = new UserFile();
        private BitFile _bitFile = new BitFile();
        private bool _initialized = false;

        // Random access file handles
        private Dictionary<int, NdfsFileHandle> _openHandles = new Dictionary<int, NdfsFileHandle>();

        /// <summary>
        /// Gets the filesystem type identifier.
        /// </summary>
        /// <value>
        /// Always <c>"NDFS"</c>.
        /// </value>
        public string FileSystemType => "NDFS";
        /// <summary>
        /// Gets the volume label from the filesystem metadata.
        /// </summary>
        /// <value>
        /// The directory name from the master block, or an empty string when no master block has been
        /// read yet.
        /// </value>
        public string VolumeLabel => _masterBlock?.DirectoryName ?? string.Empty;
        /// <summary>
        /// Gets the separator used between a file name and its type (extension).
        /// </summary>
        /// <value>
        /// Always <c>":"</c>.
        /// </value>
        public string ExtensionSeparator => ":";

        /// <summary>
        /// Reads the master block from page 0 and loads the file system structures.
        /// </summary>
        /// <param name="device">
        /// The mounted block device that holds the NDFS volume.
        /// </param>
        /// <exception cref="System.ArgumentNullException">
        /// Thrown when <paramref name="device"/> is null.
        /// </exception>
        /// <exception cref="System.InvalidOperationException">
        /// Thrown when the device is not mounted, or when its master block is not a valid NDFS master block.
        /// </exception>
        public void Initialize(IBlockDevice device)
        {
            _device = device ?? throw new ArgumentNullException(nameof(device));

            if (!_device.IsMounted)
                throw new InvalidOperationException("Block device must be mounted before initializing filesystem");

            // Read master block from first page
            var pageBuffer = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
            _device.ReadBlock(BlockAddress.FromLBA(0), pageBuffer);

            // Parse master block
            _masterBlock = MasterBlock.FromBytes(pageBuffer);

            // IBlockFileSystem.Initialize documents InvalidOperationException for a device that does not hold this filesystem.
            if (!_masterBlock.IsValid())
                throw new InvalidOperationException("Invalid NDFS master block");

            // Load filesystem structures
            LoadFileSystemStructures();
            _initialized = true;
        }

        /// <summary>
        /// Writes the in-memory master block (offset <see cref="NdfsBlockDeviceDescriptor.MASTER_BLOCK_OFFSET"/>
        /// within page 0) back to the disk: name, file pointers and the stored "Unreserved Pages" word
        /// at offset 0x1C exactly as they are in memory.
        ///
        /// The unreserved word is NOT worked out here. It is SINTRAN's directory field 23B and SINTRAN
        /// keeps it as a stored count, changed one step at a time (see <see cref="TakeUnreservedForIndexPages"/>,
        /// <see cref="AddUser"/>, <see cref="UpdateUserQuota"/>, <see cref="RemoveUser"/>; carve of DIRST
        /// 141531B in NDInsight tools/sintran-segment-carver/versions/L-VSX-500/re/file-system-s3fs/routines/
        /// 141531-DIRST/README.md). An earlier version rewrote it here from a formula (capacity - 1 - bit
        /// file pages - 3 - the users' reserved pages, measured with SINTRAN M on 9 runs, norskdata-ndfs
        /// docs/NDFS-ALLOCATION-RULES.md section 7a). That threw away the value SINTRAN had stored on the
        /// pack and replaced it with a number that is right only while every step SINTRAN took is one the
        /// formula happens to model (a second user-file data page, an object-file sub-index, an image
        /// whose stored word differs for any other reason, all break it).
        ///
        /// This must be called AFTER the bit file itself has been persisted (i.e. after
        /// <c>_bitFile.WriteToDisk</c>), and only after mutating operations — never after
        /// read-only ones (ListDirectory, ReadFile, GetMetadata, etc.).
        ///
        /// Only the 32-byte master-block region of page 0 is touched (see
        /// <see cref="MasterBlock.WriteToBytes"/>), so this never disturbs the separate Extended
        /// Info Block (offset 0x07D0) or its checksum.
        /// </summary>
        private void PersistMasterBlock()
        {
            if (_device == null || _masterBlock == null)
                return;

            // Read page 0 fresh so we only patch the master-block bytes within it and leave
            // everything else (including the Extended Info Block) exactly as it is on disk.
            var pageBuffer = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
            _device.ReadBlock(BlockAddress.FromLBA(0), pageBuffer);

            _masterBlock.WriteToBytes(pageBuffer);

            _device.WriteBlock(BlockAddress.FromLBA(0), pageBuffer);
        }

        /// <summary>
        /// Checks that <paramref name="pages"/> can come off the stored unreserved count for a
        /// user-file or object-file page take (WUSER, WOBJE), and stops by name when it cannot.
        /// </summary>
        /// <remarks>
        /// Call this BEFORE any page is allocated, so a stop leaves the pack unchanged.
        /// </remarks>
        /// <param name="pages">
        /// The pages that will come off.
        /// </param>
        /// <param name="step">
        /// The SINTRAN step, for the message.
        /// </param>
        /// <exception cref="NotSupportedException">
        /// Thrown when the take would push the count below 0: what SINTRAN does there has not been read.
        /// </exception>
        private void CheckUnreservedTake(uint pages, string step)
        {
            if (_masterBlock != null && pages > _masterBlock.UnreservedPages)
                throw new NotSupportedException(
                    $"{step} would take {pages} page(s) off the unreserved count {_masterBlock.UnreservedPages}, " +
                    "pushing it below 0. The carve of WUSER/WOBJE (NDInsight 141531-DIRST, 052501-WINDX) has not " +
                    "read what SINTRAN does in that case, so this stops instead of guessing.");
        }

        /// <summary>
        /// Takes the index or data pages of a WUSER or WOBJE step off the stored unreserved count
        /// (SINTRAN's directory field 23B) and writes the master block at once, as SINTRAN's PDDRT does.
        /// </summary>
        /// <remarks>
        /// WUSER 053512B-053523B: minus T + 1 when the user file needs a new data page (T = index pages
        /// WINDX took). WOBJE 056101B-056120B: minus T only; the object file's new data page is charged to
        /// the owning user instead (CUSED, 056033B-056053B). Carve: NDInsight
        /// tools/sintran-segment-carver/versions/L-VSX-500/re/file-system-s3fs/routines/141531-DIRST/README.md
        /// and 052501-WINDX/README.md.
        /// </remarks>
        /// <param name="pages">
        /// The pages that come off.
        /// </param>
        /// <param name="step">
        /// The SINTRAN step, for the message.
        /// </param>
        private void TakeUnreservedForIndexPages(uint pages, string step)
        {
            if (_masterBlock == null || pages == 0)
                return;
            CheckUnreservedTake(pages, step);
            _masterBlock.UnreservedPages -= pages;
            PersistMasterBlock();
        }

        /// <summary>
        /// Makes sure <paramref name="needed"/> pages are unreserved. When the stored count is too low,
        /// users' unused reserved pages (reserved minus used) are taken back into it first: SYSTEM's, then the
        /// other users', the user with the most unused pages first.
        /// </summary>
        /// <remarks>
        /// A LIBRARY CONVENIENCE chosen by Ronny (2026-12-21, options A and A1), NOT SINTRAN behaviour:
        /// SINTRAN never does this by itself; an operator would run TAKE-USER-SPACE first. It is done the way
        /// that command does it: the user's reservation goes down, the stored unreserved count goes up by the
        /// same number (TAUSE 145300B-145327B), and that user's entry is written. Rules:
        /// <list type="bullet">
        /// <item><description>SYSTEM first, then the others by most unused pages; on equal counts the lower
        /// user index first.</description></item>
        /// <item><description>Never from <paramref name="forUser"/>, the user the pages are for.</description></item>
        /// <item><description>Only the pages that are missing are taken.</description></item>
        /// <item><description>Nothing changes when the count plus every other user's unused pages is still too
        /// small (no page on the disc is free); the caller then refuses as before.</description></item>
        /// </list>
        /// The same C, Python and TypeScript libraries follow the same order.
        /// </remarks>
        /// <param name="needed">
        /// The pages that must be unreserved.
        /// </param>
        /// <param name="forUser">
        /// The user the pages are for, or <c>null</c> for a user not created yet.
        /// </param>
        /// <returns>
        /// <c>true</c> when at least <paramref name="needed"/> pages are now unreserved.
        /// </returns>
        private bool TakeBackUnusedFor(uint needed, UserEntry? forUser)
        {
            if (_masterBlock == null)
                return false;
            if (needed <= _masterBlock.UnreservedPages)
                return true;

            uint shortfall = needed - _masterBlock.UnreservedPages;
            if ((ulong)UnusedReservedPages(forUser) < shortfall)
                return false;

            IReadOnlyList<UserEntry> users = _userFile.GetUsers();

            // SYSTEM first.
            UserEntry? system = _userFile.GetUser(0);
            if (system != null && !ReferenceEquals(system, forUser))
                shortfall -= TakeUnusedFrom(system, shortfall);

            // Then the user with the most unused pages, again and again, until nothing is missing.
            while (shortfall > 0)
            {
                UserEntry? best = null;
                uint bestUnused = 0;
                for (int i = 0; i < users.Count; i++)
                {
                    UserEntry u = users[i];
                    if (ReferenceEquals(u, forUser) || ReferenceEquals(u, system))
                        continue;
                    uint unused = u.PagesReserved > u.PagesUsed ? u.PagesReserved - u.PagesUsed : 0;
                    if (unused > bestUnused || (unused == bestUnused && unused > 0 && best != null && u.UserIndex < best.UserIndex))
                    {
                        best = u;
                        bestUnused = unused;
                    }
                }
                if (best == null)
                    throw new InvalidOperationException("Unused reserved pages were counted but none could be taken back");
                shortfall -= TakeUnusedFrom(best, shortfall);
            }

            PersistMasterBlock();
            return true;
        }

        /// <summary>
        /// The sum of every user's unused reserved pages, leaving out <paramref name="except"/>.
        /// </summary>
        private ulong UnusedReservedPages(UserEntry? except)
        {
            ulong sum = 0;
            IReadOnlyList<UserEntry> users = _userFile.GetUsers();
            for (int i = 0; i < users.Count; i++)
            {
                UserEntry u = users[i];
                if (!ReferenceEquals(u, except) && u.PagesReserved > u.PagesUsed)
                    sum += u.PagesReserved - u.PagesUsed;
            }
            return sum;
        }

        /// <summary>
        /// TAKE-USER-SPACE on one user for at most <paramref name="max"/> of its unused pages: its
        /// reservation down, the stored count up, its entry written.
        /// </summary>
        /// <returns>
        /// The pages taken.
        /// </returns>
        private uint TakeUnusedFrom(UserEntry user, uint max)
        {
            uint unused = user.PagesReserved > user.PagesUsed ? user.PagesReserved - user.PagesUsed : 0;
            uint take = unused < max ? unused : max;
            if (take == 0 || _masterBlock == null)
                return 0;
            user.PagesReserved -= take;
            _masterBlock.UnreservedPages += take;
            if (_device != null && _masterBlock.UserFilePointer != null)
                _userFile.WritePageForEntry(_device, _masterBlock.UserFilePointer, user.UserIndex);
            return take;
        }
        /// <summary>
        /// Raises a user's reserved pages by <paramref name="pages"/> for a write that needs more than
        /// the user has, as GIVE-USER-SPACE does: the stored unreserved count goes down by the same number.
        /// </summary>
        /// <param name="user">
        /// The user whose quota grows.
        /// </param>
        /// <param name="pages">
        /// The pages given.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// Thrown, with nothing changed, when <paramref name="pages"/> is more than the stored unreserved
        /// count (SINTRAN's GIVE-USER-SPACE refuses with error 54B, GIUSE 144673B).
        /// </exception>
        private void GiveUserSpaceForWrite(UserEntry user, uint pages)
        {
            if (_masterBlock == null)
                return;
            TakeBackUnusedFor(pages, user);
            if (pages > _masterBlock.UnreservedPages)
                throw new InvalidOperationException(
                    $"User {user.UserName} needs {pages} more reserved page(s), but only {_masterBlock.UnreservedPages} " +
                    "page(s) are unreserved on the directory (SINTRAN GIVE-USER-SPACE error 54B).");
            user.PagesReserved += pages;
            _masterBlock.UnreservedPages -= pages;
            PersistMasterBlock();
        }

        /// <summary>
        /// Determines whether the given block device holds an NDFS volume, for auto-detection.
        /// </summary>
        /// <remarks>
        /// Reads page 0, parses it as a master block and checks it with <see cref="MasterBlock.IsValid"/>.
        /// The device is not changed.
        /// </remarks>
        /// <param name="device">
        /// The block device to inspect.
        /// </param>
        /// <returns>
        /// <c>true</c> when the master block is valid; <c>false</c> when it is not, when
        /// <paramref name="device"/> is null or not mounted, or when reading or parsing throws.
        /// </returns>
        public bool CanHandle(IBlockDevice device)
        {
            if (device == null || !device.IsMounted)
                return false;

            try
            {
                // Read first page
                var pageBuffer = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
                device.ReadBlock(BlockAddress.FromLBA(0), pageBuffer);

                // Try to parse master block
                var masterBlock = MasterBlock.FromBytes(pageBuffer);
                return masterBlock.IsValid();
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Lists the users at the root, or the files of one user.
        /// </summary>
        /// <param name="path">
        /// An empty path for the root, or a single user name.
        /// </param>
        /// <returns>
        /// The entries found.
        /// </returns>
        /// <exception cref="System.InvalidOperationException">
        /// Thrown when the path has more than one part, because NDFS has no subdirectories.
        /// </exception>
        public DirectoryEntry[] ListDirectory(string path)
        {
            EnsureInitialized();

            var entries = new List<DirectoryEntry>();

            // Normalize path: remove leading/trailing slashes
            if (string.IsNullOrEmpty(path))
                path = string.Empty;
            else
            {
                path = path.Trim('/');
            }

            // NDFS has no real directories - only users as virtual folders
            // Root level (empty path): show users as directories
            // User level (single component): show that user's files

            if (string.IsNullOrEmpty(path))
            {
                // Root level - list all users as directories
                var users = _userFile.GetUsers();
                for (int i = 0; i < users.Count; i++)
                {
                    var user = users[i];

                    entries.Add(new DirectoryEntry
                    {
                        Name = user.UserName,
                        Metadata = new FileMetadata
                        {
                            Name = user.UserName,
                            Path = $"/{user.UserName}",
                            Size = 0,
                            IsDirectory = true,
                            FileType = "NDFS User",
                            CreatedTime = NdDateTime.FromNdDate(user.DateCreated),
                            ModifiedTime = NdDateTime.FromNdDate(user.LastDateEntered),
                            Attributes = $"UserIndex:{user.UserIndex},Reserved:{user.PagesReserved},Used:{user.PagesUsed}"
                        }
                    });
                }
            }
            else
            {
                // Check if this is a user directory or a file path
                var parts = path.Split('/');

                if (parts.Length == 1)
                {
                    // User level - list files for this user
                    var userName = parts[0];
                    var objects = _objectFile.GetUserObjects(userName);

                    for (int i = 0; i < objects.Count; i++)
                    {
                        var obj = objects[i];

                        // Combine object name and type (e.g. "FILENAME:TYPE")
                        // NDFS uses colon as separator, type is 4 chars like :MODE, :SYMB, :PROG, :BPUN
                        string displayName = string.IsNullOrEmpty(obj.Type)
                            ? obj.ObjectName
                            : $"{obj.ObjectName}{ExtensionSeparator}{obj.Type.TrimEnd('\x27', ' ')}";

                        entries.Add(new DirectoryEntry
                        {
                            Name = displayName,
                            Metadata = new FileMetadata
                            {
                                // Use the full display name (NAME:TYPE) as the metadata Name too.
                                // The UI surfaces entry.Metadata.Name, so using the bare ObjectName
                                // here dropped the ":TYPE" (e.g. "fs.bpun" showed as just "FS").
                                Name = displayName,
                                Path = $"/{obj.UserName}/{displayName}",
                                Size = (long)obj.BytesInFile,
                                IsDirectory = false,
                                FileType = obj.FileTypeAsText,
                                CreatedTime = NdDateTime.FromNdDate(obj.DateCreated),
                                ModifiedTime = NdDateTime.FromNdDate(obj.LastDateOpenedForWrite),
                                Attributes = $"User:{obj.UserName}"
                            }
                        });
                    }
                }
                else
                {
                    // This is a file path (USER/FILENAME), not a directory listing
                    // NDFS doesn't support subdirectories, so this is invalid for listing
                    throw new InvalidOperationException($"Cannot list directory at path '{path}'. NDFS does not support subdirectories.");
                }
            }

            return entries.ToArray();
        }

        /// <summary>
        /// Reads the whole contents of a file.
        /// </summary>
        /// <param name="path">
        /// The file path, with or without a user part.
        /// </param>
        /// <returns>
        /// The file contents.
        /// </returns>
        /// <exception cref="System.IO.FileNotFoundException">
        /// Thrown when no file matches the path.
        /// </exception>
        public byte[] ReadFile(string path)
        {
            EnsureInitialized();

            var (userName, fileName) = ParseNdfsPath(path);

            // Normalize filename: convert . separator to : for lookup compatibility
            fileName = NormalizeFileNameForLookup(fileName);

            ObjectEntry? obj = null;

            if (string.IsNullOrEmpty(userName))
            {
                // Search all objects by full name (objectname:type) - NO LINQ
                var objects = _objectFile.GetObjects();
                for (int i = 0; i < objects.Count; i++)
                {
                    var o = objects[i];
                    var fullName = string.IsNullOrEmpty(o.Type)
                        ? o.ObjectName
                        : $"{o.ObjectName}{ExtensionSeparator}{o.Type.TrimEnd('\x27', ' ')}";
                    if (string.Equals(fullName, fileName, StringComparison.OrdinalIgnoreCase))
                    {
                        obj = o;
                        break;
                    }
                }
            }
            else
            {
                // Search by user and filename - NO LINQ
                var objects = _objectFile.GetObjects();
                for (int i = 0; i < objects.Count; i++)
                {
                    var o = objects[i];
                    if (!string.Equals(o.UserName, userName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    var fullName = string.IsNullOrEmpty(o.Type)
                        ? o.ObjectName
                        : $"{o.ObjectName}{ExtensionSeparator}{o.Type.TrimEnd('\x27', ' ')}";
                    if (string.Equals(fullName, fileName, StringComparison.OrdinalIgnoreCase))
                    {
                        obj = o;
                        break;
                    }
                }
            }

            if (obj == null)
                throw new FileNotFoundException($"File not found: {path}");

            return ReadObjectData(obj);
        }

        /// <summary>
        /// Writes a file.
        /// </summary>
        /// <param name="path">
        /// The file path.
        /// </param>
        /// <param name="data">
        /// The data to write.
        /// </param>
        /// <exception cref="System.InvalidOperationException">
        /// Thrown when the device is read-only.
        /// </exception>
        /// <exception cref="System.ArgumentNullException">
        /// Thrown when <paramref name="data"/> is null.
        /// </exception>
        public void WriteFile(string path, byte[] data)
        {
            EnsureInitialized();

            if (_device == null || _device.IsReadOnly)
                throw new InvalidOperationException("Cannot write to read-only device");

            if (data == null)
                throw new ArgumentNullException(nameof(data));

            var (userName, fileName) = ParseNdfsPath(path);

            if (string.IsNullOrEmpty(fileName))
                throw new ArgumentException("Invalid path: filename required", nameof(path));

            UserEntry user = ResolveUserForWrite(userName);

            // Parse filename into object name and type
            var (objectName, fileType) = ParseFileName(fileName);

            // Calculate required pages for this file. Quota tracks only REAL disk consumption —
            // sparse (all-zero) pages allocate no block and the index/sub-index structural
            // blocks are filesystem overhead, not charged to the user — see CountRealDataPages.
            uint requiredPages = CountRealDataPages(data);

            // SINTRAN also charges the file's index and sub-index blocks to the user (measured), so the
            // reservation must cover them too.
            uint filePagesForQuota = (uint)((data.Length + NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE - 1) /
                                           NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE);
            // An empty file has no index block either (StructuralPagesFor(0) is 0).
            requiredPages += StructuralPagesFor(filePagesForQuota);

            // Check if file already exists
            var existingObj = _objectFile.FindObject(objectName, user.UserName);

            // Calculate how many additional pages are needed
            uint additionalPagesNeeded = requiredPages;
            if (existingObj != null && existingObj.FileTypeFlags.IsContiguous())
            {
                // A contiguous file already owns every page it will ever have, so a write can never
                // need more. Skipping the quota step matters: the check below would otherwise
                // expand the user's reservation for pages that are never allocated, and it would do
                // so before UpdateExistingContiguousFile rejects an oversized write.
                additionalPagesNeeded = 0;
            }
            else if (existingObj != null)
            {
                // When updating, we free old pages and allocate new ones
                // So we need to check if user has quota for the new size
                uint existingPages = 0;
                if (existingObj.FilePointer != null && existingObj.FilePointer.BlockID > 0)
                {
                    var existingBlocks = GetAllBlockPointersForFile(existingObj.FilePointer, existingObj.BytesInFile);
                    existingPages = CountChargedPages(existingObj.FilePointer, existingBlocks);
                }

                if (requiredPages > existingPages)
                    additionalPagesNeeded = requiredPages - existingPages;
                else
                    additionalPagesNeeded = 0;
            }

            // The first file of a user also needs the user's first object data page, which is charged
            // to the user as well.
            if (existingObj == null && CountUserObjectPages(user.UserIndex) == 0)
                additionalPagesNeeded++;

            // Check and expand quota if needed
            if (additionalPagesNeeded > 0)
            {
                uint pagesAvailableToUser = user.PagesReserved - user.PagesUsed;

                if (pagesAvailableToUser < additionalPagesNeeded)
                {
                    // Need to expand quota
                    uint expansionNeeded = additionalPagesNeeded - pagesAvailableToUser;
                    // Pages SINTRAN would report free: 0 bits below the directory's capacity, not the whole image
                    // (NDInsight tools/sintran-segment-carver/.../141531-DIRST/README.md).
                    uint availableOnDisk = _bitFile.GetUnusedPages();

                    if (availableOnDisk < expansionNeeded)
                        throw new InvalidOperationException($"Insufficient disk space. Need {expansionNeeded} pages, only {availableOnDisk} available.");

                    // Automatically expand user quota. Raising a user's reserved pages is GIVE-USER-SPACE,
                    // so it comes off the stored unreserved count, with SINTRAN's error 54B.
                    GiveUserSpaceForWrite(user, expansionNeeded);

                    // Write just this user's page
                    if (_masterBlock?.UserFilePointer != null)
                        _userFile.WritePageForEntry(_device, _masterBlock.UserFilePointer, user.UserIndex);
                }
            }

            if (existingObj != null)
            {
                // Update existing file
                UpdateExistingFile(existingObj, data);
            }
            else
            {
                // Create new file
                CreateNewFile(objectName, fileType, user, data);
            }
        }

        /// <summary>
        /// Deletes a file.
        /// </summary>
        /// <param name="path">
        /// The file path.
        /// </param>
        /// <exception cref="System.InvalidOperationException">
        /// Thrown when the device is read-only.
        /// </exception>
        /// <exception cref="System.IO.FileNotFoundException">
        /// Thrown when no file matches the path.
        /// </exception>
        /// <exception cref="System.ArgumentException">
        /// Thrown when <paramref name="path"/> has no file name.
        /// </exception>
        public void DeleteFile(string path)
        {
            EnsureInitialized();

            if (_device == null || _device.IsReadOnly)
                throw new InvalidOperationException("Cannot delete from read-only device");

            var (userName, fileName) = ParseNdfsPath(path);

            if (string.IsNullOrEmpty(fileName))
                throw new ArgumentException("Invalid path: filename required", nameof(path));

            // Parse filename
            var (objectName, fileType) = ParseFileName(fileName);

            // Find file - NO LINQ
            ObjectEntry? obj = null;
            if (!string.IsNullOrEmpty(userName))
            {
                obj = _objectFile.FindObject(objectName, userName);
            }
            else
            {
                // Search all users - NO LINQ
                var objects = _objectFile.GetObjects();
                for (int i = 0; i < objects.Count; i++)
                {
                    if (string.Equals(objects[i].ObjectName, objectName, StringComparison.OrdinalIgnoreCase))
                    {
                        obj = objects[i];
                        break;
                    }
                }
            }

            // IBlockFileSystem.DeleteFile documents FileNotFoundException, as ReadFile and RenameFile already throw.
            if (obj == null)
                throw new FileNotFoundException($"File not found: {path}");

            // Get the user for updating pages used
            var user = _userFile.GetUser(obj.UserIndex);

            // Free blocks used by file
            List<BlockPointer>? blocks = null;
            uint chargedPages = 0;
            if (obj.FilePointer != null && obj.FilePointer.BlockID > 0)
            {
                blocks = GetAllBlockPointersForFile(obj.FilePointer, obj.BytesInFile);

                // What the owner was charged for this file: data pages plus index blocks. Counted before
                // the blocks are freed. The object page is handled after the entry is removed: SINTRAN gives
                // it back when it is left empty (row 29; this comment said it never did until 2026-12-20).
                chargedPages = CountChargedPages(obj.FilePointer, blocks);
                FreeFileBlocks(blocks);

                // Also free the top-level index/sub-index block, plus (for SubIndexed) every
                // group's own index block.
                FreeStructuralBlocks(obj.FilePointer);
            }

            // Update user's pages used. Quota tracks only REAL disk consumption — count actual
            // data blocks freed (blocks already excludes structural entries and sparse holes
            // report BlockID==0, per GetAllBlockPointersForFile), never the index/sub-index
            // block itself. See CountRealDataPages.
            if (user != null)
            {
                uint totalBlocks = chargedPages;

                if (user.PagesUsed >= totalBlocks)
                    user.PagesUsed -= totalBlocks;
                else
                    user.PagesUsed = 0; // Safety check
            }

            // Remove from object file
            int deletedObjectIndex = obj.ObjectIndex;
            _objectFile.RemoveObject(deletedObjectIndex);
            bool pageGivenBack = ReleaseObjectDirPageIfEmpty(deletedObjectIndex, obj.UserIndex);

            // Write just the affected pages
            if (_masterBlock != null && _device != null)
            {
                if (_masterBlock.UserFilePointer != null && user != null)
                    _userFile.WritePageForEntry(_device, _masterBlock.UserFilePointer, user.UserIndex);

                if (_masterBlock.ObjectFilePointer != null && !pageGivenBack)
                    _objectFile.WritePageForEntry(_device, _masterBlock.ObjectFilePointer, deletedObjectIndex);

                if (_masterBlock.BitFilePointer != null)
                    _bitFile.WriteToDisk(_device, _masterBlock.BitFilePointer);

                // File deletion frees pages back to the bitmap — refresh the cached
                // "Unreserved Pages" count so SINTRAN's free-space report stays accurate.
                PersistMasterBlock();
            }
        }

        /// <summary>
        /// Gets the metadata of a file.
        /// </summary>
        /// <param name="path">
        /// The file path, with or without a user part.
        /// </param>
        /// <returns>
        /// The metadata, or null when no file matches the path.
        /// </returns>
        public FileMetadata? GetMetadata(string path)
        {
            EnsureInitialized();

            var (userName, fileName) = ParseNdfsPath(path);

            // A path of one name is a user first: the root lists the users as folders, so each
            // folder it lists must be found by its own path.
            if (string.IsNullOrEmpty(userName))
            {
                var users = _userFile.GetUsers();
                for (int i = 0; i < users.Count; i++)
                {
                    var user = users[i];
                    if (string.Equals(user.UserName, fileName, StringComparison.OrdinalIgnoreCase))
                    {
                        return new FileMetadata
                        {
                            Name = user.UserName,
                            Path = $"/{user.UserName}",
                            Size = 0,
                            IsDirectory = true,
                            FileType = "NDFS User",
                            CreatedTime = NdDateTime.FromNdDate(user.DateCreated),
                            ModifiedTime = NdDateTime.FromNdDate(user.LastDateEntered),
                            Attributes = $"UserIndex:{user.UserIndex},Reserved:{user.PagesReserved},Used:{user.PagesUsed}"
                        };
                    }
                }
            }

            // Normalize filename: convert . separator to : for lookup compatibility
            fileName = NormalizeFileNameForLookup(fileName);

            // NO LINQ - search by full name (objectname:type)
            ObjectEntry? obj = null;
            var objects = _objectFile.GetObjects();
            for (int i = 0; i < objects.Count; i++)
            {
                var o = objects[i];
                // Filter by user if specified
                if (!string.IsNullOrEmpty(userName) &&
                    !string.Equals(o.UserName, userName, StringComparison.OrdinalIgnoreCase))
                    continue;

                var fullName = string.IsNullOrEmpty(o.Type)
                    ? o.ObjectName
                    : $"{o.ObjectName}{ExtensionSeparator}{o.Type.TrimEnd('\x27', ' ')}";
                if (string.Equals(fullName, fileName, StringComparison.OrdinalIgnoreCase))
                {
                    obj = o;
                    break;
                }
            }

            if (obj == null)
                return null;

            // Build display name with type extension (e.g., "FILENAME:PROG")
            string displayName = string.IsNullOrEmpty(obj.Type)
                ? obj.ObjectName
                : $"{obj.ObjectName}{ExtensionSeparator}{obj.Type.TrimEnd('\x27', ' ')}";

            return new FileMetadata
            {
                Name = displayName,
                Path = $"/{obj.UserName}/{displayName}",
                Size = (long)obj.BytesInFile,
                IsDirectory = false,
                FileType = obj.FileTypeAsText,
                Attributes = $"User:{obj.UserName},Pages:{obj.PagesInFile},Pointer:{obj.FilePointer}"
            };
        }

        /// <summary>
        /// Returns the number of free pages in the bitmap.
        /// </summary>
        /// <returns>
        /// The number of free pages.
        /// </returns>
        public int GetBlocksFree()
        {
            EnsureInitialized();
            // Pages SINTRAN would report free: 0 bits below the directory's capacity, not the whole image
            // (NDInsight tools/sintran-segment-carver/.../141531-DIRST/README.md).
            return (int)_bitFile.GetUnusedPages();
        }

        /// <summary>
        /// Counts the pages of 2048 bytes the allocator can give to files, and the free ones.
        /// </summary>
        /// <param name="freePages">
        /// The free pages in the allocator's window.
        /// </param>
        /// <returns>
        /// The pages in that window: page 7 up to the directory's declared capacity.
        /// </returns>
        public uint CountFilePages(out uint freePages)
        {
            EnsureInitialized();
            return _bitFile.CountAllocatable(out freePages);
        }

        /// <summary>
        /// Creates a user. A root-level path names the new user, who is given 10% of the unused pages, at least 100,
        /// or what is left (the unreserved count plus SYSTEM's unused pages) when that much is not there, down to 0.
        /// </summary>
        /// <param name="path">
        /// The root-level path whose last part is the new user name.
        /// </param>
        /// <exception cref="System.InvalidOperationException">
        /// Thrown when the device is read-only, the path has a user part, or the user could not be created.
        /// </exception>
        /// <exception cref="System.ArgumentException">
        /// Thrown when the path has no user name.
        /// </exception>
        public void CreateDirectory(string path)
        {
            EnsureInitialized();

            if (_device == null || _device.IsReadOnly)
                throw new InvalidOperationException("Cannot create directory on read-only device");

            // Parse path - for NDFS, creating directory at root means creating a user
            // ParseNdfsPath("/NEWUSER") returns (userName="", fileName="NEWUSER")
            // We interpret this as creating user "NEWUSER"
            var (parsedUser, parsedFile) = ParseNdfsPath(path);

            // For root-level path like "/NEWUSER", swap the interpretation
            string userName;
            if (string.IsNullOrEmpty(parsedUser) && !string.IsNullOrEmpty(parsedFile))
            {
                // Root-level directory → user name
                userName = parsedFile;
            }
            else if (!string.IsNullOrEmpty(parsedUser) && !string.IsNullOrEmpty(parsedFile))
            {
                // Path like "/USER/SUBDIR" → subdirectories not supported
                throw new InvalidOperationException("NDFS does not support subdirectories. Directories can only be created at root level to add users.");
            }
            else
            {
                throw new ArgumentException("Invalid path: user name required", nameof(path));
            }

            // RetroIO's default for a folder-style new user (Ronny, 2026-12-21): 10% of the unused pages,
            // at least 100. Pages SINTRAN would report free: 0 bits below the directory's capacity, not the
            // whole image (NDInsight tools/sintran-segment-carver/.../141531-DIRST/README.md).
            uint availablePages = _bitFile.GetUnusedPages();
            uint defaultQuota = Math.Max(100, availablePages / 10);

            // The quota is a GIVE-USER-SPACE off the stored unreserved count (AddUser checks error 54B),
            // after WUSER's possible new user-file data page. A LIBRARY CHOICE by Ronny (2026-12-21, his
            // option A), not SINTRAN behaviour: when that much is not there, the user gets what is left,
            // down to 0, and is still created. "Left" is the stored count plus every user's unused reserved
            // pages, taken back in the order of TakeBackUnusedFor (SYSTEM, then the most unused first).
            uint pageTake = UserFilePageMissing(_userFile.GetNextAvailableIndex()) ? 1u : 0u;
            ulong left = (_masterBlock?.UnreservedPages ?? 0) + UnusedReservedPages(null);
            ulong canGiveLong = left > pageTake ? left - pageTake : 0;
            uint canGive = canGiveLong > uint.MaxValue ? uint.MaxValue : (uint)canGiveLong;
            if (defaultQuota > canGive)
                defaultQuota = canGive;

            // Take back from SYSTEM only what this user and its possible new user-file page need. If even
            // the page cannot be covered, AddUser stops by name (CheckUnreservedTake).
            TakeBackUnusedFor(defaultQuota + pageTake, null);
            // Add user with default quota
            bool success = AddUser(userName, defaultQuota);
            if (!success)
                throw new InvalidOperationException($"Failed to create user '{userName}'. User may already exist.");
        }

        /// <summary>
        /// Deletes a user that has no files. A root-level path names the user.
        /// </summary>
        /// <param name="path">
        /// The root-level path whose last part is the user name.
        /// </param>
        /// <exception cref="System.InvalidOperationException">
        /// Thrown when the device is read-only, the path has a user part, the user still has files, or the user could not be deleted.
        /// </exception>
        /// <exception cref="System.ArgumentException">
        /// Thrown when the path has no user name.
        /// </exception>
        /// <exception cref="System.IO.DirectoryNotFoundException">
        /// Thrown when the user does not exist.
        /// </exception>
        public void DeleteDirectory(string path)
        {
            EnsureInitialized();

            if (_device == null || _device.IsReadOnly)
                throw new InvalidOperationException("Cannot delete directory on read-only device");

            // Parse path - for NDFS, deleting directory at root means deleting a user
            // ParseNdfsPath("/TEMPUSER") returns (userName="", fileName="TEMPUSER")
            // We interpret this as deleting user "TEMPUSER"
            var (parsedUser, parsedFile) = ParseNdfsPath(path);

            // For root-level path like "/TEMPUSER", swap the interpretation
            string userName;
            if (string.IsNullOrEmpty(parsedUser) && !string.IsNullOrEmpty(parsedFile))
            {
                // Root-level directory → user name
                userName = parsedFile;
            }
            else if (!string.IsNullOrEmpty(parsedUser) && !string.IsNullOrEmpty(parsedFile))
            {
                // Path like "/USER/SUBDIR" → subdirectories not supported
                throw new InvalidOperationException("NDFS does not support subdirectories.");
            }
            else
            {
                throw new ArgumentException("Invalid path: user name required", nameof(path));
            }

            // Find user by name
            var user = _userFile.FindUser(userName);
            if (user == null)
                throw new DirectoryNotFoundException($"User '{userName}' not found");

            // Check if user has any files
            var userObjects = _objectFile.GetUserObjects(userName);
            if (userObjects.Count > 0)
                throw new InvalidOperationException($"Cannot delete user '{userName}': user has {userObjects.Count} files. Delete all files first.");

            // Remove user
            bool success = RemoveUser(user.UserIndex);
            if (!success)
                throw new InvalidOperationException($"Failed to delete user '{userName}'");
        }

        /// <summary>
        /// Renames a file within the same user.
        /// </summary>
        /// <param name="oldPath">
        /// The current file path.
        /// </param>
        /// <param name="newPath">
        /// The new file path.
        /// </param>
        /// <exception cref="System.InvalidOperationException">
        /// Thrown when the device is read-only.
        /// </exception>
        /// <exception cref="System.NotSupportedException">
        /// Thrown when the paths name users, the new path names a different user, or the file is kept in several versions.
        /// </exception>
        /// <exception cref="System.IO.IOException">
        /// Thrown when the user already has a file with the new name and type.
        /// </exception>
        /// <exception cref="System.ArgumentException">
        /// Thrown when either path has no file name, or the new name is too long.
        /// </exception>
        public void Rename(string oldPath, string newPath)
        {
            EnsureInitialized();

            if (_device == null || _device.IsReadOnly)
                throw new InvalidOperationException("Cannot rename on read-only device");

            var (oldUserName, oldFileName) = ParseNdfsPath(oldPath);
            var (newUserName, newFileName) = ParseNdfsPath(newPath);

            // Renaming users (directories at root) is not allowed
            if (string.IsNullOrEmpty(oldFileName) && string.IsNullOrEmpty(newFileName))
                throw new NotSupportedException("Renaming users is not supported in NDFS");

            // Moving files between users is not allowed
            if (!string.IsNullOrEmpty(oldUserName) && !string.IsNullOrEmpty(newUserName) &&
                !string.Equals(oldUserName, newUserName, StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("Moving files between users is not supported in NDFS");

            // Renaming files within same user
            if (string.IsNullOrEmpty(oldFileName) || string.IsNullOrEmpty(newFileName))
                throw new ArgumentException("Invalid path for file rename");

            ObjectEntry obj = FindByNameAndType(oldFileName, oldUserName, null) ?? throw new FileNotFoundException($"File not found: {oldPath}");
            if (!string.IsNullOrEmpty(newUserName) && !string.Equals(newUserName, obj.UserName, StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("Moving files between users is not supported in NDFS");

            // The versions of a file point at each other and share the name; what SINTRAN does with them on a rename was not looked up.
            if (obj.ObjectEntryNextVersion != (uint)obj.ObjectIndex)
                throw new NotSupportedException($"{oldPath} is kept in several versions, and such a file cannot be renamed here");

            var (newObjectName, newFileType) = ParseFileName(newFileName);
            string shortened = newFileType.Length == 0 ? newObjectName : newObjectName + ExtensionSeparator + newFileType;
            if (!string.Equals(shortened, NormalizeFileNameForLookup(newFileName), StringComparison.Ordinal))
                throw new ArgumentException($"A name has at most 16 characters and a type at most 4: {newFileName}", nameof(newPath));

            if (FindByNameAndType(newFileName, obj.UserName, obj) != null)
                throw new IOException($"There is already a file with this name: {newPath}");

            obj.ObjectName = newObjectName.ToUpperInvariant();
            obj.Type = newFileType.ToUpperInvariant();

            // Write just this entry's page
            if (_masterBlock?.ObjectFilePointer != null)
                _objectFile.WritePageForEntry(_device, _masterBlock.ObjectFilePointer, obj.ObjectIndex);
        }

        // A:TEXT and A:SYMB are two files, so the type counts. Without a user every user is searched.
        private ObjectEntry? FindByNameAndType(string fileName, string userName, ObjectEntry? notThis)
        {
            string wanted = NormalizeFileNameForLookup(fileName);
            var objects = _objectFile.GetObjects();
            for (int i = 0; i < objects.Count; i++)
            {
                ObjectEntry o = objects[i];
                string type = o.Type.TrimEnd('\x27', ' ');
                string name = type.Length == 0 ? o.ObjectName : o.ObjectName + ExtensionSeparator + type;
                if (o != notThis && string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrEmpty(userName) || string.Equals(o.UserName, userName, StringComparison.OrdinalIgnoreCase)))
                {
                    return o;
                }
            }

            return null;
        }

        // ==================== INdfsFileSystem Implementation ====================

        /// <summary>
        /// Gets all users defined in the filesystem.
        /// </summary>
        /// <returns>
        /// A new list of the user entries loaded from the user file.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the filesystem is not initialized.
        /// </exception>
        public IReadOnlyList<UserEntry> GetUsers()
        {
            EnsureInitialized();
            return _userFile.GetUsers();
        }

        /// <summary>
        /// Gets a specific user by index.
        /// </summary>
        /// <param name="userIndex">
        /// The index of the user.
        /// </param>
        /// <returns>
        /// The user entry, or <c>null</c> when no user has that index.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the filesystem is not initialized.
        /// </exception>
        public UserEntry? GetUser(int userIndex)
        {
            EnsureInitialized();
            return _userFile.GetUser(userIndex);
        }

        /// <summary>
        /// Adds a user and writes the user entry to the disk.
        /// </summary>
        /// <param name="userName">
        /// The user name. It is stored in upper case and may be at most 16 characters.
        /// </param>
        /// <param name="reservedPages">
        /// The number of pages reserved for the user.
        /// </param>
        /// <returns>
        /// True when the user was added. False, with nothing changed, when a user with that name already
        /// exists, or when <paramref name="reservedPages"/> is more than the stored unreserved count
        /// (SINTRAN's GIVE-USER-SPACE refuses with error 54B).
        /// </returns>
        /// <remarks>
        /// SINTRAN does this as two commands: CREATE-USER, which does not touch the unreserved count
        /// itself (CRUSE has no access to directory field 23B) but writes the user entry with WUSER, and
        /// then GIVE-USER-SPACE for the quota. WUSER takes T + 1 off the count when the entry needs a new
        /// user-file data page (T = 0 here: the user-file index page always exists). GIVE takes the quota.
        /// Measured on lane 2 (DST4): CREATE-USER with the user page already there, 4986 -> 4986.
        /// </remarks>
        /// <exception cref="System.ArgumentException">
        /// Thrown when <paramref name="userName"/> is empty or longer than 16 characters.
        /// </exception>
        /// <exception cref="NotSupportedException">
        /// Thrown when the new user-file data page would push the unreserved count below 0 (not read in SINTRAN).
        /// </exception>
        public bool AddUser(string userName, uint reservedPages)
        {
            EnsureInitialized();

            if (string.IsNullOrWhiteSpace(userName))
                throw new ArgumentException("User name cannot be empty", nameof(userName));

            if (userName.Length > 16)
                throw new ArgumentException("User name cannot exceed 16 characters", nameof(userName));

            // Check if user already exists
            if (_userFile.FindUser(userName) != null)
                return false;

            // Get next available user index
            int userIndex = _userFile.GetNextAvailableIndex();

            // Check both unreserved steps before anything changes: WUSER's new data page (if one is
            // needed), then GIVE-USER-SPACE's error 54B against what is left.
            uint pageTake = UserFilePageMissing(userIndex) ? 1u : 0u;
            // The new user-file data page needs the count above 0: take unused reserved pages back first
            // (library choice, TakeBackUnusedFor). The stop by name below then fires only when no user has
            // an unused page left.
            // The quota itself must come from the stored count (GIVE-USER-SPACE, error 54B): checked
            // BEFORE anything is taken back, so a refused AddUser changes nothing on the pack.
            if (_masterBlock != null && reservedPages > _masterBlock.UnreservedPages)
                return false;
            if (pageTake > 0)
                TakeBackUnusedFor(reservedPages + pageTake, null);
            CheckUnreservedTake(pageTake, "CREATE-USER (WUSER, a new user-file data page)");
            if (_masterBlock != null && reservedPages > _masterBlock.UnreservedPages - pageTake)
                return false;

            // Create new user entry
            var newUser = new UserEntry
            {
                // Mark the slot as a used user entry. ToBytes writes UF verbatim now, so a zero here
                // would make FromBytes reject the slot on the next mount.
                UF = UserEntry.UfValidUser,
                UserIndex = userIndex,
                UserName = userName.ToUpperInvariant(),
                PagesReserved = reservedPages,
                PagesUsed = 0
            };

            // Add to user file
            _userFile.AddUser(newUser);

            // On a freshly-created image the user-file index page is empty (the image creator only
            // writes a zero-filled index — "SINTRAN initializes users on first mount"), so the data
            // page that will hold this entry has not been allocated yet. WritePageForEntry silently
            // no-ops when the page pointer is 0, which is why a newly-added user never persisted.
            // Allocate (and persist) the data page first so the entry actually reaches disk.
            EnsureUserFilePageAllocated(newUser.UserIndex);

            if (_device == null || _masterBlock == null || _masterBlock.UserFilePointer == null)
                throw new InvalidOperationException("Filesystem not properly initialized");

            // Write just this user's page
            _userFile.WritePageForEntry(_device, _masterBlock.UserFilePointer, newUser.UserIndex);

            // GIVE-USER-SPACE n (GIUSE 144662B-144707B): the stored count minus n. Checked above.
            _masterBlock.UnreservedPages -= reservedPages;
            PersistMasterBlock();

            return true;
        }

        /// <summary>
        /// Ensures the user-file data page that holds <paramref name="userIndex"/> is allocated and
        /// recorded in the user-file index block. NDFS user entries are 64 bytes, 32 per 2 KB page;
        /// the index block at <c>UserFilePointer</c> holds a 4-byte (big-endian) data-page pointer
        /// per page at offset pageNum*4. If that pointer is 0 (page not yet allocated), grab a free
        /// page from the bitmap, write the pointer into the index block, zero the new data page, and
        /// persist the bitmap — mirroring the object-file allocation path.
        /// </summary>
        private void EnsureUserFilePageAllocated(int userIndex)
        {
            if (_device == null || _masterBlock == null)
                return;

            const int pageSize = NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE; // 2048
            const int entriesPerPage = 32;                                 // 2048 / 64
            int pageNum = userIndex / entriesPerPage;

            if (_masterBlock.UserFilePointer == null)
                throw new InvalidOperationException("User file index block is not allocated");

            uint indexBlockId = _masterBlock.UserFilePointer.BlockID;
            if (indexBlockId == 0)
                throw new InvalidOperationException("User file index block is not allocated");

            // Read the user-file index block and look at this page's data pointer.
            byte[] indexBuffer = new byte[pageSize];
            _device.ReadBlock(RetroIO.Storage.Core.BlockAddress.FromLBA(indexBlockId), indexBuffer);

            BlockPointer dataPointer = BlockPointer.FromBytes(indexBuffer, pageNum * 4);
            if (dataPointer.BlockID != 0)
                return; // already allocated — WritePageForEntry can write directly

            // WUSER (053444B-053524B): a new user-file data page takes T + 1 off the stored unreserved
            // count. T = 0: the user-file index page already exists (it is made with the directory and
            // the user file never grows past its 8 data pages here). Checked and taken before the page
            // is allocated, so a stop leaves the pack unchanged.
            TakeUnreservedForIndexPages(1, "CREATE-USER (WUSER, a new user-file data page)");

            // Allocate a fresh data page from the free-space bitmap.
            // User pages follow SINTRAN's RSBPG rule: first free page going down from the home word of
            // the bit file address (BitAddress - 1).
            uint? freeBlock = _bitFile.FindFreeHint();
            if (freeBlock == null)
                throw new InvalidOperationException("No free pages available to allocate a user-file page");
            _bitFile.AllocateBlocks(freeBlock.Value, 1);

            // Record the new data page in the index block (Contiguous data pointer) and persist it.
            BlockPointer newPointer = new BlockPointer(freeBlock.Value, BlockPointer.PointerType.Contiguous);
            byte[] ptrBytes = newPointer.ToBytes();
            Array.Copy(ptrBytes, 0, indexBuffer, pageNum * 4, 4);
            _device.WriteBlock(RetroIO.Storage.Core.BlockAddress.FromLBA(indexBlockId), indexBuffer);

            // Zero-initialize the new data page so stale disk bytes are not mistaken for entries.
            byte[] zeroed = new byte[pageSize];
            _device.WriteBlock(RetroIO.Storage.Core.BlockAddress.FromLBA(freeBlock.Value), zeroed);

            // Persist the bitmap so the allocation survives a remount.
            if (_masterBlock.BitFilePointer == null)
                throw new InvalidOperationException("Bit file is not allocated");

            _bitFile.WriteToDisk(_device, _masterBlock.BitFilePointer);
        }

        /// <summary>
        /// Tells whether the user-file data page that would hold <paramref name="userIndex"/> is not
        /// there yet, so writing that entry needs a new page (WUSER's RSPAG path).
        /// </summary>
        /// <remarks>
        /// RetroIO never gives a user-file page back. SINTRAN's WUSER adds 1 to the unreserved count
        /// after RLPAG gives a page back (053632B-053637B); when that path runs has not been read, and
        /// nothing here takes it.
        /// </remarks>
        private bool UserFilePageMissing(int userIndex)
        {
            if (_device == null || _masterBlock?.UserFilePointer == null || _masterBlock.UserFilePointer.BlockID == 0)
                return false;
            byte[] indexBuffer = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
            _device.ReadBlock(BlockAddress.FromLBA(_masterBlock.UserFilePointer.BlockID), indexBuffer);
            return BlockPointer.FromBytes(indexBuffer, (userIndex / 32) * 4).BlockID == 0;
        }

        /// <summary>
        /// Removes a user that has no files.
        /// </summary>
        /// <param name="userIndex">
        /// The index of the user to remove.
        /// </param>
        /// <returns>
        /// True when the user was removed, false when the user does not exist.
        /// </returns>
        /// <exception cref="System.InvalidOperationException">
        /// Thrown when the user still has files.
        /// </exception>
        public bool RemoveUser(int userIndex)
        {
            EnsureInitialized();

            // Get user to verify it exists
            var user = _userFile.GetUser(userIndex);
            if (user == null)
                return false;

            // Check if user has any files. Kept as a refusal: the carve has not read what DELETE-USER
            // does with files (or with the user's object-file pages), so deleting a user that still
            // has files is not done here.
            var userObjects = _objectFile.GetUserObjects(user.UserName);
            if (userObjects.Count > 0)
                throw new InvalidOperationException($"Cannot delete user {user.UserName}: user has {userObjects.Count} files. Delete files first.");

            // Remove user from user file
            bool removed = _userFile.RemoveUser(userIndex);
            if (!removed)
                return false;

            if (_device == null || _masterBlock == null || _masterBlock.UserFilePointer == null)
                throw new InvalidOperationException("Filesystem not properly initialized");

            // Write just this user's page
            _userFile.WritePageForEntry(_device, _masterBlock.UserFilePointer, userIndex);

            // DELETE-USER: ALPOF (144503B-144516B) adds the user's reserved pages (word 43B) back to the
            // stored unreserved count. Measured on lane 2 (DST4): 4981 -> 4986 for a user holding 5.
            _masterBlock.UnreservedPages += user.PagesReserved;
            PersistMasterBlock();

            return true;
        }

        /// <summary>
        /// Sets the number of reserved pages of a user and writes the user's page to the device.
        /// </summary>
        /// <param name="userIndex">
        /// The index of the user.
        /// </param>
        /// <param name="newReservedPages">
        /// The new number of reserved pages.
        /// </param>
        /// <returns>
        /// True when the user was found and the change was written; false when the user does not exist or the
        /// device is read-only, in which case nothing is changed. Also false, with nothing changed, when the
        /// increase is larger than the master block's Unreserved Pages (SINTRAN error 54B) or the new count is
        /// below the pages the user has used (SINTRAN error 55B).
        /// </returns>
        public bool UpdateUserQuota(int userIndex, uint newReservedPages)
        {
            EnsureInitialized();

            if (_userFile.GetUser(userIndex) == null)
                return false;

            // Refuse BEFORE changing the in-memory user: a quota that cannot reach the disk must not
            // look changed to the rest of the program.
            if (_device == null || _device.IsReadOnly || _masterBlock == null || _masterBlock.UserFilePointer == null)
                return false;

            // SINTRAN's own checks, from the carve of DIRST and its neighbours (NDInsight
            // tools/sintran-segment-carver/.../141531-DIRST/README.md):
            //  - GIVE-USER-SPACE n (GIUSE 144662B-144707B): Unreserved Pages minus n; below 0 is
            //    error 54B and nothing changes.
            //  - TAKE-USER-SPACE n (TAUSE 145233B-145305B): the new reserved count minus the pages the
            //    user has used; below 0 is error 55B and nothing changes.
            UserEntry current = _userFile.GetUser(userIndex)!;
            uint oldReservedPages = current.PagesReserved;
            if (newReservedPages > oldReservedPages
                && newReservedPages - oldReservedPages > _masterBlock.UnreservedPages)
                return false;
            if (newReservedPages < oldReservedPages && newReservedPages < current.PagesUsed)
                return false;

            if (!_userFile.UpdateUserQuota(userIndex, newReservedPages))
                return false;

            _userFile.WritePageForEntry(_device, _masterBlock.UserFilePointer, userIndex);

            // GIVE-USER-SPACE n takes n off the stored unreserved count, TAKE-USER-SPACE n adds n back
            // (GIUSE 144662B-144707B, TAUSE 145300B-145327B). Measured on lane 2 (DST4): GIVE 10
            // 4986 -> 4976, TAKE 5 4976 -> 4981.
            if (newReservedPages > oldReservedPages)
                _masterBlock.UnreservedPages -= newReservedPages - oldReservedPages;
            else
                _masterBlock.UnreservedPages += oldReservedPages - newReservedPages;
            PersistMasterBlock();

            // The block device holds writes in memory until it is flushed (see ClearUserPassword).
            _device.Flush();
            return true;
        }

        /// <summary>
        /// Clears (sets to 0) the password of a user and writes the user entry to the device.
        /// </summary>
        /// <remarks>
        /// The device is flushed after the write so the change reaches the image at once. On a
        /// read-only device nothing is changed, neither on the device nor in the in-memory user entry,
        /// and the method returns <c>false</c>.
        /// </remarks>
        /// <param name="userIndex">
        /// The index of the user whose password is cleared.
        /// </param>
        /// <returns>
        /// <c>true</c> when the password was cleared and written; <c>false</c> when the user does not
        /// exist, the user file is not available, or the device is read-only.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the filesystem is not initialized.
        /// </exception>
        public bool ClearUserPassword(int userIndex)
        {
            EnsureInitialized();

            // Refuse a read-only device BEFORE touching the in-memory user entry.
            if (_device == null || _device.IsReadOnly || _masterBlock == null || _masterBlock.UserFilePointer == null)
                return false;

            var user = _userFile.GetUser(userIndex);
            if (user == null)
                return false;

            user.Password = 0;

            _userFile.WritePageForEntry(_device, _masterBlock.UserFilePointer, userIndex);

            // GenericBlockDevice buffers writes into an in-memory image and only writes them back to
            // the underlying stream on Flush()/Dispose(). Without this flush the cleared password lived
            // only in memory and was lost when the device was disposed AFTER its stream (CanWrite==false
            // makes the dispose-time flush a silent no-op) — the reason `NdfsPasswordTool clear` printed
            // "Changes saved" while the on-disk password stayed unchanged. Flush here so the change
            // reaches disk immediately, independent of dispose ordering.
            _device.Flush();
            return true;
        }

        /// <summary>
        /// Clears (sets to 0) the password of a user found by name.
        /// </summary>
        /// <remarks>
        /// The name is matched without regard to case, and the work is done by
        /// <see cref="ClearUserPassword(int)"/>.
        /// </remarks>
        /// <param name="userName">
        /// The name of the user whose password is cleared.
        /// </param>
        /// <returns>
        /// <c>true</c> when the user was found and the password cleared and written; <c>false</c> when
        /// <paramref name="userName"/> is null or empty, no user has that name, or
        /// <see cref="ClearUserPassword(int)"/> returns <c>false</c>.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the filesystem is not initialized.
        /// </exception>
        public bool ClearUserPassword(string userName)
        {
            EnsureInitialized();

            if (string.IsNullOrEmpty(userName))
                return false;

            var user = _userFile.FindUser(userName);
            if (user == null)
                return false;

            return ClearUserPassword(user.UserIndex);
        }

        /// <summary>
        /// Gets the manual instructions for clearing the password of a user with FILE-SYSTEM-INVESTIGATOR.
        /// </summary>
        /// <remarks>
        /// The text gives the page and word numbers of the password word in octal for
        /// FILE-SYSTEM-INVESTIGATOR, followed by technical details and the byte offset of the
        /// password word in the image file for a hex editor. The device is only read, never written.
        /// </remarks>
        /// <param name="userIndex">
        /// The index of the user.
        /// </param>
        /// <returns>
        /// The instruction text, or <c>null</c> when the user does not exist, the user file is not
        /// available or not indexed, or the data block of the user cannot be found.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the filesystem is not initialized.
        /// </exception>
        public string? GetPasswordClearInstructions(int userIndex)
        {
            EnsureInitialized();

            if (_device == null || _masterBlock == null || _masterBlock.UserFilePointer == null)
                return null;

            var user = _userFile.GetUser(userIndex);
            if (user == null)
                return null;

            var userFileIndexPointer = _masterBlock.UserFilePointer;
            if (userFileIndexPointer.Type != BlockPointer.PointerType.Indexed)
                return null;

            var indexBuffer = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
            _device.ReadBlock(BlockAddress.FromLBA(userFileIndexPointer.BlockID), indexBuffer);

            int dataBlockIndex = userIndex / 32;
            int userOffsetInBlock = userIndex % 32;

            if (dataBlockIndex >= 8)
                return null;

            var dataPointer = BlockPointer.FromBytes(indexBuffer, dataBlockIndex * 4);
            if (dataPointer.BlockID == 0)
                return null;

            uint userFileIndexPage = userFileIndexPointer.BlockID;
            uint dataBlockPage = dataPointer.BlockID;
            int userEntryWordOffset = userOffsetInBlock * 32;
            int passwordWordOffset = userEntryWordOffset + 9;

            // Calculate absolute byte offset in file for hex editors
            long absoluteByteOffset = (long)dataBlockPage * NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE + (userOffsetInBlock * 64) + 18;

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"=== CLEAR PASSWORD: User '{user.UserName}' (Index {userIndex}) ===");
            sb.AppendLine();
            sb.AppendLine("FILE-SYSTEM-INVESTIGATOR Instructions:");
            sb.AppendLine();
            sb.AppendLine("1. Start FILE-SYSTEM-INVESTIGATOR:");
            sb.AppendLine("   @FILE-SYSTEM-INVESTIGATOR");
            sb.AppendLine("   Password: OK");
            sb.AppendLine();
            sb.AppendLine("2. [OPTIONAL] View current password value:");
            sb.AppendLine("   DUMP-PAGE");
            sb.AppendLine($"   Page no. ( 0-110120 ): {Convert.ToString(dataBlockPage, 8)}");
            sb.AppendLine($"   First wordno. (0-01777): {Convert.ToString(passwordWordOffset, 8)}");
            sb.AppendLine($"   Second wordno. (000000  - 001777): {Convert.ToString(passwordWordOffset, 8)}");
            sb.AppendLine("   Ascii or octal (A/O): O");
            sb.AppendLine();
            sb.AppendLine("3. Clear password to zero:");
            sb.AppendLine("   CHANGE-PAGE");
            sb.AppendLine($"   Give page no. ( 0-110120 ): {Convert.ToString(dataBlockPage, 8)}");
            sb.AppendLine("   Ready:");
            sb.AppendLine($"   {Convert.ToString(dataBlockPage, 8)}/{Convert.ToString(passwordWordOffset, 8)}");
            sb.AppendLine("   <current_password_value>    <- Will be displayed");
            sb.AppendLine("   000000                       <- Type this to clear");
            sb.AppendLine("   .                            <- Type period to save");
            sb.AppendLine();
            sb.AppendLine("4. [OPTIONAL] Verify password cleared:");
            sb.AppendLine("   DUMP-PAGE");
            sb.AppendLine($"   Page no. ( 0-110120 ): {Convert.ToString(dataBlockPage, 8)}");
            sb.AppendLine($"   First wordno. (0-01777): {Convert.ToString(passwordWordOffset, 8)}");
            sb.AppendLine($"   Second wordno. (000000  - 001777): {Convert.ToString(passwordWordOffset, 8)}");
            sb.AppendLine("   Ascii or octal (A/O): O");
            sb.AppendLine("   (Should show 000000 at the password word)");
            sb.AppendLine();
            sb.AppendLine("=== TECHNICAL DETAILS ===");
            sb.AppendLine($"Master Block Page:        0");
            sb.AppendLine($"User File Index Page:     {userFileIndexPage} (octal: {Convert.ToString(userFileIndexPage, 8)})");
            sb.AppendLine($"User Data Block Page:     {dataBlockPage} (octal: {Convert.ToString(dataBlockPage, 8)})");
            sb.AppendLine($"Data Block Index:         {dataBlockIndex} (users {dataBlockIndex * 32}-{dataBlockIndex * 32 + 31})");
            sb.AppendLine($"User Offset in Block:     {userOffsetInBlock}");
            sb.AppendLine($"User Entry Word Offset:   {userEntryWordOffset} (octal: {Convert.ToString(userEntryWordOffset, 8)})");
            sb.AppendLine($"Password Word Offset:     {passwordWordOffset} (decimal) = {Convert.ToString(passwordWordOffset, 8)} (octal)");
            sb.AppendLine($"Password Byte Offset:     {userOffsetInBlock * 64 + 18}-{userOffsetInBlock * 64 + 19}");
            sb.AppendLine($"Current Password Hash:    {user.Password} (decimal) = {Convert.ToString(user.Password, 8)} (octal) = 0x{user.Password:X4} (hex)");
            sb.AppendLine();
            sb.AppendLine("NOTE: All numbers in FILE-SYSTEM-INVESTIGATOR commands are OCTAL (base 8).");
            sb.AppendLine("      Word offset 11 (octal) = 9 (decimal)");
            sb.AppendLine();
            sb.AppendLine("=== HEX EDITOR INSTRUCTIONS (Windows/Linux/Unix) ===");
            sb.AppendLine($"File Offset (Decimal):    {absoluteByteOffset} bytes from start of file");
            sb.AppendLine($"File Offset (Hex):        0x{absoluteByteOffset:X} (0x{absoluteByteOffset:X8})");
            sb.AppendLine($"Bytes to Change:          2 bytes (big-endian 16-bit word)");
            sb.AppendLine($"Current Value (Hex):      {(user.Password >> 8):X2} {(user.Password & 0xFF):X2}");
            sb.AppendLine($"New Value (Clear):        00 00");
            sb.AppendLine();
            sb.AppendLine("Steps for Hex Editor:");
            sb.AppendLine("1. Open disk image in hex editor (HxD, ImHex, xxd, hexedit, etc.)");
            sb.AppendLine($"2. Go to offset 0x{absoluteByteOffset:X} (or decimal {absoluteByteOffset})");
            sb.AppendLine($"3. Current bytes should be: {(user.Password >> 8):X2} {(user.Password & 0xFF):X2}");
            sb.AppendLine("4. Change both bytes to: 00 00");
            sb.AppendLine("5. Save file");
            sb.AppendLine();
            sb.AppendLine("Common Hex Editors:");
            sb.AppendLine("  Windows:  HxD, ImHex, Hex Workshop");
            sb.AppendLine("  Linux:    hexedit, ghex, ImHex, xxd");
            sb.AppendLine("  macOS:    Hex Fiend, ImHex, xxd");
            sb.AppendLine($"  Command:  printf '\\x00\\x00' | dd of=disk.img bs=1 seek={absoluteByteOffset} count=2 conv=notrunc");

            return sb.ToString();
        }

        /// <summary>
        /// Gets the manual instructions for clearing the password of a user, found by name, with
        /// FILE-SYSTEM-INVESTIGATOR.
        /// </summary>
        /// <remarks>
        /// The name is matched without regard to case, and the text is built by
        /// <see cref="GetPasswordClearInstructions(int)"/>.
        /// </remarks>
        /// <param name="userName">
        /// The name of the user.
        /// </param>
        /// <returns>
        /// The instruction text, or <c>null</c> when <paramref name="userName"/> is null or empty, no
        /// user has that name, or <see cref="GetPasswordClearInstructions(int)"/> returns <c>null</c>.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the filesystem is not initialized.
        /// </exception>
        public string? GetPasswordClearInstructions(string userName)
        {
            EnsureInitialized();

            if (string.IsNullOrEmpty(userName))
                return null;

            var user = _userFile.FindUser(userName);
            if (user == null)
                return null;

            return GetPasswordClearInstructions(user.UserIndex);
        }

        /// <summary>
        /// Gets the bit file that holds the allocation bitmap.
        /// </summary>
        /// <returns>
        /// The loaded bit file itself, not a copy.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the filesystem is not initialized.
        /// </exception>
        public BitFile GetBitFile()
        {
            EnsureInitialized();
            return _bitFile;
        }

        /// <summary>
        /// Checks whether a block (page) is marked used in the allocation bitmap.
        /// </summary>
        /// <param name="blockId">
        /// The block number to check.
        /// </param>
        /// <returns>
        /// <c>true</c> when the block is marked used; <c>false</c> when it is free, or when the bitmap
        /// is not loaded or <paramref name="blockId"/> is past its last page.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the filesystem is not initialized.
        /// </exception>
        public bool IsBlockUsed(uint blockId)
        {
            EnsureInitialized();
            return _bitFile.IsBlockUsed(blockId);
        }

        /// <summary>
        /// Returns the unreserved page count held in the loaded master block.
        /// </summary>
        /// <returns>
        /// The unreserved page count.
        /// </returns>
        public uint GetUnreservedPages()
        {
            EnsureInitialized();
            return _masterBlock?.UnreservedPages ?? 0;
        }

        /// <summary>
        /// Returns the number of free pages in the bitmap.
        /// </summary>
        /// <returns>
        /// The number of free pages.
        /// </returns>
        public uint GetPagesAvailable()
        {
            EnsureInitialized();
            // Pages SINTRAN would report free: 0 bits below the directory's capacity, not the whole image
            // (NDInsight tools/sintran-segment-carver/.../141531-DIRST/README.md).
            return _bitFile.GetUnusedPages();
        }

        /// <summary>
        /// Gets all object (file) entries in the filesystem.
        /// </summary>
        /// <returns>
        /// A new list of the object entries loaded from the object file.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the filesystem is not initialized.
        /// </exception>
        public IReadOnlyList<ObjectEntry> GetObjectEntries()
        {
            EnsureInitialized();
            return _objectFile.GetObjects();
        }

        /// <summary>
        /// Gets the object (file) entry with the given name that belongs to the given user.
        /// </summary>
        /// <remarks>
        /// Both names are matched without regard to case.
        /// </remarks>
        /// <param name="objectName">
        /// The object name.
        /// </param>
        /// <param name="userName">
        /// The name of the owning user.
        /// </param>
        /// <returns>
        /// The object entry, or <c>null</c> when none matches.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the filesystem is not initialized.
        /// </exception>
        public ObjectEntry? GetObjectEntry(string objectName, string userName)
        {
            EnsureInitialized();
            return _objectFile.FindObject(objectName, userName);
        }

        /// <summary>
        /// Gets the object file structure.
        /// </summary>
        /// <returns>
        /// The loaded object file itself, not a copy.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the filesystem is not initialized.
        /// </exception>
        public ObjectFile GetObjectFile()
        {
            EnsureInitialized();
            return _objectFile;
        }

        /// <summary>
        /// Gets the master block information.
        /// </summary>
        /// <returns>
        /// The loaded master block itself, not a copy.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the filesystem is not initialized.
        /// </exception>
        public MasterBlock GetMasterBlock()
        {
            EnsureInitialized();
            return _masterBlock!;
        }

        /// <summary>
        /// Gets the directory name from the master block.
        /// </summary>
        /// <returns>
        /// The directory name, or an empty string when there is no master block.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the filesystem is not initialized.
        /// </exception>
        public string GetDirectoryName()
        {
            EnsureInitialized();
            return _masterBlock?.DirectoryName ?? string.Empty;
        }

        /// <summary>
        /// Renames the directory (volume) by rewriting the directory-name field of the 32-byte
        /// master block at page-0 offset 0x07E0. The name is up to 16 ASCII bytes, terminated by
        /// 0x27 (<c>'</c>) when shorter than 16 (SINTRAN convention). This does NOT touch the
        /// separate Extended Info block or its checksum — the name is not part of the checksummed
        /// range (words 1751B–1757B), so no checksum recompute is needed. Requires a read-write mount.
        /// </summary>
        /// <param name="name">
        /// New directory name, 1 to 16 printable ASCII characters.
        /// </param>
        /// <returns>
        /// True if the name was changed and persisted; false if the device is read-only.
        /// </returns>
        public bool SetDirectoryName(string name)
        {
            EnsureInitialized();

            if (name == null)
                throw new ArgumentNullException(nameof(name));
            if (name.Length == 0)
                throw new ArgumentException("Directory name cannot be empty", nameof(name));

            // NDFS directory names are ASCII, max 16 bytes, printable only.
            var bytes = Encoding.ASCII.GetBytes(name);
            if (bytes.Length > 16)
                throw new ArgumentException("Directory name cannot exceed 16 characters", nameof(name));
            for (int i = 0; i < bytes.Length; i++)
            {
                if (bytes[i] < 0x20 || bytes[i] > 0x7E)
                    throw new ArgumentException("Directory name must be printable ASCII", nameof(name));
            }

            if (_device == null || _masterBlock == null || _device.IsReadOnly)
                return false;

            _masterBlock.DirectoryName = name;

            // PersistMasterBlock rewrites only the 32-byte master-block region of page 0 (name +
            // pointers + unreserved pages), leaving the Extended Info block and boot code intact.
            PersistMasterBlock();

            // GenericBlockDevice buffers writes in memory and only writes them back on Flush()/Dispose().
            // Flush now so an interactive rename hits disk immediately, independent of when (and in what
            // order) the mount is later disposed — same guarantee as ClearUserPassword / initial commands.
            _device.Flush();
            return true;
        }

        /// <summary>
        /// Clears flag-word bit 15 ("directory entered") in the Extended Info block and
        /// rewrites the block with a recomputed additive checksum. Mirrors the kernel
        /// release routine REENB (40162B). See <see cref="INdfsFileSystem.ClearEnteredDirectory"/>.
        /// </summary>
        public bool ClearEnteredDirectory()
        {
            EnsureInitialized();

            if (_device == null || _masterBlock == null || _device.IsReadOnly)
                return false;

            // Only meaningful on volumes that carry a valid Extended Info block
            // (hard disks). FLOMON floppies have no such block.
            if (!_masterBlock.ExtValid)
                return false;

            // Nothing to do if the interlock is already clear.
            if (!_masterBlock.IsDirectoryEntered)
                return false;

            // Clear bit 15, preserving bits 0–14 (no kernel-assigned meaning).
            _masterBlock.ExtFlagWord &= unchecked((uint)~MasterBlock.EXT_FLAG_ENTERED);

            // Read page 0 fresh and patch only the 8-word Extended Info block so the
            // master block and boot code are left byte-for-byte intact.
            var pageBuffer = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
            _device.ReadBlock(BlockAddress.FromLBA(0), pageBuffer);
            _masterBlock.WriteExtendedInfoToBytes(pageBuffer);
            _device.WriteBlock(BlockAddress.FromLBA(0), pageBuffer);

            // Flush the buffered write to disk immediately (see SetDirectoryName / ClearUserPassword).
            _device.Flush();
            return true;
        }

        /// <summary>
        /// Generates a bitmap consistency report.
        /// </summary>
        /// <remarks>
        /// The report lists the total, used and free page counts of the bitmap, one error line for
        /// each block a file uses (index blocks included) that is not marked used in the bitmap, and
        /// the sum of the page counts of all files. It does not report pages marked used that no file
        /// uses.
        /// </remarks>
        /// <returns>
        /// The report text.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the filesystem is not initialized.
        /// </exception>
        public string GenerateBitmapReport()
        {
            EnsureInitialized();

            var sb = new StringBuilder();
            sb.AppendLine("=== NDFS Bitmap Report ===");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "Total Pages: {0}", _bitFile.TotalPages));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "Used Pages: {0}", _bitFile.CalcUsedPages()));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "Free Pages: {0}", _bitFile.GetFreePages()));
            sb.AppendLine();

            // Check consistency
            uint filesystemUsed = 0;
            foreach (var obj in _objectFile.GetObjects())
            {
                filesystemUsed += obj.PagesInFile;

                // Check if all blocks for this file are marked as used
                var pointers = GetAllBlockIdsForObjectIncludingIndex(obj);
                foreach (var pointer in pointers)
                {
                    if (!_bitFile.IsBlockUsed(pointer))
                    {
                        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "ERROR: Block {0} used by {1} but not marked in bitmap", pointer, obj.ObjectName));
                    }
                }
            }

            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "Pages used by files: {0}", filesystemUsed));

            return sb.ToString();
        }

        /// <summary>
        /// Dumps filesystem information as text, for debugging.
        /// </summary>
        /// <remarks>
        /// The text holds the directory name, image size and unreserved pages from the master block,
        /// one line per user (index, name, pages used and reserved), and one line per file (index,
        /// user, name, type, file type, pages and bytes).
        /// </remarks>
        /// <returns>
        /// The information text.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the filesystem is not initialized.
        /// </exception>
        public string DumpFileSystemInfo()
        {
            EnsureInitialized();

            var sb = new StringBuilder();
            sb.AppendLine("=== NDFS Filesystem Information ===");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "Directory Name: {0}", _masterBlock?.DirectoryName));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "Image Size: {0} pages", _masterBlock?.ImageSize));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "Unreserved Pages: {0}", _masterBlock?.UnreservedPages));
            sb.AppendLine();

            sb.AppendLine("=== Users ===");
            foreach (var user in _userFile.GetUsers())
            {
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "[{0:D3}] {1,-16} - Used: {2}, Reserved: {3}", user.UserIndex, user.UserName, user.PagesUsed, user.PagesReserved));
            }
            sb.AppendLine();

            sb.AppendLine("=== Files ===");
            foreach (var obj in _objectFile.GetObjects())
            {
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "[{0:D3}] ({1}){2}:{3} - {4}, {5} pages, {6} bytes", obj.ObjectIndex, obj.UserName, obj.ObjectName, obj.Type, obj.FileTypeAsText, obj.PagesInFile, obj.BytesInFile));
            }

            return sb.ToString();
        }

        /// <summary>
        /// Verifies filesystem integrity.
        /// </summary>
        /// <remarks>
        /// Checks that the master block is valid and that every block each file uses (index blocks
        /// included) is marked used in the bitmap. Any exception during the check counts as a failure.
        /// </remarks>
        /// <returns>
        /// <c>true</c> when both checks pass; otherwise <c>false</c>.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the filesystem is not initialized.
        /// </exception>
        public bool VerifyFileSystemIntegrity()
        {
            EnsureInitialized();

            try
            {
                // Check master block
                if (!_masterBlock!.IsValid())
                    return false;

                // Check bitmap consistency
                foreach (var obj in _objectFile.GetObjects())
                {
                    var pointers = GetAllBlockIdsForObjectIncludingIndex(obj);
                    foreach (var pointer in pointers)
                    {
                        if (!_bitFile.IsBlockUsed(pointer))
                            return false;
                    }
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        // ==================== Private Methods ====================

        private void LoadFileSystemStructures()
        {
            if (_device == null || _masterBlock == null)
                throw new InvalidOperationException("Device and master block must be initialized");

            // Load user file first (needed for object file user names)
            if (_masterBlock.UserFilePointer != null)
            {
                LoadUserFile(_masterBlock.UserFilePointer);
            }

            // Load object file
            if (_masterBlock.ObjectFilePointer != null)
            {
                LoadObjectFile(_masterBlock.ObjectFilePointer);
            }

            // Link object entries to user names
            LinkObjectsToUsers();

            // Load bit file
            if (_masterBlock.BitFilePointer != null)
            {
                LoadBitFile(_masterBlock.BitFilePointer);
            }
        }

        private void LinkObjectsToUsers()
        {
            // Map user index to user name for all objects
            var objects = _objectFile.GetObjects();
            for (int i = 0; i < objects.Count; i++)
            {
                var obj = objects[i];
                var user = _userFile.GetUser(obj.UserIndex);
                if (user != null)
                {
                    obj.UserName = user.UserName;
                }
            }
        }

        private void LoadObjectFile(BlockPointer pointer)
        {
            _objectFile.IndexPointer = pointer;

            if (_device == null || pointer == null || pointer.BlockID == 0)
                return;

            if (pointer.Type == BlockPointer.PointerType.SubIndexed)
            {
                // Sub-indexed: Read sub-index block containing pointers to index blocks
                var subIndexBuffer = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
                _device.ReadBlock(BlockAddress.FromLBA(pointer.BlockID), subIndexBuffer);

                for (int i = 0; i < 512; i++)
                {
                    var indexPointer = BlockPointer.FromBytes(subIndexBuffer, i * 4);

                    if (indexPointer.BlockID == 0)
                        continue;

                    if (indexPointer.Type == BlockPointer.PointerType.Indexed)
                    {
                        ReadIndexedObjectFileBlock(indexPointer, (uint)i);
                    }
                }
            }
            else if (pointer.Type == BlockPointer.PointerType.Indexed)
            {
                // Indexed: Direct index block
                ReadIndexedObjectFileBlock(pointer, 0);
            }
        }

        private void ReadIndexedObjectFileBlock(BlockPointer indexPointer, uint subindex)
        {
            if (_device == null)
                return;

            // Read the index block containing 512 pointers to data blocks
            var indexBuffer = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
            _device.ReadBlock(BlockAddress.FromLBA(indexPointer.BlockID), indexBuffer);

            for (int i = 0; i < 512; i++)
            {
                var dataPointer = BlockPointer.FromBytes(indexBuffer, i * 4);

                if (dataPointer.BlockID == 0)
                    continue;

                // Must be Contiguous type
                if (dataPointer.Type != BlockPointer.PointerType.Contiguous)
                    continue;

                // Read the data block containing 32 object entries
                var dataBuffer = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
                _device.ReadBlock(BlockAddress.FromLBA(dataPointer.BlockID), dataBuffer);

                // Parse 32 object entries (each 64 bytes)
                for (int j = 0; j < 32; j++)
                {
                    int entryOffset = j * 64;

                    // Check if entry is in use (0x80 bit in header)
                    if ((dataBuffer[entryOffset] & 0x80) == 0)
                        continue;

                    var entry = ObjectEntry.FromBytes(dataBuffer, entryOffset);
                    if (entry != null && !string.IsNullOrEmpty(entry.ObjectName))
                    {
                        // ObjectIndex is the entry's PHYSICAL position: the GLOBAL directory-page
                        // index (subindex*512 + i, where subindex is which SubIndexed group this
                        // index block belongs to — 0 for a plain Indexed object file) * 32 + entry
                        // slot (j). This equals user<<8|fileEntry on a real disk, so the in-memory
                        // index matches SINTRAN's layout. Real bug fixed here: this used to ignore
                        // `subindex` entirely (always `i * 32 + j`), which was harmless for a plain
                        // Indexed object file (subindex is always 0 there) but would have produced
                        // colliding/wrong ObjectIndex values for every group beyond the first once
                        // the object file grows past 512 pages (16,384 files) into SubIndexed.
                        entry.ObjectIndex = (int)((subindex * 512) + (uint)i) * 32 + j;

                        // ObjectIndex above is the PHYSICAL position. The number SINTRAN shows the
                        // user is per-user and differs as soon as a user owns more than one object
                        // block, because block n sits 2048 pages further on. See
                        // ObjectEntry.ComputeFileNumber; AssignFileNumber also marks an entry the old
                        // placement wrote.
                        entry.AssignFileNumber();

                        _objectFile.AddObject(entry);
                    }
                }
            }

            AssignFileNumbers();
        }

        /// <summary>
        /// Assigns every entry the number SINTRAN reports — the 307 in "FILE 307".
        /// </summary>
        /// <remarks>
        /// <para><b>The number comes from the position</b></para>
        /// It is <c>block * 256 + entry</c>, block b of user u being pages b*2048 + u*8. Measured, nd-lang lane 2
        /// S3FN1-S3FN2 (commit 0eaab2174): with block 1 emptied by deletes, F512 in block 2 stays FILE 512; the rank
        /// below would give 256. SINTRAN finds a block with a fixed formula and moves none (carve ROBJE, FINDX,
        /// COBJE). Entries the old placement wrote keep their old-rule number and are marked
        /// (<see cref="ObjectEntry.SintranCannotSee"/>).
        /// <para><b>HISTORY, until 2026-12-20</b> - this used the ORDINAL RANK of the entry's index-block group
        /// among the groups that user occupies, from the 2026-08-02 account below. Which program wrote the group-2
        /// and group-3 states it describes is NOT VALIDATED.</para>
        /// <para>
        /// That distinction only appears once an overflow block has been relocated, and SINTRAN
        /// relocates them freely. Measured live on a SINTRAN III K pack, 2026-08-02: user 8 with
        /// 300 files held block 0 in group 0 and its overflow in group 2. Creating files for user
        /// 136 — whose HOME is group 2, slot 8 — moved user 8's overflow to group 3; creating
        /// files for user 200 then moved it to group 4. All 300 files survived every move, and
        /// SINTRAN reported them throughout as FILE 0..299.
        /// </para>
        /// <para>
        /// The old <c>block = page / 512</c> formula gave that user 0..255 and then 1024..1067,
        /// where SINTRAN says 256..299. It looked correct on the earlier BIGMAN pack only because
        /// nothing had displaced that pack's overflow block, so rank happened to equal the group
        /// number.
        /// </para>
        /// <para>
        /// A user's blocks always sit at slot <c>user % 64</c> of a group; only the group varies.
        /// </para>
        /// </remarks>
        private void AssignFileNumbers()
        {
            IReadOnlyList<ObjectEntry> all = _objectFile.GetObjects();
            for (int i = 0; i < all.Count; i++)
            {
                all[i].AssignFileNumber();
            }
        }

        private void LoadUserFile(BlockPointer pointer)
        {
            _userFile.IndexPointer = pointer;

            if (_device == null || pointer == null || pointer.BlockID == 0)
                return;

            // UserFile pointer must be Indexed type
            if (pointer.Type != BlockPointer.PointerType.Indexed)
                return;

            // Read the index block containing 8 pointers
            var indexBuffer = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
            _device.ReadBlock(BlockAddress.FromLBA(pointer.BlockID), indexBuffer);

            // There are 8 pointers in this index block
            // Each pointer points to a block with 32 user entries (max 256 users total)
            for (int i = 0; i < 8; i++)
            {
                var userBlockPointer = BlockPointer.FromBytes(indexBuffer, i * 4);

                if (userBlockPointer.BlockID == 0)
                    continue;

                // Must be Contiguous type
                if (userBlockPointer.Type != BlockPointer.PointerType.Contiguous)
                    continue;

                // Read the user block
                var userBuffer = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
                _device.ReadBlock(BlockAddress.FromLBA(userBlockPointer.BlockID), userBuffer);

                // Parse 32 user entries (each 64 bytes)
                for (int j = 0; j < 32; j++)
                {
                    int offset = j * 64;
                    var entry = UserEntry.FromBytes(userBuffer, offset);

                    if (entry != null && !string.IsNullOrEmpty(entry.UserName))
                    {
                        entry.UserIndex = (i * 32) + j; // Calculate absolute user index
                        _userFile.AddUser(entry);
                    }
                }
            }
        }

        /// <summary>
        /// Number of pages the bit file occupies on disk: <c>ceil(capacity / 16384)</c>, where the
        /// capacity is the declared directory size when a valid Extended Info Block gives it and
        /// otherwise the length of the device.
        /// </summary>
        private int BitFileDiskPages()
        {
            const int pageSize = NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE;
            uint basis = _device!.TotalBlocks;
            if (_masterBlock != null && _masterBlock.ExtValid &&
                _masterBlock.ExtPagesAvailable > 0 &&
                _masterBlock.ExtPagesAvailable <= _device.TotalBlocks)
            {
                basis = _masterBlock.ExtPagesAvailable;
            }

            int bytes = (int)(((basis + 7) / 8 + 1) & ~1u);   // whole 16-bit words
            return (bytes + pageSize - 1) / pageSize;
        }

        private void LoadBitFile(BlockPointer pointer)
        {
            _bitFile.IndexPointer = pointer;

            if (_device == null || pointer == null || pointer.BlockID == 0)
                return;

            // Initialize bitmap sized to the physical device geometry (SINTRAN sizes the
            // bitmap to device pages, not to declared capacity).
            _bitFile.Initialize(_device.TotalBlocks);

            // The bit file's own address is the hint SINTRAN's RSBPG and RSPAG rules start from
            // (docs/NDFS-ALLOCATION-RULES.md in the norskdata-ndfs repository).
            _bitFile.BitAddress = pointer.BlockID;

            // Bound the allocation window by the directory's declared capacity
            // (pages_available, extended-info words 1756B-1757B) when it is valid. SINTRAN's
            // downward allocator (RSPAG/TESTP) never allocates above capacity-1; the gap
            // between capacity and device size stays free-but-unreachable. Falls back to the
            // full device when Extended Info is absent (e.g. FLOMON floppies).
            if (_masterBlock != null && _masterBlock.ExtValid &&
                _masterBlock.ExtPagesAvailable > 0 &&
                _masterBlock.ExtPagesAvailable <= _device.TotalBlocks)
            {
                _bitFile.AllocCeiling = _masterBlock.ExtPagesAvailable;
            }

            // NDFS bitmap: one bit per page, 0 = free, 1 = used, LSB-first within each byte
            // The bit file is CONTIGUOUS: it spans ceil(TotalBlocks / 8) bytes, rounded up to
            // a whole 16-bit word, across consecutive pages starting at the pointer. Page N
            // lives at bit N%16 of the 16-bit big-endian word N/16 - i.e. global byte
            // (N>>3)^1, bit N&7. See BitFile.BitPosition. We MUST read the FULL
            // span so every reserved/used block is known — otherwise the allocator would treat
            // unread high blocks (including the bit file's own later pages and the object/user
            // index blocks) as free and hand them out, corrupting the filesystem.
            const int pageSize = NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE;
            // Whole 16-bit words: the bit file is word addressed (see BitFile.BitPosition), so
            // ceil(pages/8) cuts the last word in half on any device whose page count is not a
            // multiple of 16, and the pages living in its high byte are never loaded. A
            // 616-page floppy loses pages 608..615 exactly this way.
            int bitmapBytes = (int)(((_device.TotalBlocks + 7) / 8 + 1) & ~1u);

            // SINTRAN sizes the bit file from the DECLARED CAPACITY, not from the length of the
            // device: ceil(capacity / 16384) pages. On a device longer than the capacity (for example
            // DISC-288MB-F: 153576 pages for a 140391 page directory) the device length would give one
            // page too many, so we would read the page after the bit file as bitmap and, worse, write
            // the bitmap over it. The bitmap in memory still covers the whole device; the pages past the
            // on-disk bit file read as free.
            int bitmapPages = BitFileDiskPages();
            _bitFile.DiskPages = (uint)bitmapPages;

            if (pointer.Type == BlockPointer.PointerType.Indexed)
            {
                // Rare INDEXED bit file: the first page is a chain of page pointers. Follow the
                // chain, reading each data page as a contiguous bitmap chunk. (Kept for
                // completeness; SINTRAN's on-disk bit file is contiguous.)
                LoadIndexedBitFile(pointer, bitmapBytes);
                return;
            }

            // CONTIGUOUS bit file (the normal case): read the exact page span linearly. Do NOT
            // interpret any leading bytes as a "next page pointer" — every byte is bitmap data.
            var pageBuffer = new byte[pageSize];
            for (int p = 0; p < bitmapPages; p++)
            {
                _device.ReadBlock(BlockAddress.FromLBA(pointer.BlockID + (uint)p), pageBuffer);

                for (int i = 0; i < pageSize; i++)
                {
                    int globalByte = p * pageSize + i;
                    if (globalByte >= bitmapBytes)
                        break;

                    byte bitByte = pageBuffer[i];
                    for (int bit = 0; bit < 8; bit++)
                    {
                        // Raw byte -> page number, inverting BitFile.BitPosition. Page N is
                        // at byte (N>>3)^1, so byte B carries pages ((B^1)*8) .. +7. Decoding
                        // this as B*8+bit and then storing through MarkBlockUsed - which
                        // applies the word convention - byte-swaps the entire map on mount.
                        uint pageNum = (uint)(((globalByte ^ 1) * 8) + bit);
                        if (pageNum >= _device.TotalBlocks)
                            break;

                        if ((bitByte & (1 << bit)) != 0)
                            _bitFile.MarkBlockUsed(pageNum);
                        else
                            _bitFile.MarkBlockFree(pageNum);
                    }
                }
            }
        }

        /// <summary>
        /// Loads a chained (INDEXED) bit file: the index page holds up to 512 pointers to the
        /// bitmap data pages, which together form the contiguous bit stream. Reads them in order
        /// and applies the same LSB-first, one-bit-per-page mapping as the contiguous path.
        /// </summary>
        private void LoadIndexedBitFile(BlockPointer pointer, int bitmapBytes)
        {
            if (_device == null)
                return;

            const int pageSize = NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE;

            var indexBuffer = new byte[pageSize];
            _device.ReadBlock(BlockAddress.FromLBA(pointer.BlockID), indexBuffer);

            var dataBuffer = new byte[pageSize];
            int chunkIndex = 0; // which contiguous bitmap chunk (data page) this is

            for (int slot = 0; slot < pageSize / 4; slot++)
            {
                var dataPtr = BlockPointer.FromBytes(indexBuffer, slot * 4);
                if (dataPtr.BlockID == 0)
                    break;

                _device.ReadBlock(BlockAddress.FromLBA(dataPtr.BlockID), dataBuffer);

                for (int i = 0; i < pageSize; i++)
                {
                    int globalByte = chunkIndex * pageSize + i;
                    if (globalByte >= bitmapBytes)
                        return;

                    byte bitByte = dataBuffer[i];
                    for (int bit = 0; bit < 8; bit++)
                    {
                        // Raw byte -> page number, inverting BitFile.BitPosition. Page N is
                        // at byte (N>>3)^1, so byte B carries pages ((B^1)*8) .. +7. Decoding
                        // this as B*8+bit and then storing through MarkBlockUsed - which
                        // applies the word convention - byte-swaps the entire map on mount.
                        uint pageNum = (uint)(((globalByte ^ 1) * 8) + bit);
                        if (pageNum >= _device.TotalBlocks)
                            break;

                        if ((bitByte & (1 << bit)) != 0)
                            _bitFile.MarkBlockUsed(pageNum);
                        else
                            _bitFile.MarkBlockFree(pageNum);
                    }
                }

                chunkIndex++;
            }
        }

        private byte[] ReadObjectData(ObjectEntry obj)
        {
            if (_device == null)
                throw new InvalidOperationException("Device not initialized");

            // A pointer of 0 is how SINTRAN stores an empty file: no page at all (measured
            // 2026-11-07, @CREATE-FILE E0:SYMB,0 on nd100x). Before then this threw, so RetroIO
            // could not read an empty file SINTRAN had made. A 0 pointer on a file that claims
            // bytes is still damage.
            if (obj.FilePointer == null || obj.FilePointer.BlockID == 0)
            {
                if (obj.BytesInFile == 0)
                    return Array.Empty<byte>();
                throw new InvalidDataException("Invalid file pointer");
            }

            var data = new byte[obj.BytesInFile];
            ulong bytesLeft = obj.BytesInFile;
            int offset = 0;

            // Get all block pointers based on pointer type
            var blockPointers = GetAllBlockPointersForFile(obj.FilePointer, obj.BytesInFile);

            for (int i = 0; i < blockPointers.Count; i++)
            {
                var pointer = blockPointers[i];
                var pageBuffer = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];

                if (pointer.BlockID == 0)
                {
                    // Empty page - fill with zeros
                    Array.Clear(pageBuffer, 0, pageBuffer.Length);
                }
                else
                {
                    _device.ReadBlock(BlockAddress.FromLBA(pointer.BlockID), pageBuffer);
                }

                int copyLength = (int)Math.Min((ulong)pageBuffer.Length, bytesLeft);
                Array.Copy(pageBuffer, 0, data, offset, copyLength);
                offset += copyLength;
                bytesLeft -= (ulong)copyLength;

                if (bytesLeft == 0)
                    break;
            }

            return data;
        }

        /// <summary>
        /// Full block-ID list for a file's diagnostic/integrity checks, including the top-level
        /// index/sub-index block itself (data blocks alone aren't enough to verify the whole
        /// on-disk footprint is bitmap-accounted-for). Replaces the old, now-removed
        /// <c>ObjectEntry.GetAllBlockPointersForFile</c> stub — that method can't actually
        /// walk index/sub-index blocks since <see cref="ObjectEntry"/> has no device access;
        /// this reuses the filesystem's own already-correct read-side walk instead
        /// (<see cref="GetAllBlockPointersForFile(BlockPointer, ulong)"/>), which single-page,
        /// Indexed, and SubIndexed files all already go through for real file reads.
        /// </summary>
        private List<uint> GetAllBlockIdsForObjectIncludingIndex(ObjectEntry obj)
        {
            var result = new List<uint>();
            if (obj.FilePointer == null || obj.FilePointer.BlockID == 0)
                return result;

            if (obj.FilePointer.Type == BlockPointer.PointerType.Indexed ||
                obj.FilePointer.Type == BlockPointer.PointerType.SubIndexed)
            {
                result.Add(obj.FilePointer.BlockID);
            }

            if (obj.FilePointer.Type == BlockPointer.PointerType.SubIndexed)
            {
                result.AddRange(GetSubIndexedGroupIndexBlockIds(obj.FilePointer));
            }

            var pointers = GetAllBlockPointersForFile(obj.FilePointer, obj.BytesInFile);
            for (int i = 0; i < pointers.Count; i++)
            {
                if (pointers[i].BlockID > 0)
                {
                    result.Add(pointers[i].BlockID);
                }
            }

            return result;
        }

        /// <summary>
        /// Reads a SubIndexed file's top-level sub-index block and returns the BlockID of each
        /// group's own Indexed index block — the structural blocks that
        /// <see cref="GetBlockPointersSubIndexed"/> deliberately excludes from its content-order
        /// return value (see the comment there) but which still need to be freed on delete/
        /// overwrite, same as the top-level pointer itself.
        /// </summary>
        private List<uint> GetSubIndexedGroupIndexBlockIds(BlockPointer subIndexPointer)
        {
            var result = new List<uint>();
            if (_device == null)
                return result;

            var subIndexBuffer = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
            _device.ReadBlock(BlockAddress.FromLBA(subIndexPointer.BlockID), subIndexBuffer);

            const uint IndexPageLimit = 512;
            for (uint i = 0; i < IndexPageLimit; i++)
            {
                var groupPointer = BlockPointer.FromBytes(subIndexBuffer, (int)(i * 4));
                if (groupPointer.BlockID != 0)
                {
                    result.Add(groupPointer.BlockID);
                }
            }

            return result;
        }

        /// <summary>
        /// Frees the structural (non-data) blocks belonging to a file's pointer: the top-level
        /// index/sub-index block, plus — for SubIndexed files — every group's own index block.
        /// Complements <c>FreeFileBlocks(GetAllBlockPointersForFile(...))</c>, which frees only
        /// the real data blocks. Must be called by every place that frees a file's blocks
        /// (DeleteFile and UpdateExistingFile's before-overwrite free) — omitting it for
        /// UpdateExistingFile was itself a real, separate pre-existing leak (every overwrite of
        /// an existing file leaked its old top-level index block), fixed alongside this.
        /// </summary>
        private void FreeStructuralBlocks(BlockPointer? filePointer)
        {
            if (_device == null || filePointer == null || filePointer.BlockID == 0)
                return;

            if (filePointer.Type != BlockPointer.PointerType.Indexed &&
                filePointer.Type != BlockPointer.PointerType.SubIndexed)
                return;

            if (filePointer.Type == BlockPointer.PointerType.SubIndexed)
            {
                var groupIds = GetSubIndexedGroupIndexBlockIds(filePointer);
                for (int i = 0; i < groupIds.Count; i++)
                {
                    _bitFile.FreeBlocks(groupIds[i], 1);
                }
            }

            _bitFile.FreeBlocks(filePointer.BlockID, 1);
        }

        private List<BlockPointer> GetAllBlockPointersForFile(BlockPointer filePointer, ulong bytesInFile)
        {
            if (_device == null)
                throw new InvalidOperationException("Device not initialized");

            uint filePages = (uint)((bytesInFile + 2047) / 2048);

            switch (filePointer.Type)
            {
                case BlockPointer.PointerType.Contiguous:
                    return GetBlockPointersContiguous(filePointer, filePages);

                case BlockPointer.PointerType.Indexed:
                    return GetBlockPointersIndexed(filePointer, ref filePages);

                case BlockPointer.PointerType.SubIndexed:
                    return GetBlockPointersSubIndexed(filePointer, ref filePages);

                default:
                    throw new InvalidDataException($"Invalid block pointer type: {filePointer.Type}");
            }
        }

        private List<BlockPointer> GetBlockPointersContiguous(BlockPointer bp, uint filePages)
        {
            var blockList = new List<BlockPointer>();
            uint blockID = bp.BlockID;

            for (int i = 0; i < filePages; i++)
            {
                blockList.Add(new BlockPointer(blockID, BlockPointer.PointerType.Contiguous));
                blockID++;
            }

            return blockList;
        }

        private List<BlockPointer> GetBlockPointersIndexed(BlockPointer bp, ref uint filePages)
        {
            if (_device == null)
                throw new InvalidOperationException("Device not initialized");

            var blockList = new List<BlockPointer>();

            // Limit to 512 pointers per index block
            uint pagesToRead = Math.Min(filePages, 512);

            // Read the index block
            var indexBuffer = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
            _device.ReadBlock(BlockAddress.FromLBA(bp.BlockID), indexBuffer);

            for (uint i = 0; i < pagesToRead; i++)
            {
                var blockPointer = BlockPointer.FromBytes(indexBuffer, (int)(i * 4));
                blockList.Add(blockPointer);
                filePages--;
            }

            return blockList;
        }

        private List<BlockPointer> GetBlockPointersSubIndexed(BlockPointer bp, ref uint filePages)
        {
            if (_device == null)
                throw new InvalidOperationException("Device not initialized");

            var blockList = new List<BlockPointer>();

            // Read the sub-index block
            var subIndexBuffer = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
            _device.ReadBlock(BlockAddress.FromLBA(bp.BlockID), subIndexBuffer);

            const uint IndexPageLimit = 512;

            for (uint i = 0; i < IndexPageLimit && filePages > 0; i++)
            {
                var indexPointer = BlockPointer.FromBytes(subIndexBuffer, (int)(i * 4));

                if (indexPointer.BlockID == 0)
                {
                    // An empty entry is a hole of 512 pages, not something to skip: entry i covers
                    // file pages i * 512 on whether it is set or not. SINTRAN III leaves the entry of
                    // a group with no page in it empty (a domain of the ND Linker B01, 2026-10-14:
                    // entries 0, 2, 4, 6 set). Skipping it moved every page behind it 512 pages
                    // (1 MB) down. BlockID 0 is a sparse hole to every reader of this list.
                    uint holes = Math.Min(filePages, IndexPageLimit);
                    for (uint h = 0; h < holes; h++)
                        blockList.Add(new BlockPointer(0, BlockPointer.PointerType.Contiguous));
                    filePages -= holes;
                    continue;
                }

                if (indexPointer.Type == BlockPointer.PointerType.Indexed)
                {
                    var indexBlocks = GetBlockPointersIndexed(indexPointer, ref filePages);
                    blockList.AddRange(indexBlocks);

                    // Deliberately NOT adding indexPointer itself here (a real, pre-existing bug
                    // fixed alongside SubIndexed write support): ReadObjectData treats this whole
                    // list as sequential file content, so splicing a structural index-block
                    // pointer in between groups corrupted every file spanning more than 512 pages
                    // at exactly each 512-page group boundary. Group index blocks are freed
                    // separately via FreeStructuralBlocks/GetAllBlockIdsForObjectIncludingIndex.
                }
                else
                {
                    throw new InvalidDataException($"Invalid pointer type in sub-index: {indexPointer.Type}");
                }

                if (filePages == 0)
                    break;
            }

            return blockList;
        }

        private static (string userName, string fileName) ParseNdfsPath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return (string.Empty, string.Empty);

            // Remove leading slash if present
            if (path.StartsWith("/"))
                path = path.Substring(1);

            // Remove trailing slash if present
            if (path.EndsWith("/"))
                path = path.Substring(0, path.Length - 1);

            // NDFS path format: [user/]filename. Empty parts are dropped, so "/SYSTEM//A:TXT" (a
            // folder given with its trailing slash, then a slash and the name) is SYSTEM and A:TXT,
            // not SYSTEM and "/A:TXT".
            var parts = path.Split('/', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2)
            {
                parts[1] = parts[1].TrimStart('/');
            }

            if (parts.Length == 0)
            {
                return (string.Empty, string.Empty);
            }

            if (parts.Length == 2)
            {
                return (parts[0], parts[1]);
            }
            else
            {
                return (string.Empty, parts[0]);
            }
        }

        private void EnsureInitialized()
        {
            if (!_initialized)
                throw new InvalidOperationException("Filesystem not initialized");
        }

        private static (string objectName, string fileType) ParseFileName(string fileName)
        {
            // NDFS uses colon as separator (FILENAME:TYPE), but also support period for compatibility
            var lastColon = fileName.LastIndexOf(':');
            if (lastColon > 0 && lastColon < fileName.Length - 1)
            {
                var name = fileName.Substring(0, lastColon);
                var type = fileName.Substring(lastColon + 1);
                return (name.Length > 16 ? name.Substring(0, 16) : name,
                       type.Length > 4 ? type.Substring(0, 4) : type);
            }

            // Fallback to period for backward compatibility
            var lastDot = fileName.LastIndexOf('.');
            if (lastDot > 0 && lastDot < fileName.Length - 1)
            {
                var name = fileName.Substring(0, lastDot);
                var type = fileName.Substring(lastDot + 1);
                return (name.Length > 16 ? name.Substring(0, 16) : name,
                       type.Length > 4 ? type.Substring(0, 4) : type);
            }

            return (fileName.Length > 16 ? fileName.Substring(0, 16) : fileName, string.Empty);
        }

        /// <summary>
        /// Normalizes a filename for lookup by converting period separator to colon.
        /// NDFS internally uses colon as extension separator, but accepts period for compatibility.
        /// </summary>
        private string NormalizeFileNameForLookup(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
                return fileName;

            // If already has colon, no normalization needed
            if (fileName.IndexOf(':') >= 0)
                return fileName;

            // Convert last period to colon for NDFS internal lookup
            var lastDot = fileName.LastIndexOf('.');
            if (lastDot > 0 && lastDot < fileName.Length - 1)
            {
                return fileName.Substring(0, lastDot) + ExtensionSeparator + fileName.Substring(lastDot + 1);
            }

            return fileName;
        }

        private void CreateNewFile(string objectName, string fileType, UserEntry user, byte[] data)
        {
            if (_device == null || _masterBlock == null)
                throw new InvalidOperationException("Device not initialized");

            uint filePages = (uint)((data.Length + NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE - 1) /
                                   NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE);

            // Determine pointer type based on file size. An empty file (0 pages) gets no block at
            // all - see AllocateEmptyOrSparse.
            BlockPointer.PointerType pointerType;
            if (filePages <= 512)
                pointerType = BlockPointer.PointerType.Indexed; // Up to 512 pages
            else if (filePages <= 262144)
                pointerType = BlockPointer.PointerType.SubIndexed; // Up to 512*512 pages
            else
                throw new InvalidOperationException($"File too large: {data.Length} bytes ({filePages} pages)");

            // Choose the object slot inside the OWNING USER's region (SINTRAN
            // partitions the object file: user U owns slots U*256..U*256+255;
            // the object-index high byte is the owner). A flat global slot would
            // place the file in the wrong user's region.
            int objIndex = AllocateUserObjectSlot(user);
            // Make sure that user's directory page is allocated and linked. This comes BEFORE the
            // file's own blocks so that, as on a real disk, the user's object page takes its place in
            // the home word of the bit file before the file's index block does.
            EnsureObjectDirPage(objIndex, user.UserIndex);

            // Allocate blocks for data with sparse support. SubIndexed files write their data
            // pages inline during allocation (see AllocateFileBlocksSparse) since a single flat
            // "skip the first element" pass can't express a file split across multiple per-group
            // index blocks the way WriteFileDataSparse assumes.
            BlockPointer filePointer = AllocateEmptyOrSparse(data, filePages, pointerType);

            // Create ObjectEntry
            uint createdNow = NdDateTime.Now();
            var newEntry = new ObjectEntry
            {
                // Mark the slot in use. ToBytes writes Header verbatim now, so leaving this unset
                // would write a zero header and SINTRAN would read the slot as free.
                Header = ObjectEntry.HeaderEntryUsed,
                ObjectName = objectName.ToUpper(),
                Type = fileType.ToUpper(),
                UserName = user.UserName,
                UserIndex = user.UserIndex,
                ObjectIndex = objIndex,
                // The user-visible number is not the physical position once a user owns more than
                // one object block, so compute it here too - otherwise a freshly created entry
                // reads 0 until the pack is reloaded.
                FileNumber = ObjectEntry.ComputeFileNumber(objIndex, user.UserIndex),
                // Object index word = [user|fileEntry]; a single-version file
                // points its next/prev version at itself (else SINTRAN ";2").
                ObjectEntryNextVersion = (uint)objIndex,
                ObjectEntryPrevVersion = (uint)objIndex,
                // The owner's default file access, as SINTRAN gives a new file (measured
                // 2026-11-04 on nd100x: with SYSTEM's default set to N,RW,RWACD,
                // @CREATE-FILE stored 0x007F for an indexed and a contiguous file alike).
                // This used to be a fixed 0x03FF, which ignored the user entry. Same
                // fallback as the norskdata-ndfs ports when the user entry holds 0.
                AccessBits = NewFileAccess(user),
                FileTypeFlags = FileTypes.IndexedFile,
                BytesInFile = (ulong)data.Length,

                // PagesInFile counts the pages ACTUALLY ALLOCATED, not the logical extent.
                //
                // Corrected 2026-07-30 to match SINTRAN. On a real pack
                // (SYSTEM)S3-CONFIG-E01:PROG records 89 while its index spans 99 slots with 10
                // holes, and the machine itself reports "No of pages in file: 89" while
                // transferring page numbers 0..53 then 64..98. Writing the logical extent here
                // charged the user quota for holes that occupy no disk, and produced packs that
                // disagreed with SINTRAN-written ones.
                //
                // The logical extent is not lost: it is ceil(BytesInFile / 2048), which is what
                // GetAllBlockPointersForFile already uses to walk the index.
                PagesInFile = CountRealDataPages(data),
                FilePointer = filePointer, // Index block, or 0 for an empty file
                FileType = 0, // DATA file
                DateCreated = createdNow,
                LastDateOpenedForWrite = createdNow
            };

            // Add to object file
            // Number and mark from the position, and the block into word 16B, as SINTRAN's create does.
            newEntry.AssignFileNumber();
            newEntry.SetBlockBits();
            _objectFile.AddObject(newEntry);

            // Update user's pages used. Quota tracks only REAL disk consumption: sparse holes
            // allocate no block (see IsPageAllZeros) and the index/sub-index structural blocks
            // are filesystem overhead, not charged against the user — see CountRealDataPages.
            // SINTRAN also charges the file's index and sub-index blocks (measured).
            user.PagesUsed += CountRealDataPages(data) + StructuralPagesFor(filePages);

            // Write just the affected pages
            if (_masterBlock.UserFilePointer != null)
                _userFile.WritePageForEntry(_device, _masterBlock.UserFilePointer, user.UserIndex);

            if (_masterBlock.ObjectFilePointer != null)
                _objectFile.WritePageForEntry(_device, _masterBlock.ObjectFilePointer, newEntry.ObjectIndex);

            if (_masterBlock.BitFilePointer != null)
                _bitFile.WriteToDisk(_device, _masterBlock.BitFilePointer);

            // File creation allocates pages from the bitmap — refresh the cached
            // "Unreserved Pages" count so SINTRAN's free-space report stays accurate.
            PersistMasterBlock();
        }

        /// <inheritdoc/>
        public void SetObjectBlockPlacement(NdfsObjectBlockPlacement placement)
        {
            if (placement != NdfsObjectBlockPlacement.Sintran && placement != NdfsObjectBlockPlacement.KRecord)
                throw new ArgumentOutOfRangeException(nameof(placement), placement, "unknown object block placement");
            _blockPlacement = placement;
        }

        /// <inheritdoc/>
        public IReadOnlyList<ObjectEntry> MoveFilesSintranCannotSee()
        {
            EnsureInitialized();
            if (_device == null || _device.IsReadOnly)
                throw new InvalidOperationException("Cannot move entries on a read-only device");

            const int filesPerBlock = NdfsObjectBlocks.FilesPerObjectBlock;

            // Collect first: the move changes the object table being walked.
            List<ObjectEntry> todo = new List<ObjectEntry>();
            IReadOnlyList<ObjectEntry> all = _objectFile.GetObjects();
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].SintranCannotSee)
                    todo.Add(all[i]);
            }

            List<ObjectEntry> moved = new List<ObjectEntry>();
            for (int i = 0; i < todo.Count; i++)
            {
                ObjectEntry obj = todo[i];
                int old = obj.ObjectIndex;

                // A file with versions links other entries by position; it is not moved.
                if (obj.ObjectEntryNextVersion != (uint)old || obj.ObjectEntryPrevVersion != (uint)old)
                    continue;

                int u = obj.UserIndex;
                int block = obj.FileNumber / filesPerBlock;
                int want = obj.FileNumber % filesPerBlock;
                int target = -1;
                for (int k = 0; k < filesPerBlock; k++)
                {
                    int cand = ObjectFile.PhysicalSlot(u, block, (want + k) % filesPerBlock);
                    if (_objectFile.GetObject(cand) == null)
                    {
                        target = cand;
                        break;
                    }
                }

                UserEntry? owner = _userFile.GetUser(u);
                if (target < 0)
                {
                    throw new ObjectBlockLimitException(
                        owner?.UserName ?? u.ToString(),
                        owner?.MaxObjectBlocks ?? 0,
                        owner?.AllocatedObjectBlocks ?? 0,
                        false);
                }

                // The new object page is made and charged to the owner, as SINTRAN's create does (row 27).
                EnsureObjectDirPage(target, u);
                _objectFile.RemoveObject(old);
                obj.ObjectIndex = target;
                obj.ObjectEntryNextVersion = (uint)target;
                obj.ObjectEntryPrevVersion = (uint)target;
                obj.AssignFileNumber();
                obj.SetBlockBits();
                _objectFile.AddObject(obj);

                if (_masterBlock?.ObjectFilePointer != null)
                {
                    _objectFile.WritePageForEntry(_device, _masterBlock.ObjectFilePointer, target);
                    if (!ReleaseObjectDirPageIfEmpty(old, u))
                        _objectFile.WritePageForEntry(_device, _masterBlock.ObjectFilePointer, old);
                }

                if (_masterBlock?.UserFilePointer != null && owner != null)
                    _userFile.WritePageForEntry(_device, _masterBlock.UserFilePointer, u);

                moved.Add(obj);
            }

            if (moved.Count > 0)
            {
                if (_masterBlock?.BitFilePointer != null)
                    _bitFile.WriteToDisk(_device, _masterBlock.BitFilePointer);
                PersistMasterBlock();
            }

            return moved;
        }

        /// <summary>
        /// Gives back the object-file page holding <paramref name="objectIndex"/> when no entry is left on it.
        /// </summary>
        /// <param name="objectIndex">
        /// A position on the page.
        /// </param>
        /// <param name="ownerUser">
        /// The user the page was charged to.
        /// </param>
        /// <returns>
        /// True when the page was freed (the caller then has no page to write).
        /// </returns>
        /// <remarks>
        /// SINTRAN frees it in the bit file, stops charging it and clears its index slot; index and sub-index
        /// pages stay (WOBJE 056215B-056250B; nd-lang lane 2 OBG7 -> OBG9, row 29 of
        /// docs/measurements/s3fs-vs-ndfs-c-2026-12-19.md).
        /// </remarks>
        private bool ReleaseObjectDirPageIfEmpty(int objectIndex, int ownerUser)
        {
            if (_device == null || _masterBlock?.ObjectFilePointer == null)
                return false;

            const int entriesPerPage = NdfsObjectBlocks.EntriesPerPage;
            const int groupCapacity = 512;
            int pageIdx = objectIndex / entriesPerPage;
            int first = pageIdx * entriesPerPage;
            for (int k = 0; k < entriesPerPage; k++)
            {
                if (_objectFile.GetObject(first + k) != null)
                    return false;
            }

            BlockPointer top = _masterBlock.ObjectFilePointer;
            uint indexBlock;
            int slot;
            if (top.Type == BlockPointer.PointerType.Indexed)
            {
                if (pageIdx >= groupCapacity)
                    return false;
                indexBlock = top.BlockID;
                slot = pageIdx;
            }
            else if (top.Type == BlockPointer.PointerType.SubIndexed)
            {
                byte[] subPage = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
                _device.ReadBlock(BlockAddress.FromLBA(top.BlockID), subPage);
                BlockPointer groupPointer = BlockPointer.FromBytes(subPage, (pageIdx / groupCapacity) * 4);
                if (groupPointer.BlockID == 0)
                    return false;
                indexBlock = groupPointer.BlockID;
                slot = pageIdx % groupCapacity;
            }
            else
            {
                return false;
            }

            byte[] indexPage = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
            _device.ReadBlock(BlockAddress.FromLBA(indexBlock), indexPage);
            BlockPointer pagePointer = BlockPointer.FromBytes(indexPage, slot * 4);
            if (pagePointer.BlockID == 0)
                return false;

            _bitFile.FreeBlocks(pagePointer.BlockID, 1);
            WriteBlockPointer(indexPage, slot * 4, 0);
            _device.WriteBlock(BlockAddress.FromLBA(indexBlock), indexPage);

            UserEntry? owner = _userFile.GetUser(ownerUser);
            if (owner != null && owner.PagesUsed > 0)
                owner.PagesUsed--;
            return true;
        }

        /// <summary>
        /// Picks a free object slot for a user, growing into a new object block when the allocated
        /// ones are full.
        /// </summary>
        /// <param name="user">
        /// The owning user. Its <see cref="UserEntry.AllocatedObjectBlocks"/> is raised when the
        /// slot falls in a block beyond the current count.
        /// </param>
        /// <returns>
        /// The physical object-file slot to place the new entry in.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown only when the user is genuinely at their ceiling - every one of their
        /// <see cref="UserEntry.MaxObjectBlocks"/> blocks is full.
        /// </exception>
        /// <remarks>
        /// A user area holds 256 files per object block, one by default and up to 16 (4096 files)
        /// once <c>@GIVE-OBJECT-BLOCKS</c> has been run on the machine. Blocks are allocated on
        /// demand, which is what makes creating file 257 work at all - previously that threw
        /// "object table is full" because only the first block was ever searched.
        /// </remarks>
        private int AllocateUserObjectSlot(UserEntry user)
        {
            bool oldPlacement = _blockPlacement == NdfsObjectBlockPlacement.KRecord;
            int slot = _objectFile.FindFreeUserSlot(
                user.UserIndex,
                user.MaxObjectBlocks,
                user.AllocatedObjectBlocks,
                oldPlacement);

            if (slot < 0)
            {
                // Two very different situations reach here, and a caller copying a folder in
                // needs to tell them apart: below 16 blocks the operator can grant more, at 16
                // nothing can help. ObjectBlockLimitException carries that as a flag so a UI
                // does not have to match on message text. It still derives from
                // InvalidOperationException, which is what this used to throw.
                throw new ObjectBlockLimitException(
                    user.UserName,
                    user.MaxObjectBlocks,
                    user.AllocatedObjectBlocks,
                    user.MaxObjectBlocks >= NdfsObjectBlocks.MaxObjectBlocks);
            }

            // Record growth into a new block. Byte 47's low nibble is how a later directory walk
            // knows how many blocks to search, so this must be persisted with the user entry.
            const int entriesPerPage = NdfsObjectBlocks.EntriesPerPage;
            const int pagesPerIndexBlock = NdfsObjectBlocks.PagesPerIndexBlock;
            const int usersPerIndexBlock = NdfsObjectBlocks.UsersPerIndexBlock;   // 64

            int block = oldPlacement
                ? (slot / entriesPerPage) / pagesPerIndexBlock
                : ObjectEntry.ComputeFileNumber(slot, user.UserIndex) / NdfsObjectBlocks.FilesPerObjectBlock;
            if (block + 1 > user.AllocatedObjectBlocks)
            {
                // Under the OLD placement, growing into block N puts this user's entries in index-block
                // group N, at the same 8-page offset as user (N*64 + U)'s FIRST block, so refuse rather
                // than write over another user's directory. Under SINTRAN's placement (block N at
                // N*2048 + U*8) no other user's block is there, so nothing can collide.
                int collidingUser = (block * usersPerIndexBlock) + user.UserIndex;
                if (oldPlacement && _userFile.GetUser(collidingUser) != null)
                {
                    throw new ObjectBlockCollisionException(user.UserName, block, collidingUser);
                }

                user.AllocatedObjectBlocks = block + 1;
            }

            return slot;
        }

        /// <summary>
        /// Grants a user additional object blocks, raising the number of files they may hold.
        /// </summary>
        /// <param name="userNameOrIndex">
        /// User name (case-insensitive) or user index.
        /// </param>
        /// <param name="count">
        /// Object blocks to ADD. Must be 1 or more.
        /// </param>
        /// <returns>
        /// The user's new maximum object block count, 2..16.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown when no user matches <paramref name="userNameOrIndex"/>.
        /// </exception>
        /// <exception cref="ArgumentOutOfRangeException">
        /// Thrown when <paramref name="count"/> is below 1, or when the grant would push the
        /// maximum past the SINTRAN limit of 16 blocks. The message reports how many blocks are
        /// still grantable so the caller can retry with a figure that fits.
        /// </exception>
        /// <remarks>
        /// <para>The <c>@GIVE-OBJECT-BLOCKS</c> equivalent</para>
        /// This mirrors the SINTRAN operator command
        /// <c>@GIVE-OBJECT-BLOCKS (directory:)user,count</c>, which likewise
        /// ADDS to the maximum rather than setting it. Each block is 256 files, so granting 3
        /// blocks to a default user takes the ceiling from 256 to 1024 — exactly what
        /// <c>@USER-STATISTICS</c> then reports as MAXIMUM NUMBER OF FILES. VERIFIED on a live
        /// SINTRAN III K pack: user BIGMAN went from 256 to 1024 after
        /// <c>@GIVE-OBJECT-BLOCKS BIGMAN,3</c>, and user-entry byte 47 read back <c>0x31</c>.
        /// <para><b>What this deliberately does not do</b></para>
        ///  - It does not allocate the blocks. Only the maximum moves; SINTRAN allocates a block
        ///    the first time a file needs it, and so does this library. A user granted 4 blocks
        ///    who holds 300 files still has <c>AllocatedObjectBlocks</c> of 2.
        ///  - It does not reserve disk pages. Object blocks limit the number of FILES, not their
        ///    size; page quota is separate (<c>@GIVE-USER-SPACE</c>).
        ///  - It does not convert an Indexed object file to SubIndexed. A second object block
        ///    lives at page 512 and up, which an Indexed object file cannot address at all, so
        ///    growth into it fails later — when a file actually needs the block. See
        ///    <c>docs/NDFS-Object-Blocks.md</c> section 4.
        /// </remarks>
        public int GiveObjectBlocks(string userNameOrIndex, int count = 1)
        {
            // A grant on a read-only mount would change only the in-memory view and
            // silently vanish, so refuse it outright - the other ports do the same.
            if (_device == null || _device.IsReadOnly)
                throw new InvalidOperationException("Filesystem is read-only");

            if (count < 1)
                throw new ArgumentOutOfRangeException(nameof(count), count, "count must be 1 or more");

            UserEntry user = RequireUser(userNameOrIndex);
            int newMax = user.MaxObjectBlocks + count;
            if (newMax > NdfsObjectBlocks.MaxObjectBlocks)
            {
                int grantable = NdfsObjectBlocks.MaxObjectBlocks - user.MaxObjectBlocks;
                throw new ArgumentOutOfRangeException(
                    nameof(count),
                    count,
                    $"Cannot give user {user.UserName} {count} more object block(s): they have "
                    + $"{user.MaxObjectBlocks} and SINTRAN allows at most "
                    + $"{NdfsObjectBlocks.MaxObjectBlocks} "
                    + $"({NdfsObjectBlocks.MaxObjectBlocks * NdfsObjectBlocks.FilesPerObjectBlock} "
                    + $"files). At most {grantable} more can be granted.");
            }

            user.MaxObjectBlocks = newMax;
            PersistUserEntry(user.UserIndex);
            return newMax;
        }

        /// <summary>
        /// Lowers a user's object-block maximum.
        /// </summary>
        /// <param name="userNameOrIndex">
        /// User name (case-insensitive) or user index.
        /// </param>
        /// <param name="count">
        /// Object blocks to remove. Must be 1 or more.
        /// </param>
        /// <returns>
        /// The user's new maximum object block count.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown when no user matches <paramref name="userNameOrIndex"/>.
        /// </exception>
        /// <exception cref="ArgumentOutOfRangeException">
        /// Thrown when <paramref name="count"/> is below 1, or when the reduction would drop the
        /// maximum below the number of blocks actually allocated.
        /// </exception>
        /// <remarks>
        /// This has no SINTRAN equivalent. No command to remove object blocks is documented
        /// in the manuals, nor was one found while carving the kernel — which is consistent with
        /// the structure, since file numbers are stable identifiers derived from the block a file
        /// sits in, so dropping a block would orphan every file in it. This exists only so a tool
        /// can undo its own grant on an image it is building, and it refuses anything that would
        /// strand a file: the maximum can never fall below the allocated count, nor below 1.
        /// </remarks>
        public int TakeObjectBlocks(string userNameOrIndex, int count = 1)
        {
            // A grant on a read-only mount would change only the in-memory view and
            // silently vanish, so refuse it outright - the other ports do the same.
            if (_device == null || _device.IsReadOnly)
                throw new InvalidOperationException("Filesystem is read-only");

            if (count < 1)
                throw new ArgumentOutOfRangeException(nameof(count), count, "count must be 1 or more");

            UserEntry user = RequireUser(userNameOrIndex);
            int newMax = user.MaxObjectBlocks - count;
            if (newMax < user.AllocatedObjectBlocks)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(count),
                    count,
                    $"Cannot take {count} object block(s) from user {user.UserName}: "
                    + $"{user.AllocatedObjectBlocks} of {user.MaxObjectBlocks} are allocated and "
                    + "hold files. Lowering the maximum below the allocated count would orphan them.");
            }

            if (newMax < 1)
                throw new ArgumentOutOfRangeException(nameof(count), count, "A user must keep at least one object block");

            user.MaxObjectBlocks = newMax;
            PersistUserEntry(user.UserIndex);
            return newMax;
        }

        /// <summary>
        /// Reports a user's object-block position: what they hold and what they may hold.
        /// </summary>
        /// <param name="userNameOrIndex">
        /// User name (case-insensitive) or user index.
        /// </param>
        /// <returns>
        /// The user's block counts, file counts and whether more blocks can be granted.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown when no user matches <paramref name="userNameOrIndex"/>.
        /// </exception>
        /// <remarks>
        /// This is the query a user interface needs in order to answer "why can I not add another
        /// file". Blocks are allocated on demand, so
        /// <see cref="ObjectBlockInfo.AllocatedObjectBlocks"/> climbs by itself as files are
        /// created; only <see cref="ObjectBlockInfo.MaxObjectBlocks"/> needs an operator.
        /// </remarks>
        public ObjectBlockInfo GetObjectBlockInfo(string userNameOrIndex)
        {
            UserEntry user = RequireUser(userNameOrIndex);

            // Count what the user actually holds. Deliberately a live count rather than a stored
            // figure: SINTRAN never compacts, so deletions leave holes and any cached total drifts.
            List<ObjectEntry> owned = _objectFile.GetUserObjects(user.UserIndex);
            int filesInUse = owned.Count;

            return new ObjectBlockInfo(
                user.UserName,
                user.UserIndex,
                user.AllocatedObjectBlocks,
                user.MaxObjectBlocks,
                filesInUse);
        }

        /// <summary>
        /// Writes the user-file page holding <paramref name="userIndex"/> back to the device.
        /// </summary>
        /// <param name="userIndex">
        /// The user whose entry changed.
        /// </param>
        /// <remarks>
        /// Does nothing when the file system has no backing device or no user-file pointer, which
        /// is the same behaviour as the other in-place user updates in this class: the change
        /// still stands in memory and is picked up by a later full serialisation.
        /// </remarks>
        private void PersistUserEntry(int userIndex)
        {
            if (_device == null || _masterBlock == null || _masterBlock.UserFilePointer == null)
                return;

            _userFile.WritePageForEntry(_device, _masterBlock.UserFilePointer, userIndex);
        }

        /// <summary>
        /// Looks a user up by name or index, throwing when absent.
        /// </summary>
        /// <param name="userNameOrIndex">
        /// User name (case-insensitive), or a decimal user index.
        /// </param>
        /// <returns>
        /// The matching user entry.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown when no user matches.
        /// </exception>
        private UserEntry RequireUser(string userNameOrIndex)
        {
            UserEntry? user = null;

            // A pure-digit reference is a user index. Names are never all digits on SINTRAN,
            // so this is unambiguous.
            int index;
            if (int.TryParse(userNameOrIndex, out index) && index >= 0 && index <= 255)
                user = _userFile.GetUser(index);
            else if (!string.IsNullOrEmpty(userNameOrIndex))
                user = _userFile.FindUser(userNameOrIndex);

            if (user == null)
                throw new ArgumentException($"User not found: {userNameOrIndex}", nameof(userNameOrIndex));

            return user;
        }

        /// <summary>
        /// Ensure the object-file directory data page that holds
        /// <paramref name="objectIndex"/> exists, allocating and linking it on
        /// demand (SINTRAN grows a user's region as needed). Page index in the
        /// object-file index block is objectIndex/32; for user U that maps to
        /// index-pointer slots U*8..U*8+7.
        /// </summary>
        /// <remarks>
        /// A plain Indexed object file caps out at 512 directory pages (16,384 files across all
        /// users combined — 64 users' worth at 8 reserved pages each). Beyond that, the object
        /// file must grow into a SubIndexed structure (sub-index block -> up to 512 group index
        /// blocks -> up to 512 directory pages each), exactly like a single file's own data does
        /// past 512 pages (see AllocateFileBlocksSparse). The one-time conversion reuses the
        /// existing single Indexed block as group 0 — no directory data is copied or moved, only
        /// a new level of indirection is added above it.
        /// </remarks>
        private void EnsureObjectDirPage(int objectIndex, int ownerUser = -1)
        {
            if (_device == null || _masterBlock?.ObjectFilePointer == null)
                return;

            int pageIdx = objectIndex / 32;
            const int GroupCapacity = 512;
            if (pageIdx >= GroupCapacity * GroupCapacity)
                throw new InvalidOperationException("Object index exceeds maximum sub-indexed object-file capacity");

            var idxPtr = _masterBlock.ObjectFilePointer;

            if (idxPtr.Type == BlockPointer.PointerType.Indexed && pageIdx < GroupCapacity)
            {
                // Fits in the existing single-level index — original behavior, unchanged.
                EnsureObjectDirPageInGroup(idxPtr.BlockID, pageIdx, pageIdx, ownerUser);
                return;
            }

            if (idxPtr.Type == BlockPointer.PointerType.Indexed)
            {
                // One-time conversion: wrap the existing Indexed block as group 0 of a new
                // SubIndexed structure. No data migration — the old block's directory-page
                // pointers for pageIdx 0-511 stay exactly where they are.
                uint oldIndexBlockId = idxPtr.BlockID;

                // WOBJE/WINDX step 4 (052564B-052637B): the new sub-index page is one of WINDX's T
                // pages, and WOBJE takes T off the stored unreserved count (056101B-056120B). Checked
                // here, before anything is allocated, for both pages this path can take: the sub-index
                // page and, below, the new inner index page (OBG7 on SINTRAN: down by 2).
                // Library choice (TakeBackUnusedFor): take unused reserved pages back first, so the stop
                // by name fires only when no user has an unused page left.
                TakeBackUnusedFor(2, null);
                CheckUnreservedTake(2, "WOBJE (object file Indexed -> SubIndexed, a new sub-index and inner index page)");

                var subIndexBlock = _bitFile.FindFreeHint();
                if (subIndexBlock == null)
                    throw new InvalidOperationException("No free block for object-file sub-index conversion");
                _bitFile.AllocateBlocks(subIndexBlock.Value, 1);

                var subIndexBuffer = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
                var group0Pointer = new BlockPointer(oldIndexBlockId, BlockPointer.PointerType.Indexed);
                WriteBlockPointer(subIndexBuffer, 0, group0Pointer.Native);
                _device.WriteBlock(BlockAddress.FromLBA(subIndexBlock.Value), subIndexBuffer);

                var newObjectFilePointer = new BlockPointer(subIndexBlock.Value, BlockPointer.PointerType.SubIndexed);
                _masterBlock.ObjectFilePointer = newObjectFilePointer;
                TakeUnreservedForIndexPages(1, "WOBJE (object file Indexed -> SubIndexed, a new sub-index page)");

                idxPtr = newObjectFilePointer;
            }

            // SubIndexed case (either already was, or was just converted above).
            int groupIdx = pageIdx / GroupCapacity;
            int innerIdx = pageIdx % GroupCapacity;

            var subIndexPage = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
            _device.ReadBlock(BlockAddress.FromLBA(idxPtr.BlockID), subIndexPage);
            var groupPointer = BlockPointer.FromBytes(subIndexPage, groupIdx * 4);

            if (groupPointer.BlockID == 0)
            {
                // WINDX step 5 (052663B-053027B): a new inner index page linked into the sub-index page
                // is one of WINDX's T pages; WOBJE takes it off the stored unreserved count. Checked
                // before the page is allocated.
                TakeBackUnusedFor(1, null);
                CheckUnreservedTake(1, "WOBJE (a new inner index page of the object file)");

                // Allocate a new group index block and link it into the sub-index block.
                var newGroupBlock = _bitFile.FindFreeHint();
                if (newGroupBlock == null)
                    throw new InvalidOperationException("No free block for object-file group index page");
                _bitFile.AllocateBlocks(newGroupBlock.Value, 1);
                _device.WriteBlock(BlockAddress.FromLBA(newGroupBlock.Value), new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE]);

                groupPointer = new BlockPointer(newGroupBlock.Value, BlockPointer.PointerType.Indexed);
                WriteBlockPointer(subIndexPage, groupIdx * 4, groupPointer.Native);
                _device.WriteBlock(BlockAddress.FromLBA(idxPtr.BlockID), subIndexPage);
                TakeUnreservedForIndexPages(1, "WOBJE (a new inner index page of the object file)");
            }

            EnsureObjectDirPageInGroup(groupPointer.BlockID, innerIdx, pageIdx, ownerUser);
        }

        /// <summary>
        /// Ensures the directory data page at <paramref name="pageIdx"/> within a single Indexed
        /// block (either the object file's top-level block, or one SubIndexed group's own index
        /// block) exists, allocating and linking it on demand.
        /// </summary>
        /// <param name="indexBlockId">
        /// Block number of the Indexed block that holds the page pointer.
        /// </param>
        /// <param name="pageIdx">
        /// The page's slot inside that Indexed block.
        /// </param>
        /// <param name="globalPageIdx">
        /// The page's number in the whole object file (the group's own offset included). It tells which
        /// user the page belongs to when <paramref name="ownerUser"/> is not given: 8 slots per user and 64 users
        /// per index block, which is right only for a user's first block.
        /// </param>
        /// <param name="ownerUser">
        /// The user whose entry the page will hold, or -1 to work it out from the position.
        /// </param>
        private void EnsureObjectDirPageInGroup(uint indexBlockId, int pageIdx, int globalPageIdx, int ownerUser = -1)
        {
            const int PAGE_SIZE = NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE;

            var indexBuffer = new byte[PAGE_SIZE];
            _device!.ReadBlock(BlockAddress.FromLBA(indexBlockId), indexBuffer);
            var existing = BlockPointer.FromBytes(indexBuffer, pageIdx * 4);
            if (existing.BlockID != 0)
                return; // already allocated and linked

            // Object pages follow SINTRAN's RSBPG rule (first free page going down from the home word of
            // the bit file address).
            var blk = _bitFile.FindFreeHint();
            if (blk == null)
                throw new InvalidOperationException("No free block for object directory page");
            _bitFile.AllocateBlocks(blk.Value, 1);

            // The new object data page is NOT taken off the stored unreserved count: WOBJE takes only
            // WINDX's index pages (T) off it (056101B-056120B).
            // SINTRAN charges a new object page to the user whose entry it will hold (WOBJE 056033B, CUSED +1;
            // nd-lang row 27). Working it out from the position names the wrong user past block 0, so the
            // caller gives it. The caller writes the user's page after the file is created.
            int chargeTo = ownerUser >= 0 ? ownerUser : (globalPageIdx / 512) * 64 + (globalPageIdx % 512) / 8;
            var owner = _userFile.GetUser(chargeTo);
            if (owner != null)
                owner.PagesUsed++;
            _device.WriteBlock(BlockAddress.FromLBA(blk.Value), new byte[PAGE_SIZE]);

            var newPtr = new BlockPointer(blk.Value, BlockPointer.PointerType.Contiguous);
            WriteBlockPointer(indexBuffer, pageIdx * 4, newPtr.Native);
            _device.WriteBlock(BlockAddress.FromLBA(indexBlockId), indexBuffer);
        }

        /// <summary>
        /// Resolves the user a write is charged to.
        /// </summary>
        /// <param name="userName">
        /// The user named in the path, or an empty string when the path carried no user prefix.
        /// </param>
        /// <returns>
        /// The matching user entry, or the first user on the pack when no user was named.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when <paramref name="userName"/> names a user that does not exist, or when the
        /// pack has no users at all.
        /// </exception>
        private UserEntry ResolveUserForWrite(string userName)
        {
            // NO LINQ - explicit scan.
            IReadOnlyList<UserEntry> users = _userFile.GetUsers();

            if (!string.IsNullOrEmpty(userName))
            {
                for (int i = 0; i < users.Count; i++)
                {
                    if (string.Equals(users[i].UserName, userName, StringComparison.OrdinalIgnoreCase))
                    {
                        return users[i];
                    }
                }

                throw new InvalidOperationException($"User '{userName}' not found");
            }

            if (users.Count > 0)
            {
                return users[0];
            }

            throw new InvalidOperationException("No users available");
        }

        /// <summary>
        /// Creates an empty contiguous file occupying a fixed run of <paramref name="pages"/> pages.
        /// </summary>
        /// <param name="path">
        /// The NDFS path, optionally carrying a <c>(USER)</c> prefix.
        /// </param>
        /// <param name="pages">
        /// The number of pages to reserve. Must be at least one.
        /// </param>
        /// <remarks>
        /// <para>
        /// This is what SINTRAN's <c>@CREATE-FILE name pages</c> builds, and what the COSMOS
        /// file-access server's <c>Create-file</c> operation asks for when it carries a page count.
        /// The file is created empty - <c>BytesInFile</c> is zero - but all of its pages are
        /// allocated up front and are guaranteed to be consecutive on the pack.
        /// </para>
        /// <para>
        /// The reservation is fixed for the life of the file. A later write of more than
        /// <paramref name="pages"/> pages fails rather than converting the file to an indexed one,
        /// because the pages following the run belong to other files and cannot be claimed.
        /// </para>
        /// </remarks>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="path"/> carries no file name.
        /// </exception>
        /// <exception cref="ArgumentOutOfRangeException">
        /// Thrown when <paramref name="pages"/> is zero.
        /// </exception>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the device is read-only, the file already exists, the user's object table is
        /// full, or no free run of <paramref name="pages"/> consecutive pages exists on the pack.
        /// </exception>
        public void CreateContiguousFile(string path, uint pages)
        {
            EnsureInitialized();

            if (_device == null || _masterBlock == null)
                throw new InvalidOperationException("Device not initialized");

            if (_device.IsReadOnly)
                throw new InvalidOperationException("Cannot write to read-only device");

            if (pages == 0)
                throw new ArgumentOutOfRangeException(nameof(pages), "A contiguous file needs at least one page");

            (string userName, string fileName) = ParseNdfsPath(path);

            if (string.IsNullOrEmpty(fileName))
                throw new ArgumentException("Invalid path: filename required", nameof(path));

            UserEntry user = ResolveUserForWrite(userName);
            (string objectName, string fileType) = ParseFileName(fileName);

            if (_objectFile.FindObject(objectName, user.UserName) != null)
                throw new InvalidOperationException($"File already exists: {path}");

            // Every page of a contiguous file is real disk, so the whole run is charged to the
            // user's quota at once - there are no holes to discount, unlike an indexed file.
            uint pagesAvailableToUser = user.PagesReserved - user.PagesUsed;
            if (pagesAvailableToUser < pages)
            {
                uint expansionNeeded = pages - pagesAvailableToUser;
                // Pages SINTRAN would report free: 0 bits below the directory's capacity, not the whole image
                // (NDInsight tools/sintran-segment-carver/.../141531-DIRST/README.md).
                if (_bitFile.GetUnusedPages() < expansionNeeded)
                    throw new InvalidOperationException(
                        $"Insufficient disk space. Need {expansionNeeded} more pages for the quota.");

                // Raising a user's reserved pages is GIVE-USER-SPACE: off the stored unreserved count.
                GiveUserSpaceForWrite(user, expansionNeeded);
            }

            // The defining property: one run, no index block. FindFreeBlockRange is the only
            // allocator that can promise consecutive blocks - the sparse allocator picks each
            // page independently and would scatter them.
            //
            // A file of ONE page is the exception: SINTRAN gives it the page its data page allocator
            // (RSPAG) would give, not the top of the disk (measured, docs/NDFS-ALLOCATION-RULES.md
            // section 3).
            uint? startBlock = pages == 1 ? _bitFile.FindFreeDataBlock() : _bitFile.FindFreeBlockRange(pages);
            if (startBlock == null)
                throw new InvalidOperationException(
                    $"No contiguous run of {pages} free pages is available on this pack");

            _bitFile.AllocateBlocks(startBlock.Value, pages);

            // Zero the run. A freshly created file must not expose whatever a deleted file left
            // behind on those pages.
            byte[] emptyPage = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
            for (uint i = 0; i < pages; i++)
            {
                _device.WriteBlock(BlockAddress.FromLBA(startBlock.Value + i), emptyPage);
            }

            int objIndex;
            try
            {
                objIndex = AllocateUserObjectSlot(user);
            }
            catch (InvalidOperationException)
            {
                // Give the run back rather than leaking it - the entry is never created.
                _bitFile.FreeBlocks(startBlock.Value, pages);
                throw;
            }

            EnsureObjectDirPage(objIndex, user.UserIndex);

            uint createdNow = NdDateTime.Now();
            ObjectEntry newEntry = new ObjectEntry
            {
                Header = ObjectEntry.HeaderEntryUsed,
                ObjectName = objectName.ToUpper(),
                Type = fileType.ToUpper(),
                UserName = user.UserName,
                UserIndex = user.UserIndex,
                ObjectIndex = objIndex,
                // The user-visible number is not the physical position once a user owns more than
                // one object block, so compute it here too - otherwise a freshly created entry
                // reads 0 until the pack is reloaded.
                FileNumber = ObjectEntry.ComputeFileNumber(objIndex, user.UserIndex),
                ObjectEntryNextVersion = (uint)objIndex,
                ObjectEntryPrevVersion = (uint)objIndex,
                // The owner's default file access, as SINTRAN gives a new file (measured
                // 2026-11-04 on nd100x: with SYSTEM's default set to N,RW,RWACD,
                // @CREATE-FILE stored 0x007F for an indexed and a contiguous file alike).
                // This used to be a fixed 0x03FF, which ignored the user entry. Same
                // fallback as the norskdata-ndfs ports when the user entry holds 0.
                AccessBits = NewFileAccess(user),

                // Contiguous, not indexed - this is the flag SINTRAN prints as "CONTINUOUS FILE".
                FileTypeFlags = FileTypes.ContiguousFile,

                // Created empty: the pages exist, but no byte of them is file content yet. This is
                // what the live machine reports for a freshly created contiguous file.
                BytesInFile = 0,

                // Unlike an indexed file, allocated and logical extent are the same here, and both
                // equal the reservation - there are no holes in a contiguous run.
                PagesInFile = pages,

                // Points straight at the first data page. There is no index block to walk: page N
                // of the file is simply block (FilePointer.BlockID + N).
                FilePointer = new BlockPointer(startBlock.Value, BlockPointer.PointerType.Contiguous),
                FileType = 0, // DATA file
                // Only the creation date: @CREATE-FILE leaves the last-write date 0 (measured
                // 2026-11-07, E0:SYMB had offset 40 set and offset 48 zero). NdDateTime.Now moves
                // today's date back 30 years so it fits (the rule is in HostToSintran).
                DateCreated = createdNow
            };

            // Number and mark from the position, and the block into word 16B, as SINTRAN's create does.
            newEntry.AssignFileNumber();
            newEntry.SetBlockBits();
            _objectFile.AddObject(newEntry);

            user.PagesUsed += pages;

            if (_masterBlock.UserFilePointer != null)
                _userFile.WritePageForEntry(_device, _masterBlock.UserFilePointer, user.UserIndex);

            if (_masterBlock.ObjectFilePointer != null)
                _objectFile.WritePageForEntry(_device, _masterBlock.ObjectFilePointer, newEntry.ObjectIndex);

            if (_masterBlock.BitFilePointer != null)
                _bitFile.WriteToDisk(_device, _masterBlock.BitFilePointer);

            PersistMasterBlock();
        }

        /// <summary>
        /// Writes into an existing contiguous file, in place and within its original reservation.
        /// </summary>
        /// <param name="existingEntry">
        /// The object entry of the contiguous file being written.
        /// </param>
        /// <param name="data">
        /// The bytes to write. Must fit inside the reserved run.
        /// </param>
        /// <remarks>
        /// The run is never reallocated, so unlike the indexed path this neither frees nor claims
        /// blocks, and the user's page count does not move: the pages were charged at creation and
        /// stay charged until the file is deleted.
        /// </remarks>
        /// <exception cref="InvalidOperationException">
        /// Thrown when <paramref name="data"/> needs more pages than the file reserved.
        /// </exception>
        private void UpdateExistingContiguousFile(ObjectEntry existingEntry, byte[] data)
        {
            if (_device == null || _masterBlock == null)
                throw new InvalidOperationException("Device not initialized");

            uint reservedPages = existingEntry.PagesInFile;
            uint neededPages = (uint)((data.Length + NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE - 1) /
                                      NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE);

            if (neededPages > reservedPages)
            {
                throw new InvalidOperationException(
                    $"Cannot write {data.Length} bytes ({neededPages} pages) to contiguous file " +
                    $"'{existingEntry.ObjectName}': it reserved {reservedPages} pages and a " +
                    "contiguous file cannot grow.");
            }

            if (existingEntry.FilePointer == null || existingEntry.FilePointer.BlockID == 0)
                throw new InvalidOperationException(
                    $"Contiguous file '{existingEntry.ObjectName}' has no allocated run");

            uint startBlock = existingEntry.FilePointer.BlockID;

            // Write the run straight through. Every page of the reservation is rewritten, not just
            // the pages the data covers, so bytes left over from a previous longer write cannot
            // reappear past the new end of file.
            byte[] page = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
            for (uint i = 0; i < reservedPages; i++)
            {
                Array.Clear(page, 0, page.Length);

                long offset = (long)i * NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE;
                if (offset < data.Length)
                {
                    int count = (int)Math.Min(NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE, data.Length - offset);
                    Array.Copy(data, offset, page, 0, count);
                }

                _device.WriteBlock(BlockAddress.FromLBA(startBlock + i), page);
            }

            existingEntry.BytesInFile = (ulong)data.Length;

            // PagesInFile stays at the reservation. For a contiguous file the pages are allocated
            // whether or not the data reaches them, so counting only the written pages would
            // under-report the disk this file actually holds.
            existingEntry.LastDateOpenedForWrite = NdDateTime.Now();

            if (_masterBlock.ObjectFilePointer != null)
                _objectFile.WritePageForEntry(_device, _masterBlock.ObjectFilePointer, existingEntry.ObjectIndex);
        }

        private void UpdateExistingFile(ObjectEntry existingEntry, byte[] data)
        {
            if (_device == null || _masterBlock == null)
                throw new InvalidOperationException("Device not initialized");

            // A contiguous file keeps the run it was created with. It is never converted to an
            // indexed file behind the caller's back, and it never grows: SINTRAN cannot grow a
            // CONTINUOUS file either, because the pages after the run belong to someone else.
            if (existingEntry.FileTypeFlags.IsContiguous())
            {
                UpdateExistingContiguousFile(existingEntry, data);
                return;
            }

            // Free existing blocks
            UserEntry? user = _userFile.GetUser(existingEntry.UserIndex);
            if (existingEntry.FilePointer != null && existingEntry.FilePointer.BlockID > 0)
            {
                var existingBlocks = GetAllBlockPointersForFile(existingEntry.FilePointer,
                                                                existingEntry.BytesInFile);
                FreeFileBlocks(existingBlocks);

                // Real, separate pre-existing leak fixed here: this path never freed the old
                // top-level index/sub-index block itself, unlike DeleteFile — every overwrite of
                // an existing file permanently leaked its previous index block.
                FreeStructuralBlocks(existingEntry.FilePointer);

                // Another real, separate bug fixed alongside: this path never adjusted the
                // user's PagesUsed at all on overwrite, even though real disk usage can grow or
                // shrink. Quota tracks only real data blocks (excludes structural blocks and
                // sparse holes, same as CreateNewFile/DeleteFile) — see CountRealDataPages.
                if (user != null)
                {
                    // Data pages plus index blocks, counted from the old top pointer (the blocks are
                    // only marked free in the bitmap, their bytes are still readable).
                    uint oldRealPages = CountChargedPages(existingEntry.FilePointer, existingBlocks);
                    if (user.PagesUsed >= oldRealPages)
                        user.PagesUsed -= oldRealPages;
                    else
                        user.PagesUsed = 0;
                }
            }

            // Allocate new blocks
            uint filePages = (uint)((data.Length + NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE - 1) /
                                   NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE);

            BlockPointer.PointerType pointerType;
            if (filePages <= 512)
                pointerType = BlockPointer.PointerType.Indexed;
            else if (filePages <= 262144)
                pointerType = BlockPointer.PointerType.SubIndexed;
            else
                throw new InvalidOperationException($"File too large: {data.Length} bytes");

            // Write file data with sparse support (SubIndexed writes its data pages inline
            // during allocation — see the comment in CreateNewFile for why). An empty file
            // gets no block at all.
            BlockPointer filePointer = AllocateEmptyOrSparse(data, filePages, pointerType);

            // Update entry
            existingEntry.BytesInFile = (ulong)data.Length;

            // Allocated count, not the logical extent - see the note at the create site.
            existingEntry.PagesInFile = CountRealDataPages(data);
            existingEntry.FilePointer = filePointer;
            existingEntry.LastDateOpenedForWrite = NdDateTime.Now();

            if (user != null)
            {
                user.PagesUsed += CountRealDataPages(data) + StructuralPagesFor(filePages);
                if (_masterBlock.UserFilePointer != null)
                    _userFile.WritePageForEntry(_device, _masterBlock.UserFilePointer, user.UserIndex);
            }

            // Write just this entry's page
            if (_masterBlock.ObjectFilePointer != null)
                _objectFile.WritePageForEntry(_device, _masterBlock.ObjectFilePointer, existingEntry.ObjectIndex);

            if (_masterBlock.BitFilePointer != null)
                _bitFile.WriteToDisk(_device, _masterBlock.BitFilePointer);

            // Overwriting a file frees the old blocks and allocates new ones — the bitmap's
            // free-page total can shift either way, so refresh the cached count on disk.
            PersistMasterBlock();
        }

        private List<BlockPointer>? AllocateFileBlocks(uint filePages, BlockPointer.PointerType pointerType)
        {
            if (_device == null)
                return null;

            var blockList = new List<BlockPointer>();

            if (pointerType == BlockPointer.PointerType.Indexed)
            {
                // Allocate index block: SINTRAN's RSBPG rule (home word of the bit file address)
                var indexBlock = _bitFile.FindFreeHint();
                if (indexBlock == null)
                    throw new InvalidOperationException("No free blocks available for index");

                _bitFile.AllocateBlocks(indexBlock.Value, 1);
                blockList.Add(new BlockPointer(indexBlock.Value, BlockPointer.PointerType.Indexed));

                // Allocate data blocks (placeholder - actual allocation done in AllocateFileBlocksSparse)
                for (uint i = 0; i < filePages; i++)
                {
                    var dataBlock = _bitFile.FindFreeDataBlock();
                    if (dataBlock == null)
                        throw new InvalidOperationException($"No free blocks available for data page {i}");

                    _bitFile.AllocateBlocks(dataBlock.Value, 1);
                    blockList.Add(new BlockPointer(dataBlock.Value, BlockPointer.PointerType.Contiguous));
                }

                // Write index block
                WriteIndexBlock(blockList[0].BlockID, blockList.Skip(1).ToList());
            }
            else if (pointerType == BlockPointer.PointerType.SubIndexed)
            {
                throw new NotSupportedException("SubIndexed allocation not yet implemented");
            }

            return blockList;
        }

        /// <summary>
        /// Allocates file blocks with sparse hole support (BlockID=0 for zero-filled pages).
        /// </summary>
        private List<BlockPointer>? AllocateFileBlocksSparse(byte[] data, BlockPointer.PointerType pointerType)
        {
            if (_device == null)
                return null;

            uint filePages = (uint)((data.Length + NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE - 1) /
                                   NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE);

            var blockList = new List<BlockPointer>();

            if (pointerType == BlockPointer.PointerType.Indexed)
            {
                // Allocate index block: SINTRAN's RSBPG rule (home word of the bit file address)
                var indexBlock = _bitFile.FindFreeHint();
                if (indexBlock == null)
                    throw new InvalidOperationException("No free blocks available for index");

                _bitFile.AllocateBlocks(indexBlock.Value, 1);
                blockList.Add(new BlockPointer(indexBlock.Value, BlockPointer.PointerType.Indexed));

                // Allocate data blocks, skipping zero-filled pages
                for (uint i = 0; i < filePages; i++)
                {
                    int pageOffset = (int)(i * NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE);
                    int pageSize = Math.Min(NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE, data.Length - pageOffset);

                    // A hole only where this write asked for one (see IsHolePage)
                    bool isZeroPage = IsHolePage(data, i, pageOffset, pageSize);

                    if (isZeroPage)
                    {
                        // Sparse hole - use BlockID=0
                        blockList.Add(new BlockPointer(0, BlockPointer.PointerType.Contiguous));
                    }
                    else
                    {
                        // Allocate real block: SINTRAN's RSPAG rule (lowest free page of a 256 page block,
                        // then the next block up, down, ...)
                        var dataBlock = _bitFile.FindFreeDataBlock();
                        if (dataBlock == null)
                            throw new InvalidOperationException($"No free blocks available for data page {i}");

                        _bitFile.AllocateBlocks(dataBlock.Value, 1);
                        blockList.Add(new BlockPointer(dataBlock.Value, BlockPointer.PointerType.Contiguous));
                    }
                }

                // Write index block with sparse holes
                WriteIndexBlock(blockList[0].BlockID, blockList.Skip(1).ToList());
            }
            else if (pointerType == BlockPointer.PointerType.SubIndexed)
            {
                // Sub-indexed: file spans more than 512 pages (over ~1MB at 2KB/page). Data is
                // split into groups of up to 512 pages, each with its own Indexed index block —
                // exactly the Indexed case above, repeated per group. A top-level sub-index block
                // (Type=SubIndexed) holds up to 512 pointers to those group index blocks, giving a
                // maximum of 512*512 = 262144 pages. Mirrors the read side's
                // GetBlockPointersSubIndexed layout exactly.
                const uint PagesPerGroup = 512;
                const int PageSize = NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE;

                var groupIndexPointers = new List<BlockPointer>();
                var allBlocksForFreeing = new List<BlockPointer>();

                uint pagesRemaining = filePages;
                uint pageCursor = 0;

                while (pagesRemaining > 0)
                {
                    uint pagesThisGroup = Math.Min(pagesRemaining, PagesPerGroup);

                    var groupIndexBlock = _bitFile.FindFreeHint();
                    if (groupIndexBlock == null)
                        throw new InvalidOperationException("No free blocks available for sub-index group index block");
                    _bitFile.AllocateBlocks(groupIndexBlock.Value, 1);
                    var groupIndexPointer = new BlockPointer(groupIndexBlock.Value, BlockPointer.PointerType.Indexed);

                    var groupDataBlocks = new List<BlockPointer>();
                    for (uint i = 0; i < pagesThisGroup; i++)
                    {
                        uint absolutePage = pageCursor + i;
                        int pageOffset = (int)(absolutePage * PageSize);
                        int pageSize = Math.Max(0, Math.Min(PageSize, data.Length - pageOffset));
                        bool isZeroPage = pageSize == 0 || IsHolePage(data, absolutePage, pageOffset, pageSize);

                        if (isZeroPage)
                        {
                            groupDataBlocks.Add(new BlockPointer(0, BlockPointer.PointerType.Contiguous));
                        }
                        else
                        {
                            var dataBlock = _bitFile.FindFreeDataBlock();
                            if (dataBlock == null)
                                throw new InvalidOperationException($"No free blocks available for data page {absolutePage}");

                            _bitFile.AllocateBlocks(dataBlock.Value, 1);
                            groupDataBlocks.Add(new BlockPointer(dataBlock.Value, BlockPointer.PointerType.Contiguous));

                            // Written inline here rather than via WriteFileDataSparse — see the
                            // comments in CreateNewFile/UpdateExistingFile for why.
                            var pageBuffer = new byte[PageSize];
                            Array.Copy(data, pageOffset, pageBuffer, 0, pageSize);
                            _device.WriteBlock(BlockAddress.FromLBA(dataBlock.Value), pageBuffer);
                        }

                        allBlocksForFreeing.Add(groupDataBlocks[groupDataBlocks.Count - 1]);
                    }

                    WriteIndexBlock(groupIndexBlock.Value, groupDataBlocks);
                    allBlocksForFreeing.Add(groupIndexPointer);
                    groupIndexPointers.Add(groupIndexPointer);

                    pageCursor += pagesThisGroup;
                    pagesRemaining -= pagesThisGroup;
                }

                if (groupIndexPointers.Count > 512)
                    throw new InvalidOperationException(
                        $"File exceeds maximum sub-indexed capacity: {groupIndexPointers.Count} index groups (max 512, i.e. 262144 pages)");

                var subIndexBlock = _bitFile.FindFreeHint();
                if (subIndexBlock == null)
                    throw new InvalidOperationException("No free blocks available for sub-index block");
                _bitFile.AllocateBlocks(subIndexBlock.Value, 1);
                WriteIndexBlock(subIndexBlock.Value, groupIndexPointers);

                blockList.Add(new BlockPointer(subIndexBlock.Value, BlockPointer.PointerType.SubIndexed));
                blockList.AddRange(allBlocksForFreeing);
            }

            return blockList;
        }

        /// <summary>
        /// Tells whether a page of the file being written is stored as a hole (no disk page).
        /// </summary>
        /// <remarks>
        /// Every page is stored unless the write asked for a hole at that page AND the page is all
        /// zeros. A plain write asks for none: FLOMON cannot load a file with holes, and the ND-made
        /// TPE floppy 210523I01-XX-01D stores its zero pages (measured on nd100x). A write with
        /// properties takes the hole list a .xat side file carries, so a sparse file copied out
        /// and back in keeps its holes.
        /// </remarks>
        /// <param name="data">
        /// The file's bytes.
        /// </param>
        /// <param name="pageIndex">
        /// The page's number in the file.
        /// </param>
        /// <param name="offset">
        /// The page's first byte in <paramref name="data"/>.
        /// </param>
        /// <param name="length">
        /// The page's length in <paramref name="data"/>.
        /// </param>
        /// <returns>
        /// <c>true</c> for a hole.
        /// </returns>
        private bool IsHolePage(byte[] data, uint pageIndex, int offset, int length)
        {
            if (_requestedHoles == null || pageIndex >= (uint)_requestedHoles.Length || !_requestedHoles[pageIndex])
            {
                return false;
            }

            return IsPageAllZeros(data, offset, length);
        }

        /// <summary>
        /// Reads the hole list of a property bag: page numbers, as numbers or as the JSON text a
        /// .xat file gives back for a list.
        /// </summary>
        /// <param name="propertyBag">
        /// The properties.
        /// </param>
        /// <param name="filePages">
        /// The file's page count; a page number past it is ignored.
        /// </param>
        /// <returns>
        /// One flag per page, or <c>null</c> when the bag names no holes.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown when the list is not a list of page numbers.
        /// </exception>
        private static bool[]? ReadRequestedHoles(IDictionary<string, object>? propertyBag, uint filePages)
        {
            if (propertyBag == null || !propertyBag.TryGetValue(PropertyBags.NdfsPropertyBagKeys.Holes, out object? raw) || raw == null)
            {
                return null;
            }

            List<long> pages = new List<long>();
            switch (raw)
            {
                case int[] ints:
                    for (int i = 0; i < ints.Length; i++)
                        pages.Add(ints[i]);
                    break;
                case long[] longs:
                    pages.AddRange(longs);
                    break;
                case string text:
                    string inner = text.Trim();
                    if (!inner.StartsWith("[", StringComparison.Ordinal) || !inner.EndsWith("]", StringComparison.Ordinal))
                        throw new ArgumentException(PropertyBags.NdfsPropertyBagKeys.Holes + " must be a list of page numbers, not " + text, nameof(propertyBag));
                    string[] parts = inner.Substring(1, inner.Length - 2).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    for (int i = 0; i < parts.Length; i++)
                    {
                        if (!long.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long page))
                            throw new ArgumentException(PropertyBags.NdfsPropertyBagKeys.Holes + " must be a list of page numbers, not " + text, nameof(propertyBag));
                        pages.Add(page);
                    }
                    break;
                default:
                    throw new ArgumentException(PropertyBags.NdfsPropertyBagKeys.Holes + " must be a list of page numbers, not " + raw, nameof(propertyBag));
            }

            bool[] holes = new bool[filePages];
            for (int i = 0; i < pages.Count; i++)
            {
                if (pages[i] >= 0 && pages[i] < filePages)
                    holes[pages[i]] = true;
            }

            return holes;
        }

        /// <summary>
        /// Checks if a page in the data buffer is all zeros.
        /// </summary>
        private bool IsPageAllZeros(byte[] data, int offset, int length)
        {
            for (int i = 0; i < length; i++)
            {
                if (data[offset + i] != 0)
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Counts how many of a file's logical pages are NOT sparse holes — i.e. how many pages
        /// AllocateFileBlocksSparse will actually allocate a real disk block for. Sparse-file
        /// accounting divergence fix (docs\NDFS-VALIDATION-PLAN.md in the norskdata-ndfs repo):
        /// user quota (PagesUsed) must reflect real disk consumption only, never the logical page
        /// count (which counts holes as if they consumed space) and never the index/sub-index
        /// structural blocks (filesystem overhead, not user data).
        /// </summary>
        private uint CountRealDataPages(byte[] data)
        {
            uint filePages = (uint)((data.Length + NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE - 1) /
                                   NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE);

            uint realPages = 0;
            for (uint i = 0; i < filePages; i++)
            {
                int pageOffset = (int)(i * NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE);
                int pageSize = Math.Min(NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE, data.Length - pageOffset);
                if (!IsHolePage(data, i, pageOffset, pageSize))
                {
                    realPages++;
                }
            }

            return realPages;
        }

        /// <summary>
        /// Counts real (non-sparse) data-block pointers in an already-resolved block list — the
        /// list returned by <see cref="GetAllBlockPointersForFile"/>, which contains only data
        /// pointers (BlockID==0 for a sparse hole), never structural index/sub-index entries.
        /// </summary>
        private static uint CountRealDataPages(List<BlockPointer> dataPointers)
        {
            uint count = 0;
            for (int i = 0; i < dataPointers.Count; i++)
            {
                if (dataPointers[i].BlockID > 0)
                {
                    count++;
                }
            }

            return count;
        }

        private void WriteIndexBlock(uint indexBlockId, List<BlockPointer> dataBlocks)
        {
            if (_device == null)
                return;

            var indexBuffer = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];

            // Write data block pointers to index
            int offset = 0;
            for (int i = 0; i < dataBlocks.Count; i++)
            {
                WriteBlockPointer(indexBuffer, offset, dataBlocks[i].Native);
                offset += 4;
            }

            _device.WriteBlock(BlockAddress.FromLBA(indexBlockId), indexBuffer);
        }

        /// <summary>
        /// Allocates and writes the blocks of an indexed or sub-indexed file, or nothing at all for
        /// an empty one.
        /// </summary>
        /// <remarks>
        /// An empty file owns no page: no index block, no data page, and a file pointer of 0. That
        /// is what SINTRAN writes (measured 2026-11-07 on nd100x, a copy of SMD0.IMG:
        /// <c>@CREATE-FILE E0:SYMB,0</c> and <c>@COPY-FILE "C0:SYMB",E0:SYMB</c> both give 0 pages
        /// and pointer 0, and the free page map does not move; a copy of an empty file that HAS a
        /// page comes out with none). Every reader here treats a 0 pointer as "no data". Until
        /// then an empty file got one index block and one data page.
        /// </remarks>
        /// <param name="data">
        /// The file contents.
        /// </param>
        /// <param name="filePages">
        /// Number of data pages the contents need; 0 for an empty file.
        /// </param>
        /// <param name="pointerType">
        /// Indexed or SubIndexed, chosen by the caller from <paramref name="filePages"/>.
        /// </param>
        /// <returns>
        /// The pointer to store in the object entry: the top index block, or 0 for an empty file.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the blocks cannot be allocated.
        /// </exception>
        private BlockPointer AllocateEmptyOrSparse(byte[] data, uint filePages, BlockPointer.PointerType pointerType)
        {
            if (filePages == 0)
                return new BlockPointer();

            var allocatedBlocks = AllocateFileBlocksSparse(data, pointerType);
            if (allocatedBlocks == null || allocatedBlocks.Count == 0)
                throw new InvalidOperationException("Failed to allocate blocks for file");

            if (pointerType != BlockPointer.PointerType.SubIndexed)
            {
                WriteFileDataSparse(allocatedBlocks, data);
            }

            // First pointer: the index (or sub-index) block.
            return allocatedBlocks[0];
        }

        /// <summary>
        /// Index and sub-index blocks that belong to a file with <paramref name="filePages"/> pages:
        /// one for an Indexed file (up to 512 pages), and for a SubIndexed file the top block plus one
        /// group index block for every 512 pages. SINTRAN charges these blocks to the owner's quota like
        /// data pages (measured in the emulator and checked against a real system pack, see
        /// docs/NDFS-ALLOCATION-RULES.md section 7).
        /// </summary>
        /// <param name="filePages">
        /// Number of data pages of the file. 0 for an empty file, which has no index block.
        /// </param>
        /// <returns>
        /// The number of index and sub-index blocks the file needs.
        /// </returns>
        private static uint StructuralPagesFor(uint filePages)
        {
            // An empty file has no index block (see AllocateEmptyOrSparse).
            if (filePages == 0)
                return 0;
            if (filePages <= 512)
                return 1;
            return 1 + (filePages + 511) / 512;
        }

        /// <summary>
        /// Counts the index and sub-index blocks that exist for a file, read from its top pointer:
        /// none for a Contiguous file, one for an Indexed file, the top block plus every group index
        /// block for a SubIndexed file. Must be called BEFORE the blocks are freed.
        /// </summary>
        /// <param name="filePointer">
        /// The file's top pointer from its object entry, or null.
        /// </param>
        /// <returns>
        /// The number of index and sub-index blocks, 0 for a Contiguous file.
        /// </returns>
        private uint CountIndexBlocks(BlockPointer? filePointer)
        {
            if (_device == null || filePointer == null || filePointer.BlockID == 0)
                return 0;
            if (filePointer.Type == BlockPointer.PointerType.Indexed)
                return 1;
            if (filePointer.Type == BlockPointer.PointerType.SubIndexed)
                return 1 + (uint)GetSubIndexedGroupIndexBlockIds(filePointer).Count;
            return 0;
        }

        /// <summary>
        /// Pages SINTRAN charges to the owner of one file: its real data pages plus its index and
        /// sub-index blocks. <paramref name="dataPointers"/> is the list from
        /// <see cref="GetAllBlockPointersForFile"/>.
        /// </summary>
        /// <param name="filePointer">
        /// The file's top pointer from its object entry, or null.
        /// </param>
        /// <param name="dataPointers">
        /// The file's data pointers, or null for none.
        /// </param>
        /// <returns>
        /// Real data pages plus index blocks.
        /// </returns>
        private uint CountChargedPages(BlockPointer? filePointer, List<BlockPointer>? dataPointers)
        {
            uint data = dataPointers != null ? CountRealDataPages(dataPointers) : 0;
            return data + CountIndexBlocks(filePointer);
        }

        /// <summary>
        /// Object data pages that belong to one user: the valid pointers in the user's 8 slots of the
        /// object index (slot = user*8 .. user*8+7, inside the user's group of 64 users). SINTRAN charges
        /// each of them to the user, so the first file of a user costs one page more than its own pages.
        /// </summary>
        /// <param name="userIndex">
        /// Index of the user.
        /// </param>
        /// <returns>
        /// The number of object data pages that exist for the user.
        /// </returns>
        private uint CountUserObjectPages(int userIndex)
        {
            if (_device == null || _masterBlock?.ObjectFilePointer == null)
                return 0;

            // Every block the user can have: block b is index group 4b + user/64 (pages b*2048 + user*8, nd-lang
            // lane 2 OBGK1/OBG13), and every object page is charged to its user (row 27). Until 2026-12-20 only
            // block 0 was counted.
            const int PAGE_SIZE = NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE;
            var top = _masterBlock.ObjectFilePointer;
            int home = userIndex / 64;
            int first = (userIndex % 64) * 8;
            var indexPage = new byte[PAGE_SIZE];
            var subPage = new byte[PAGE_SIZE];
            uint count = 0;

            for (int b = 0; b < NdfsObjectBlocks.MaxObjectBlocks; b++)
            {
                int group = (b * 4) + home;
                if (top.Type == BlockPointer.PointerType.Indexed)
                {
                    if (group != 0)
                        break;
                    _device.ReadBlock(BlockAddress.FromLBA(top.BlockID), indexPage);
                }
                else if (top.Type == BlockPointer.PointerType.SubIndexed)
                {
                    _device.ReadBlock(BlockAddress.FromLBA(top.BlockID), subPage);
                    var groupPointer = BlockPointer.FromBytes(subPage, group * 4);
                    if (groupPointer.BlockID == 0)
                        continue;
                    _device.ReadBlock(BlockAddress.FromLBA(groupPointer.BlockID), indexPage);
                }
                else
                {
                    return 0;
                }

                for (int k = 0; k < 8; k++)
                {
                    if (BlockPointer.FromBytes(indexPage, (first + k) * 4).BlockID != 0)
                        count++;
                }
            }

            return count;
        }

        private static void WriteBlockPointer(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value >> 24);
            buffer[offset + 1] = (byte)(value >> 16);
            buffer[offset + 2] = (byte)(value >> 8);
            buffer[offset + 3] = (byte)value;
        }

        private void WriteFileData(List<BlockPointer> allocatedBlocks, byte[] data)
        {
            if (_device == null)
                return;

            // Skip index block (first element)
            var dataBlocks = allocatedBlocks.Skip(1).ToList();
            int dataOffset = 0;

            for (int i = 0; i < dataBlocks.Count; i++)
            {
                var pageBuffer = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
                int bytesToWrite = Math.Min(NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE,
                                           data.Length - dataOffset);

                if (bytesToWrite > 0)
                {
                    Array.Copy(data, dataOffset, pageBuffer, 0, bytesToWrite);
                    dataOffset += bytesToWrite;
                }

                _device.WriteBlock(BlockAddress.FromLBA(dataBlocks[i].BlockID), pageBuffer);
            }
        }

        /// <summary>
        /// Writes file data with sparse hole support (skips BlockID=0).
        /// </summary>
        private void WriteFileDataSparse(List<BlockPointer> allocatedBlocks, byte[] data)
        {
            if (_device == null)
                return;

            // Skip index block (first element)
            var dataBlocks = allocatedBlocks.Skip(1).ToList();
            int dataOffset = 0;

            for (int i = 0; i < dataBlocks.Count; i++)
            {
                // Skip sparse holes (BlockID=0)
                if (dataBlocks[i].BlockID == 0)
                {
                    // Skip the page in data
                    dataOffset += NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE;
                    continue;
                }

                var pageBuffer = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
                int bytesToWrite = Math.Min(NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE,
                                           data.Length - dataOffset);

                if (bytesToWrite > 0)
                {
                    Array.Copy(data, dataOffset, pageBuffer, 0, bytesToWrite);
                    dataOffset += bytesToWrite;
                }

                _device.WriteBlock(BlockAddress.FromLBA(dataBlocks[i].BlockID), pageBuffer);
            }
        }

        private void FreeFileBlocks(List<BlockPointer> blocks)
        {
            for (int i = 0; i < blocks.Count; i++)
            {
                if (blocks[i].BlockID > 0)
                    _bitFile.FreeBlocks(blocks[i].BlockID, 1);
            }
        }

        // ==================== Boot Sector Operations ====================

        /// <summary>
        /// Loads boot code from NDFS block 0.
        /// </summary>
        public NdfsBootCode? LoadBootCode()
        {
            EnsureInitialized();

            if (_device == null)
                return null;

            return NdfsBootLoader.LoadBootCode(_device);
        }

        /// <summary>
        /// Detects the boot format without loading full code.
        /// </summary>
        public NdfsBootFormat DetectBootFormat()
        {
            EnsureInitialized();

            if (_device == null)
                return NdfsBootFormat.None;

            return NdfsBootLoader.DetectBootFormat(_device);
        }

        /// <summary>
        /// Checks if the NDFS disk is bootable.
        /// </summary>
        public bool IsBootable()
        {
            EnsureInitialized();

            if (_device == null)
                return false;

            return NdfsBootLoader.IsBootable(_device);
        }

        /// <summary>
        /// Detects the hard-disk controller family (SMD/ECC, Winchester, SCSI) targeted by a
        /// raw-binary bootstrap. Returns <see cref="NdfsBootControllerType.Unknown"/> for
        /// BPUN/FLOMON (floppy) boots or non-bootable disks.
        /// </summary>
        public NdfsBootControllerType DetectBootControllerType()
        {
            EnsureInitialized();

            if (_device == null)
                return NdfsBootControllerType.Unknown;

            return NdfsBootLoader.DetectControllerType(_device);
        }

        // ==================== PropertyBag Support ====================

        /// <summary>
        /// Reads a file and populates PropertyBag with NDFS-specific metadata.
        /// </summary>
        public byte[] ReadFileWithProperties(string path, IDictionary<string, object> propertyBag)
        {
            EnsureInitialized();

            var (userName, fileName) = ParseNdfsPath(path);
            ObjectEntry? obj = FindObjectEntry(userName, fileName);

            if (obj == null)
                throw new FileNotFoundException($"File not found: {path}");

            // Serialize NDFS metadata to property bag
            if (propertyBag != null)
            {
                PropertyBags.NdfsPropertyBagSerializer.SerializeObjectEntry(obj, propertyBag, _userFile.GetUsers());
                AddSparseHoles(obj, propertyBag);
            }

            return ReadObjectData(obj);
        }

        /// <summary>
        /// Records where a file's sparse holes are, as ascending logical page indices.
        /// </summary>
        /// <param name="obj">
        /// The object entry whose file is being described.
        /// </param>
        /// <param name="propertyBag">
        /// Property bag to add <see cref="PropertyBags.NdfsPropertyBagKeys.Holes"/> to.
        /// </param>
        /// <remarks>
        /// <para>
        /// Only the file system can supply this: the holes live in the file's index, not in the
        /// object entry, so the serializer working from an entry alone cannot see them. Without it a
        /// sidecar records THAT a file is sparse - <c>BytesInFile / 2048</c> exceeds
        /// <c>PagesInFile</c> - but not where, and a file copied out to a host and back would return
        /// with a different layout.
        /// </para>
        /// <para>
        /// An empty array means the file was checked and is solid. The key is absent only when the
        /// file has no contents at all, which is not the same claim.
        /// </para>
        /// <para>
        /// "No contents" is decided by the byte count, not by whether a page exists: SINTRAN
        /// stores an empty file with no page (pointer 0, measured 2026-11-07), while an empty file
        /// written by an older tool still carries one index block and one unused page. Both are
        /// the same empty file and get the same answer.
        /// </para>
        /// </remarks>
        private void AddSparseHoles(ObjectEntry obj, IDictionary<string, object> propertyBag)
        {
            if (obj.BytesInFile == 0 || obj.FilePointer == null || obj.FilePointer.BlockID == 0)
                return;

            List<BlockPointer> blocks = GetAllBlockPointersForFile(obj.FilePointer, obj.BytesInFile);

            int holeCount = 0;
            for (int i = 0; i < blocks.Count; i++)
            {
                if (blocks[i].BlockID == 0)
                    holeCount++;
            }

            var holes = new int[holeCount];
            int at = 0;
            for (int i = 0; i < blocks.Count; i++)
            {
                if (blocks[i].BlockID == 0)
                    holes[at++] = i;
            }

            propertyBag[PropertyBags.NdfsPropertyBagKeys.Holes] = holes;
        }

        /// <summary>
        /// Writes a file and applies NDFS-specific metadata from PropertyBag.
        /// </summary>
        public void WriteFileWithProperties(string path, byte[] data, IDictionary<string, object> propertyBag)
        {
            EnsureInitialized();

            if (_device == null || _device.IsReadOnly)
                throw new InvalidOperationException("Cannot write to read-only device");

            if (data == null)
                throw new ArgumentNullException(nameof(data));

            // Perform the real write first — this is the single source of truth for structural
            // fields (page allocation, byte count, file pointer, object slot/owner). A property bag
            // may have come from a different write entirely (e.g. a re-imported ".xat" sidecar from
            // a previous export), so it must never be allowed to override what was actually just
            // allocated on disk — see NdfsPropertyBagSerializer.ApplyPortableMetadata for exactly
            // which fields are safe to restore afterward.
            uint filePages = (uint)((data.Length + NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE - 1) / NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE);
            _requestedHoles = ReadRequestedHoles(propertyBag, filePages);
            try
            {
                WriteFile(path, data);
            }
            finally
            {
                _requestedHoles = null;
            }

            if (propertyBag == null || !PropertyBags.NdfsPropertyBagSerializer.HasNdfsMetadata(propertyBag))
                return;

            var (userName, fileName) = ParseNdfsPath(path);
            ObjectEntry? written = FindObjectEntry(userName, fileName);
            if (written == null)
                return; // WriteFile above just created/updated it; should not happen

            PropertyBags.NdfsPropertyBagSerializer.ApplyPortableMetadata(propertyBag, written);

            if (_masterBlock?.ObjectFilePointer != null)
                _objectFile.WritePageForEntry(_device, _masterBlock.ObjectFilePointer, written.ObjectIndex);
        }

        /// <summary>
        /// Gets PropertyBag for a file without reading its contents.
        /// </summary>
        public IDictionary<string, object>? GetFileProperties(string path)
        {
            EnsureInitialized();

            var (userName, fileName) = ParseNdfsPath(path);
            ObjectEntry? obj = FindObjectEntry(userName, fileName);

            if (obj == null)
                return null;

            var propertyBag = new Dictionary<string, object>();
            PropertyBags.NdfsPropertyBagSerializer.SerializeObjectEntry(obj, propertyBag, _userFile.GetUsers());
            AddSparseHoles(obj, propertyBag);
            return propertyBag;
        }

        /// <summary>
        /// Helper method to find an ObjectEntry by user and file name.
        /// </summary>
        private ObjectEntry? FindObjectEntry(string userName, string fileName)
        {
            // Normalize filename: convert . separator to : for lookup compatibility
            fileName = NormalizeFileNameForLookup(fileName);

            if (string.IsNullOrEmpty(userName))
            {
                // Search all objects by full name (objectname:type)
                for (int i = 0; i < _objectFile.GetObjects().Count; i++)
                {
                    var o = _objectFile.GetObjects()[i];
                    var fullName = string.IsNullOrEmpty(o.Type)
                        ? o.ObjectName
                        : $"{o.ObjectName}{ExtensionSeparator}{o.Type.TrimEnd('\x27', ' ')}";

                    if (string.Equals(fullName, fileName, StringComparison.OrdinalIgnoreCase))
                        return o;
                }
            }
            else
            {
                // Search by user and filename
                for (int i = 0; i < _objectFile.GetObjects().Count; i++)
                {
                    var o = _objectFile.GetObjects()[i];
                    if (!string.Equals(o.UserName, userName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var fullName = string.IsNullOrEmpty(o.Type)
                        ? o.ObjectName
                        : $"{o.ObjectName}{ExtensionSeparator}{o.Type.TrimEnd('\x27', ' ')}";

                    if (string.Equals(fullName, fileName, StringComparison.OrdinalIgnoreCase))
                        return o;
                }
            }

            return null;
        }

        /// <summary>
        /// Extracts file name without extension.
        /// NDFS uses colon as separator (FILENAME:TYPE), also supports period for compatibility.
        /// </summary>
        private string GetFileNameWithoutExtension(string fileName)
        {
            // Check for colon separator first (NDFS native format)
            int colonIndex = fileName.LastIndexOf(':');
            if (colonIndex > 0)
                return fileName.Substring(0, colonIndex);

            // Fallback to period for compatibility
            int dotIndex = fileName.LastIndexOf('.');
            return dotIndex > 0 ? fileName.Substring(0, dotIndex) : fileName;
        }

        /// <summary>
        /// Extracts file extension.
        /// NDFS uses colon as separator (FILENAME:TYPE), also supports period for compatibility.
        /// </summary>
        private string GetFileExtension(string fileName)
        {
            // Check for colon separator first (NDFS native format)
            int colonIndex = fileName.LastIndexOf(':');
            if (colonIndex > 0 && colonIndex < fileName.Length - 1)
                return fileName.Substring(colonIndex + 1);

            // Fallback to period for compatibility
            int dotIndex = fileName.LastIndexOf('.');
            return dotIndex > 0 && dotIndex < fileName.Length - 1
                ? fileName.Substring(dotIndex + 1)
                : string.Empty;
        }

        // ==================== Extended Master Block Information ====================

        /// <summary>
        /// Gets the Extended Master Block information (if available).
        /// Extended Info is only valid for hard disks (not FLOMON floppy disks).
        /// </summary>
        public IDictionary<string, object>? GetExtendedMasterBlockInfo()
        {
            EnsureInitialized();

            if (_masterBlock == null || !_masterBlock.ExtValid)
                return null;

            var info = new Dictionary<string, object>
            {
                ["Checksum"] = _masterBlock.ExtCheckSum,
                ["ChecksumCalculated"] = _masterBlock.ExtCalculatedChecksum,
                ["ChecksumState"] = _masterBlock.ChecksumState.ToString(),
                ["ChecksumValid"] = (_masterBlock.ChecksumState == Structures.ChecksumValidationState.CrcValid),
                ["HasFlomon"] = _masterBlock.HasFlomon,
                ["PagesAvailable"] = _masterBlock.ExtPagesAvailable,
                ["SystemNumber"] = _masterBlock.ExtLastSystemNumber,
                ["FlagWord"] = _masterBlock.ExtFlagWord,
                ["Reserved1"] = _masterBlock.ExtReserved1,
                ["Reserved2"] = _masterBlock.ExtReserved2,
                ["Reserved3"] = _masterBlock.ExtReserved3,
                ["IsHardDisk"] = !_masterBlock.HasFlomon,
                ["IsFloppy"] = _masterBlock.HasFlomon
            };

            return info;
        }

        /// <summary>
        /// Checks if the Extended Master Block information is valid.
        /// Valid Extended Info has: Reserved fields = 0, Checksum != 0.
        /// FLOMON floppy disks have non-zero Reserved fields and should return false.
        /// </summary>
        public bool HasValidExtendedInfo()
        {
            EnsureInitialized();
            return _masterBlock != null && _masterBlock.ExtValid;
        }

        /// <summary>
        /// Marks the file system as not initialized and drops the reference to the block device. The device itself is not disposed.
        /// </summary>
        public void Dispose()
        {
            _initialized = false;
            _device = null;
        }
    }
}
