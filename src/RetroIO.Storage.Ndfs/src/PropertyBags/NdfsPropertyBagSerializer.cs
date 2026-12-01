//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using RetroIO.Storage.Core;
using System.Text;
using RetroIO.Storage.Ndfs.Elements;
using RetroIO.Storage.Ndfs.Security;

namespace RetroIO.Storage.Ndfs.PropertyBags
{
    /// <summary>
    /// Serializes and deserializes NDFS metadata to/from property bags.
    /// Enables preservation of NDFS-specific metadata when copying files across filesystems.
    /// </summary>
    public static class NdfsPropertyBagSerializer
    {
        /// <summary>
        /// The keys <see cref="SerializeObjectEntry"/> writes for every file, plus
        /// <see cref="NdfsPropertyBagKeys.Holes"/>, which the file system adds for a file with data.
        /// </summary>
        public static readonly string[] FileKeys =
        {
            NdfsPropertyBagKeys.Header, NdfsPropertyBagKeys.ObjectIndex, NdfsPropertyBagKeys.ObjectName,
            NdfsPropertyBagKeys.Type, NdfsPropertyBagKeys.UserName, NdfsPropertyBagKeys.UserIndex,
            NdfsPropertyBagKeys.ObjectEntryNextVersion, NdfsPropertyBagKeys.ObjectEntryPrevVersion,
            NdfsPropertyBagKeys.IsVersioned, NdfsPropertyBagKeys.AccessBits, NdfsPropertyBagKeys.AccessPermissionString,
            NdfsPropertyBagKeys.FileTypeFlags, NdfsPropertyBagKeys.FileTypeString,
            NdfsPropertyBagKeys.DeviceNumber, NdfsPropertyBagKeys.UserIndexOfReservingUser,
            NdfsPropertyBagKeys.ReservingUserDirectoryIndex,
            NdfsPropertyBagKeys.CurrentOpenCount, NdfsPropertyBagKeys.TotalOpenCount,
            NdfsPropertyBagKeys.DateCreated, NdfsPropertyBagKeys.LastDateOpenedForRead,
            NdfsPropertyBagKeys.LastDateOpenedForWrite, NdfsPropertyBagKeys.PagesInFile,
            NdfsPropertyBagKeys.BytesInFile, NdfsPropertyBagKeys.Holes,
        };

