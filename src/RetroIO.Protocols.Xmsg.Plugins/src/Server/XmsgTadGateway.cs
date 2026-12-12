//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

using RetroIO.Protocols.Xmsg.Node;
using RetroIO.Protocols.Xmsg.Node.Services;
using RetroIO.Protocols.Xmsg.Node.Tad;

namespace RetroIO.Protocols.Xmsg.Plugins.Server
{
    /// <summary>
    /// The console's way onto SINTRAN machines: one terminal session (a TAD asker) per console user,
    /// running inside the node.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It is registered with the node like a server. <see cref="OwnsPort"/> claims each session's port,
    /// so the node acknowledges the machine's datagrams and hands them to <see cref="Handle"/>; what a
    /// console user does (connect, type a line, leave) is queued from the console's own thread and sent
    /// by <see cref="DrainPending"/> on the node's thread, the one thread that touches the node.
    /// </para>
    /// <para>
    /// Every frame is built and numbered by the node (<see cref="TadAskerSession.RunInsideNode"/>): the
    /// node keeps one frame counter per machine, and a second counter would repeat numbers the machine
    /// drops in silence.
    /// </para>
    /// <para>
    /// NOT handled yet: the machine ending the session on its own (nothing in the asker reports it), and
    /// a machine reached through a neighbour (frames are addressed to the machine itself).
    /// </para>
    /// </remarks>
    public sealed class XmsgTadGateway : IXmsgServer
    {
        private readonly ushort _self;
        private readonly ConcurrentQueue<Request> _requests = new ConcurrentQueue<Request>();
        private readonly Dictionary<ushort, GatewaySession> _byPort = new Dictionary<ushort, GatewaySession>();

        // Read from the console's thread for the session count, written on the node's thread.
        private int _count;

        /// <summary>
        /// Initializes a new instance of the <see cref="XmsgTadGateway"/> class.
        /// </summary>
        /// <param name="self">
        /// This node's system number.
        /// </param>
        public XmsgTadGateway(ushort self)
        {
            _self = self;
        }

        /// <summary>
        /// Opens the node's link to a machine so we can speak first.
        /// </summary>
        /// <param name="machine">
        /// The machine's system number.
        /// </param>
        /// <returns>
        /// False when the node has no route to the machine; then nothing is sent.
        /// </returns>
        public delegate bool LinkOpener(ushort machine);

        /// <summary>
        /// Gets or sets how a session's link is opened before its first frame, called on the node's
        /// thread. Null means only machines that have already sent us something can be reached.
        /// </summary>
        /// <remarks>
        /// A machine we have not heard from has no link yet, and the node cannot build a frame for it.
        /// Opening the link first is how a file client speaks first too (Hosting <c>CosmosLink</c>);
        /// nothing on the wire depends on the seed the link learns later (XmsgServerHost.OpenLink).
        /// </remarks>
        public LinkOpener? OpenLink { get; set; }

        /// <inheritdoc/>
        public string Name => "(console gateway)";

        /// <inheritdoc/>
        public int LogicalPort => 0;

        /// <inheritdoc/>
        public ushort WirePort => 0;

        /// <inheritdoc/>
        public int SessionCount => Volatile.Read(ref _count);

        /// <inheritdoc/>
        public int SessionCapacity => 0;

        /// <inheritdoc/>
        public bool AdvancesOutputOnAck => false;

        /// <summary>
        /// Opens a terminal session to a SINTRAN machine for a console user. Safe from any thread.
        /// </summary>
        /// <param name="machine">
        /// The machine's system number.
        /// </param>
        /// <param name="userName">
        /// The console user, sent to the machine as the user on our side (at most 16 characters).
        /// </param>
        /// <returns>
        /// The session; its text arrives on <see cref="GatewaySession.Output"/>.
        /// </returns>
        public GatewaySession Open(ushort machine, string userName)
        {
            return Open(machine, "D" + machine.ToString(CultureInfo.InvariantCulture), userName);
        }

        /// <summary>
        /// Opens a terminal session to a SINTRAN machine for a console user, naming the machine in the connect
        /// letter. Safe from any thread.
        /// </summary>
        /// <param name="machine">
        /// The machine's system number.
        /// </param>
        /// <param name="remoteName">
        /// The machine's name, sent as parameter 2 of the connect letter (XSLET), as real SINTRAN sends the name
        /// from its XROUT name table: capture ARCHIVE-2026-07/conn-to-d102-from-100.pcapng frame 508 carries
        /// <c>fe 04 "D102"</c> (Communication Guide ND-60.134.2, XSLET around lines 2128-2136). See
        /// <see cref="XmsgRemoteNames"/>.
        /// </param>
        /// <param name="userName">
        /// The console user, sent to the machine as the user on our side (at most 16 characters).
        /// </param>
        /// <returns>
        /// The session; its text arrives on <see cref="GatewaySession.Output"/>.
        /// </returns>
        public GatewaySession Open(ushort machine, string remoteName, string userName)
        {
            ArgumentNullException.ThrowIfNull(remoteName);
            GatewaySession session = new GatewaySession(this, machine, remoteName, userName);
            _requests.Enqueue(new Request(session, RequestKind.Open, string.Empty));
            return session;
        }

