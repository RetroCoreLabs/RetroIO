//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Sdlc
{
    /// <summary>
    /// How the frames on a link are numbered (GA27-3093-3 page 26, "Frame Numbering").
    /// </summary>
    public enum SdlcModulus : byte
    {
        /// <summary>
        /// Counts 0 to 7, a one-byte control field, at most 7 frames outstanding. Set by SNRM.
        /// </summary>
        Modulo8 = 8,

        /// <summary>
        /// Counts 0 to 127, a two-byte control field in information and supervisory frames, at most
        /// 127 frames outstanding. Set by SNRME (GA27-3093-3 page 39).
        /// </summary>
        Modulo128 = 128,
    }

    /// <summary>
    /// The three control field formats (GA27-3093-3 page 24, Figure 13).
    /// </summary>
    public enum SdlcFormat : byte
    {
        /// <summary>
        /// Information format: low-order control bit 0. Carries N(S), N(R) and data.
        /// </summary>
        Information = 0,

        /// <summary>
        /// Supervisory format: low-order control bits 1 and 0. RR, RNR, REJ.
        /// </summary>
        Supervisory = 1,

        /// <summary>
        /// Unnumbered format: low-order control bits 1 and 1. Everything without counts.
        /// </summary>
        Unnumbered = 3,
    }

    /// <summary>
    /// Every frame this package can name.
    /// </summary>
    /// <remarks>
    /// <para>
    /// All names but four come from GA27-3093-3, Figure 18 (pages 37 and 38), the full list of SDLC
    /// commands and responses. <see cref="Srej"/>, <see cref="Sarm"/>, <see cref="Sabm"/> and
    /// <see cref="Sabme"/> are NOT in that list: they are HDLC frames (ISO 4335). They are named here
    /// only so that a log can say what such a frame is when it shows up on an SDLC line;
    /// <see cref="SdlcFrame.IsSdlc"/> is false for them, and the stations treat them as commands
    /// they do not have. SABME appears in SNA for links in asynchronous balanced mode
    /// (GA27-3136-10 page 2-7, XID format 3).
    /// </para>
    /// </remarks>
    public enum SdlcFrameType : byte
    {
        /// <summary>
        /// A control field that matches no frame in the list, for the direction it was sent in.
        /// </summary>
        Unknown = 0,

        /// <summary>
        /// Information frame, numbered.
        /// </summary>
        Information,

        /// <summary>
        /// Receive Ready: confirms frames through N(R)-1, ready for more.
        /// </summary>
        ReceiveReady,

        /// <summary>
        /// Receive Not Ready: confirms frames through N(R)-1, busy.
        /// </summary>
        ReceiveNotReady,

        /// <summary>
        /// Reject: send again starting with frame N(R).
        /// </summary>
        Reject,

        /// <summary>
        /// Selective Reject. HDLC only, not SDLC (no such frame in GA27-3093-3 Figure 18).
        /// </summary>
        Srej,

        /// <summary>
        /// Unnumbered Information, a command or a response (formerly NSI).
        /// </summary>
        UnnumberedInformation,

        /// <summary>
        /// Set Normal Response Mode, modulo 8.
        /// </summary>
        Snrm,

        /// <summary>
        /// Set Normal Response Mode Extended, modulo 128.
        /// </summary>
        Snrme,

        /// <summary>
        /// Set Asynchronous Response Mode. HDLC only; same code as DM but sent as a command.
        /// </summary>
        Sarm,

        /// <summary>
        /// Set Asynchronous Balanced Mode. HDLC and LAPB only.
        /// </summary>
        Sabm,

        /// <summary>
        /// Set Asynchronous Balanced Mode Extended. HDLC; named by SNA for balanced links.
        /// </summary>
        Sabme,

        /// <summary>
        /// Disconnect (command).
        /// </summary>
        Disc,

        /// <summary>
        /// Request Disconnect (response, formerly ROD). Same code as DISC.
        /// </summary>
        RequestDisconnect,

        /// <summary>
        /// Unnumbered Acknowledgment (response, formerly NSA).
        /// </summary>
        UnnumberedAcknowledgment,

        /// <summary>
        /// Disconnected Mode (response, formerly ROL).
        /// </summary>
        DisconnectedMode,

        /// <summary>
        /// Frame Reject (response, formerly CMDR). Its information field is decoded by
        /// <see cref="SdlcFrameReject"/>.
        /// </summary>
        FrameReject,

        /// <summary>
        /// Exchange Station Identification, a command or a response.
        /// </summary>
        Xid,

        /// <summary>
        /// Test, a command or a response.
        /// </summary>
        Test,

        /// <summary>
        /// Set Initialization Mode (command).
        /// </summary>
        Sim,

        /// <summary>
        /// Request Initialization Mode (response, formerly RQI). Same code as SIM.
        /// </summary>
        Rim,

        /// <summary>
        /// Configure, loop diagnostics, a command or a response.
        /// </summary>
        Configure,

        /// <summary>
        /// Beacon (response): the station lost its input on a loop.
        /// </summary>
        Beacon,

        /// <summary>
        /// Unnumbered Poll (command, formerly NSP), loops.
        /// </summary>
        UnnumberedPoll,
    }

    /// <summary>
    /// What an address means to the station that reads it (GA27-3093-3 page 24).
    /// </summary>
    public enum SdlcAddressKind : byte
    {
        /// <summary>
        /// The station's own individual address.
        /// </summary>
        Station,

        /// <summary>
        /// One of the station's group addresses: a command meant for several stations.
        /// </summary>
        Group,

        /// <summary>
        /// All 1s, X'FF': every station on the line accepts it.
        /// </summary>
        Broadcast,

        /// <summary>
        /// All 0s, X'00': reserved as "no station's address"; never assigned to a station.
        /// </summary>
        NoStation,

        /// <summary>
        /// Some other station's address.
        /// </summary>
        Other,
    }
}