        /// <summary>
        /// The description of every key in <see cref="FileKeys"/>, in the same order. Only the access
        /// can be changed in place, as SINTRAN letters (NdfsFileSystem.SetFileAccess); the name and type change by
        /// renaming, and the rest is decided by the disk.
        /// </summary>
        public static readonly OptionDescription[] FileDescriptions =
        {
            new OptionDescription { Id = NdfsPropertyBagKeys.Header, Label = "Entry header", Description = "The 16-bit header word of the object entry: bit 15 in use, bit 14 open for write, bit 12 modified, bits 10-0 the terminal of the last user.", Kind = OptionKind.Number, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.ObjectIndex, Label = "Object slot", Description = "The slot of the file in the object table; given by the directory, not by the file.", Kind = OptionKind.Number, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.ObjectName, Label = "Name", Description = "The file name, up to 16 characters. Changed by renaming the file.", Kind = OptionKind.Text, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.Type, Label = "Type", Description = "The type text after the colon in a SINTRAN file name, such as DATA or SYMB. Changed by renaming the file.", Kind = OptionKind.Text, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.UserName, Label = "Owner", Description = "The name of the user that owns the file; it is part of the path.", Kind = OptionKind.Text, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.UserIndex, Label = "Owner index", Description = "The owning user's index in the user table.", Kind = OptionKind.Number, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.ObjectEntryNextVersion, Label = "Next version", Description = "The object slot of the next version of the file, or 0.", Kind = OptionKind.Number, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.ObjectEntryPrevVersion, Label = "Previous version", Description = "The object slot of the previous version of the file, or 0.", Kind = OptionKind.Number, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.IsVersioned, Label = "Has versions", Description = "The file has an older or newer version.", Kind = OptionKind.Flag, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.AccessBits, Label = "Access word", Description = "The 15-bit access word as stored: owner in bits 0-4, friend in bits 5-9, public in bits 10-14; in each, R bit 0, W bit 1, A bit 2, C bit 3, D bit 4. Shown only; the word is changed through Access, in letters.", Kind = OptionKind.Number, CanChange = false, Minimum = 0, Maximum = 32767 },
            new OptionDescription { Id = NdfsPropertyBagKeys.AccessPermissionString, ReadableFormOf = NdfsPropertyBagKeys.AccessBits, Label = "Access", Description = "Who may do what, as SINTRAN writes it: PUBLIC,FRIEND,OWN, each N (none) or letters R read, W write, A append, C common, D directory (@SET-FILE-ACCESS, SINTRAN III Reference Manual ND-60.128.5). An empty field keeps that group.", Kind = OptionKind.Text, CanChange = true, Hint = "N,N,RWACD", FormCheck = CheckAccessTriple },
            new OptionDescription { Id = NdfsPropertyBagKeys.FileTypeFlags, Label = "File kind flags", Description = "The file kind word: 1 terminal, 2 peripheral, 4 spooling, 8 indexed, 16 contiguous, 32 allocated, 64 magnetic tape, 128 library.", Kind = OptionKind.Number, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.FileTypeString, Label = "File kind", Description = "The file kind flags in words.", Kind = OptionKind.Text, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.ReservingUserDirectoryIndex, Label = "Reserved by (directory)", Description = "The main directory index of the user that last reserved the file (byte 32).", Kind = OptionKind.Number, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.DeviceNumber, Label = "Device number", Description = "The device a peripheral file stands for.", Kind = OptionKind.Number, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.UserIndexOfReservingUser, Label = "Reserved by", Description = "The user index of the user that last reserved the file (byte 33).", Kind = OptionKind.Number, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.CurrentOpenCount, Label = "Open now", Description = "How many times the file was open when the pack was last used.", Kind = OptionKind.Number, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.TotalOpenCount, Label = "Times opened", Description = "How many times the file has been opened in all.", Kind = OptionKind.Number, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.DateCreated, Label = "Created", Description = "When the file was created. Empty when the disk holds no date. Stored as a packed ND date word, kept as it is in a .xat file.", Kind = OptionKind.Date, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.LastDateOpenedForRead, Label = "Last read", Description = "When the file was last opened for reading. Empty when the disk holds no date. Stored as a packed ND date word, kept as it is in a .xat file.", Kind = OptionKind.Date, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.LastDateOpenedForWrite, Label = "Last written", Description = "When the file was last opened for writing. Empty when the disk holds no date. Stored as a packed ND date word, kept as it is in a .xat file.", Kind = OptionKind.Date, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.PagesInFile, Label = "Pages", Description = "The pages of 2048 bytes the file has on the disk; fewer than its length when it has holes.", Kind = OptionKind.Number, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.BytesInFile, Label = "Length", Description = "The file's length in bytes.", Kind = OptionKind.Number, CanChange = false },
            new OptionDescription { Id = NdfsPropertyBagKeys.Holes, Label = "Holes", Description = "The page numbers that have no block on the disk (a sparse file), separated by commas; empty for a solid file.", Kind = OptionKind.Text, CanChange = false },
        };

        /// <summary>
        /// The keys of a file whose stored value is a packed ND date word; shown as a date.
        /// </summary>
        public static readonly string[] DateKeys =
        {
            NdfsPropertyBagKeys.DateCreated, NdfsPropertyBagKeys.LastDateOpenedForRead,
            NdfsPropertyBagKeys.LastDateOpenedForWrite,
        };

