//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Storage.Core;  // IBlockFileSystem moved to Core to fix circular dependency
using RetroIO.Storage.Ndfs.Boot;
using RetroIO.Storage.Ndfs.Elements;
using RetroIO.Storage.Ndfs.Structures;

namespace RetroIO.Storage.Ndfs.FileSystems
{
    /// <summary>
    /// Extended interface providing NDFS-specific functionality.
    /// This interface exposes Nord-specific features not available in the generic filesystem interface.
    /// </summary>
    public interface INdfsFileSystem : IBlockFileSystem
    {
        // ==================== User Management ====================

        /// <summary>
        /// Gets all users defined in the filesystem.
        /// </summary>
        IReadOnlyList<UserEntry> GetUsers();

        /// <summary>
        /// Gets a specific user by index.
        /// </summary>
        UserEntry? GetUser(int userIndex);

        // ==================== Object blocks (files per user) ====================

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
        /// <remarks>
        /// The library equivalent of the SINTRAN operator command
        /// <c>@GIVE-OBJECT-BLOCKS user,count</c>, which likewise ADDS to the
        /// maximum rather than setting it. One block is 256 files; the ceiling is 16 blocks,
        /// i.e. 4096 files. Blocks are allocated on demand, so this moves only the maximum.
        /// </remarks>
        int GiveObjectBlocks(string userNameOrIndex, int count = 1);

        /// <summary>
        /// Chooses where object blocks made from now on go. Blocks already on the disc stay where they are.
        /// </summary>
        /// <param name="placement">
        /// <see cref="NdfsObjectBlockPlacement.Sintran"/> (the default) or <see cref="NdfsObjectBlockPlacement.KRecord"/>.
        /// </param>
        /// <exception cref="System.ArgumentOutOfRangeException">
        /// Thrown for a value that is neither.
        /// </exception>
        void SetObjectBlockPlacement(NdfsObjectBlockPlacement placement);

        /// <summary>
        /// Moves every entry the old placement put where SINTRAN does not look to where SINTRAN looks.
        /// </summary>
        /// <returns>
        /// The entries moved, at their new positions.
        /// </returns>
        /// <remarks>
        /// An old-way entry is block n at pages n*512 + user*8 (see <see cref="ObjectEntry.SintranCannotSee"/>). It goes
        /// to block n at pages n*2048 + user*8: the same file number when that entry is free, else the lowest free
        /// entry of the block. Only the 64-byte entry moves; pointer, pages and data stay. A file with versions is
        /// not moved. The same as fsck repair R8 of norskdata-ndfs ndfs-c.
        /// </remarks>
        IReadOnlyList<ObjectEntry> MoveFilesSintranCannotSee();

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
        /// <remarks>
        /// This has no SINTRAN equivalent — no command to remove object blocks is documented.
        /// It exists so a tool can undo its own grant, and refuses to drop the maximum below the
        /// number of blocks actually holding files.
        /// </remarks>
        int TakeObjectBlocks(string userNameOrIndex, int count = 1);

        /// <summary>
        /// Reports a user's object-block position: what they hold and what they may hold.
        /// </summary>
        /// <param name="userNameOrIndex">
        /// User name (case-insensitive) or user index.
        /// </param>
        /// <returns>
        /// The user's block counts, file counts, and whether more blocks can be granted.
        /// </returns>
        ObjectBlockInfo GetObjectBlockInfo(string userNameOrIndex);

        // ==================== File access and friends ====================
        //
        // The SINTRAN commands @LIST-FRIENDS, @CREATE-FRIEND, @DELETE-FRIEND,
        // @SET-FRIEND-ACCESS, @SET-FILE-ACCESS and @SET-DEFAULT-FILE-ACCESS
        // (SINTRAN III Reference Manual ND-60.128.5). Each change is written to the
        // device at once. Access fields use SINTRAN's own form, see
        // Security.SintranAccessForm.

        /// <summary>
        /// Lists a user's friends in slot order (<c>@LIST-FRIENDS</c>).
        /// </summary>
        /// <param name="userNameOrIndex">
        /// The owner, by name or decimal index.
        /// </param>
        /// <returns>
        /// The friends; empty when the user has none.
        /// </returns>
        IReadOnlyList<NdfsFriendInfo> ListFriends(string userNameOrIndex);

