//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// The five rights one level of a file can grant, with the same bit values as SINTRAN III uses
    /// inside its access word (read 1, write 2, append 4, common 8, directory 16).
    /// </summary>
    [Flags]
    public enum FileRightBits : byte
    {
        /// <summary>
        /// No rights at all.
        /// </summary>
        None = 0,

        /// <summary>
        /// May read the file.
        /// </summary>
        Read = 1 << 0,

        /// <summary>
        /// May change and overwrite the file.
        /// </summary>
        Write = 1 << 1,

        /// <summary>
        /// May add to the end of the file only.
        /// </summary>
        Append = 1 << 2,

        /// <summary>
        /// SINTRAN common access: several users may have the file open at once. It is stored and shown
        /// but not enforced (see BUGS.md), because what it does on a real machine is not measured.
        /// </summary>
        Common = 1 << 3,

        /// <summary>
        /// Directory access: may create, delete, rename and change the rights of the file.
        /// </summary>
        Directory = 1 << 4,

        /// <summary>
        /// All five rights.
        /// </summary>
        All = Read | Write | Append | Common | Directory,
    }

    /// <summary>
    /// Which of the three levels of a file applies to a caller.
    /// </summary>
    public enum FileRightsLevel : byte
    {
        /// <summary>
        /// The caller is the owner of the file: the user who created it.
        /// </summary>
        Owner = 0,

        /// <summary>
        /// The caller is on the owner's friend list.
        /// </summary>
        Friend = 1,

        /// <summary>
        /// Anybody else (SINTRAN calls this level public).
        /// </summary>
        Other = 2,
    }

    /// <summary>
    /// The kinds of work a rights check is asked about.
    /// </summary>
    public enum FileOperation : byte
    {
        /// <summary>
        /// Read the file, or list the folder.
        /// </summary>
        Read = 0,

        /// <summary>
        /// Change bytes inside the file without replacing it.
        /// </summary>
        Write = 1,

        /// <summary>
        /// Add bytes at the end of the file.
        /// </summary>
        Append = 2,

        /// <summary>
        /// Replace the whole file (save over it, or cut it to zero length).
        /// </summary>
        Overwrite = 3,

        /// <summary>
        /// Create a new file or folder inside this folder.
        /// </summary>
        Create = 4,

        /// <summary>
        /// Delete the file.
        /// </summary>
        Delete = 5,

        /// <summary>
        /// Rename or move the file.
        /// </summary>
        Rename = 6,

        /// <summary>
        /// Change the rights of the file.
        /// </summary>
        ChangeRights = 7,
    }

    /// <summary>
    /// The rights word of one file or folder: three levels of five rights each, laid out as SINTRAN
    /// III lays out the access word of an object entry (owner in bits 0-4, friend in bits 5-9, other
    /// in bits 10-14), plus a lock in bit 15 taken from the Acorn L flag. A locked file cannot be
    /// deleted, renamed or saved over.
    /// </summary>
    public readonly struct FileRights : IEquatable<FileRights>
    {
        /// <summary>
        /// The property key the rights word is stored under, beside the file.
        /// </summary>
        public const string PropertyKey = "rights";

        /// <summary>
        /// The property key the owner (the user ID of whoever created the file) is stored under.
        /// </summary>
        public const string OwnerPropertyKey = "rights.owner";

        /// <summary>
        /// Where the owner level starts in the word.
        /// </summary>
        public const int OwnerShift = 0;

        /// <summary>
        /// Where the friend level starts in the word.
        /// </summary>
        public const int FriendShift = 5;

        /// <summary>
        /// Where the other (public) level starts in the word.
        /// </summary>
        public const int OtherShift = 10;

        /// <summary>
        /// The lock bit.
        /// </summary>
        public const ushort LockBit = 0x8000;

        /// <summary>
        /// The rights SINTRAN III gives a new file (ND-60.128.5, page 256): other read, friend read,
        /// write and append, owner everything. A file with no stored rights gets these once checking
        /// is on.
        /// </summary>
        public static readonly FileRights SintranDefault = Pack(
            FileRightBits.All,
            FileRightBits.Read | FileRightBits.Write | FileRightBits.Append,
            FileRightBits.Read,
            false);

        /// <summary>
        /// Makes a rights value from the raw word.
        /// </summary>
        /// <param name="word">
        /// The 16-bit word as stored.
        /// </param>
        public FileRights(ushort word)
        {
            Word = word;
        }

        /// <summary>
        /// The raw 16-bit word.
        /// </summary>
        public ushort Word { get; }

        /// <summary>
        /// What the owner may do.
        /// </summary>
        public FileRightBits Owner => (FileRightBits)((Word >> OwnerShift) & 0x1F);

        /// <summary>
        /// The most a friend of the owner may do; each friend's own mask is ANDed with this.
        /// </summary>
        public FileRightBits Friend => (FileRightBits)((Word >> FriendShift) & 0x1F);

        /// <summary>
        /// What anybody else may do.
        /// </summary>
        public FileRightBits Other => (FileRightBits)((Word >> OtherShift) & 0x1F);

        /// <summary>
        /// True when the file is locked against delete, rename and save-over.
        /// </summary>
        public bool IsLocked => (Word & LockBit) != 0;

        /// <summary>
        /// Packs three levels and a lock into one word.
        /// </summary>
        /// <param name="owner">
        /// What the owner may do.
        /// </param>
        /// <param name="friend">
        /// The most a friend may do.
        /// </param>
        /// <param name="other">
        /// What anybody else may do.
        /// </param>
        /// <param name="locked">
        /// True to lock the file.
        /// </param>
        /// <returns>
        /// The packed rights.
        /// </returns>
        public static FileRights Pack(FileRightBits owner, FileRightBits friend, FileRightBits other, bool locked)
        {
            int word = ((int)(owner & FileRightBits.All) << OwnerShift)
                | ((int)(friend & FileRightBits.All) << FriendShift)
                | ((int)(other & FileRightBits.All) << OtherShift);
            if (locked)
            {
                word |= LockBit;
            }

            return new FileRights((ushort)word);
        }

        /// <summary>
        /// The property key under which the Acorn (Econet) file server keeps its access byte. A file
        /// with that byte and no rights word of its own is checked with the byte mapped onto the word.
        /// </summary>
        public const string AcornAccessPropertyKey = "acorn.access";

        /// <summary>
        /// The property key under which a SINTRAN pack (the NDFS driver) gives a file's access word.
        /// That word has the same layout as this rights word (own bits 0-4, friend 5-9, public 10-14;
        /// bit 15 unused), so a file on a pack is checked with its own access word, unchanged.
        /// </summary>
        public const string SintranAccessPropertyKey = "ndfs.access_bits";

        /// <summary>
        /// Reads a stored rights or access word, whatever number type the storage gave it back as.
        /// </summary>
        /// <param name="value">
        /// The stored value: a whole number, a double from a JSON store, or text.
        /// </param>
        /// <param name="word">
        /// Receives the word, or 0.
        /// </param>
        /// <returns>
        /// True when the value is a number from 0 to 65535.
        /// </returns>
        public static bool TryReadWord(object? value, out ushort word)
        {
            switch (value)
            {
                case ushort u16:
                    word = u16;
                    return true;
                case int i32 when i32 >= 0 && i32 <= ushort.MaxValue:
                    word = (ushort)i32;
                    return true;
                case long i64 when i64 >= 0 && i64 <= ushort.MaxValue:
                    word = (ushort)i64;
                    return true;
                case uint u32 when u32 <= ushort.MaxValue:
                    word = (ushort)u32;
                    return true;
                case short i16 when i16 >= 0:
                    word = (ushort)i16;
                    return true;
                case double number when number >= 0 && number <= ushort.MaxValue:
                    // A JSON property store may give a number back as a double.
                    word = (ushort)number;
                    return true;
                case string text when ushort.TryParse(text, out ushort parsed):
                    word = parsed;
                    return true;
                default:
                    word = 0;
                    return false;
            }
        }

        /// <summary>
        /// Reads a SINTRAN access word as rights. The layouts are the same; bit 15 is not used by
        /// SINTRAN and is dropped, so a word from a pack is never locked.
        /// </summary>
        /// <param name="accessWord">
        /// The access word from the object entry (bytes 26-27).
        /// </param>
        /// <returns>
        /// The rights word.
        /// </returns>
        public static FileRights FromSintranAccess(ushort accessWord)
        {
            return new FileRights((ushort)(accessWord & 0x7FFF));
        }

        /// <summary>
        /// Maps an Acorn access byte onto the rights word (Acorn Econet Level 2/3 user guide, pages
        /// 14-15 and 24-26). Owner R and W go to owner read and write, public r and w to other read
        /// and write; Acorn write means write anywhere, so it also gives append. L is the lock. The
        /// owner always has D, because on an Acorn the owner may delete and set the access of its own
        /// objects; public never has D. On a folder R and W mean nothing on an Acorn: the owner gets
        /// everything there (create, delete, list) and everybody else may list it. Acorn has no
        /// friends, so the friend level is empty. Bits of the byte: owner R 0x01, owner W 0x02,
        /// L 0x04, public r 0x10, public w 0x20.
        /// </summary>
        /// <param name="access">
        /// The Acorn access byte.
        /// </param>
        /// <param name="isDirectory">
        /// True when the object is a folder.
        /// </param>
        /// <returns>
        /// The rights word.
        /// </returns>
        public static FileRights FromAcornAccess(byte access, bool isDirectory)
        {
            bool locked = (access & 0x04) != 0;
            if (isDirectory)
            {
                return Pack(FileRightBits.All, FileRightBits.None, FileRightBits.Read, locked);
            }

            FileRightBits owner = FileRightBits.Directory | AcornHalf((access & 0x01) != 0, (access & 0x02) != 0);
            FileRightBits other = AcornHalf((access & 0x10) != 0, (access & 0x20) != 0);
            return Pack(owner, FileRightBits.None, other, locked);
        }

        /// <summary>
        /// Puts an Acorn access byte into an existing word: the owner and other read, write and append
        /// rights and the lock come from the byte (as in <see cref="FromAcornAccess"/>), while the friend
        /// level and the common and directory rights stay as they are.
        /// </summary>
        /// <param name="access">
        /// The Acorn access byte.
        /// </param>
        /// <returns>
        /// The changed word.
        /// </returns>
        public FileRights WithAcornAccess(byte access)
        {
            const FileRightBits kept = FileRightBits.Common | FileRightBits.Directory;
            FileRightBits owner = (Owner & kept) | AcornHalf((access & 0x01) != 0, (access & 0x02) != 0);
            FileRightBits other = (Other & kept) | AcornHalf((access & 0x10) != 0, (access & 0x20) != 0);
            return Pack(owner, Friend, other, (access & 0x04) != 0);
        }

        /// <summary>
        /// One half of an Acorn access byte as rights.
        /// </summary>
        private static FileRightBits AcornHalf(bool read, bool write)
        {
            FileRightBits bits = FileRightBits.None;
            if (read)
            {
                bits |= FileRightBits.Read;
            }

            if (write)
            {
                bits |= FileRightBits.Write | FileRightBits.Append;
            }

            return bits;
        }

        /// <summary>
        /// The rights a caller at the given level actually has. A friend gets its own mask from the
        /// owner's friend list ANDed with the friend level of the file (ND-60.128.5, page 260).
        /// </summary>
        /// <param name="level">
        /// Which level the caller is at.
        /// </param>
        /// <param name="friendMask">
        /// The caller's mask on the owner's friend list; only used for <see cref="FileRightsLevel.Friend"/>.
        /// </param>
        /// <returns>
        /// The rights that apply.
        /// </returns>
        public FileRightBits EffectiveFor(FileRightsLevel level, FileRightBits friendMask)
        {
            if (level == FileRightsLevel.Owner)
            {
                return Owner;
            }

            if (level == FileRightsLevel.Friend)
            {
                return Friend & friendMask;
            }

            return Other;
        }

        /// <summary>
        /// Says whether a caller at the given level may do the given work. Write needs W; append needs
        /// W or A; save-over needs W and no lock; create, delete and rename need D (delete and rename
        /// also no lock); changing rights needs D, and works on a locked file so the lock can be
        /// taken off. Common access is not checked here.
        /// </summary>
        /// <param name="level">
        /// Which level the caller is at.
        /// </param>
        /// <param name="friendMask">
        /// The caller's mask on the owner's friend list; only used for <see cref="FileRightsLevel.Friend"/>.
        /// </param>
        /// <param name="operation">
        /// The work asked for.
        /// </param>
        /// <returns>
        /// True when it is allowed.
        /// </returns>
        public bool Allows(FileRightsLevel level, FileRightBits friendMask, FileOperation operation)
        {
            return AllowsBits(EffectiveFor(level, friendMask), operation);
        }

        /// <summary>
        /// Says whether a caller that has the given letters may do the given work on this file, with the
        /// same rules as <see cref="Allows"/> (the lock of this word still applies). Used where the letters
        /// are added up from several parts (owner, other and grants) instead of one level.
        /// </summary>
        /// <param name="have">
        /// The letters the caller has.
        /// </param>
        /// <param name="operation">
        /// The work asked for.
        /// </param>
        /// <returns>
        /// True when it is allowed.
        /// </returns>
        public bool AllowsBits(FileRightBits have, FileOperation operation)
        {
            switch (operation)
            {
                case FileOperation.Read:
                    return (have & FileRightBits.Read) != 0;
                case FileOperation.Write:
                    return (have & FileRightBits.Write) != 0;
                case FileOperation.Append:
                    return (have & (FileRightBits.Write | FileRightBits.Append)) != 0;
                case FileOperation.Overwrite:
                    return !IsLocked && (have & FileRightBits.Write) != 0;
                case FileOperation.Create:
                    return (have & FileRightBits.Directory) != 0;
                case FileOperation.Delete:
                case FileOperation.Rename:
                    return !IsLocked && (have & FileRightBits.Directory) != 0;
                case FileOperation.ChangeRights:
                    return (have & FileRightBits.Directory) != 0;
                default:
                    return false;
            }
        }

        /// <inheritdoc/>
        public bool Equals(FileRights other)
        {
            return Word == other.Word;
        }

        /// <inheritdoc/>
        public override bool Equals(object? obj)
        {
            return obj is FileRights other && Equals(other);
        }

        /// <inheritdoc/>
        public override int GetHashCode()
        {
            return Word;
        }
    }
}