        // The form check of the SINTRAN access text: what ApplyAccessTriple refuses.
        private static string? CheckAccessTriple(string value)
        {
            try
            {
                Security.SintranAccessForm.ApplyAccessTriple(0, value);
                return null;
            }
            catch (System.ArgumentException e)
            {
                return e.Message;
            }
        }

        /// <summary>
        /// The keys <see cref="ApplyPortableMetadata"/> puts back after a write. Everything else is
        /// decided by the write itself (pages, byte count, object slot, owner).
        /// </summary>
        public static readonly string[] PortableKeys =
        {
            NdfsPropertyBagKeys.AccessBits, NdfsPropertyBagKeys.DateCreated,
            NdfsPropertyBagKeys.LastDateOpenedForRead, NdfsPropertyBagKeys.LastDateOpenedForWrite,
        };

        /// <summary>
        /// Populates a property bag with NDFS metadata from an ObjectEntry.
        /// </summary>
        /// <param name="entry">
        /// Object entry to serialize
        /// </param>
        /// <param name="propertyBag">
        /// Property bag to populate
        /// </param>
        public static void SerializeObjectEntry(ObjectEntry entry, IDictionary<string, object> propertyBag)
        {
            if (entry == null || propertyBag == null)
                return;

            // Core identification
            propertyBag[NdfsPropertyBagKeys.Header] = entry.Header;
            propertyBag[NdfsPropertyBagKeys.ObjectIndex] = entry.ObjectIndex;
            propertyBag[NdfsPropertyBagKeys.ObjectName] = entry.ObjectName;
            propertyBag[NdfsPropertyBagKeys.Type] = entry.Type;

            // Owner information
            propertyBag[NdfsPropertyBagKeys.UserName] = entry.UserName;
            propertyBag[NdfsPropertyBagKeys.UserIndex] = entry.UserIndex;

            // Versioning
            propertyBag[NdfsPropertyBagKeys.ObjectEntryNextVersion] = entry.ObjectEntryNextVersion;
            propertyBag[NdfsPropertyBagKeys.ObjectEntryPrevVersion] = entry.ObjectEntryPrevVersion;
            propertyBag[NdfsPropertyBagKeys.IsVersioned] =
                (entry.ObjectEntryNextVersion != 0 || entry.ObjectEntryPrevVersion != 0);

            // Access control
            propertyBag[NdfsPropertyBagKeys.AccessBits] = entry.AccessBits;
            // SINTRAN's own PUBLIC,FRIEND,OWN form, as the descriptor of this key says and as
            // NdfsDriver.PropertyText shows it; ApplyAccessTriple reads it back. Until December 2026 this
            // was AccessPermissions.ToString() under a wrong six-bit layout ("Own:DLXAWR ...").
            propertyBag[NdfsPropertyBagKeys.AccessPermissionString] = SintranAccessForm.FormatAccessTriple((ushort)entry.AccessBits);

            // File type
            propertyBag[NdfsPropertyBagKeys.FileTypeFlags] = (ushort)entry.FileTypeFlags;
            propertyBag[NdfsPropertyBagKeys.FileTypeString] = entry.FileTypeFlags.ToLongString();
            // Byte 32 under its real name. ObjectEntry.FileType reads the same byte under a wrong name;
            // ReservingUserDirectoryIndex is the field FromBytes fills for it.
            propertyBag[NdfsPropertyBagKeys.ReservingUserDirectoryIndex] = entry.ReservingUserDirectoryIndex;

            // Device and reservation
            propertyBag[NdfsPropertyBagKeys.DeviceNumber] = entry.DeviceNumber;
            propertyBag[NdfsPropertyBagKeys.UserIndexOfReservingUser] = entry.UserIndexOfReservingUser;

            // Open tracking
            propertyBag[NdfsPropertyBagKeys.CurrentOpenCount] = entry.CurrentOpenCount;
            propertyBag[NdfsPropertyBagKeys.TotalOpenCount] = entry.TotalOpenCount;

            // Timestamps
            propertyBag[NdfsPropertyBagKeys.DateCreated] = entry.DateCreated;
            propertyBag[NdfsPropertyBagKeys.LastDateOpenedForRead] = entry.LastDateOpenedForRead;
            propertyBag[NdfsPropertyBagKeys.LastDateOpenedForWrite] = entry.LastDateOpenedForWrite;

            // Size information
            propertyBag[NdfsPropertyBagKeys.PagesInFile] = entry.PagesInFile;
            propertyBag[NdfsPropertyBagKeys.BytesInFile] = entry.BytesInFile;
        }

