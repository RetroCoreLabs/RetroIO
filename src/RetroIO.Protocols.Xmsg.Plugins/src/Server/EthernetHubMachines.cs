//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

using RetroIO.Protocols.Xmsg.Ethernet;
using RetroIO.Protocols.Xmsg.Live.Seam;
using RetroIO.Protocols.Xmsg.Node.Seam;

namespace RetroIO.Protocols.Xmsg.Plugins.Server
{
    /// <summary>
    /// The machines the node meets on one Ethernet hub: each station that sends a frame to our address gets its own
    /// <see cref="EthernetLink"/> on the shared hub connection, put on that machine's links in a <see cref="PeerLinkTable"/>.
    /// </summary>
    /// <remarks>
    /// <para><b>One hub connection, one link per machine</b></para>
    /// <para>
    /// An <see cref="EthernetLink"/> talks to ONE station: it drops frames from every other source address, because ND's
    /// link layer would otherwise learn its peer from whichever station spoke last. So several machines on one hub
    /// need one link each, all on the same backend, made with <c>ownsBackend</c> false so that none of them starts or
    /// stops the hub connection; this class owns it.
    /// </para>
    /// <para><b>Which frames make a new link</b></para>
    /// <para>
    /// A frame whose destination is our own station address (<c>08 00 26</c>, our system number low byte first, then
    /// 0) and whose source is an ND station address naming another system. Frames to other stations and broadcasts
    /// make no link: a machine that never addresses us has nothing for the node. This rule is ours, not measured; it
    /// is written in the RetroServer plan, Phase 5.
    /// </para>
    /// <para>
    /// The frame that made the link is handed to it (<see cref="EthernetLink.AcceptFrame"/>), since the backend only
    /// raises a frame to the subscribers it already had.
    /// </para>
    /// <para><b>A limit</b></para>
    /// <para>
    /// At most <see cref="MaxMachines"/> machines, so a hub full of stations, or a station that makes up source
    /// addresses, cannot make links without end. The station over the limit is logged once and ignored.
    /// </para>
    /// </remarks>
    public sealed class EthernetHubMachines : IDisposable
    {
        private readonly object _gate = new object();
        private readonly IEthernetBackend _backend;
        private readonly ushort _self;
        private readonly NdMacAddress _selfMac;
        private readonly PeerLinkTable _machines;
        private readonly int _pathsPerMachine;
        private readonly string _pathName;
        private readonly Dictionary<ushort, EthernetLink> _links = new Dictionary<ushort, EthernetLink>();
        private readonly HashSet<ushort> _refused = new HashSet<ushort>();
        private bool _learning;
        private bool _disposed;

        /// <summary>
        /// Initialises the hub's machines with none known yet.
        /// </summary>
        /// <param name="backend">
        /// The hub connection, owned by this object from now on: started by <see cref="Start"/>, stopped and released by
        /// <see cref="Dispose"/>.
        /// </param>
        /// <param name="self">
        /// Our system number.
        /// </param>
        /// <param name="machines">
        /// The node's links to every machine.
        /// </param>
        /// <param name="pathsPerMachine">
        /// How many paths a machine may have, for a machine first named here.
        /// </param>
        /// <param name="maxMachines">
        /// The most machines the hub may give links to; at least 1.
        /// </param>
        /// <param name="pathName">
        /// The name each machine's Ethernet path gets, for the log.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="backend"/>, <paramref name="machines"/> or <paramref name="pathName"/> is null.
        /// </exception>
        /// <exception cref="ArgumentOutOfRangeException">
        /// Thrown when <paramref name="maxMachines"/> is below 1.
        /// </exception>
        public EthernetHubMachines(IEthernetBackend backend, ushort self, PeerLinkTable machines, int pathsPerMachine, int maxMachines, string pathName)
        {
            _backend = backend ?? throw new ArgumentNullException(nameof(backend));
            _machines = machines ?? throw new ArgumentNullException(nameof(machines));
            _pathName = pathName ?? throw new ArgumentNullException(nameof(pathName));
            if (maxMachines < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(maxMachines), "At least one machine.");
            }

            _self = self;
            _selfMac = NdMacAddress.FromSystemNumber(self);
            _pathsPerMachine = pathsPerMachine;
            MaxMachines = maxMachines;
        }

        /// <summary>
        /// Says a machine got an Ethernet link.
        /// </summary>
        /// <param name="system">
        /// The machine's system number.
        /// </param>
        /// <param name="link">
        /// Its link.
        /// </param>
        public delegate void MachineEvent(ushort system, EthernetLink link);

        /// <summary>
        /// Raised on the hub's receive thread when a station first addresses us and its link is made, started and on
        /// its machine's links, before the frame that made it is handed to it.
        /// </summary>
        public event MachineEvent? MachineAdded;

        /// <summary>
        /// Raised on the hub's receive thread when a machine's link confirms a new connection.
        /// </summary>
        public event MachineEvent? ConnectionOpened;

        /// <summary>
        /// Gets or sets where the log lines go.
        /// </summary>
        public XmsgLogHandler? Log { get; set; }

        /// <summary>
        /// Gets the most machines the hub may give links to.
        /// </summary>
        public int MaxMachines { get; }

