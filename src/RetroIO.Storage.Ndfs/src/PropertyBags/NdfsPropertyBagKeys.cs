//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Storage.Ndfs.PropertyBags
{
    /// <summary>
    /// Property bag keys for NDFS-specific metadata.
    /// These keys are used to preserve NDFS metadata when copying files across filesystems.
    /// </summary>
    public static class NdfsPropertyBagKeys
    {
        // Base prefix for all NDFS properties
        private const string Prefix = "ndfs.";

        // ObjectEntry properties

        /// <summary>
        /// The object entry's 16-bit header word, taken whole from bytes 0-1 of the on-disk entry.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Bit 15 marks the entry as used and bit 12 marks the file as modified. A real entry
        /// recorded off an ND-100 carries <c>0x90</c> in byte 0, which is both of those bits, so the
        /// whole word is kept rather than the single used flag.
        /// </para>
        /// <para>
        /// The other bits the entry class models are bit 14 (currently opened for write), bit 13
        /// (reserved), bit 8 (the user/object entry discriminator, clear for an object entry) and
        /// bits 10-0 (the terminal number of the last user that opened the file, zero for an RT
        /// program). Bits 10-0 overlap bit 8 because they share the same word.
        /// </para>
        /// </remarks>
        public const string Header = Prefix + "header";

        /// <summary>
        /// The slot this file occupies in the object table.
        /// </summary>
        /// <remarks>
        /// Recorded on export. It is not restored on a fresh write, because the slot is assigned by
        /// the create path in the destination directory and is not a portable property of the file.
        /// </remarks>
        public const string ObjectIndex = Prefix + "object_index";

        /// <summary>
        /// The file name, up to 16 characters, held at bytes 2-17 of the entry.
        /// </summary>
        /// <remarks>
        /// On disk the name is terminated by an apostrophe (<c>0x27</c>) when it is shorter than 16
        /// characters. The property carries the decoded name without that terminator.
        /// </remarks>
        public const string ObjectName = Prefix + "object_name";

        /// <summary>
        /// The file's type text, up to 4 characters, held at bytes 18-21 of the entry.
        /// </summary>
        /// <remarks>
        /// This is the text after the colon in a SINTRAN file name, such as <c>DATA</c> or
        /// <c>SYMB</c>. An empty type is preserved as empty and is never defaulted. It is distinct
        /// from <see cref="FileTypeFlags"/>, the file kind bits. (The key <see cref="FileType"/> is an
        /// old, wrong name for byte 32, which is not a type.)
        /// </remarks>
        public const string Type = Prefix + "type";

        /// <summary>
        /// The name of the user that owns the file.
        /// </summary>
        /// <remarks>
        /// Also written by the user-entry path, where it is the user's own name from bytes 2-17 of
        /// the user entry. It is not restored onto a fresh write, because NDFS ties ownership to the
        /// object-table slot the file physically occupies.
        /// </remarks>
        public const string UserName = Prefix + "user_name";

        /// <summary>
        /// The owning user's index, byte 34 of the object entry.
        /// </summary>
        /// <remarks>
        /// The user-entry path writes this key too, taking the user's own index from byte 37 of the
        /// user entry. Like <see cref="UserName"/> it is recorded but not reapplied to a new write.
        /// </remarks>
        public const string UserIndex = Prefix + "user_index";

        /// <summary>
        /// Link to the next version of this file, at bytes 22-23 of the entry.
        /// </summary>
        /// <remarks>
        /// The value references an object table slot. It is recorded but deliberately never restored
        /// on import, because slots are reassigned and the old number would point at an unrelated
        /// file. See <see cref="ObjectEntryPrevVersion"/> for the other end of the chain.
        /// </remarks>
        public const string ObjectEntryNextVersion = Prefix + "next_version";

        /// <summary>
        /// Link to the previous version of this file, at bytes 24-25 of the entry.
        /// </summary>
        /// <remarks>
        /// Like <see cref="ObjectEntryNextVersion"/> this references an object table slot, and is
        /// recorded but never restored on import.
        /// </remarks>
        public const string ObjectEntryPrevVersion = Prefix + "prev_version";

        /// <summary>
        /// The raw access permission word at bytes 26-27 of the entry.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The word holds three tiers of five bits: own access is bits 4-0, friend access bits 9-5,
        /// public access bits 14-10; bit 15 is not used. Settled in NDInsight
        /// (SINTRAN/Filesystem/on-disk-format/object-entry.md, section 4.2) from ND's worked example in
        /// ND-30.003.007: the word <c>002377</c> octal decodes as own RWACD, friend RWA, public R.
        /// </para>
        /// <para>
        /// Within a tier the bits are R read 1, W write 2, A append 4, C common 8, D directory 16 (the
        /// letter-to-bit order is inferred from the NDFS reader). This text used to give a six-bit
        /// layout (public 14-9, friend 8-3) taken from an older <c>AccessPermissions</c>; that was wrong.
        /// See <see cref="AccessPermissionString"/> for the readable rendering of the same word.
        /// </para>
        /// <para>
        /// This is one of the few keys that is safe to reapply to a fresh write, and
        /// <c>ApplyPortableMetadata</c> does so.
        /// </para>
        /// </remarks>
        public const string AccessBits = Prefix + "access_bits";

        /// <summary>
        /// The file type flag word at bytes 28-29 of the entry, stored as a 16-bit value.
        /// </summary>
        /// <remarks>
        /// The flags are terminal file (<c>0x0001</c>), peripheral file (<c>0x0002</c>), spooling
        /// file (<c>0x0004</c>), indexed file (<c>0x0008</c>), contiguous file (<c>0x0010</c>),
        /// allocated file (<c>0x0020</c>), magnetic tape file (<c>0x0040</c>) and library file
        /// (<c>0x0080</c>). More than one may be set. Indexed is the common case, and it decides
        /// whether the file's data is reached through index blocks or lies in one contiguous run.
        /// See <see cref="FileTypeString"/> for the readable rendering.
        /// </remarks>
        public const string FileTypeFlags = Prefix + "file_type_flags";

        /// <summary>
        /// The device number at bytes 30-31 of the entry, which identifies the hardware a device
        /// file stands for.
        /// </summary>
        /// <remarks>
        /// Meaningful for the device flags in <see cref="FileTypeFlags"/>. The mapping from a number
        /// to a particular device is UNKNOWN - not determined from the code.
        /// </remarks>
        public const string DeviceNumber = Prefix + "device_number";

        /// <summary>
        /// The user index of the last user that reserved the file, byte 33 of the entry.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Bytes 32-33 are one word, the LAST RESERVING USER: byte 32 the main-directory index
        /// (<see cref="ReservingUserDirectoryIndex"/>), byte 33 the user index (this key). Sources:
        /// ND-860228-2 Monitor Calls appendix C, ND-30.003.007 System Supervisor appendix F.6 and its
        /// annotated @DUMP-OBJECT-ENTRY; NDInsight SINTRAN/Filesystem/on-disk-format/object-entry.md
        /// section 4.4. It is a record of the last reservation, not a live lock.
        /// </para>
        /// <para>
        /// The object entry parser read byte 34 (the owner) here until July 2026, so this key and
        /// <see cref="UserIndex"/> came back equal in exports made before then. This text said byte 34
        /// until December 2026, after the parser was already fixed.
        /// </para>
        /// </remarks>
        public const string UserIndexOfReservingUser = Prefix + "reserving_user";

        /// <summary>
        /// The main-directory index of the last user that reserved the file, byte 32 of the entry.
        /// </summary>
        /// <remarks>
        /// The high half of the LAST RESERVING USER word; see <see cref="UserIndexOfReservingUser"/>.
        /// Exports made before December 2026 carry this byte under the wrong name
        /// <see cref="FileType"/>; the serializer still reads that key when this one is missing.
        /// </remarks>
        public const string ReservingUserDirectoryIndex = Prefix + "reserving_user_directory";

        /// <summary>
        /// The name of the last user that reserved the file: the user on this pack whose user index
        /// is <see cref="UserIndexOfReservingUser"/>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A .xat file names users by name, never only by a number that depends on the order the
        /// users were created (owner's decision, 2026-12-01); the numbers stay in
        /// <see cref="UserIndexOfReservingUser"/> and <see cref="ReservingUserDirectoryIndex"/> as
        /// they were on the pack.
        /// </para>
        /// <para>
        /// The name is looked up by user index in the user list of the pack the file is read from.
        /// Byte 32 (the main-directory index) is not used for the lookup: the pack does not record
        /// which main-directory index SINTRAN gave it, so a reservation made by a user of another
        /// main directory would be named after this pack's user with the same index. Empty when this
        /// pack has no user with that index.
        /// </para>
        /// <para>
        /// On import the name is read first and turned back into a user index on the target pack;
        /// when it is missing, empty or not a user there, <see cref="UserIndexOfReservingUser"/> is
        /// used, as in exports made before December 2026.
        /// </para>
        /// </remarks>
        public const string ReservingUserName = Prefix + "reserving_user_name";

        /// <summary>
        /// How many times the file is open right now, from bytes 36-37 of the entry.
        /// </summary>
        /// <remarks>
        /// A live count belonging to the pack it was read from. It describes the state of that
        /// system at that moment, so it is recorded but not reapplied to a new write.
        /// </remarks>
        public const string CurrentOpenCount = Prefix + "current_open_count";

        /// <summary>
        /// How many times the file has been opened in total, from bytes 38-39 of the entry.
        /// </summary>
        public const string TotalOpenCount = Prefix + "total_open_count";

        /// <summary>
        /// When the file was created, from bytes 40-43 of the entry, in the ND date format.
        /// </summary>
        /// <remarks>
        /// One of the three timestamps that survive a copy: <c>ApplyPortableMetadata</c> reapplies
        /// this alongside <see cref="LastDateOpenedForRead"/> and
        /// <see cref="LastDateOpenedForWrite"/>, because none of them depend on how the file was
        /// physically written.
        /// </remarks>
        public const string DateCreated = Prefix + "date_created";

        /// <summary>
        /// When the file was last opened for reading, from bytes 44-47 of the entry, in the ND date
        /// format.
        /// </summary>
        public const string LastDateOpenedForRead = Prefix + "last_read_date";

        /// <summary>
        /// When the file was last opened for writing, from bytes 48-51 of the entry, in the ND date
        /// format.
        /// </summary>
        public const string LastDateOpenedForWrite = Prefix + "last_write_date";

        /// <summary>
        /// The count of pages actually allocated to the file, from bytes 52-55 of the entry.
        /// </summary>
        /// <remarks>
        /// A page is 1024 words (2048 bytes). This counts only the pages that exist on disk, so it
        /// falls short of the file's logical extent whenever the file is sparse. Compare it against
        /// <see cref="BytesInFile"/> to tell: if <c>BytesInFile / 2048</c> exceeds this value the
        /// file has holes, and <see cref="Holes"/> says where they are.
        /// </remarks>
        public const string PagesInFile = Prefix + "pages_in_file";

        /// <summary>
        /// The file's length in bytes, spanning its whole logical extent.
        /// </summary>
        /// <remarks>
        /// Stored at bytes 56-59 of the entry as the length minus one, so the parser adds one back
        /// and the writer subtracts one again. For a sparse file this reaches past the last
        /// allocated page; see <see cref="PagesInFile"/> and <see cref="Holes"/>.
        /// </remarks>
        public const string BytesInFile = Prefix + "bytes_in_file";

        /// <summary>
        /// The old, wrong name for byte 32 of the entry. Read only, from exports made before
        /// December 2026; never written.
        /// </summary>
        /// <remarks>
        /// Byte 32 is not a file type code: it is the main-directory index of the last reserving user
        /// (NDInsight SINTRAN/Filesystem/on-disk-format/object-entry.md section 4.4, from
        /// ND-860228-2 appendix C and ND-30.003.007 appendix F.6). The entry class named the codes
        /// 0 DATA, 1 PROG, 2 SYMB, 3 TEXT, but no ND manual has a type code anywhere in the entry,
        /// and byte 32 is 0 on all 293 entries of a real pack across PROG, SYMB, BPUN and DATA
        /// files. The file's type is the <see cref="Type"/> text. The byte is now written as
        /// <see cref="ReservingUserDirectoryIndex"/>.
        /// </remarks>
        public const string FileType = Prefix + "file_type";

        /// <summary>
        /// Ascending logical page indices of a file's sparse holes, as an <c>int[]</c>. Empty when
        /// the file is solid; absent when the holes were not determined.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Nothing else in the sidecar says WHERE the holes are. <see cref="PagesInFile"/> and
        /// <see cref="BytesInFile"/> together reveal THAT a file is sparse - if
        /// <c>BytesInFile / 2048</c> exceeds <c>PagesInFile</c> there must be holes - but not their
        /// positions. Without this a sparse file copied out to a host and back returns with a
        /// different layout from the one it left with.
        /// </para>
        /// <para>
        /// It also preserves a distinction the file contents cannot carry: a hole and a page of
        /// genuine zeros read back identically, but they are not the same thing on disk.
        /// </para>
        /// <para>
        /// Restored on write. A plain write stores every page, zero pages too, because FLOMON cannot
        /// load a file with holes and the ND-made TPE floppy 210523I01-XX-01D stores its zero pages
        /// (measured on nd100x). A write with properties that carry this list makes a hole at each
        /// listed page that is all zeros, and at no other page.
        /// </para>
        /// </remarks>
        public const string Holes = Prefix + "holes";

        // UserEntry properties (for user metadata files)

        /// <summary>
        /// The user entry's flags byte, byte 0 of the on-disk entry, taken whole.
        /// </summary>
        /// <remarks>
        /// Bit 7 marks the entry as used and bit 0 marks it as a user entry rather than an object
        /// entry, so a valid entry has both bits of <c>0x81</c> set. Any other bit is unknown to the
        /// entry class and is preserved rather than interpreted, which is why the whole byte travels
        /// in this property.
        /// </remarks>
        public const string UserFlags = Prefix + "user_flags";

        /// <summary>
        /// How many times the user has logged in, from byte 1 of the user entry.
        /// </summary>
        /// <remarks>
        /// A single byte, and the login recorder stops incrementing it at 255 rather than wrapping.
        /// </remarks>
        public const string EnterCount = Prefix + "enter_count";

        /// <summary>
        /// The user's 16-bit password value, from bytes 18-19 of the user entry.
        /// </summary>
        /// <remarks>
        /// The password is checked by comparing this value directly, so it is the stored form and
        /// not a modern hash. It is carried so a user entry survives a copy unchanged.
        /// </remarks>
        public const string Password = Prefix + "password";

        /// <summary>
        /// When the user was created, from bytes 20-23 of the user entry, in the ND date format.
        /// </summary>
        /// <remarks>
        /// This is the user's own creation date and is a separate key from
        /// <see cref="DateCreated"/>, which belongs to a file, so both can sit in one bag without
        /// colliding.
        /// </remarks>
        public const string UserDateCreated = Prefix + "user_date_created";

        /// <summary>
        /// When the user last logged in, from bytes 24-27 of the user entry, in the ND date format.
        /// </summary>
        public const string LastDateEntered = Prefix + "last_entered";

        /// <summary>
        /// The user's page quota, from bytes 28-31 of the user entry.
        /// </summary>
        /// <remarks>
        /// A page is 1024 words (2048 bytes). The user is over quota once
        /// <see cref="PagesUsed"/> passes this value.
        /// </remarks>
        public const string PagesReserved = Prefix + "pages_reserved";

        /// <summary>
        /// The pages the user currently occupies, from bytes 32-35 of the user entry.
        /// </summary>
        /// <remarks>
        /// Measured in the same 1024-word (2048-byte) pages as <see cref="PagesReserved"/>; the
        /// difference between the two is the user's remaining allowance.
        /// </remarks>
        public const string PagesUsed = Prefix + "pages_used";

        /// <summary>
        /// The user's directory index, byte 36 of the user entry.
        /// </summary>
        /// <remarks>
        /// It selects which directory the user belongs to on a pack that carries more than one.
        /// </remarks>
        public const string DirectoryIndex = Prefix + "directory_index";

        /// <summary>
        /// The access word given to files this user creates, from bytes 40-41 of the user entry.
        /// </summary>
        /// <remarks>
        /// It has the same three-tier layout as <see cref="AccessBits"/>. A new entry starts at
        /// <c>0x4FF</c>. Bytes 38-39 of the entry are unused, and this field's position at 40 was
        /// verified against real images.
        /// </remarks>
        public const string DefaultFileAccess = Prefix + "default_file_access";

        // Friend list (stored as JSON array)

        /// <summary>
        /// The user's friend list by name, with each friend's rights in SINTRAN letters, for example
        /// <c>GUEST=RWA,OPER=R</c>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The user entry holds eight friend slots of two bytes each at bytes 48-63: bit 15 in use,
        /// bits 12-8 D C A W R, bits 7-0 the friend's user index. Only the slots in use are written,
        /// as <c>NAME=LETTERS</c> separated by commas; the letters are R W A C D in that order, or
        /// <c>N</c> for none (the letters of @SET-FRIEND-ACCESS, SINTRAN III Reference Manual
        /// ND-60.128.5). The name is the friend's user name on the pack the entry was read from.
        /// </para>
        /// <para>
        /// A .xat file names users by name, never only by a number that depends on the order users
        /// were created (owner's decision, 2026-12-01). The numbers are kept in
        /// <see cref="FriendsOriginal"/>. A friend whose user index has no user on the pack is
        /// written with its index in place of the name (<c>12=RWA</c>).
        /// </para>
        /// <para>
        /// Exports made before December 2026 hold <c>index:bits</c> pairs here instead (the form now
        /// in <see cref="FriendsOriginal"/>); the import tells the two apart by the <c>=</c> and
        /// still reads the old form. On import a name is turned back into the user index it has on
        /// the target pack; a name that is not a user there fails the import by name. Reading the
        /// string back always yields eight slots with the unused ones cleared.
        /// </para>
        /// <para>
        /// The friend order is not preserved: entries are packed from the first slot on the way
        /// back in, so a friend that sat in slot 5 can return in slot 0.
        /// </para>
        /// </remarks>
        public const string Friends = Prefix + "friends";

        /// <summary>
        /// The user's friend list as the numbers stored on the pack: <c>index:bits</c> pairs,
        /// separated by commas, the form <see cref="Friends"/> held before December 2026.
        /// </summary>
        /// <remarks>
        /// <c>index</c> is the friend's user index (bits 7-0 of the slot word) and <c>bits</c> the
        /// whole 16-bit slot word in decimal: bit 15 in use, bits 12-8 D C A W R, bits 7-0 the index
        /// again. Kept for completeness; the user index depends on the order users were created on
        /// that pack, so it means nothing on another pack. <see cref="Friends"/>, by name, is what an
        /// import reads first.
        /// </remarks>
        public const string FriendsOriginal = Prefix + "friends_original";

        // Computed/derived properties

        /// <summary>
        /// The readable rendering of <see cref="AccessBits"/>.
        /// </summary>
        /// <remarks>
        /// Written in SINTRAN's own form <c>PUBLIC,FRIEND,OWN</c>, each field N (none) or the letters
        /// R W A C D, for example <c>R,RWA,RWACD</c> for 0x04FF (<c>SintranAccessForm.FormatAccessTriple</c>).
        /// Derived on export for readability; <see cref="AccessBits"/> is what is read back. Exports
        /// made before December 2026 hold <c>Own:DLXAWR Friend:DLXAWR Public:DLXAWR</c> instead, from
        /// a wrong six-bit layout.
        /// </remarks>
        public const string AccessPermissionString = Prefix + "access_string";

        /// <summary>
        /// The readable rendering of <see cref="FileTypeFlags"/>.
        /// </summary>
        /// <remarks>
        /// A comma-separated list of the flag names that are set, such as <c>Indexed</c>, or
        /// <c>Standard file</c> when none are. Derived on export for readability;
        /// <see cref="FileTypeFlags"/> is what is read back.
        /// </remarks>
        public const string FileTypeString = Prefix + "file_type_string";

        /// <summary>
        /// Whether the file sits in a version chain, as a <c>bool</c>.
        /// </summary>
        /// <remarks>
        /// True when either <see cref="ObjectEntryNextVersion"/> or
        /// <see cref="ObjectEntryPrevVersion"/> is non-zero. Derived on export and never read back,
        /// since the links it summarises are themselves never restored.
        /// </remarks>
        public const string IsVersioned = Prefix + "is_versioned";

        /// <summary>
        /// Intended to count the versions in a file's version chain.
        /// </summary>
        /// <remarks>
        /// Nothing writes this key and nothing reads it. What value it would hold, and whether it
        /// would count the whole chain or only the versions after this one, is UNKNOWN - not
        /// determined from the code. It appears only in the list returned by
        /// <see cref="GetAllKeys"/>.
        /// </remarks>
        public const string VersionCount = Prefix + "version_count";

        /// <summary>
        /// Whether the file is stored with even parity in bit 7 on SINTRAN, as a <c>bool</c>; on
        /// the host the copy is kept without it.
        /// </summary>
        /// <remarks>
        /// <para>
        /// SINTRAN stores text with even parity in bit 7 of every byte: bit 7 is set when the low
        /// seven bits hold an odd number of ones, so every byte has an even number of ones.
        /// <c>true</c> means the host copy beside this .xat had that bit taken off when it was
        /// copied out of an NDFS disk image, so a host program reads plain 7-bit text; a copy back
        /// into an NDFS image puts the bit back on every byte. <c>false</c> or missing means the
        /// bytes on the host are the bytes on the pack.
        /// </para>
        /// <para>
        /// Written only by a copy-out that was asked to take the parity off (an option, off by
        /// default, <c>FileCopyOptions.StripTextParity</c>). A file where not every byte has even
        /// parity is never changed and gets no <c>true</c> here; the copy says so in its result. Not
        /// a field of the object entry: SINTRAN keeps no such flag, the parity is in the bytes
        /// themselves. The NDFS driver names this key as its
        /// <c>FileSystemCapabilities.TextParityKey</c>.
        /// </para>
        /// </remarks>
        public const string Parity = Prefix + "parity";

        /// <summary>
        /// The host's own time of creation of the file, in Unix seconds (a JSON number).
        /// </summary>
        /// <remarks>
        /// Written by ndmonlib beside the SINTRAN dates, which are 30 years back. Not a field of the
        /// object entry: a disk image has no place for it, and nothing here writes it. A copy from
        /// one host folder to another keeps it in the side file.
        /// </remarks>
        public const string HostCreated = Prefix + "host_created";

        /// <summary>
        /// The host's own time of the last write of the file that SINTRAN knows about, in Unix
        /// seconds (a JSON number). See <see cref="HostCreated"/>.
        /// </summary>
        public const string HostWritten = Prefix + "host_written";

        /// <summary>
        /// Checks if a property key is an NDFS-specific key.
        /// </summary>
        /// <param name="key">
        /// The property name to test. A null <paramref name="key"/> is accepted and reported as not
        /// an NDFS key.
        /// </param>
        /// <returns>
        /// <c>true</c> when <paramref name="key"/> starts with the NDFS prefix, otherwise
        /// <c>false</c>.
        /// </returns>
        public static bool IsNdfsProperty(string key)
        {
            return key != null && key.StartsWith(Prefix);
        }

        /// <summary>
        /// Gets all NDFS property keys.
        /// </summary>
        /// <returns>
        /// A new array holding every key this class defines, in a fresh array on each call so a
        /// caller may sort or otherwise modify it.
        /// </returns>
        public static string[] GetAllKeys()
        {
            return new[]
            {
                Header, ObjectIndex, ObjectName, Type, UserName, UserIndex,
                ObjectEntryNextVersion, ObjectEntryPrevVersion, AccessBits,
                FileTypeFlags, DeviceNumber, UserIndexOfReservingUser, ReservingUserDirectoryIndex,
                CurrentOpenCount, TotalOpenCount, DateCreated,
                LastDateOpenedForRead, LastDateOpenedForWrite,
                PagesInFile, BytesInFile, Holes,
                UserFlags, EnterCount, Password, UserDateCreated,
                LastDateEntered, PagesReserved, PagesUsed,
                DirectoryIndex, DefaultFileAccess, Friends, FriendsOriginal, ReservingUserName,
                AccessPermissionString, FileTypeString, IsVersioned, VersionCount, Parity,
                HostCreated, HostWritten
            };
        }
    }
}