        /// <summary>
        /// Restores NDFS metadata from a property bag into an ObjectEntry.
        /// </summary>
        /// <param name="propertyBag">
        /// Property bag containing metadata
        /// </param>
        /// <param name="entry">
        /// Object entry to populate
        /// </param>
        public static void DeserializeObjectEntry(IDictionary<string, object> propertyBag, ObjectEntry entry)
        {
            if (propertyBag == null || entry == null)
                return;

            // Core identification
            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.Header, out var header))
                entry.Header = Convert.ToUInt32(header);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.ObjectIndex, out var objIdx))
                entry.ObjectIndex = Convert.ToInt32(objIdx);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.ObjectName, out var objName))
                entry.ObjectName = objName?.ToString() ?? string.Empty;

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.Type, out var type))
                entry.Type = type?.ToString() ?? string.Empty;

            // Owner information
            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.UserName, out var userName))
                entry.UserName = userName?.ToString() ?? string.Empty;

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.UserIndex, out var userIdx))
                entry.UserIndex = Convert.ToInt32(userIdx);

            // Versioning
            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.ObjectEntryNextVersion, out var nextVer))
                entry.ObjectEntryNextVersion = Convert.ToUInt32(nextVer);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.ObjectEntryPrevVersion, out var prevVer))
                entry.ObjectEntryPrevVersion = Convert.ToUInt32(prevVer);

            // Access control
            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.AccessBits, out var accessBits))
                entry.AccessBits = Convert.ToUInt32(accessBits);

            // File type
            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.FileTypeFlags, out var fileTypeFlags))
                entry.FileTypeFlags = (FileTypes)Convert.ToUInt16(fileTypeFlags);

            // Byte 32, the reserving user's main-directory index. Exports made before December 2026
            // hold it under the old wrong key ndfs.file_type. ObjectEntry.ToBytes writes byte 32 from
            // FileType, so both fields get the value.
            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.ReservingUserDirectoryIndex, out var resDir)
                || propertyBag.TryGetValue(NdfsPropertyBagKeys.FileType, out resDir))
            {
                entry.ReservingUserDirectoryIndex = Convert.ToUInt32(resDir);
                entry.FileType = Convert.ToInt32(resDir);
            }

            // Device and reservation
            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.DeviceNumber, out var deviceNum))
                entry.DeviceNumber = Convert.ToUInt32(deviceNum);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.UserIndexOfReservingUser, out var resUser))
                entry.UserIndexOfReservingUser = Convert.ToUInt32(resUser);

            // Open tracking
            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.CurrentOpenCount, out var curOpen))
                entry.CurrentOpenCount = Convert.ToUInt32(curOpen);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.TotalOpenCount, out var totOpen))
                entry.TotalOpenCount = Convert.ToUInt32(totOpen);

            // Timestamps
            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.DateCreated, out var dateCreated))
                entry.DateCreated = Convert.ToUInt32(dateCreated);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.LastDateOpenedForRead, out var lastRead))
                entry.LastDateOpenedForRead = Convert.ToUInt32(lastRead);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.LastDateOpenedForWrite, out var lastWrite))
                entry.LastDateOpenedForWrite = Convert.ToUInt32(lastWrite);

            // Size information
            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.PagesInFile, out var pages))
                entry.PagesInFile = Convert.ToUInt32(pages);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.BytesInFile, out var bytes))
                entry.BytesInFile = Convert.ToUInt64(bytes);
        }

        /// <summary>
        /// Serializes UserEntry friend list to JSON-like string.
        /// Format: "userId:permissions,userId:permissions,..."
        /// </summary>
        private static string SerializeFriendList(UserFriend[] friends)
        {
            if (friends == null || friends.Length == 0)
                return string.Empty;

            var sb = new StringBuilder();
            bool first = true;

            for (int i = 0; i < friends.Length; i++)
            {
                if (friends[i].EntryUsed)
                {
                    if (!first) sb.Append(',');
                    sb.Append(friends[i].FriendUserIndex);
                    sb.Append(':');
                    sb.Append(friends[i].Bits);
                    first = false;
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// Deserializes friend list from string.
        /// </summary>
        private static UserFriend[] DeserializeFriendList(string friendsData)
        {
            var friends = new UserFriend[8];
            for (int i = 0; i < 8; i++)
                friends[i] = new UserFriend();

            if (string.IsNullOrEmpty(friendsData))
                return friends;

            var pairs = friendsData.Split(',');
            int friendIdx = 0;

            for (int i = 0; i < pairs.Length && friendIdx < 8; i++)
            {
                var parts = pairs[i].Split(':');
                if (parts.Length == 2)
                {
                    // parts[0] is parsed only to validate the pair, then deliberately discarded.
                    // It is REDUNDANT, not lost: UserFriend.FriendUserIndex is derived as
                    // (Bits & 0xFF), and the constructor that takes a user id stores it in exactly
                    // those low bits. So bits alone reconstructs the friend completely, identity
                    // included. Checked 2026-07-30 after this was reported as a defect; it is not
                    // one, and the id is written out again on the next serialize.
                    //
                    // What this DOES lose is slot position: friends are packed from index 0, so a
                    // friend that sat in slot 5 with 0-4 empty comes back in slot 0. Whether NDFS
                    // attaches meaning to the slot is UNKNOWN, and no test covers it.
                    if (ushort.TryParse(parts[0], out ushort userId) &&
                        ushort.TryParse(parts[1], out ushort bits))
                    {
                        friends[friendIdx] = new UserFriend(bits);
                        friendIdx++;
                    }
                }
            }

            return friends;
        }

        /// <summary>
        /// Populates property bag with UserEntry metadata.
        /// </summary>
        public static void SerializeUserEntry(UserEntry entry, IDictionary<string, object> propertyBag)
        {
            if (entry == null || propertyBag == null)
                return;

            propertyBag[NdfsPropertyBagKeys.UserFlags] = entry.UF;
            propertyBag[NdfsPropertyBagKeys.EnterCount] = entry.EnterCount;
            propertyBag[NdfsPropertyBagKeys.UserIndex] = entry.UserIndex;
            propertyBag[NdfsPropertyBagKeys.UserName] = entry.UserName;
            propertyBag[NdfsPropertyBagKeys.Password] = entry.Password;
            propertyBag[NdfsPropertyBagKeys.UserDateCreated] = entry.DateCreated;
            propertyBag[NdfsPropertyBagKeys.LastDateEntered] = entry.LastDateEntered;
            propertyBag[NdfsPropertyBagKeys.PagesReserved] = entry.PagesReserved;
            propertyBag[NdfsPropertyBagKeys.PagesUsed] = entry.PagesUsed;
            propertyBag[NdfsPropertyBagKeys.DirectoryIndex] = entry.DirectoryIndex;
            propertyBag[NdfsPropertyBagKeys.DefaultFileAccess] = entry.DefaultFileAccess;
            propertyBag[NdfsPropertyBagKeys.Friends] = SerializeFriendList(entry.Friends);
        }

        /// <summary>
        /// Restores UserEntry from property bag.
        /// </summary>
        public static void DeserializeUserEntry(IDictionary<string, object> propertyBag, UserEntry entry)
        {
            if (propertyBag == null || entry == null)
                return;

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.UserFlags, out var uf))
                entry.UF = Convert.ToByte(uf);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.EnterCount, out var ec))
                entry.EnterCount = Convert.ToByte(ec);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.UserIndex, out var ui))
                entry.UserIndex = Convert.ToInt32(ui);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.UserName, out var un))
                entry.UserName = un?.ToString() ?? string.Empty;

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.Password, out var pw))
                entry.Password = Convert.ToUInt16(pw);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.UserDateCreated, out var dc))
                entry.DateCreated = Convert.ToUInt32(dc);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.LastDateEntered, out var lde))
                entry.LastDateEntered = Convert.ToUInt32(lde);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.PagesReserved, out var pr))
                entry.PagesReserved = Convert.ToUInt32(pr);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.PagesUsed, out var pu))
                entry.PagesUsed = Convert.ToUInt32(pu);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.DirectoryIndex, out var di))
                entry.DirectoryIndex = Convert.ToByte(di);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.DefaultFileAccess, out var dfa))
                entry.DefaultFileAccess = Convert.ToUInt16(dfa);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.Friends, out var friends))
            {
                var friendsStr = friends?.ToString() ?? string.Empty;
                entry.Friends = DeserializeFriendList(friendsStr);
            }
        }

        /// <summary>
        /// Applies just the metadata fields that are safe to restore onto an ObjectEntry
        /// independently of the write that produced it: access permissions and the three
        /// historical timestamps (created, last read, last write — all equally portable, none of
        /// them tied to the physical allocation of THIS write). Deliberately does NOT touch
        /// structural/allocation fields (pages, bytes, file pointer, object index, owner/user
        /// index, open counts, versioning, device number) — those must always reflect the write
        /// that actually just happened, not a property bag that may have come from a different
        /// file (e.g. a re-imported ".xat" sidecar written on a previous export, being merged into
        /// a brand new write). NDFS also structurally ties file ownership to the object-table slot
        /// the file physically occupies (assigned when the object is created, based on the
        /// destination directory's user), not to a freeform property value — UserName/UserIndex
        /// are intentionally excluded rather than being (impossibly) reassigned after the fact.
        /// See NdfsFileSystem.WriteFileWithProperties, the sole caller.
        ///
        /// Regression note: LastDateOpenedForRead/LastDateOpenedForWrite were originally omitted
        /// here by oversight (not a deliberate safety exclusion, unlike the structural fields
        /// above) — a real re-imported .xat sidecar containing all three date fields only had
        /// DateCreated actually restored. See NdfsPropertyBagSerializerApplyPortableMetadataTests.
        /// </summary>
        public static void ApplyPortableMetadata(IDictionary<string, object> propertyBag, ObjectEntry entry)
        {
            if (propertyBag == null || entry == null)
                return;

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.AccessBits, out var accessBits))
                entry.AccessBits = Convert.ToUInt32(accessBits);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.DateCreated, out var dateCreated))
                entry.DateCreated = Convert.ToUInt32(dateCreated);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.LastDateOpenedForRead, out var lastRead))
                entry.LastDateOpenedForRead = Convert.ToUInt32(lastRead);

            if (propertyBag.TryGetValue(NdfsPropertyBagKeys.LastDateOpenedForWrite, out var lastWrite))
                entry.LastDateOpenedForWrite = Convert.ToUInt32(lastWrite);
        }

        /// <summary>
        /// Checks if property bag contains NDFS metadata.
        /// </summary>
        public static bool HasNdfsMetadata(IDictionary<string, object> propertyBag)
        {
            if (propertyBag == null)
                return false;

            // Check for at least one NDFS property
            foreach (var key in propertyBag.Keys)
            {
                if (NdfsPropertyBagKeys.IsNdfsProperty(key))
                    return true;
            }

            return false;
        }
    }
}
