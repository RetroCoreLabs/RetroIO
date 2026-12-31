//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.FileSystems
{
    /// <summary>
    /// Reads a copy of the install tape of Amiga Unix: a folder with one file for each tape file, and <c>index.tape</c>, which lists
    /// them in the order of the tape.
    /// </summary>
    /// <remarks>
    /// The rules for <c>index.tape</c> are those of WinUAE, which uses such a folder as a tape (scsitape.cpp): one name on a line,
    /// and an empty line for one more file mark, with no file. The files are cpio archives. One is opened when its folder is.
    /// </remarks>
    internal sealed class AmigaUnixTape : IDisposable
    {
        /// <summary>
        /// The name of the file with the list.
        /// </summary>
        internal const string IndexName = "index.tape";

        private const int LongestIndex = 65536;

        private readonly string _folder;
        private readonly List<Stream> _open = new List<Stream>();

        /// <summary>
        /// Reads the list.
        /// </summary>
        /// <param name="index">
        /// The contents of <c>index.tape</c>.
        /// </param>
        /// <param name="folder">
        /// The folder on this computer with the tape files.
        /// </param>
        /// <exception cref="InvalidDataException">
        /// Thrown when it is not such a list.
        /// </exception>
        internal AmigaUnixTape(Stream index, string folder)
        {
            byte[] text = new byte[Math.Min(index.Length, LongestIndex)];
            index.Position = 0;
            index.ReadExactly(text);
            if (index.Length > LongestIndex || !IsList(text))
            {
                throw new InvalidDataException("This is not a list of tape files");
            }

            _folder = folder;
            string[] lines = Encoding.Latin1.GetString(text).Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string name = lines[i].Trim();
                if (name.Length != 0)
                {
                    Part part = new Part(name);
                    Parts.Add(part);
                    Root.Add(name, new TreeNode { Mode = UnixFileProperties.TypeDirectory << 12, Links = 1, Fill = node => Open(part, node) });
                }
            }
        }

        /// <summary>
        /// The folder with a folder for each tape file.
        /// </summary>
        internal TreeNode Root { get; } = new TreeNode { Mode = UnixFileProperties.TypeDirectory << 12, Links = 1 };

        /// <summary>
        /// The tape files in the order of the tape.
        /// </summary>
        internal List<Part> Parts { get; } = new List<Part>();

        /// <summary>
        /// Says whether data can be a list of names: text, with something on at least one line.
        /// </summary>
        /// <param name="data">
        /// The data, or the start of it.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when it can.
        /// </returns>
        internal static bool IsList(ReadOnlySpan<byte> data)
        {
            bool found = false;
            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] < ' ' && data[i] is not ((byte)'\r' or (byte)'\n'))
                {
                    return false;
                }

                found |= data[i] > ' ';
            }

            return found;
        }

        /// <summary>
        /// Closes the tape files.
        /// </summary>
        public void Dispose()
        {
            for (int i = 0; i < _open.Count; i++)
            {
                _open[i].Dispose();
            }

            _open.Clear();
        }

        private void Open(Part part, TreeNode node)
        {
            try
            {
                // Only a file beside the list is opened, whatever the list says.
                if (part.Name is "." or ".." || part.Name.AsSpan().IndexOfAny('/', '\\', ':') >= 0)
                {
                    throw new InvalidDataException("this is not the name of a file beside " + IndexName);
                }

                string path = Path.Combine(_folder, part.Name);
                if (!File.Exists(path))
                {
                    throw new InvalidDataException("this tape file is not beside " + IndexName);
                }

                CpioArchive archive = Read(path);
                part.State = archive.Damage.Length == 0 ? archive.Count + " files and folders" : archive.Damage;
                part.IsDamaged = archive.Damage.Length != 0;
                for (int i = 0; i < archive.Root.Names.Count; i++)
                {
                    node.Add(archive.Root.Names[i], archive.Root.Children[i]);
                }
            }
            catch (Exception problem) when (problem is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                part.State = problem.Message;
                part.IsDamaged = true;
                throw;
            }
        }

        // A packed archive is in memory after it is opened. One that is not packed is read from its file each time.
        private CpioArchive Read(string path)
        {
            FileStream file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            bool keep = false;
            try
            {
                CpioArchive archive = new CpioArchive(file);
                keep = !archive.IsPacked;
                return archive;
            }
            finally
            {
                if (keep)
                {
                    _open.Add(file);
                }
                else
                {
                    file.Dispose();
                }
            }
        }

        /// <summary>
        /// A tape file.
        /// </summary>
        /// <param name="name">
        /// Its name in the list.
        /// </param>
        internal sealed class Part(string name)
        {
            /// <summary>
            /// Its name in the list.
            /// </summary>
            internal string Name { get; } = name;

            /// <summary>
            /// What was found in it.
            /// </summary>
            internal string State { get; set; } = "not opened yet";

            /// <summary>
            /// Whether it cannot be read, or not all of it.
            /// </summary>
            internal bool IsDamaged { get; set; }
        }
    }
}