        /// <summary>
        /// Adds a friend to a user (<c>@CREATE-FRIEND</c>).
        /// </summary>
        /// <param name="userNameOrIndex">
        /// The owner, by name or decimal index.
        /// </param>
        /// <param name="friendNameOrIndex">
        /// The friend, by name or decimal index (0-255).
        /// </param>
        /// <param name="rights">
        /// One SINTRAN access field; SINTRAN gives a new friend RWA.
        /// </param>
        void AddFriend(string userNameOrIndex, string friendNameOrIndex, string rights = "RWA");

        /// <summary>
        /// Removes a friend from a user (<c>@DELETE-FRIEND</c>).
        /// </summary>
        /// <param name="userNameOrIndex">
        /// The owner, by name or decimal index.
        /// </param>
        /// <param name="friendNameOrIndex">
        /// The friend, by name or decimal index.
        /// </param>
        void RemoveFriend(string userNameOrIndex, string friendNameOrIndex);

        /// <summary>
        /// Changes the rights of a friend already on the list (<c>@SET-FRIEND-ACCESS</c>).
        /// </summary>
        /// <param name="userNameOrIndex">
        /// The owner, by name or decimal index.
        /// </param>
        /// <param name="friendNameOrIndex">
        /// The friend, by name or decimal index.
        /// </param>
        /// <param name="rights">
        /// One SINTRAN access field: <c>N</c> or letters RWACD; empty means no change.
        /// </param>
        void SetFriendAccess(string userNameOrIndex, string friendNameOrIndex, string rights);

        /// <summary>
        /// Sets the 15-bit access word of an existing file (<c>@SET-FILE-ACCESS</c>).
        /// </summary>
        /// <param name="path">
        /// <c>USER/NAME:TYPE</c>.
        /// </param>
        /// <param name="accessBits">
        /// The new access word: OWN bits 0-4, FRIEND 5-9, PUBLIC 10-14.
        /// </param>
        void SetFileAccess(string path, ushort accessBits);

        /// <summary>
        /// Gets the 15-bit access word of an existing file.
        /// </summary>
        /// <param name="path">
        /// <c>USER/NAME:TYPE</c>.
        /// </param>
        /// <returns>
        /// The access word.
        /// </returns>
        ushort GetFileAccess(string path);

        /// <summary>
        /// Works out what one user may do with a file, as SINTRAN's GFIAC (S3FS 057771B) does. Same as norskdata-ndfs
        /// ndfs_get_file_access (C), get_file_access (Python) and getFileAccess (TypeScript).
        /// </summary>
        /// <remarks>
        /// <para>
        /// It only answers: no other call checks it, every other call is a full-rights operator call. Rules from
        /// nd-lang docs/measurements/s3fs-vs-ndfs-c-2026-12-19.md row 76 and the lane-2 runs after it:
        /// </para>
        /// <list type="bullet">
        /// <item><description>the owner (the same user in the same directory: the whole CUSER word equals the file's
        /// object index word, 060021B-060027B) gets the owner group only (S3OW1);</description></item>
        /// <item><description>a friend (an in-use slot of the owner's 8 naming the user) gets the file's friend group
        /// AND the slot's own rights (S3AC2); everyone else, SYSTEM included, gets public (S3AC3, S3SY2); nothing
        /// falls back to public;</description></item>
        /// <item><description>a user in another directory is looked up here by his EXACT name (GUSEN 055111B, GUSEI
        /// 053740B, COMPS 041552B; GFIAC 060035B-060047B); found with an index other than 0, the owner's friend
        /// slots are matched against that index, and he is never the owner; not found, or index 0: public;
        /// </description></item>
        /// <item><description>bit 3 of the device's field 13B set cuts every group to read and common (060014B).
        /// What the bit means is not known; it is not the drive's write protection (S3WP2, S3WP3).</description></item>
        /// </list>
        /// </remarks>
        /// <param name="path">
        /// <c>USER/NAME:TYPE</c>.
        /// </param>
        /// <param name="cuser">
        /// The user as SINTRAN's CUSER holds it: the directory index in the high byte, the user index in the low byte.
        /// </param>
        /// <param name="userName">
        /// The user's name as his own directory stores it; used only when he is in another directory.
        /// </param>
        /// <param name="directoryIndex">
        /// This pack's directory index in the running SINTRAN.
        /// </param>
        /// <param name="deviceField13B">
        /// Field 13B of the device-table entry of the device the pack is on.
        /// </param>
        /// <returns>
        /// The rights, 5 bits: read 1, write 2, append 4, common 8, directory/delete 16.
        /// </returns>
        /// <exception cref="System.IO.FileNotFoundException">
        /// Thrown when the file does not exist.
        /// </exception>
        /// <exception cref="Security.NdfsOtherDirectoryException">
        /// Thrown when the user is in another directory and <paramref name="userName"/> is null.
        /// </exception>
        byte GetFileRights(string path, ushort cuser, string? userName, byte directoryIndex, ushort deviceField13B);

