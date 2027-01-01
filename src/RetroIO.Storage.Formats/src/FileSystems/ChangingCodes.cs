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
    /// Huffman codes that are not in the packed data: they change after each command, so that the commands that come often get short
    /// codes. The packer and the unpacker make the same changes. Used by lh1 of .lha archives and by the Deep method of DMS.
    /// </summary>
    internal sealed class ChangingCodes
    {
        private const int Commands = 314;
        private const int Nodes = (Commands * 2) - 1;
        private const int Root = Nodes - 1;
        private const int MostCounted = 0x8000;

        // The codes for the upper bits of a distance never change: 1 of 3 bits, 3 of 4 bits, and so on up to 8 bits.
        internal static readonly CodeTable HighDistances = MakeDistances();

        // The tree of the codes. The nodes are in the order of how often they were used, the root is the last.
        private readonly int[] _used;
        private readonly int[] _parents; // of each node, and from Nodes on, of each command
        private readonly int[] _children; // the first of two nodes that follow each other, or a command and Nodes

        internal ChangingCodes()
        {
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
        /// Reads the next command and changes the codes.
        /// </summary>
        /// <param name="packed">
        /// The packed data.
        /// </param>
        /// <returns>
        /// The command: a byte, or 256 and more for a copy.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// Thrown when the data ends before it.
        /// </exception>
        internal int Next(ref PackedBits packed)
        {
            int node = _children[Root];
            while (node < Nodes)
            {
                node = _children[node + packed.Bits(1)];
            }

            Count(node);
            return node - Nodes;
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

        private void Connect(int node, int child)
        {
            _children[node] = child;
            _parents[child] = node;
            if (child < Nodes)
            {
                _parents[child + 1] = node;
            }
        }

        // Counts a command, in its own node and in all above it. A node that was used more often than the ones after it changes
        // places with the last of them, so the order stays right.
        private void Count(int command)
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
        private void Halve()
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
