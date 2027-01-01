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
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.FileSystems
{
    // Listing a directory, also a damaged one.
    //
    // A name does not always lead to its entry: two entries can have the same name, as capitals make no difference, and an entry can
    // be in the chain of another hash than that of its name. AmigaDOS finds neither. The path of such an entry has the number of its
    // header block too: Notes{882}. The block stays the same when other files are deleted.
    public sealed partial class AmigaDosFileSystem
    {
        private sealed class FolderEntry
        {
            public required uint Block { get; init; }

            public required byte[] Header { get; init; }

            public required string Name { get; init; }

            public required bool FoundByName { get; init; } // it is the one its name leads to

            public string PathName { get; set; } = string.Empty;
        }

        /// <inheritdoc/>
        /// <remarks>
        /// Of a damaged directory the entries that can be read are given; <see cref="GetDirectoryDamage"/> says what is missing. The path
        /// of an entry that its name does not lead to ends with the number of its block, as in "/Notes{882}".
        /// </remarks>
        public DirectoryEntry[] ListDirectory(string path) => ListDirectory(path, new List<string>());

        /// <inheritdoc/>
        public string[] GetDirectoryDamage(string path)
        {
            List<string> damage = new List<string>();
            ListDirectory(path, damage);
            return damage.ToArray();
        }

        private DirectoryEntry[] ListDirectory(string path, List<string> damage)
        {
            string[] parts = Split(path);
            List<uint> above = new List<uint>();
            uint block = Find(parts, parts.Length, above);
            if (block != 0)
            {
                block = Enter(block, above);
            }

            if (block == 0 || !IsDirectory(KindOf(ReadHeader(block))))
            {
                throw new DirectoryNotFoundException("There is no such directory: " + path);
            }

            string folder = "/" + string.Join('/', parts);
            List<FolderEntry> found = ReadFolder(block, above, damage);
            List<DirectoryEntry> entries = new List<DirectoryEntry>(found.Count);
            for (int i = 0; i < found.Count; i++)
            {
                try
                {
                    FileMetadata metadata = Describe(found[i].Block, found[i].Header, folder, found[i].PathName);
                    entries.Add(new DirectoryEntry { Name = metadata.Name, Metadata = metadata });
                }
                catch (InvalidDataException e)
                {
                    damage.Add($"{found[i].Name} is not listed: {e.Message}"); // a link to nothing, for example
                }
            }

            return entries.ToArray();
        }

        // Follows a link to a directory on the way down and remembers the directories passed. They start again after a link: what
        // is above the link is not above the directory it stands for.
        private uint Enter(uint block, List<uint>? above)
        {
            uint real = FollowLink(block);
            if (real != block)
            {
                above?.Clear();
            }

            above?.Add(real);
            return real;
        }

        // The entries of a directory that can be read, in the order of the hash table. The checksums are not checked, so that a wrong
        // one does not hide the entries after it; reading the file itself does check. In above are the directories this one is in and
        // itself: listed again inside, a program that walks the tree would never come to the end.
        private List<FolderEntry> ReadFolder(uint directory, List<uint>? above, List<string> damage)
        {
            byte[] table = ReadHeader(directory);
            List<FolderEntry> entries = new List<FolderEntry>();
            HashSet<uint> seen = new HashSet<uint>();
            for (int i = 0; i < TableSize; i++)
            {
                int first = entries.Count;
                uint block = Get(table, TableAt + 4 * i);
                while (block != 0)
                {
                    string problem = ReadEntry(block, directory, above, seen, out byte[] header);
                    if (problem.Length != 0)
                    {
                        damage.Add(problem);
                        break; // where the chain goes on is not known
                    }

                    string name = NameOf(header);
                    bool isFirst = name.Length != 0 && Hash(name) == i;
                    for (int k = first; isFirst && k < entries.Count; k++)
                    {
                        isFirst = !SameName(entries[k].Name, name);
                    }

                    entries.Add(new FolderEntry { Block = block, Header = header, Name = name, FoundByName = isFirst });
                    block = Get(header, HashChainAt);
                }
            }

            for (int i = 0; i < entries.Count; i++)
            {
                FolderEntry entry = entries[i];
                bool plain = entry.FoundByName && FindNumbered(entries, entry.Name) == 0;
                entry.PathName = plain ? entry.Name : entry.Name + "{" + entry.Block.ToString(CultureInfo.InvariantCulture) + "}";
            }

            return entries;
        }

        // Gives what is wrong with an entry, or an empty text.
        private string ReadEntry(uint block, uint directory, List<uint>? above, HashSet<uint> seen, out byte[] header)
        {
            header = Array.Empty<byte>();
            if (block == _root || block == directory || (above != null && above.Contains(block)))
            {
                return $"Block {block} is listed as a directory in itself";
            }

            if (!seen.Add(block))
            {
                return $"Block {block} is listed twice";
            }

            return TryReadHeader(block, checkSum: false, out header)
                ? string.Empty
                : $"Block {block} should hold a file or directory, and it does not; what comes after it is not known";
        }

        // The entry for a name such as Notes{882}, and 0 when there is none. It is also given when its plain name leads to it: that can be
        // so since the first file of that name was deleted, and the paths of a list must stay good.
        private uint FindNumbered(List<FolderEntry> entries, string text)
        {
            if (!HasNumber(text, out string name, out uint number))
            {
                return 0;
            }

            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].Block == number && SameName(entries[i].Name, name))
                {
                    return number;
                }
            }

            return 0;
        }

        private static bool HasNumber(string text, out string name, out uint number)
        {
            int open = text.LastIndexOf('{');
            number = 0;
            name = open < 0 ? text : text.Substring(0, open);
            return open >= 0 && text[^1] == '}' && uint.TryParse(text.AsSpan(open + 1, text.Length - open - 2), NumberStyles.None, CultureInfo.InvariantCulture, out number);
        }

        // The entry block in a directory for the last part of a path; 0 when there is none.
        private uint FindIn(uint directory, string name)
        {
            byte[] table = ReadHeader(directory);
            if (HasNumber(name, out _, out _))
            {
                uint numbered = FindNumbered(ReadFolder(directory, null, new List<string>()), name);
                if (numbered != 0)
                {
                    return numbered;
                }
            }

            uint block = Get(table, TableAt + 4 * Hash(name));
            for (uint steps = 0; block != 0 && block != _root; steps++)
            {
                byte[] entry = ReadHeader(block, checkSum: false); // as in the list; who uses the entry checks it
                if (SameName(NameOf(entry), name))
                {
                    return block;
                }

                StopLoop(steps);
                block = Get(entry, HashChainAt);
            }

            return 0;
        }

        // Before an entry goes in a chain: every block of it must be right, as some are written again with a new checksum.
        private void CheckChain(uint directory, string name)
        {
            uint block = Get(ReadHeader(directory), TableAt + 4 * Hash(name));
            for (uint steps = 0; block != 0; steps++)
            {
                if (block == _root || block == directory)
                {
                    throw new InvalidDataException($"The disk is damaged: block {block} is listed as a directory in itself");
                }

                StopLoop(steps);
                block = Get(ReadHeader(block), HashChainAt);
            }
        }

        // Finds what points to an entry: the directory or the entry before it in the chain, and where in that block. The chain of its
        // name is looked at first; an entry can also be in another one.
        private uint FindBefore(uint directory, uint block, byte[] entry, out int at)
        {
            byte[] table = ReadHeader(directory);
            int own = Hash(NameOf(entry));
            for (int i = -1; i < TableSize; i++)
            {
                uint before = directory;
                at = TableAt + 4 * (i < 0 ? own : i);
                uint next = Get(table, at);
                for (uint steps = 0; next != 0 && next != _root && steps <= _blocks; steps++)
                {
                    if (next == block)
                    {
                        return before;
                    }

                    if (!TryReadHeader(next, checkSum: true, out byte[] data))
                    {
                        break;
                    }

                    before = next;
                    at = HashChainAt;
                    next = Get(data, at);
                }
            }

            throw new InvalidDataException($"The disk is damaged: block {block} is not in the chain of its directory");
        }
    }
}