        /// <summary>
        /// Sets the access a user's new files get (<c>@SET-DEFAULT-FILE-ACCESS</c>).
        /// </summary>
        /// <param name="userNameOrIndex">
        /// The user, by name or decimal index.
        /// </param>
        /// <param name="accessBits">
        /// The new default access word.
        /// </param>
        void SetDefaultFileAccess(string userNameOrIndex, ushort accessBits);

        /// <summary>
        /// Gets the access a user's new files get.
        /// </summary>
        /// <param name="userNameOrIndex">
        /// The user, by name or decimal index.
        /// </param>
        /// <returns>
        /// The default access word.
        /// </returns>
        ushort GetDefaultFileAccess(string userNameOrIndex);

        /// <summary>
        /// Adds a new user to the filesystem.
        /// </summary>
        bool AddUser(string userName, uint reservedPages);

        /// <summary>
        /// Removes a user from the filesystem.
        /// </summary>
        bool RemoveUser(int userIndex);

        /// <summary>
        /// Updates a user's quota and writes it to the device.
        /// </summary>
        bool UpdateUserQuota(int userIndex, uint newReservedPages);

        /// <summary>
        /// Clears (sets to 0) a user's password.
        /// </summary>
        /// <param name="userIndex">
        /// User index to clear password for
        /// </param>
        /// <returns>
        /// True if password was cleared successfully
        /// </returns>
        bool ClearUserPassword(int userIndex);

        /// <summary>
        /// Clears (sets to 0) a user's password by username.
        /// </summary>
        /// <param name="userName">
        /// Username to clear password for
        /// </param>
        /// <returns>
        /// True if user found and password cleared successfully
        /// </returns>
        bool ClearUserPassword(string userName);

        /// <summary>
        /// Gets the exact manual instructions for clearing a user's password using FILE-SYSTEM-INVESTIGATOR.
        /// </summary>
        /// <param name="userIndex">
        /// User index to get instructions for
        /// </param>
        /// <returns>
        /// Detailed instructions string, or null if user not found
        /// </returns>
        string? GetPasswordClearInstructions(int userIndex);

        /// <summary>
        /// Gets the exact manual instructions for clearing a user's password using FILE-SYSTEM-INVESTIGATOR.
        /// </summary>
        /// <param name="userName">
        /// Username to get instructions for
        /// </param>
        /// <returns>
        /// Detailed instructions string, or null if user not found
        /// </returns>
        string? GetPasswordClearInstructions(string userName);

        // ==================== Bitmap Operations ====================

        /// <summary>
        /// Gets the bit file containing the allocation bitmap.
        /// </summary>
        BitFile GetBitFile();

        /// <summary>
        /// Checks if a specific block is used.
        /// </summary>
        bool IsBlockUsed(uint blockId);

        /// <summary>
        /// Gets the number of unreserved pages.
        /// </summary>
        uint GetUnreservedPages();

        /// <summary>
        /// Gets the total number of available pages.
        /// </summary>
        uint GetPagesAvailable();

        // ==================== Object File Operations ====================

        /// <summary>
        /// Gets all object entries in the filesystem.
        /// </summary>
        IReadOnlyList<ObjectEntry> GetObjectEntries();

        /// <summary>
        /// Gets a specific object entry.
        /// </summary>
        ObjectEntry? GetObjectEntry(string objectName, string userName);

        /// <summary>
        /// Gets the object file structure.
        /// </summary>
        ObjectFile GetObjectFile();

        // ==================== Master Block Access ====================

        /// <summary>
        /// Gets the master block information.
        /// </summary>
        MasterBlock GetMasterBlock();

        /// <summary>
        /// Gets the directory name from the master block.
        /// </summary>
        string GetDirectoryName();

