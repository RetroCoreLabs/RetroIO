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
    /// Unpacks a file of an .lha archive that is packed with lh1, the oldest method with Huffman codes.
    /// </summary>
    /// <remarks>
    /// The format was read from the source of lhasa (github.com/fragglet/lhasa, lib/lh1_decoder.c). A command is a byte, or a copy
    /// of 3 to 60 bytes from up to 4096 bytes back. The codes of the commands are not in the data: they change after each
    /// command, so that those that come often get short codes. The packer and the unpacker make the same changes.
    /// </remarks>
    internal ref struct Lh1Unpacker
    {
        private const int Commands = 314;
        private const int Nodes = (Commands * 2) - 1;
        private const int Root = Nodes - 1;
        private const int MostCounted = 0x8000;
        private const int ShortestCopy = 3;
        private const int LowDistanceBits = 6;

        // The codes for the upper six bits of a distance never change: 1 of 3 bits, 3 of 4 bits, and so on up to 8 bits.
        private static readonly CodeTable HighDistances = MakeDistances();

        // The tree of the codes. The nodes are in the order of how often they were used, the root is the last.
        private readonly int[] _used;
        private readonly int[] _parents; // of each node, and from Nodes on, of each command
        private readonly int[] _children; // the first of two nodes that follow each other, or a command and Nodes
        private PackedBits _packed;

        private Lh1Unpacker(ReadOnlySpan<byte> packed)
        {
            _packed = new PackedBits(packed);
            _used = new int[Nodes + 1];
            _parents = new int[Nodes + Commands];
            _children = new int[Nodes];
            for (int i = 0; i < Commands; i++)
            {
                _used[i] = 1;
                Connect(i, i + Nodes);
            }

            for (int node = Commands, child = 0; node < Nodes; node++, child += 2)
            {
                _used[node] = _used[child] + _used[child + 1];
                Connect(node, child);
            }

            // Stops the search for the last node that was used as often.
            _used[Nodes] = int.MaxValue;
        }

        /// <summary>
        /// Unpacks a file.
        /// </summary>
        /// <param name="packed">
        /// The packed data.
        /// </param>
        /// <param name="size">
        /// The length of the file.
        /// </param>
        /// <returns>
        /// The file.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// Thrown when the data is damaged.
        /// </exception>
        internal static byte[] Unpack(ReadOnlySpan<byte> packed, int size)
        {
            Lh1Unpacker unpacker = new Lh1Unpacker(packed);
            byte[] data = new byte[size];
            int at = 0;
            while (at < size)
            {
                int command = unpacker.NextCommand();
                if (command < 256)
                {
                    data[at++] = (byte)command;
                    continue;
                }

                int distance = unpacker._packed.Next(HighDistances) << LowDistanceBits;
                distance |= unpacker._packed.Bits(LowDistanceBits);
                at = LzhUnpacker.Copy(data, at, distance, command - 256 + ShortestCopy);
            }

            return data;
        }

        private static CodeTable MakeDistances()
        {
            ReadOnlySpan<byte> counts = new byte[] { 1, 3, 8, 12, 24, 16 };
            byte[] lengths = new byte[64];
            int at = 0;
            for (int i = 0; i < counts.Length; i++)
            {
                lengths.AsSpan(at, counts[i]).Fill((byte)(i + 3));
                at += counts[i];
            }

            return new CodeTable(lengths);
        }

        private readonly void Connect(int node, int child)
        {
            _children[node] = child;
            _parents[child] = node;
            if (child < Nodes)
            {
                _parents[child + 1] = node;
            }
        }

        private int NextCommand()
        {
            int node = _children[Root];
            while (node < Nodes)
            {
                node = _children[node + _packed.Bits(1)];
            }

            Count(node);
            return node - Nodes;
        }

        // Counts a command, in its own node and in all above it. A node that was used more often than the ones after it changes
        // places with the last of them, so the order stays right.
        private readonly void Count(int command)
        {
            if (_used[Root] == MostCounted)
            {
                Halve();
            }

            int node = _parents[command];
            while (true)
            {
                int used = _used[node] + 1;
                int last = node;
                while (_used[last + 1] < used)
                {
                    last++;
                }

                if (last != node)
                {
                    // All nodes between the two were used equally often, so only what hangs under them changes places.
                    int child = _children[node];
                    Connect(node, _children[last]);
                    Connect(last, child);
                    node = last;
                }

                _used[node] = used;
                if (node == Root)
                {
                    return;
                }

                node = _parents[node];
            }
        }

        // Makes the tree again with half the counts, so that what came long ago counts less.
        private readonly void Halve()
        {
            int leaves = 0;
            for (int i = 0; i < Nodes; i++)
            {
                if (_children[i] >= Nodes)
                {
                    _used[leaves] = (_used[i] + 1) / 2;
                    _children[leaves++] = _children[i];
                }
            }

            for (int node = Commands, child = 0; node < Nodes; node++, child += 2)
            {
                // The new node goes after all that were used as often.
                int used = _used[child] + _used[child + 1];
                int place = node;
                while (_used[place - 1] > used)
                {
                    place--;
                }

                Array.Copy(_used, place, _used, place + 1, node - place);
                Array.Copy(_children, place, _children, place + 1, node - place);
                _used[place] = used;
                _children[place] = child;
            }

            for (int i = 0; i < Nodes; i++)
            {
                Connect(i, _children[i]);
            }
        }
    }
}
