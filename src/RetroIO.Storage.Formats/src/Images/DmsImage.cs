//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using RetroIO.Storage.Formats.FileSystems;

namespace RetroIO.Storage.Formats.Images
{
    /// <summary>
    /// A floppy packed by the Disk Masher System of the Amiga (.dms): a header, and then the cylinders, each with a header of its own.
    /// </summary>
    /// <remarks>
    /// The layout was read from the source of xDMS 1.3.2 by Andre Rodrigues de la Rocha, which is in the public domain. Every cylinder has
    /// a checksum of the packed data and one of the unpacked data. There can also be texts between them: a banner, a description, and a
    /// boot block with advertising that does not belong to the disk. They are left out. New .dms files are not made.
    /// </remarks>
    public sealed class DmsImage
    {
        /// <summary>
        /// The length of the header of the file.
        /// </summary>
        public const int HeaderBytes = 56;

        private const int Cylinders = 80;
        private const int CylinderBytes = 2 * 11 * 512;
        private const int CylinderHeaderBytes = 20;
        private const int LongestText = 2048; // what is shorter than this and called a cylinder is a boot block with advertising
        private const int FilesNotDisk = 7;   // the kind of an archive with files, made by the program FMS

        // The flags in the header.
        private const int HasPassword = 2;
        private const int IsHighDensity = 16;
        private const int IsMsDos = 32;

        private readonly bool[] _whole;

        private DmsImage(byte[] sectors, bool[] whole, string[] damage)
        {
            Sectors = sectors;
            _whole = whole;
            Damage = damage;
        }

        /// <summary>
        /// Gets the sectors of the floppy, as they are in an .adf file. Those that could not be read are zeros.
        /// </summary>
        public byte[] Sectors { get; }

        /// <summary>
        /// Gets one sentence for each thing that is wrong, empty when the whole floppy was read.
        /// </summary>
        public string[] Damage { get; }

        /// <summary>
        /// Tells whether a cylinder was read.
        /// </summary>
        /// <param name="number">
        /// The number of the cylinder, 0 to 79. The boot block is in the first one.
        /// </param>
        /// <returns>
        /// <see langword="false"/> when it is not in the file or is damaged, and its sectors are zeros.
        /// </returns>
        public bool HasCylinder(int number) => _whole[number];

        /// <summary>
        /// Tells whether a file is a packed floppy of this kind.
        /// </summary>
        /// <param name="start">
        /// The start of the file, at least <see cref="HeaderBytes"/>.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when the header is right.
        /// </returns>
        public static bool HasHeader(ReadOnlySpan<byte> start)
        {
            return start.Length >= HeaderBytes && start.StartsWith("DMS!"u8) && Crc16.Of(start.Slice(4, 50)) == Word(start, 54);
        }

        /// <summary>
        /// Unpacks a floppy.
        /// </summary>
        /// <param name="file">
        /// The whole file.
        /// </param>
        /// <returns>
        /// The floppy. When a cylinder is damaged or missing the others are still there, and <see cref="Damage"/> says so.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// Thrown when it is no such file, has a password, or has nothing of an Amiga floppy in it.
        /// </exception>
        public static DmsImage Unpack(ReadOnlySpan<byte> file)
        {
            if (!HasHeader(file))
            {
                throw new InvalidDataException("Not a .dms file: the header is wrong");
            }

            int flags = Word(file, 10);
            if (Word(file, 50) == FilesNotDisk)
            {
                throw new InvalidDataException("This .dms file holds files and no floppy; it was made by the program FMS");
            }

            if ((flags & HasPassword) != 0)
            {
                throw new InvalidDataException("This .dms file has a password");
            }

            if ((flags & IsMsDos) != 0)
            {
                throw new InvalidDataException("This .dms file holds a floppy of MS-DOS");
            }

            int cylinderBytes = (flags & IsHighDensity) != 0 ? 2 * CylinderBytes : CylinderBytes;
            byte[] sectors = new byte[Cylinders * cylinderBytes];
            bool[] found = new bool[Cylinders];
            bool[] whole = new bool[Cylinders];
            List<string> damage = new List<string>();
            DmsUnpacker unpacker = new DmsUnpacker();
            int at = HeaderBytes;
            while (at + CylinderHeaderBytes <= file.Length && file.Slice(at).StartsWith("TR"u8)) // other bytes can follow the last one
            {
                ReadOnlySpan<byte> header = file.Slice(at, CylinderHeaderBytes);
                if (Crc16.Of(header.Slice(0, 18)) != Word(header, 18))
                {
                    damage.Add("The header after byte " + at + " is damaged; what comes after it is not known");
                    break;
                }

                int number = Word(header, 2);
                int size = Word(header, 10);
                at += CylinderHeaderBytes;
                int packedBytes = Math.Min(Word(header, 6), file.Length - at);
                if (number < Cylinders && size > LongestText)
                {
                    found[number] = true;
                    string problem = Read(header, file.Slice(at, packedBytes), unpacker, sectors.AsSpan(number * cylinderBytes, cylinderBytes));
                    whole[number] = problem.Length == 0;
                    if (problem.Length != 0)
                    {
                        damage.Add($"Cylinder {number} cannot be read: {problem}");
                    }
                }

                at += packedBytes;
            }

            AddMissing(found, damage);
            return new DmsImage(sectors, whole, damage.ToArray());
        }

        // Gives what is wrong with a cylinder, or an empty text.
        private static string Read(ReadOnlySpan<byte> header, ReadOnlySpan<byte> packed, DmsUnpacker unpacker, Span<byte> cylinder)
        {
            int size = Word(header, 10);
            string problem = packed.Length != Word(header, 6) ? "the file ends in the middle of it"
                : Crc16.Of(packed) != Word(header, 16) ? "the checksum of its packed data is wrong"
                : size > cylinder.Length ? $"it is {size} bytes long"
                : string.Empty;
            if (problem.Length != 0)
            {
                return problem;
            }

            try
            {
                byte[] data = unpacker.Unpack(packed, Word(header, 8), size, header[13], header[12]);
                ushort sum = 0;
                for (int i = 0; i < data.Length; i++)
                {
                    sum += data[i];
                }

                if (sum != Word(header, 14))
                {
                    return "its checksum is wrong";
                }

                data.CopyTo(cylinder);
                return string.Empty;
            }
            catch (InvalidDataException e)
            {
                return e.Message;
            }
        }

        private static void AddMissing(bool[] found, List<string> damage)
        {
            int first = Array.IndexOf(found, true);
            if (first < 0)
            {
                throw new InvalidDataException("This .dms file has no cylinder of a floppy in it");
            }

            int last = Array.LastIndexOf(found, true);
            if (first != 0 || last != found.Length - 1)
            {
                damage.Add($"It has only the cylinders {first} to {last} of {found.Length}. A floppy can be split over two files");
            }

            for (int i = first; i < last; i++)
            {
                if (!found[i])
                {
                    damage.Add($"Cylinder {i} is not in the file");
                }
            }
        }

        private static ushort Word(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16BigEndian(data.Slice(at));
    }
}
