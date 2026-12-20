//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Storage.Ndfs.Elements;

namespace RetroIO.Storage.Ndfs.Structures
{
    /// <summary>
    /// Represents the NDFS object file, which contains all file entries.
    /// </summary>
    public class ObjectFile
    {
        /// <summary>
        /// Pointer to the object file index block.
        /// </summary>
        public BlockPointer? IndexPointer { get; set; }

        /// <summary>
        /// Dictionary of object entries, keyed by object index.
        /// </summary>
        private Dictionary<int, ObjectEntry> _objectEntries = new Dictionary<int, ObjectEntry>();

        private const int PAGE_SIZE = 2048;
        private const int ENTRIES_PER_PAGE = 32; // 2048 / 64

        /// <summary>
        /// Gets all object entries.
        /// </summary>
        public IReadOnlyList<ObjectEntry> GetObjects()
        {
            return _objectEntries.Values.ToList();
        }

        /// <summary>
        /// Gets an object entry by index.
        /// </summary>
        public ObjectEntry? GetObject(int index)
        {
            return _objectEntries.TryGetValue(index, out var entry) ? entry : null;
        }

        /// <summary>
        /// Finds an object by name and user - NO LINQ.
        /// </summary>
        public ObjectEntry? FindObject(string objectName, string userName)
        {
            // NO LINQ - use manual iteration
            Dictionary<int, ObjectEntry>.ValueCollection.Enumerator enumerator = _objectEntries.Values.GetEnumerator();
            while (enumerator.MoveNext())
            {
                ObjectEntry obj = enumerator.Current;
                if (string.Equals(obj.ObjectName, objectName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(obj.UserName, userName, StringComparison.OrdinalIgnoreCase))
                {
                    enumerator.Dispose();
                    return obj;
                }
            }
            enumerator.Dispose();
            return null;
        }

        /// <summary>
        /// Adds an object entry to the in-memory collection.
        /// </summary>
        public void AddObject(ObjectEntry entry)
        {
            if (entry == null)
                throw new ArgumentNullException(nameof(entry));

            _objectEntries[entry.ObjectIndex] = entry;
        }

        /// <summary>
        /// Removes an object entry from the in-memory collection.
        /// </summary>
        public bool RemoveObject(int index)
        {
            return _objectEntries.Remove(index);
        }

        /// <summary>
        /// Gets all objects for a specific user - NO LINQ.
        /// </summary>
        public List<ObjectEntry> GetUserObjects(string userName)
        {
            // NO LINQ - use manual iteration
            var result = new List<ObjectEntry>();
            Dictionary<int, ObjectEntry>.ValueCollection.Enumerator enumerator = _objectEntries.Values.GetEnumerator();
            while (enumerator.MoveNext())
            {
                ObjectEntry obj = enumerator.Current;
                if (string.Equals(obj.UserName, userName, StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(obj);
                }
            }
            enumerator.Dispose();
            return result;
        }

        /// <summary>
        /// Gets all objects for a specific user by index - NO LINQ.
        /// </summary>
        public List<ObjectEntry> GetUserObjects(int userIndex)
        {
            // NO LINQ - use manual iteration
            var result = new List<ObjectEntry>();
            Dictionary<int, ObjectEntry>.ValueCollection.Enumerator enumerator = _objectEntries.Values.GetEnumerator();
            while (enumerator.MoveNext())
            {
                ObjectEntry obj = enumerator.Current;
                if (obj.UserIndex == userIndex)
                {
                    result.Add(obj);
                }
            }
            enumerator.Dispose();
            return result;
        }

        /// <summary>
        /// Calculates the total pages used by all objects.
        /// </summary>
        public uint GetTotalPagesUsed()
        {
            return (uint)_objectEntries.Values.Sum(obj => obj.PagesInFile);
        }

        /// <summary>
        /// Calculates the total bytes used by all objects.
        /// </summary>
        public ulong GetTotalBytesUsed()
        {
            return (ulong)_objectEntries.Values.Sum(obj => (long)obj.BytesInFile);
        }

        /// <summary>
        /// Finds the next available object index.
        /// </summary>
        public int GetNextAvailableIndex()
        {
            if (_objectEntries.Count == 0)
                return 0;

            // Find the first gap or return max + 1
            int maxIndex = _objectEntries.Keys.Max();
            for (int i = 0; i <= maxIndex; i++)
            {
                if (!_objectEntries.ContainsKey(i))
                    return i;
            }

            return maxIndex + 1;
        }

        /// <summary>
        /// Finds the next free object slot WITHIN a user's FIRST object block. SINTRAN
        /// partitions the object file so user U owns slots U*256..U*256+255 and
        /// the object-index high byte is the owning user. Returns -1 if that block is full.
        /// </summary>
        /// <param name="userIndex">
        /// The owning user.
        /// </param>
        /// <returns>
        /// A free physical slot in the user's first object block, or <c>-1</c> when it is full.
        /// </returns>
        /// <remarks>
        /// <para>
        /// KNOWN INCOMPLETE (2026-08-01): this only ever searches ONE object block, so it cannot
        /// place file 257.
        /// </para>
        /// <para>
        /// A SINTRAN user area holds 256 files per object block, and may be granted up to 16
        /// blocks (4096 files) with <c>@GIVE-OBJECT-BLOCKS</c>. Block <c>n</c> for user <c>U</c>
        /// lives at object-file pages <c>n*512 + U*8 .. +7</c>, so a correct search spans every
        /// ALLOCATED block (<see cref="Elements.UserEntry.AllocatedObjectBlocks"/>) and returns
        /// "needs a new block" - not "full" - while
        /// <see cref="Elements.UserEntry.AllocatedObjectBlocks"/> is below
        /// <see cref="Elements.UserEntry.MaxObjectBlocks"/>.
        /// </para>
        /// <para>
        /// Returning <c>-1</c> here currently makes callers throw "object table is full" at 256
        /// files, which is premature on any user that has been granted more blocks.
        /// </para>
        /// <para>
        /// Doc: <c>RetroFS/docs/NDFS-Object-Blocks.md</c> and
        /// <c>norskdata-ndfs/docs/NDFS-OBJECT-BLOCKS-SPEC.md</c>.
        /// </para>
        /// </remarks>
        public int FindFreeUserSlot(int userIndex)
        {
            return FindFreeUserSlot(userIndex, 1, 1);
        }

        /// <summary>
        /// Physical object-file position of a slot inside one of a user's object blocks.
        /// </summary>
        /// <param name="userIndex">
        /// The owning user.
        /// </param>
        /// <param name="block">
        /// The object block, 0-based.
        /// </param>
        /// <param name="slotInBlock">
        /// The slot within that block, 0..255.
        /// </param>
        /// <returns>
        /// The value to store in <see cref="Elements.ObjectEntry.ObjectIndex"/>.
        /// </returns>
        /// <remarks>
        /// Object block <c>block</c> for user <c>userIndex</c> occupies object-file pages
        /// <c>block*512 + userIndex*8 .. +7</c>, and each page holds 32 entries. The user-visible
        /// file number for the same slot is <c>block*256 + slotInBlock</c> - see
        /// <see cref="Elements.ObjectEntry.ComputeFileNumber"/>.
        /// </remarks>
        public static int PhysicalSlot(int userIndex, int block, int slotInBlock)
        {
            const int entriesPerPage = 32;
            const int pagesPerObjectBlock = 8;
            // Block b of user u is pages b*2048 + u*8 .. +7, as SINTRAN K and L place it (nd-lang lane 2
            // OBG7/OBG13/OBGK1; carve ROBJE 055607B-055611B). Read 2026-12-20 off BIGDISK0-K-100.IMG: BIGMAN
            // (user 8) has entries on pages 64-71 and 2112-2119. Until then this used b*512, the old placement
            // (PhysicalSlotKRecord), which SINTRAN K does not see (OBGK2).
            const int pagesPerBlockRow = 2048;

            int page = (block * pagesPerBlockRow)
                     + (userIndex * pagesPerObjectBlock)
                     + (slotInBlock / entriesPerPage);
            return (page * entriesPerPage) + (slotInBlock % entriesPerPage);
        }

        /// <summary>
        /// Physical position of a slot under the OLD placement of this library: block n at pages n*512 + user*8.
        /// </summary>
        /// <param name="userIndex">
        /// The owning user.
        /// </param>
        /// <param name="block">
        /// The object block, 0-based.
        /// </param>
        /// <param name="slotInBlock">
        /// The slot within that block, 0..255.
        /// </param>
        /// <returns>
        /// The physical position.
        /// </returns>
        /// <remarks>
        /// NOT what SINTRAN K or L does (measured OBGK1, nd-lang 8b9885d22). Used only by
        /// <c>NdfsObjectBlockPlacement.KRecord</c>.
        /// </remarks>
        public static int PhysicalSlotKRecord(int userIndex, int block, int slotInBlock)
        {
            const int entriesPerPage = 32;
            const int pagesPerObjectBlock = 8;
            const int pagesPerIndexBlock = 512;

            int page = (block * pagesPerIndexBlock)
                     + (userIndex * pagesPerObjectBlock)
                     + (slotInBlock / entriesPerPage);
            return (page * entriesPerPage) + (slotInBlock % entriesPerPage);
        }

        /// <summary>
        /// Finds the next free object slot for a user, searching every object block they have.
        /// </summary>
        /// <param name="userIndex">
        /// The owning user.
        /// </param>
        /// <param name="maxObjectBlocks">
        /// The user's MXOBL - see <see cref="Elements.UserEntry.MaxObjectBlocks"/>.
        /// </param>
        /// <param name="allocatedObjectBlocks">
        /// The user's ACOBL - see <see cref="Elements.UserEntry.AllocatedObjectBlocks"/>.
        /// </param>
        /// <returns>
        /// A free physical slot, or <c>-1</c> when every block the user is permitted is full.
        /// </returns>
        /// <remarks>
        /// <para>
        /// A user area holds 256 files per object block, one by default and up to
        /// <paramref name="maxObjectBlocks"/> (16 max, 4096 files) once the operator has run
        /// <c>@GIVE-OBJECT-BLOCKS</c>. Blocks are allocated on demand, so this searches every block
        /// already allocated and, when they are all full, returns the first slot of the NEXT block
        /// while one is still permitted.
        /// </para>
        /// <para>
        /// The caller must raise the user's <see cref="Elements.UserEntry.AllocatedObjectBlocks"/>
        /// when the returned slot falls in a block beyond the current count, and must make the page
        /// exist. Holes are normal and are reused: deleting a file leaves one and SINTRAN never
        /// compacts.
        /// </para>
        /// <para>
        /// <c>-1</c> now means the user is genuinely at their SINTRAN ceiling, rather than merely
        /// past 256 files as it used to.
        /// </para>
        /// </remarks>
        public int FindFreeUserSlot(int userIndex, int maxObjectBlocks, int allocatedObjectBlocks)
        {
            return FindFreeUserSlot(userIndex, maxObjectBlocks, allocatedObjectBlocks, false);
        }

        /// <summary>
        /// Finds a free physical slot for a user, under SINTRAN's placement or the old one.
        /// </summary>
        /// <param name="userIndex">
        /// The owning user.
        /// </param>
        /// <param name="maxObjectBlocks">
        /// The user's MXOBL.
        /// </param>
        /// <param name="allocatedObjectBlocks">
        /// The user's ACOBL.
        /// </param>
        /// <param name="oldPlacement">
        /// False (the default): block n at pages n*2048 + user*8, as SINTRAN K and L place it - no other user's
        /// block can be there, since the 256 users' first blocks fill pages 0..2047. True: the old placement of
        /// this library (block n at pages n*512 + user*8), where block 1 and above overlap user 64*n + user's first
        /// block, so the caller must refuse to grow into a block another user owns - see
        /// <c>NdfsFileSystem.AllocateUserObjectSlot</c>. NOT what SINTRAN does (nd-lang OBGK1).
        /// </param>
        /// <returns>
        /// A free physical slot, or <c>-1</c> when every block the user is permitted is full.
        /// </returns>
        /// <remarks>
        /// A new file takes the lowest free number, block 0 first (lane 2 OBG11, COBJE 061502B).
        /// </remarks>
        public int FindFreeUserSlot(int userIndex, int maxObjectBlocks, int allocatedObjectBlocks, bool oldPlacement)
        {
            const int filesPerObjectBlock = 256;
            const int maxObjectBlocksAllowed = 16;

            int maxBlocks = maxObjectBlocks < 1 ? 1 : (maxObjectBlocks > maxObjectBlocksAllowed ? maxObjectBlocksAllowed : maxObjectBlocks);
            int allocated = allocatedObjectBlocks < 1 ? 1 : allocatedObjectBlocks;
            if (allocated > maxBlocks)
            {
                allocated = maxBlocks;
            }

            for (int block = 0; block < allocated; block++)
            {
                for (int slotInBlock = 0; slotInBlock < filesPerObjectBlock; slotInBlock++)
                {
                    int physical = oldPlacement
                        ? PhysicalSlotKRecord(userIndex, block, slotInBlock)
                        : PhysicalSlot(userIndex, block, slotInBlock);
                    if (!_objectEntries.ContainsKey(physical))
                    {
                        return physical;
                    }
                }
            }

            // Every allocated block is full: open the next one if the user's maximum allows.
            if (allocated < maxBlocks)
            {
                return oldPlacement ? PhysicalSlotKRecord(userIndex, allocated, 0) : PhysicalSlot(userIndex, allocated, 0);
            }

            return -1;
        }

        /// <summary>
        /// Clears all object entries.
        /// </summary>
        public void Clear()
        {
            _objectEntries.Clear();
        }

        /// <summary>
        /// Writes the single page that contains the given objectIndex to disk.
        /// Reads the index block (walking one extra level of indirection first if the object
        /// file has grown into a SubIndexed structure), finds the data block for that page,
        /// rebuilds the page from in-memory entries, writes it back.
        /// </summary>
        public void WritePageForEntry(RetroIO.Storage.Core.IBlockDevice device, BlockPointer indexPointer, int objectIndex)
        {
            if (device == null || indexPointer == null || indexPointer.BlockID == 0)
                throw new ArgumentException("Invalid device or index pointer");

            int pageNum = objectIndex / ENTRIES_PER_PAGE;
            const int GroupCapacity = 512;
            if (pageNum < 0 || pageNum >= GroupCapacity * GroupCapacity)
                throw new ArgumentOutOfRangeException(nameof(objectIndex));

            // Resolve the actual Indexed group block + within-group page number. For a plain
            // Indexed object file (the common case, and the only case this method used to
            // support) this is a no-op: indexPointer IS the group block and pageNum is already
            // relative to it. For a SubIndexed object file (more than 512 directory pages,
            // i.e. more than 16,384 files or more than ~64 users touched), one extra level of
            // indirection must be walked first.
            uint groupBlockId = indexPointer.BlockID;
            int pageWithinGroup = pageNum;

            if (indexPointer.Type == BlockPointer.PointerType.SubIndexed)
            {
                if (pageNum >= GroupCapacity)
                {
                    int groupIdx = pageNum / GroupCapacity;
                    pageWithinGroup = pageNum % GroupCapacity;

                    var subIndexBuffer = new byte[PAGE_SIZE];
                    device.ReadBlock(RetroIO.Storage.Core.BlockAddress.FromLBA(indexPointer.BlockID), subIndexBuffer);
                    var groupPointer = BlockPointer.FromBytes(subIndexBuffer, groupIdx * 4);
                    if (groupPointer.BlockID == 0)
                        return; // group not allocated — nothing to write

                    groupBlockId = groupPointer.BlockID;
                }
                // else: pageNum < 512 falls in "group 0", which for a converted object file is
                // the original Indexed block, reachable only by reading the sub-index block's
                // slot 0 — resolve that the same way as any other group, for consistency.
                else
                {
                    var subIndexBuffer = new byte[PAGE_SIZE];
                    device.ReadBlock(RetroIO.Storage.Core.BlockAddress.FromLBA(indexPointer.BlockID), subIndexBuffer);
                    var group0Pointer = BlockPointer.FromBytes(subIndexBuffer, 0);
                    if (group0Pointer.BlockID == 0)
                        return;

                    groupBlockId = group0Pointer.BlockID;
                }
            }

            // Read the (now definitely plain Indexed) group block to find the on-disk block ID
            // for this page.
            var indexBuffer = new byte[PAGE_SIZE];
            device.ReadBlock(RetroIO.Storage.Core.BlockAddress.FromLBA(groupBlockId), indexBuffer);

            var dataPointer = BlockPointer.FromBytes(indexBuffer, pageWithinGroup * 4);
            if (dataPointer.BlockID == 0)
                return; // page not allocated — nothing to write

            // Rebuild this single page from in-memory entries.
            var dataBuffer = new byte[PAGE_SIZE]; // zero-filled
            for (int slot = 0; slot < ENTRIES_PER_PAGE; slot++)
            {
                int objIdx = pageNum * ENTRIES_PER_PAGE + slot;
                if (_objectEntries.TryGetValue(objIdx, out var entry))
                {
                    entry.ToBytes(dataBuffer, slot * 64);
                }
                // slots with no entry stay zeroed (clears deleted files)
            }
            device.WriteBlock(RetroIO.Storage.Core.BlockAddress.FromLBA(dataPointer.BlockID), dataBuffer);
        }
    }
}
