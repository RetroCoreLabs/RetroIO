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
    /// The addresses one secondary station answers to: its own, any group addresses it belongs to,
    /// and the broadcast address (GA27-3093-3 pages 23 and 24).
    /// </summary>
    /// <remarks>
    /// In SDLC the address field always holds a SECONDARY station's address, in commands and in
    /// responses alike; the primary has no address of its own. X'FF' is reserved for broadcast and
    /// X'00' as "no station's address", so neither can be a station or a group address.
    /// </remarks>
    public sealed class SdlcAddressFilter
    {
        /// <summary>
        /// The broadcast (all stations) address, all 1s.
        /// </summary>
        public const byte Broadcast = 0xFF;

        /// <summary>
        /// The "no station's address", all 0s.
        /// </summary>
        public const byte NoStation = 0x00;

        private readonly byte[] _groups;

        /// <summary>
        /// Makes a filter.
        /// </summary>
        /// <param name="station">
        /// The station's individual address.
        /// </param>
        /// <param name="groups">
        /// Its group addresses; may be empty.
        /// </param>
        /// <exception cref="ArgumentException">
        /// An address is X'00' or X'FF', or a group equals the station address.
        /// </exception>
        public SdlcAddressFilter(byte station, ReadOnlySpan<byte> groups)
        {
            if (station == Broadcast || station == NoStation)
            {
                throw new ArgumentException("X'00' and X'FF' are reserved and cannot be a station's address (GA27-3093-3 page 24).", nameof(station));
            }

            _groups = groups.ToArray();
            for (int i = 0; i < _groups.Length; i++)
            {
                if (_groups[i] == Broadcast || _groups[i] == NoStation || _groups[i] == station)
                {
                    throw new ArgumentException("A group address cannot be X'00', X'FF' or the station's own address.", nameof(groups));
                }
            }

            Station = station;
        }

        /// <summary>
        /// Gets the station's individual address.
        /// </summary>
        public byte Station { get; }

        /// <summary>
        /// Gets the group addresses.
        /// </summary>
        public ReadOnlySpan<byte> Groups => _groups;

        /// <summary>
        /// Says what an address means to this station.
        /// </summary>
        /// <param name="address">
        /// The address field of a received frame.
        /// </param>
        /// <returns>
        /// The kind of address.
        /// </returns>
        public SdlcAddressKind Classify(byte address)
        {
            if (address == Station) return SdlcAddressKind.Station;
            if (address == Broadcast) return SdlcAddressKind.Broadcast;
            if (address == NoStation) return SdlcAddressKind.NoStation;
            for (int i = 0; i < _groups.Length; i++)
            {
                if (_groups[i] == address) return SdlcAddressKind.Group;
            }

            return SdlcAddressKind.Other;
        }

        /// <summary>
        /// Whether a frame with this address is for this station.
        /// </summary>
        /// <param name="address">
        /// The address field.
        /// </param>
        /// <returns>
        /// True for its own address, one of its groups, or broadcast.
        /// </returns>
        public bool Accepts(byte address)
        {
            SdlcAddressKind kind = Classify(address);
            return kind == SdlcAddressKind.Station || kind == SdlcAddressKind.Group || kind == SdlcAddressKind.Broadcast;
        }

        /// <summary>
        /// An address in plain words, without knowing any station's groups.
        /// </summary>
        /// <param name="address">
        /// The address.
        /// </param>
        /// <returns>
        /// "X'C1'", "X'FF' (broadcast)" or "X'00' (no station)".
        /// </returns>
        public static string Describe(byte address)
        {
            if (address == Broadcast) return "X'FF' (broadcast)";
            if (address == NoStation) return "X'00' (no station)";
            return "X'" + address.ToString("X2") + "'";
        }
    }
}
