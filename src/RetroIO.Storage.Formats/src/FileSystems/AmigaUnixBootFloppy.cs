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
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.FileSystems
{
    /// <summary>
    /// Reads the boot floppy of Amiga Unix: an Amiga boot block, and then the programs one after another, without a file system.
    /// </summary>
    /// <remarks>
    /// Commodore did not describe this layout. It was measured on the boot floppies of 1.1, 2.01, 2.03 and 2.1. From 2.01 on there
    /// are two "info blocks" of 512 bytes, each in front of what it describes: the loader, and the kernel packed with compress. All
    /// six lengths and checksums are right. The floppy of 1.1 has the kernel only: a program file in the COFF format of Unix
    /// System V, not packed.
    /// </remarks>
    internal sealed class AmigaUnixBootFloppy
    {
        /// <summary>
        /// How many bytes from the start of the disk are needed to recognise it.
        /// </summary>
        internal const int HeaderBytes = Start + InfoSize;

        // The boot block of an Amiga floppy is two sectors.
        private const int Start = 1024;
        private const int InfoSize = 512;
        private const uint AmigaMark = 0x444F5300; // "DOS", 0
        private const uint InfoMark = 0x49424C4B; // "IBLK"
        private const int CoffMark = 0x150; // COFF for the Motorola 68000 family
        private const int CoffHeaderSize = 20;
        private const int CoffSectionSize = 40;

        private readonly Stream _image;

        /// <summary>
        /// Opens the floppy.
        /// </summary>
        /// <param name="image">
        /// The disk.
        /// </param>
        /// <exception cref="InvalidDataException">
        /// Thrown when it is not such a floppy.
        /// </exception>
        internal AmigaUnixBootFloppy(Stream image)
        {
            byte[] header = new byte[HeaderBytes];
            image.Position = 0;
            image.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            if (!IsBootFloppy(header, image.Length))
            {
                throw new InvalidDataException("This is not a boot floppy of Amiga Unix");
            }

            _image = image;
            Root = new TreeNode { Mode = UnixFileProperties.TypeDirectory << 12 };
            int size = CoffSize(header.AsSpan(Start));
            if (size > 0)
            {
                Add(new Part("kernel", Start, size, 0, null));
                return;
            }

            long at = AddInfo("loader", Start);
            AddInfo("kernel", at);
        }

        /// <summary>
        /// The folder with the programs.
        /// </summary>
        internal TreeNode Root { get; }

        /// <summary>
        /// The programs as they are on the disk.
        /// </summary>
        internal List<Part> Parts { get; } = new List<Part>();

        /// <summary>
        /// Says whether a disk is such a floppy.
        /// </summary>
        /// <param name="header">
        /// Its first <see cref="HeaderBytes"/> bytes.
        /// </param>
        /// <param name="imageSize">
        /// The size of the disk.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when the first program is there and fits.
        /// </returns>
        internal static bool IsBootFloppy(ReadOnlySpan<byte> header, long imageSize)
        {
            if (header.Length < HeaderBytes || Get(header, 0) != AmigaMark)
            {
                return false;
            }

            ReadOnlySpan<byte> first = header.Slice(Start);
            long size = Get(first, 0) == InfoMark ? InfoSize + (long)Get(first, 8) : CoffSize(first);
            return size > 0 && Start + size <= imageSize;
        }

        // The sections of a COFF file say where their data is; the last one ends the file. The one on the floppy of 1.1 has no
        // table of names or relocations after it. 0 when it is no COFF file.
        private static int CoffSize(ReadOnlySpan<byte> file)
        {
            int sections = BinaryPrimitives.ReadUInt16BigEndian(file.Slice(2));
            int table = CoffHeaderSize + BinaryPrimitives.ReadUInt16BigEndian(file.Slice(16));
            if (BinaryPrimitives.ReadUInt16BigEndian(file) != CoffMark || table + sections * CoffSectionSize > InfoSize)
            {
                return 0;
            }

            long end = 0;
            for (int i = 0; i < sections; i++)
            {
                ReadOnlySpan<byte> section = file.Slice(table + i * CoffSectionSize);
                long place = Get(section, 20);
                end = place == 0 ? end : Math.Max(end, place + Get(section, 16));
            }

            return end > int.MaxValue ? 0 : (int)end;
        }

        // The info block: mark, 0, length on the disk, length when unpacked (0 when it is not packed), checksum, FFFFFFFFh.
        // Gives the place after the program.
        private long AddInfo(string name, long at)
        {
            byte[] info = new byte[InfoSize];
            _image.Position = at;
            int count = _image.ReadAtLeast(info, info.Length, throwOnEndOfStream: false);
            uint size = Get(info, 8);
            if (count < InfoSize || Get(info, 0) != InfoMark || at + InfoSize + size > _image.Length)
            {
                throw new InvalidDataException("The boot floppy of Amiga Unix is damaged: there is no " + name + " at byte " + at);
            }

            Part part = new Part(name, at + InfoSize, (int)size, Get(info, 12), null);
            Add(part with { ChecksumIsRight = Sum(Stored(part)) == Get(info, 16) });
            return at + InfoSize + size;
        }

        private void Add(Part part)
        {
            Parts.Add(part);
            Root.Add(part.Name, new TreeNode { Mode = 0x8000, Size = part.Unpacked == 0 ? part.Stored : part.Unpacked, Read = () => Read(part) });
        }

        private byte[] Stored(Part part)
        {
            byte[] data = new byte[part.Stored];
            _image.Position = part.Offset;
            _image.ReadExactly(data);
            return data;
        }

        private byte[] Read(Part part)
        {
            byte[] stored = Stored(part);
            if (part.Unpacked == 0)
            {
                return stored;
            }

            using MemoryStream data = new MemoryStream();
            bool good = UnixCompress.IsPacked(stored) && UnixCompress.Unpack(stored, data) && data.Length == part.Unpacked;
            return good ? data.ToArray() : throw new InvalidDataException("the packed data is damaged");
        }

        // The sum of all bytes, with what is above 16 bits added to the rest, twice.
        private static uint Sum(byte[] data)
        {
            uint sum = 0;
            for (int i = 0; i < data.Length; i++)
            {
                sum += data[i];
            }

            sum = (sum >> 16) + (sum & 0xFFFF);
            return (sum >> 16) + (sum & 0xFFFF);
        }

        private static uint Get(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32BigEndian(data.Slice(at));

        /// <summary>
        /// A program on the floppy.
        /// </summary>
        /// <param name="Name">
        /// The name it is shown with. The floppy has no names.
        /// </param>
        /// <param name="Offset">
        /// Where it starts.
        /// </param>
        /// <param name="Stored">
        /// Its length on the floppy.
        /// </param>
        /// <param name="Unpacked">
        /// Its length when unpacked, or 0 when it is not packed.
        /// </param>
        /// <param name="ChecksumIsRight">
        /// Whether its checksum is right, or null when it has none.
        /// </param>
        internal sealed record Part(string Name, long Offset, int Stored, uint Unpacked, bool? ChecksumIsRight);
    }
}
