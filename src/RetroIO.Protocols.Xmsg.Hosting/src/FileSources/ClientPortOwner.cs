//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using RetroIO.Protocols.Xmsg.Node.Services;

namespace RetroIO.Protocols.Xmsg.Hosting.FileSources
{
    /// <summary>
    /// Owns the ports our own client conversations use, so the node treats the answers to them as
    /// traffic it expects: it acknowledges each datagram instead of refusing it.
    /// </summary>
    /// <remarks>
    /// <para><b>Why a client needs this</b></para>
    /// <para>
    /// The node answers data for a port no registered server owns with a bare XEIMA error and no
    /// acknowledgement, which is what a real ND machine does (see <c>XmsgNode.HandleFrames</c>).
    /// A client port is allocated by the node but owned by no server, so without this every reply
    /// D100 sent to a listing was refused. MEASURED 2026-11-29 on D100 over HDLC: the connection
    /// confirmation arrived, our reserve request was acknowledged at the datagram level, and then
    /// nothing more came for 120 seconds.
    /// </para>
    /// <para>
    /// The frames themselves go to the job through the layer's message event; this class only
    /// says the port is ours and handles nothing.
    /// </para>
    /// </remarks>
    internal sealed class ClientPortOwner : IXmsgServer
    {
        private readonly HashSet<ushort> _ports = new HashSet<ushort>();

        /// <summary>
        /// Gets the name shown by the node's "list servers"; no letter is ever routed to it, as no
        /// server name starts without the star.
        /// </summary>
        public string Name => "(client conversations)";

        /// <inheritdoc/>
        public int LogicalPort => 0;

        /// <inheritdoc/>
        public ushort WirePort => 0;

        /// <inheritdoc/>
        public int SessionCount => _ports.Count;

        /// <inheritdoc/>
        public int SessionCapacity => 0;

        /// <inheritdoc/>
        public bool AdvancesOutputOnAck => false;

        /// <summary>
        /// Takes a port as ours.
        /// </summary>
        /// <param name="port">
        /// The port.
        /// </param>
        public void Add(ushort port)
        {
            if (port != 0)
            {
                _ports.Add(port);
            }
        }

        /// <summary>
        /// Gives a port up once its conversation has ended.
        /// </summary>
        /// <param name="port">
        /// The port.
        /// </param>
        public void Remove(ushort port)
        {
            _ports.Remove(port);
        }

        /// <inheritdoc/>
        public bool OwnsPort(ushort port)
        {
            return port != 0 && _ports.Contains(port);
        }

        /// <inheritdoc/>
        public IReadOnlyList<XmsgFrame> Handle(XmsgFrame incoming, IXmsgServerTransport transport)
        {
            return Array.Empty<XmsgFrame>();
        }

        /// <inheritdoc/>
        public IReadOnlyList<XmsgFrame> DrainPending(IXmsgServerTransport transport)
        {
            return Array.Empty<XmsgFrame>();
        }

        /// <inheritdoc/>
        public void NotifyAck(ushort remoteNode, ushort ackedFlags1)
        {
            // Nothing waits on acknowledgements here.
        }
    }
}
