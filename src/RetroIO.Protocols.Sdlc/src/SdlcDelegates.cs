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
    /// A frame to put on the line: address, control and information, no flags, no frame check.
    /// </summary>
    /// <param name="frame">
    /// The frame; only valid during the call.
    /// </param>
    public delegate void SdlcFrameReady(ReadOnlySpan<byte> frame);

    /// <summary>
    /// Bytes to write to a byte stream: whole HDLC frames with flags, escapes and frame check.
    /// </summary>
    /// <param name="bytes">
    /// The bytes; only valid during the call.
    /// </param>
    public delegate void SdlcBytesReady(ReadOnlySpan<byte> bytes);

    /// <summary>
    /// An information field that arrived in sequence (an I frame), or in a UI frame.
    /// </summary>
    /// <param name="address">
    /// The secondary station's address the frame carried.
    /// </param>
    /// <param name="information">
    /// The information field; only valid during the call.
    /// </param>
    public delegate void SdlcInformationReceived(byte address, ReadOnlySpan<byte> information);

    /// <summary>
    /// An XID frame arrived: a command at a secondary, a response at the primary.
    /// </summary>
    /// <param name="address">
    /// The secondary station's address.
    /// </param>
    /// <param name="information">
    /// The identification, possibly empty; only valid during the call.
    /// </param>
    public delegate void SdlcXidReceived(byte address, ReadOnlySpan<byte> information);

    /// <summary>
    /// A secondary station changed mode (SNRM, SNRME, DISC, SIM).
    /// </summary>
    /// <param name="mode">
    /// The new mode.
    /// </param>
    public delegate void SdlcSecondaryModeChanged(SdlcSecondaryMode mode);

    /// <summary>
    /// The primary station's view of one secondary changed.
    /// </summary>
    /// <param name="address">
    /// The secondary station's address.
    /// </param>
    /// <param name="state">
    /// The new state.
    /// </param>
    public delegate void SdlcLinkStateChanged(byte address, SdlcLinkState state);

    /// <summary>
    /// An FRMR response arrived at the primary.
    /// </summary>
    /// <param name="address">
    /// The secondary station's address.
    /// </param>
    /// <param name="reject">
    /// The decoded information field.
    /// </param>
    public delegate void SdlcFrameRejectReceived(byte address, SdlcFrameReject reject);

    /// <summary>
    /// Something went wrong on the link, in plain words.
    /// </summary>
    /// <param name="address">
    /// The secondary station's address.
    /// </param>
    /// <param name="message">
    /// What happened.
    /// </param>
    public delegate void SdlcLinkProblem(byte address, string message);

    /// <summary>
    /// A CFGR command arrived at a secondary (GA27-3093-3 pages 47-49). The handler carries out the
    /// configure function and returns the byte for the CFGR response: the same function in the
    /// first seven bits, and the low-order bit 1 when the function was started, 0 when it was
    /// stopped (for Self-Test: 1 when the test failed).
    /// </summary>
    /// <param name="descriptor">
    /// The function descriptor, the one byte of the command's information field.
    /// </param>
    /// <returns>
    /// The function descriptor of the response.
    /// </returns>
    public delegate byte SdlcConfigureRequested(byte descriptor);
}