        /// <inheritdoc/>
        public bool OwnsPort(ushort port)
        {
            return port != 0 && _byPort.ContainsKey(port);
        }

        /// <inheritdoc/>
        public IReadOnlyList<XmsgFrame> Handle(XmsgFrame incoming, IXmsgServerTransport transport)
        {
            GatewaySession? session;
            if (incoming.SubHeader == null || !_byPort.TryGetValue(incoming.SubHeader.DestinationPort, out session)
                || session.Asker == null)
            {
                return Array.Empty<XmsgFrame>();
            }

            // C7 (Ronny, 2026-12-12): XROUT hands a letter it cannot deliver back to its sender, the same bytes with its
            // status written over the service byte (measured on D100 2026-12-01 for the file server's letter, and
            // 2026-12-12 with XRBUS for the 31st seat). The asker does not know that shape and ignored it, so the user
            // waited for ever. Now the user is told the status in ND's words and the session ends.
            XroutError returned;
            if (session.ConnectLetter != null
                && RetroIO.Protocols.Xmsg.Fa.FaConnectLetter.TryReadReturnedStatus(session.ConnectLetter, incoming.GetBodyBytes(), out returned))
            {
                session.Output.Writer.TryWrite("Machine " + session.Machine.ToString(CultureInfo.InvariantCulture)
                    + " handed the connect back: " + XmsgCodeText.Explain(returned) + ".\n");
                _byPort.Remove(session.Port);
                Volatile.Write(ref _count, _byPort.Count);
                session.Output.Writer.TryComplete();
                return Array.Empty<XmsgFrame>();
            }

            IReadOnlyList<XmsgFrame> answer = session.Asker.OnReceive(incoming);
            if (!session.Asker.SessionOver)
            {
                return answer;
            }

            // The user logged out on the machine (SYCN 0B, then its last CESC): the session is over, so the
            // console user goes back to the menu and the machine gets our 7DCON. A real asker sends its 7DCON
            // too, but 89 s later, after TADADM's 7POLL (NDInsight captures ND-TO-ND-2026-08-08/
            // nd-to-nd-scenarios.pcapng frames 1256-1268); what made it wait is not known, so it goes now.
            List<XmsgFrame> all = new List<XmsgFrame>(answer.Count + 1);
            all.AddRange(answer);
            all.AddRange(session.Asker.Hangup());
            _byPort.Remove(session.Port);
            Volatile.Write(ref _count, _byPort.Count);
            session.Output.Writer.TryComplete();
            return all;
        }

        /// <inheritdoc/>
        public IReadOnlyList<XmsgFrame> DrainPending(IXmsgServerTransport transport)
        {
            List<XmsgFrame>? outgoing = null;
            Request request;
            while (_requests.TryDequeue(out request))
            {
                IReadOnlyList<XmsgFrame> frames = Carry(request, transport);
                if (frames.Count > 0)
                {
                    outgoing ??= new List<XmsgFrame>();
                    outgoing.AddRange(frames);
                }
            }

            return outgoing != null ? outgoing : (IReadOnlyList<XmsgFrame>)Array.Empty<XmsgFrame>();
        }

        /// <inheritdoc/>
        public void NotifyAck(ushort remoteNode, ushort ackedFlags1)
        {
            // Nothing waits on acknowledgements here.
        }

        private IReadOnlyList<XmsgFrame> Carry(Request request, IXmsgServerTransport transport)
        {
            GatewaySession session = request.Session;
            switch (request.Kind)
            {
                case RequestKind.Open:
                    return Start(session, transport);
                case RequestKind.Line:
                    // The console hands over a line without its end; the terminal sends the Return with the
                    // text, as a real CONNECT-TO does ("sys" + CR in one letter, NDInsight captures
                    // ARCHIVE-2026-07/conn-to-d102-from-100.pcapng frame 706). Without it SINTRAN waited at
                    // ENTER for ever (live, 2026-12-09).
                    return session.Asker != null ? session.Asker.SendLine(request.Text + "\r") : Array.Empty<XmsgFrame>();
                default:
                    if (session.Asker == null)
                    {
                        return Array.Empty<XmsgFrame>();
                    }

                    IReadOnlyList<XmsgFrame> goodbye = session.Asker.Hangup();
                    _byPort.Remove(session.Port);
                    Volatile.Write(ref _count, _byPort.Count);
                    session.Output.Writer.TryComplete();
                    return goodbye;
            }
        }

