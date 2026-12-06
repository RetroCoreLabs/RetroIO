//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Xmsg.Plugins.Server
{
    /// <summary>
    /// One of the node's routes as it stands now: a machine, how it is reached, and whether that way is up.
    /// </summary>
    public readonly struct XmsgNodeRoute
    {
        /// <summary>
        /// Initialises a route.
        /// </summary>
        /// <param name="system">
        /// The machine's system number.
        /// </param>
        /// <param name="through">
        /// The neighbour that relays to it, or 0 when it has a link of its own.
        /// </param>
        /// <param name="up">
        /// Whether a link that leads to it is up now.
        /// </param>
        /// <param name="path">
        /// The path datagrams go on now, such as <c>Ethernet tcp:127.0.0.1:5010</c>; empty when none is up.
        /// </param>
        public XmsgNodeRoute(ushort system, ushort through, bool up, string path)
        {
            System = system;
            Through = through;
            Up = up;
            Path = path;
        }

        /// <summary>
        /// Gets the machine's system number.
        /// </summary>
        public ushort System { get; }

        /// <summary>
        /// Gets the neighbour that relays to the machine, or 0 when it has a link of its own.
        /// </summary>
        public ushort Through { get; }

        /// <summary>
        /// Gets whether a link that leads to the machine is up now.
        /// </summary>
        public bool Up { get; }

        /// <summary>
        /// Gets the path datagrams go on now; empty when none is up.
        /// </summary>
        public string Path { get; }
    }
}
