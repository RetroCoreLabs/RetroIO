//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;

namespace RetroIO.Storage.Formats.FileSystems
{
    /// <summary>
    /// Unpacks the cylinders of a floppy packed by the Disk Masher System of the Amiga (.dms), one after the other.
    /// </summary>
    /// <remarks>
    /// The methods were read from the source of xDMS 1.3.2 by Andre Rodrigues de la Rocha, which is in the public domain. A command is a
    /// byte, or a copy of bytes that came before. What came before can be in an earlier cylinder, so they must be unpacked in
    /// order. All methods but None give data in which runs of one byte are still packed.
    /// </remarks>
    internal sealed class DmsUnpacker
    {
        private const int WindowBytes = 0x4000;
        private const int QuickWindow = 0x100;
        private const int ShortestCopy = 3;
        private const int HeavyCommands = 510;
        private const byte RunMark = 0x90;

        // The flags of a cylinder.
        private const int KeepsState = 1;  // the next one goes on with the window and the codes of this one
        private const int HasCodes = 2;    // Heavy: the codes are in front of the data; without it those of the one before count
        private const int HasRuns = 4;     // Heavy: runs are packed

        private readonly byte[] _window = new byte[WindowBytes];
        private ChangingCodes? _deepCodes;
        private CodeTable _commands = new CodeTable(0);
        private CodeTable _distances = new CodeTable(0);
        private int _lastDistance;
        private int _quickAt;
        private int _mediumAt;
        private int _deepAt;
        private int _heavyAt;

        /// <summary>
        /// Makes an unpacker for one floppy.
        /// </summary>
        internal DmsUnpacker() => Restart();

        /// <summary>
        /// The ways a cylinder can be packed.
        /// </summary>
        private enum Method
        {
            None,
            Simple,
            Quick,
            Medium,
            Deep,
            Heavy1,
            Heavy2,
        }

        /// <summary>
        /// Unpacks the next cylinder.
        /// </summary>
        /// <param name="packed">
        /// The packed data.
        /// </param>
        /// <param name="middle">
        /// The length with runs still packed.
        /// </param>
        /// <param name="size">
        /// The length of the cylinder.
        /// </param>
        /// <param name="method">
        /// The number of the method.
        /// </param>
        /// <param name="flags">
        /// The flags of the cylinder.
        /// </param>
        /// <returns>
        /// The cylinder.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// Thrown when the data is damaged, or the method is not known.
        /// </exception>
        internal byte[] Unpack(ReadOnlySpan<byte> packed, int middle, int size, int method, int flags)
        {
            try
            {
                return Run(packed, middle, size, (Method)method, flags);
            }
            finally
            {
                // Also after damage: the next cylinder can then still be right.
                if ((flags & KeepsState) == 0)
                {
                    Restart();
                }
            }
        }

        private byte[] Run(ReadOnlySpan<byte> packed, int middle, int size, Method method, int flags)
        {
            byte[] data = new byte[middle];
            PackedBits bits = new PackedBits(packed);
            bool runs = true;
            switch (method)
            {
                case Method.None:
                    data = packed.ToArray();
                    runs = false;
                    break;
                case Method.Simple:
                    data = packed.ToArray();
                    break;
                case Method.Quick:
                    Quick(ref bits, data);
                    break;
                case Method.Medium:
                    Medium(ref bits, data);
                    break;
                case Method.Deep:
                    Deep(ref bits, data);
                    break;
                case Method.Heavy1:
                case Method.Heavy2:
                    Heavy(ref bits, data, method == Method.Heavy2 ? 13 : 12, (flags & HasCodes) != 0);
                    runs = (flags & HasRuns) != 0;
                    break;
                default:
                    throw new InvalidDataException($"it is packed with method {(int)method}, which is not known");
            }

            if (runs)
            {
                return UnpackRuns(data, size);
            }

            return data.Length == size ? data : throw PackedBits.Damaged();
        }

        // Every method has its own place in the window, and where they start differs.
        private void Restart()
        {
            _quickAt = 251;
            _mediumAt = 0x3FBE;
            _deepAt = 0x3FC4;
            _heavyAt = 0;
            _deepCodes = null;
            Array.Clear(_window);
        }

        private void Quick(ref PackedBits bits, byte[] data)
        {
            for (int done = 0; done < data.Length;)
            {
                if (bits.Bits(1) == 1)
                {
                    Put(data, ref done, ref _quickAt, QuickWindow, (byte)bits.Bits(8));
                    continue;
                }

                int count = bits.Bits(2) + 2;
                Copy(data, ref done, ref _quickAt, QuickWindow, bits.Bits(8), count);
            }

            _quickAt = (_quickAt + 5) % QuickWindow;
        }