        /// <summary>
        /// Sets the directory name in the master block.
        /// </summary>
        bool SetDirectoryName(string name);

        /// <summary>
        /// Clears the "directory entered / in use" interlock (flag-word bit 15) in the
        /// Extended Info block and rewrites the block with a freshly recomputed additive
        /// checksum. This mirrors the SINTRAN kernel's release routine REENB (40162B),
        /// which clears bit 15 on a clean release; an image whose bit 15 is still set was
        /// left "entered" (not cleanly unmounted) by <see cref="MasterBlock.ExtLastSystemNumber"/>.
        /// No-op (returns false) when the volume has no valid Extended Info (e.g. FLOMON
        /// floppies) or the flag was already clear.
        /// </summary>
        /// <returns>
        /// True if the flag was set and has now been cleared and persisted.
        /// </returns>
        bool ClearEnteredDirectory();

        // ==================== Diagnostics ====================

        /// <summary>
        /// Generates a bitmap consistency report.
        /// </summary>
        string GenerateBitmapReport();

        /// <summary>
        /// Dumps filesystem information for debugging.
        /// </summary>
        string DumpFileSystemInfo();

        /// <summary>
        /// Verifies filesystem integrity.
        /// </summary>
        bool VerifyFileSystemIntegrity();

        // ==================== Boot Sector Operations ====================

        /// <summary>
        /// Loads boot code from NDFS block 0.
        /// Supports BPUN, FLOMON, and raw binary formats.
        /// </summary>
        /// <returns>
        /// Boot code information, or null if no valid boot code found
        /// </returns>
        NdfsBootCode? LoadBootCode();

        /// <summary>
        /// Detects the boot format without loading full code.
        /// </summary>
        /// <returns>
        /// Boot format detected (None, Binary, BPUN, or FloMon)
        /// </returns>
        NdfsBootFormat DetectBootFormat();

        /// <summary>
        /// Checks if the NDFS disk is bootable.
        /// </summary>
        /// <returns>
        /// True if valid boot code exists in block 0
        /// </returns>
        bool IsBootable();

        /// <summary>
        /// Detects the hard-disk controller family (SMD/ECC, Winchester, SCSI) targeted by a
        /// raw-binary bootstrap. Returns <see cref="NdfsBootControllerType.Unknown"/> for
        /// BPUN/FLOMON (floppy) boots or non-bootable disks.
        /// </summary>
        NdfsBootControllerType DetectBootControllerType();

        // ==================== Contiguous Files ====================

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
        /// This is SINTRAN's <c>@CREATE-FILE name pages</c>, the form that produces a file the
        /// machine reports as <c>CONTINUOUS FILE</c>. All pages are allocated up front and are
        /// consecutive on the pack, but the file is created empty.
        /// </para>
        /// <para>
        /// The reservation is fixed. Writing more than <paramref name="pages"/> pages into the file
        /// later fails instead of growing it, matching SINTRAN, which cannot extend a contiguous
        /// run once the following pages belong to other files.
        /// </para>
        /// </remarks>
        void CreateContiguousFile(string path, uint pages);

        // ==================== PropertyBag Support ====================

        /// <summary>
        /// Reads a file and populates PropertyBag with NDFS-specific metadata.
        /// </summary>
        /// <param name="path">
        /// Path to file
        /// </param>
        /// <param name="propertyBag">
        /// Dictionary to populate with properties
        /// </param>
        /// <returns>
        /// File contents
        /// </returns>
        byte[] ReadFileWithProperties(string path, IDictionary<string, object> propertyBag);

        /// <summary>
        /// Writes a file and applies NDFS-specific metadata from PropertyBag.
        /// </summary>
        /// <param name="path">
        /// Path to file
        /// </param>
        /// <param name="data">
        /// File contents
        /// </param>
        /// <param name="propertyBag">
        /// Dictionary containing properties to apply
        /// </param>
        void WriteFileWithProperties(string path, byte[] data, IDictionary<string, object> propertyBag);

        /// <summary>
        /// Gets PropertyBag for a file without reading its contents.
        /// </summary>
        /// <param name="path">
        /// Path to file
        /// </param>
        /// <returns>
        /// Dictionary containing file properties, or null if not found
        /// </returns>
        IDictionary<string, object>? GetFileProperties(string path);