        /// <summary>
        /// Gets the hub connection.
        /// </summary>
        public IEthernetBackend Backend
        {
            get { return _backend; }
        }

        /// <summary>
        /// Starts the hub connection. Links are made only after <see cref="StartLearning"/>.
        /// </summary>
        public void Start()
        {
            _backend.Start();
        }

        /// <summary>
        /// Makes the link to a machine the node is configured for, before any frame from it.
        /// </summary>
        /// <param name="system">
        /// The machine's system number.
        /// </param>
        /// <returns>
        /// The link, made but not started and not on any path: the caller puts it where the configured peer's order wants
        /// it and starts it.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the machine already has a link here.
        /// </exception>
        public EthernetLink AddConfigured(ushort system)
        {
            lock (_gate)
            {
                if (_links.ContainsKey(system))
                {
                    throw new InvalidOperationException("System " + system + " already has an Ethernet link.");
                }

                EthernetLink link = MakeLink(system);
                _links.Add(system, link);
                return link;
            }
        }

        /// <summary>
        /// Starts making a link for every station that addresses us.
        /// </summary>
        public void StartLearning()
        {
            lock (_gate)
            {
                if (_learning || _disposed)
                {
                    return;
                }

                _learning = true;
            }

            _backend.OnPacketReceived += OnHubFrame;
        }

        /// <summary>
        /// Gets the link to a machine when it has one.
        /// </summary>
        /// <param name="system">
        /// The machine's system number.
        /// </param>
        /// <param name="link">
        /// Its link, or null.
        /// </param>
        /// <returns>
        /// True when the machine has a link here.
        /// </returns>
        public bool TryGetLink(ushort system, out EthernetLink? link)
        {
            lock (_gate)
            {
                bool found = _links.TryGetValue(system, out EthernetLink? value);
                link = value;
                return found;
            }
        }

        /// <summary>
        /// Gets every machine's link, in no set order.
        /// </summary>
        /// <returns>
        /// A fresh array.
        /// </returns>
        public EthernetLink[] Links()
        {
            lock (_gate)
            {
                EthernetLink[] links = new EthernetLink[_links.Count];
                _links.Values.CopyTo(links, 0);
                return links;
            }
        }

        /// <summary>
        /// Stops making links, stops and releases every link, then stops and releases the hub connection.
        /// </summary>
        public void Dispose()
        {
            EthernetLink[] links;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                links = new EthernetLink[_links.Count];
                _links.Values.CopyTo(links, 0);
            }

            _backend.OnPacketReceived -= OnHubFrame;
            for (int i = 0; i < links.Length; i++)
            {
                links[i].Dispose();
            }

            _backend.Stop();
            _backend.Dispose();
        }

        /// <summary>
        /// Makes one machine's link on the shared hub connection, with its log lines wired.
        /// </summary>
        /// <param name="system">
        /// The machine's system number.
        /// </param>
        /// <returns>
        /// The link, not started.
        /// </returns>
        private EthernetLink MakeLink(ushort system)
        {
            EthernetLink link = new EthernetLink("eth:" + system, _self, system, _backend, ownsBackend: false);
            link.Log = Log;
            link.ConnectionOpened += delegate (EthernetLink opened)
            {
                ConnectionOpened?.Invoke(system, opened);
            };
            return link;
        }

        /// <summary>
        /// Looks at every frame on the hub and makes a link for a station that addresses us for the first time.
        /// </summary>
        /// <param name="data">
        /// The frame, starting at the destination address.
        /// </param>
        /// <param name="length">
        /// The number of valid bytes.
        /// </param>
        private void OnHubFrame(byte[] data, int length)
        {
            if (data == null || length <= 0
                || !Ieee8023Frame.TryParse(new ReadOnlySpan<byte>(data, 0, length), out NdMacAddress destination, out NdMacAddress source, out int _, out int _)
                || !destination.Equals(_selfMac)
                || !source.TryGetSystemNumber(out ushort system)
                || system == 0
                || system == _self)
            {
                return;
            }

            EthernetLink link;
            lock (_gate)
            {
                if (_disposed || _links.ContainsKey(system))
                {
                    return;
                }

                if (_links.Count >= MaxMachines)
                {
                    if (_refused.Add(system))
                    {
                        Log?.Invoke($"[link] Ethernet: system {system} addressed us, but {MaxMachines} machines already have links on this hub; ignored");
                    }

                    return;
                }

                link = MakeLink(system);
                _links.Add(system, link);
            }

            MultiPathLink paths = _machines.GetOrAddPeer(system, _pathsPerMachine);
            int path;
            try
            {
                EthernetLink carried = link;
                path = paths.AddPath(_pathName, XmsgLinkKind.Ethernet, false, () => carried.IsBackendConnected);
            }
            catch (InvalidOperationException ex)
            {
                Log?.Invoke($"[link] Ethernet: system {system} addressed us, but it has no room for another path ({ex.Message}); ignored");
                return;
            }

            paths.Attach(path, link);
            if (!link.Start())
            {
                Log?.Invoke($"[link] Ethernet: the link to system {system} did not start");
                return;
            }

            Log?.Invoke($"[link] Ethernet: system {system} addressed us; it has a link on this hub now");
            MachineAdded?.Invoke(system, link);
            link.AcceptFrame(data, length);
        }
    }
}