        private void Medium(ref PackedBits bits, byte[] data)
        {
            for (int done = 0; done < data.Length;)
            {
                if (bits.Bits(1) == 1)
                {
                    Put(data, ref done, ref _mediumAt, WindowBytes, (byte)bits.Bits(8));
                    continue;
                }

                int count = bits.Next(ChangingCodes.HighDistances) + ShortestCopy;
                Copy(data, ref done, ref _mediumAt, WindowBytes, FarDistance(ref bits), count);
            }

            _mediumAt = (_mediumAt + 66) % WindowBytes;
        }

        private void Deep(ref PackedBits bits, byte[] data)
        {
            _deepCodes ??= new ChangingCodes();
            for (int done = 0; done < data.Length;)
            {
                int command = _deepCodes.Next(ref bits);
                if (command < 256)
                {
                    Put(data, ref done, ref _deepAt, WindowBytes, (byte)command);
                    continue;
                }

                Copy(data, ref done, ref _deepAt, WindowBytes, FarDistance(ref bits), command - 256 + ShortestCopy);
            }

            _deepAt = (_deepAt + 60) % WindowBytes;
        }

        private static int FarDistance(ref PackedBits bits)
        {
            int high = bits.Next(ChangingCodes.HighDistances);
            return high << 8 | bits.Bits(8);
        }

        private void Heavy(ref PackedBits bits, byte[] data, int windowBits, bool hasCodes)
        {
            int window = 1 << windowBits;
            int again = windowBits + 1; // the code that stands for the distance of the copy before
            if (hasCodes)
            {
                _commands = ReadCodes(ref bits, 9, 5, HeavyCommands);
                _distances = ReadCodes(ref bits, 5, 4, again + 1);
            }

            for (int done = 0; done < data.Length;)
            {
                int command = bits.Next(_commands);
                if (command < 256)
                {
                    Put(data, ref done, ref _heavyAt, window, (byte)command);
                    continue;
                }

                int length = bits.Next(_distances);
                if (length > again)
                {
                    throw PackedBits.Damaged();
                }

                if (length != again)
                {
                    _lastDistance = length < 2 ? length : 1 << (length - 1) | bits.Bits(length - 1);
                }

                Copy(data, ref done, ref _heavyAt, window, _lastDistance, command - 256 + ShortestCopy);
            }
        }

        private static CodeTable ReadCodes(ref PackedBits bits, int countBits, int lengthBits, int most)
        {
            int count = bits.Bits(countBits);
            if (count == 0)
            {
                return new CodeTable(bits.Bits(countBits));
            }

            byte[] lengths = new byte[Math.Max(most, count)];
            for (int i = 0; i < count; i++)
            {
                // Real disks have codes of 17 bits. One of more than MostBits would need more bytes than a cylinder has.
                int length = bits.Bits(lengthBits);
                lengths[i] = length <= CodeTable.MostBits ? (byte)length : throw PackedBits.Damaged();
            }

            return new CodeTable(lengths);
        }

        private void Put(byte[] data, ref int done, ref int at, int window, byte value)
        {
            _window[at] = value;
            at = (at + 1) % window;
            if (done < data.Length)
            {
                data[done] = value;
            }

            done++;
        }

        // A copy can go past the end of the cylinder. The window gets all of it, because the packer counted on with that.
        private void Copy(byte[] data, ref int done, ref int at, int window, int distance, int count)
        {
            int from = (at - distance - 1) & (window - 1);
            for (; count > 0; count--)
            {
                Put(data, ref done, ref at, window, _window[from]);
                from = (from + 1) % window;
            }
        }

        // 90h starts a run: how often, and the byte. 90h and 0 is the byte 90h; FFh is followed by the byte and a count of two bytes.
        private static byte[] UnpackRuns(byte[] packed, int size)
        {
            byte[] data = new byte[size];
            int at = 0;
            for (int done = 0; done < size;)
            {
                byte value = Take(packed, ref at);
                int count = value == RunMark ? Take(packed, ref at) : 0;
                if (count == 0)
                {
                    data[done++] = value;
                    continue;
                }

                value = Take(packed, ref at);
                if (count == byte.MaxValue)
                {
                    count = Take(packed, ref at) << 8;
                    count |= Take(packed, ref at);
                }

                if (count > size - done)
                {
                    throw PackedBits.Damaged();
                }

                data.AsSpan(done, count).Fill(value);
                done += count;
            }

            return data;
        }

        private static byte Take(byte[] packed, ref int at) => at < packed.Length ? packed[at++] : throw PackedBits.Damaged();
    }
}
