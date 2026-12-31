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
    /// The modes of a secondary station (GA27-3093-3 pages 35 and 36).
    /// </summary>
    public enum SdlcSecondaryMode : byte
    {
        /// <summary>
        /// Normal disconnected mode (NDM): takes no information or supervisory frames, answers a
        /// poll with DM (or RIM when it asked for initialization).
        /// </summary>
        Disconnected,

        /// <summary>
        /// Normal response mode (NRM), modulo 8: sends only when polled.
        /// </summary>
        NormalResponse,

        /// <summary>
        /// Normal response mode extended (NRME), modulo 128.
        /// </summary>
        NormalResponseExtended,

        /// <summary>
        /// Initialization mode, after SIM: what is done in it is up to the system (GA27-3093-3 page 39).
        /// </summary>
        Initialization,
    }

    /// <summary>
    /// The primary station's view of one secondary.
    /// </summary>
    public enum SdlcLinkState : byte
    {
        /// <summary>
        /// Not in use: no commands are sent to it.
        /// </summary>
        Disconnected,

        /// <summary>
        /// XID command sent each turn until an XID response comes.
        /// </summary>
        Identifying,

        /// <summary>
        /// SNRM (or SNRME) sent each turn until UA comes.
        /// </summary>
        Connecting,

        /// <summary>
        /// In normal response mode: polled each turn, information frames both ways.
        /// </summary>
        Connected,

        /// <summary>
        /// DISC sent each turn until UA or DM comes.
        /// </summary>
        Disconnecting,

        /// <summary>
        /// No answer after the retries: given up, reported, no more commands.
        /// </summary>
        Failed,
    }

    /// <summary>
    /// Settings of a secondary station.
    /// </summary>
    public sealed record SdlcSecondaryOptions
    {
        /// <summary>
        /// Gets the station's address. Not X'00' or X'FF'.
        /// </summary>
        public byte Address { get; init; }

        /// <summary>
        /// Gets the group addresses it also takes commands for. Empty by default.
        /// </summary>
        public byte[] GroupAddresses { get; init; } = Array.Empty<byte>();

        /// <summary>
        /// Gets a value indicating whether it takes SNRME (modulo 128). Off by default: without it SNRME is a
        /// command it does not have.
        /// </summary>
        public bool AllowExtended { get; init; }

        /// <summary>
        /// Gets the most information frames it sends before it needs a confirmation: at most 7
        /// modulo 8. Default 7.
        /// </summary>
        public int Window { get; init; } = 7;

        /// <summary>
        /// Gets the same for modulo 128: at most 127. Default 127.
        /// </summary>
        public int WindowExtended { get; init; } = 127;

        /// <summary>
        /// Gets the longest information field it takes and sends. Default 265: the 3274's value, six
        /// bytes of transmission header, three of request header and 256 of unit (GA23-0061-2
        /// page 5-59). A longer received I frame is rejected with FRMR bit y.
        /// </summary>
        public int MaximumInformation { get; init; } = 265;

        /// <summary>
        /// Gets how many information fields it holds to send. Default 8 (a modulo-8 window and one more).
        /// </summary>
        public int QueueCapacity { get; init; } = 8;

        /// <summary>
        /// Gets the information field of its XID response (for example a 3274's six bytes, format 0).
        /// Empty by default.
        /// </summary>
        public byte[] Identification { get; init; } = Array.Empty<byte>();

        /// <summary>
        /// Gets a value indicating whether it has SIM and RIM (initialization mode). Off by default.
        /// </summary>
        public bool SupportsInitialization { get; init; }

        /// <summary>
        /// Gets a value indicating whether it sends REJ when an information frame comes out of sequence.
        /// Off by default, as on the 3274 (GA23-0061-2 page 5-57: only RR and RNR); SNA requires REJ
        /// only when both ends are two-way simultaneous (GA27-3136-5 page 4-197, note 2).
        /// </summary>
        public bool UseReject { get; init; }

        /// <summary>
        /// Gets a value indicating whether it takes UP (unnumbered poll), the loop poll. Off by default.
        /// </summary>
        public bool AllowUnnumberedPoll { get; init; }
    }

    /// <summary>
    /// Settings of a primary station.
    /// </summary>
    public sealed record SdlcPrimaryOptions
    {
        /// <summary>
        /// Gets the numbering it sets: SNRM for modulo 8, SNRME for modulo 128.
        /// </summary>
        public SdlcModulus Modulus { get; init; } = SdlcModulus.Modulo8;

        /// <summary>
        /// Gets the most information frames it sends to one secondary before a confirmation: at most
        /// the modulus minus 1 (GA27-3093-3 page 39). Default 7.
        /// </summary>
        public int Window { get; init; } = 7;

        /// <summary>
        /// Gets the longest information field. Default 265 (see <see cref="SdlcSecondaryOptions.MaximumInformation"/>).
        /// </summary>
        public int MaximumInformation { get; init; } = 265;

        /// <summary>
        /// Gets how many information fields it holds per secondary. Default 8.
        /// </summary>
        public int QueueCapacity { get; init; } = 8;

        /// <summary>
        /// Gets the idle-detect time-out: how long it waits for a secondary to answer a frame with
        /// the poll bit, in the units of the times passed to <see cref="SdlcPrimaryStation.Advance"/>
        /// (GA27-3093-3 page 29, "Idle Detect"). Must be more than 0; there is no default because the
        /// right value depends on the line (page 29 gives the parts of it).
        /// </summary>
        public long ReplyTimeout { get; init; }

        /// <summary>
        /// Gets how many times a command is repeated after a time-out before the secondary is given
        /// up (<see cref="SdlcLinkState.Failed"/>). SDLC leaves the number to the user (GA27-3093-3
        /// page 32). Default 3.
        /// </summary>
        public int RetryLimit { get; init; } = 3;

        /// <summary>
        /// Gets the least time between the end of one turn and the next poll, in the same units. 0
        /// polls at once. Default 0.
        /// </summary>
        public long PollInterval { get; init; }

        /// <summary>
        /// Gets the information field of its XID command; may be empty (GA27-3093-3 page 40).
        /// </summary>
        public byte[] Identification { get; init; } = Array.Empty<byte>();

        /// <summary>
        /// Gets a value indicating whether it sends REJ when an information frame comes out of sequence. Off by default.
        /// </summary>
        public bool UseReject { get; init; }
    }
}