        // ==================== Extended Master Block Information ====================

        /// <summary>
        /// Gets the Extended Master Block information (if available).
        /// Extended Info is only valid for hard disks (not FLOMON floppy disks).
        /// </summary>
        /// <returns>
        /// Dictionary with Extended Info fields, or null if not valid
        /// </returns>
        IDictionary<string, object>? GetExtendedMasterBlockInfo();

        /// <summary>
        /// Checks if the Extended Master Block information is valid.
        /// Valid Extended Info has: Reserved fields = 0, Checksum != 0.
        /// FLOMON floppy disks have non-zero Reserved fields and should return false.
        /// </summary>
        /// <returns>
        /// True if Extended Info is valid (hard disk), false if FLOMON (floppy)
        /// </returns>
        bool HasValidExtendedInfo();

        // ==================== SINTRAN Initial-Command Buffer ====================

        /// <summary>
        /// Locates and decodes the SINTRAN III initial-command buffer (the commands SINTRAN runs first
        /// at every restart, as printed by <c>@LIST-INITIAL-COMMANDS</c>). The buffer has no file form:
        /// it lives at kernel symbol INIBU inside the command segment stored in (SYSTEM)SEGFIL0:DATA.
        /// Returns null when the pack is not a SINTRAN system disk or the buffer cannot be located.
        /// </summary>
        SintranInitialCommandBuffer? ReadSintranInitialCommands();

        /// <summary>
        /// Replaces the SINTRAN III initial-command buffer with the supplied commands and writes it back
        /// to SEGFIL0 in place (no re-allocation of the contiguous system file). Returns false when the
        /// pack has no locatable buffer. Throws on a read-only device or when the commands overflow the
        /// buffer / contain an embedded quote.
        /// </summary>
        bool WriteSintranInitialCommands(IReadOnlyList<string> commands);

        // ==================== SINTRAN CPU number / type and segments ====================

        /// <summary>
        /// Reads the CPU number (<c>SYSNO</c>, <c>FCPUN</c>) and CPU type (<c>HWINF+2</c>) from both disk
        /// copies of the resident data page (segments <c>S3IDPIT</c> and <c>S3SDPIT</c>), the generation
        /// symbols <c>33CPN</c> / <c>33CPU</c>, and the directory's "entered by system N" stamp. Word
        /// addresses come from the pack's own symbol lists, segment numbers from the RT-loader name
        /// records, pages from the segment table. Throws <c>SintranCpuIdentityException</c> on a pack that
        /// lacks any of those.
        /// </summary>
        SintranCpuIdentityInfo ReadSintranCpuIdentity();

        /// <summary>
        /// Sets the CPU number in both copies, the CPU type when given, rewrites <c>33CPN</c> / <c>33CPU</c>,
        /// clears the directory stamp unless <paramref name="keepStamp"/>, and reads everything back.
        /// Nothing is written unless every target word is reachable.
        /// </summary>
        SintranCpuIdentityInfo WriteSintranCpuIdentity(int cpuNumber, int? cpuType, bool keepStamp);

        /// <summary>
        /// Clears the directory's "entered by system N" stamp: flag word bit 15 and the system number,
        /// with a fresh checksum. Reports what the stamp was.
        /// </summary>
        void ReleaseDirectory(out bool wasEntered, out int wasSystemNumber);

        /// <summary>
        /// Lists every SINTRAN segment on the pack with its name, segment file and first disk page.
        /// </summary>
        SintranSegmentList ListSintranSegments();

        /// <summary>
        /// The pages of one segment as they are on the pack.
        /// </summary>
        byte[] ExportSintranSegment(SintranSegmentList list, int index);

        /// <summary>
        /// Writes bytes over one segment's pages; a last partial page keeps its remaining bytes.
        /// </summary>
        void ImportSintranSegment(SintranSegmentList list, int index, ReadOnlySpan<byte> data);

        /// <summary>
        /// Gets the number of 2048-byte pages the device holds.
        /// </summary>
        uint TotalPages { get; }

        /// <summary>
        /// Reads one raw disk page.
        /// </summary>
        byte[] ReadDiskPage(uint page);

        /// <summary>
        /// Overwrites one raw disk page.
        /// </summary>
        void WriteDiskPage(uint page, ReadOnlySpan<byte> pageData);
    }
}
