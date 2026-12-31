//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Protocols.X25.Client
{
    /// <summary>
    /// Raised when a remote party places a call to our local address. The handler accepts the circuit
    /// by calling <see cref="X25Client.Accept"/>; not accepting rejects the call.
    /// </summary>
    /// <param name="client">
    /// The client that received the call.
    /// </param>
    /// <param name="vc">
    /// The proposed virtual circuit.
    /// </param>
    public delegate void X25IncomingCallHandler(X25Client client, X25Vc vc);

    /// <summary>
    /// Raised when a call we placed is accepted by the remote party and the circuit is established.
    /// </summary>
    /// <param name="client">
    /// The client that placed the call.
    /// </param>
    /// <param name="vc">
    /// The now-connected virtual circuit.
    /// </param>
    public delegate void X25CallConnectedHandler(X25Client client, X25Vc vc);

    /// <summary>
    /// Raised when data arrives on an established circuit.
    /// </summary>
    /// <param name="client">
    /// The client that received the data.
    /// </param>
    /// <param name="vc">
    /// The virtual circuit the data arrived on.
    /// </param>
    /// <param name="data">
    /// Buffer holding the received data.
    /// </param>
    /// <param name="length">
    /// Number of valid bytes in <paramref name="data"/>.
    /// </param>
    /// <param name="qBit">
    /// X.25 Qualifier bit.
    /// </param>
    /// <param name="mBit">
    /// X.25 More-data bit.
    /// </param>
    /// <param name="dBit">
    /// X.25 Delivery-confirmation bit.
    /// </param>
    public delegate void X25DataHandler(X25Client client, X25Vc vc, byte[] data, int length, bool qBit, bool mBit, bool dBit);

    /// <summary>
    /// Raised when a circuit is cleared (torn down).
    /// </summary>
    /// <param name="client">
    /// The client whose circuit was cleared.
    /// </param>
    /// <param name="vc">
    /// The virtual circuit that was cleared.
    /// </param>
    /// <param name="cause">
    /// X.25 clear cause code.
    /// </param>
    /// <param name="diagnostic">
    /// X.25 diagnostic code.
    /// </param>
    public delegate void X25ClearHandler(X25Client client, X25Vc vc, byte cause, byte diagnostic);

    /// <summary>
    /// Called when a circuit was reset by the other end or the network (X.25 (10/96) 4.4.3). The packet layer has
    /// already confirmed it; the call stays.
    /// </summary>
    /// <param name="client">
    /// The client whose circuit was reset.
    /// </param>
    /// <param name="vc">
    /// The virtual circuit that was reset.
    /// </param>
    /// <param name="cause">
    /// Resetting cause (X.25 Table 5-8).
    /// </param>
    /// <param name="diagnostic">
    /// Diagnostic code.
    /// </param>
    public delegate void X25ResetHandler(X25Client client, X25Vc vc, byte cause, byte diagnostic);
}
