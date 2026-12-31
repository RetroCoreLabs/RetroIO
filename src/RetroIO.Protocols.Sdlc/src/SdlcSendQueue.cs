//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Protocols.Sdlc
{
    /// <summary>
    /// The information fields a station has to send, oldest first: those sent and not yet
    /// confirmed, then those not sent yet. "All unconfirmed frames must be retained by the
    /// transmitter" (GA27-3093-3 page 27). A fixed ring; nothing is allocated after construction.
    /// </summary>
    internal sealed class SdlcSendQueue
    {
        private readonly byte[][] _slots;
        private readonly int[] _lengths;
        private int _head;
        private int _count;

        /// <summary>
        /// Makes a queue.
        /// </summary>
        /// <param name="capacity">
        /// How many fields it holds.
        /// </param>
        /// <param name="maximumInformation">
        /// The longest field.
        /// </param>
        public SdlcSendQueue(int capacity, int maximumInformation)
        {
            _slots = new byte[capacity][];
            _lengths = new int[capacity];
            for (int i = 0; i < capacity; i++) _slots[i] = new byte[maximumInformation];
            MaximumInformation = maximumInformation;
        }

        /// <summary>
        /// Gets the longest field.
        /// </summary>
        public int MaximumInformation { get; }

        /// <summary>
        /// Gets the fields held.
        /// </summary>
        public int Count => _count;

        /// <summary>
        /// Gets the capacity.
        /// </summary>
        public int Capacity => _slots.Length;

        /// <summary>
        /// Adds a field at the end.
        /// </summary>
        /// <param name="information">
        /// The field.
        /// </param>
        /// <returns>
        /// False when full or too long.
        /// </returns>
        public bool Enqueue(ReadOnlySpan<byte> information)
        {
            if (_count == _slots.Length || information.Length > MaximumInformation) return false;
            int slot = (_head + _count) % _slots.Length;
            information.CopyTo(_slots[slot]);
            _lengths[slot] = information.Length;
            _count++;
            return true;
        }

        /// <summary>
        /// Gets a field by its place from the oldest.
        /// </summary>
        /// <param name="index">
        /// 0 for the oldest.
        /// </param>
        /// <returns>
        /// The field.
        /// </returns>
        public ReadOnlySpan<byte> Get(int index)
        {
            int slot = (_head + index) % _slots.Length;
            return new ReadOnlySpan<byte>(_slots[slot], 0, _lengths[slot]);
        }

        /// <summary>
        /// Drops the oldest fields: they were confirmed.
        /// </summary>
        /// <param name="count">
        /// How many.
        /// </param>
        public void Remove(int count)
        {
            _head = (_head + count) % _slots.Length;
            _count -= count;
        }

        /// <summary>
        /// Drops everything.
        /// </summary>
        public void Clear()
        {
            _head = 0;
            _count = 0;
        }
    }
}