        private IReadOnlyList<XmsgFrame> Start(GatewaySession session, IXmsgServerTransport transport)
        {
            ushort machine = session.Machine;
            if (OpenLink != null && !OpenLink(machine))
            {
                session.Output.Writer.TryWrite("No route to machine "
                    + machine.ToString(CultureInfo.InvariantCulture) + ". Type systems for the machines this node can reach.\n");
                session.Output.Writer.TryComplete();
                return Array.Empty<XmsgFrame>();
            }

            ushort port = transport.AllocateSessionPort();

            // The seed is not used inside a node: the node builds every frame.
            // The letter names the machine by the name the user chose or the table gave (session.RemoteName),
            // no longer always "D" + number: SINTRAN takes it from XROUT's name table (XmsgRemoteNames remarks).
            TadAskerSession asker = new TadAskerSession(_self, machine, port, seed: 0, session.RemoteName);
            asker.RunInsideNode((uint service, byte flags, byte role, ushort from, ushort to, byte[] payload) =>
                transport.BuildDatagram(machine, machine, to, from, service, flags, role, payload, XmsgAnsweredFlags1.None));
            asker.UserName = session.UserName;
            asker.TerminalText += (string text) =>
            {
                session.AnyOutput = true;
                session.Output.Writer.TryWrite(text);
            };

            IReadOnlyList<XmsgFrame> connect;
            try
            {
                connect = asker.Start();
            }
            catch (InvalidOperationException ex)
            {
                // The node has no link to that machine; it says so when asked to build the frame.
                session.Output.Writer.TryWrite("Cannot reach machine "
                    + machine.ToString(CultureInfo.InvariantCulture) + ": " + ex.Message + "\n");
                session.Output.Writer.TryComplete();
                return Array.Empty<XmsgFrame>();
            }

            session.Asker = asker;
            session.Port = port;
            session.ConnectLetter = connect.Count > 0 ? connect[0].GetBodyBytes() : null;
            _byPort[port] = session;
            Volatile.Write(ref _count, _byPort.Count);
            return connect;
        }

        internal void Enqueue(GatewaySession session, RequestKind kind, string text)
        {
            _requests.Enqueue(new Request(session, kind, text));
        }

        internal enum RequestKind
        {
            Open,
            Line,
            Close,
        }

        // One thing a console user did, waiting for the node's thread.
        private readonly struct Request
        {
            public Request(GatewaySession session, RequestKind kind, string text)
            {
                Session = session;
                Kind = kind;
                Text = text;
            }

            public GatewaySession Session { get; }

            public RequestKind Kind { get; }

            public string Text { get; }
        }
    }

    /// <summary>
    /// One console user's terminal session on a SINTRAN machine.
    /// </summary>
    public sealed class GatewaySession
    {
        private readonly XmsgTadGateway _gateway;

        internal GatewaySession(XmsgTadGateway gateway, ushort machine, string remoteName, string userName)
        {
            _gateway = gateway;
            Machine = machine;
            RemoteName = remoteName;
            UserName = userName;
        }

        /// <summary>
        /// Gets the machine's system number.
        /// </summary>
        public ushort Machine { get; }

        /// <summary>
        /// Gets the machine's name, carried in the connect letter.
        /// </summary>
        public string RemoteName { get; }

        /// <summary>
        /// Gets the console user.
        /// </summary>
        public string UserName { get; }

        /// <summary>
        /// Gets the machine's terminal text; the channel completes when the session is closed.
        /// </summary>
        public Channel<string> Output { get; } = Channel.CreateUnbounded<string>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

        internal TadAskerSession? Asker { get; set; }

        internal ushort Port { get; set; }

        // True once the machine has sent any terminal text; read from the console's thread.
        private volatile bool _anyOutput;

        internal bool AnyOutput
        {
            get { return _anyOutput; }
            set { _anyOutput = value; }
        }

        // The connect letter's body as it went out, so a copy handed back by XROUT is recognised.
        internal byte[]? ConnectLetter { get; set; }

        /// <summary>
        /// Sends a typed line to the machine. Safe from any thread.
        /// </summary>
        /// <param name="line">
        /// The line, without its line end.
        /// </param>
        public void SendLine(string line)
        {
            _gateway.Enqueue(this, XmsgTadGateway.RequestKind.Line, line);
        }

        /// <summary>
        /// Gets the number of typed bytes, line ends included, that wait for the machine to grant input.
        /// </summary>
        /// <remarks>
        /// 0 before the session's terminal exists on the node's thread. Read from any thread; the value
        /// may be one step behind the node's thread.
        /// </remarks>
        public int PendingInputLength
        {
            get
            {
                TadAskerSession? asker = Asker;
                return asker != null ? asker.PendingInputLength : 0;
            }
        }

        /// <summary>
        /// Logs the session out on the machine and closes it. Safe from any thread.
        /// </summary>
        public void Close()
        {
            _gateway.Enqueue(this, XmsgTadGateway.RequestKind.Close, string.Empty);
        }

        /// <summary>
        /// Waits until the session's text channel is closed.
        /// </summary>
        /// <returns>
        /// A task that completes when the session has ended.
        /// </returns>
        public Task Completion => Output.Reader.Completion;
    }
}
