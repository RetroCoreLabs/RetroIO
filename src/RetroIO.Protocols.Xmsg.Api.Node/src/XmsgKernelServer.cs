//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Threading;

using RetroIO.Protocols.Xmsg;
using RetroIO.Protocols.Xmsg.Api;
using RetroIO.Protocols.Xmsg.ListNames;
using RetroIO.Protocols.Xmsg.Node.Services;

namespace RetroIO.Protocols.Xmsg.Api.Node
{
    /// <summary>
    /// Runs an <see cref="XmsgKernel"/> as a node server, so tasks written against the manual's API
    /// can talk to another system over the real transport.
    /// </summary>
    /// <remarks>
    /// <para><b>Both halves of the bridge</b></para>
    /// Inbound, this is an <see cref="IXmsgServer"/>: the node routes a datagram here and it becomes
    /// a message on one of the kernel's ports, addressed by magic number. Outbound, it is the
    /// kernel's <see cref="IXmsgDatagramSink"/>: a send the kernel cannot satisfy locally is turned
    /// into a datagram and queued for the node to transmit.
    /// <para><b>Node number and system number</b></para>
    /// The two are treated as the same value, which is what every capture shows (nodes 100, 102 and
    /// 103 appear as both the header node and the sub-header system). If a topology ever separates
    /// them, this is the one place that assumption lives.
    /// <para><b>The frame class is OURS</b></para>
    /// A datagram needs an XMCSM control word, a frame-flags byte and a role byte. The values used
    /// for application traffic are configurable and default to the ones observed on data-carrying
    /// frames; they describe OUR traffic and are not a claim about what any ND product sends. The
    /// letters and TAD sessions decoded elsewhere in this repo are unaffected - they are built by
    /// their own code paths.
    /// </remarks>
    public sealed class XmsgKernelServer : IXmsgServer, IXmsgDatagramSink, IXmsgNameOwner, IXmsgRejectAware, IXmsgExchangeAware
    {
        /// <summary>
        /// The time between one send of an un-ACKed secure message and the next.
        /// </summary>
        /// <remarks>
        /// MEASURED on lane 2 (SINTRAN III VSX/500 L on nd100x; nd-lang
        /// <c>docs/measurements/xmsg-repeat-resend-2026-12-07.md</c>, section 3): gaps of 19.83 to
        /// 19.93 s in three runs, the same bytes each time. NOT MEASURED there: whether the period
        /// runs on emulated or wall-clock time. A real D100 capture (BUGS.md, our own resends) showed
        /// about 40 s between its resend sweeps; the two do not agree and only lane 2 was measured
        /// through to the give-up.
        /// </remarks>
        public static readonly TimeSpan ResendInterval = TimeSpan.FromMilliseconds(19900);

        /// <summary>
        /// How many times an un-ACKed secure message is sent again after its first send.
        /// </summary>
        /// <remarks>
        /// MEASURED on lane 2, the same file, section 3: the first send plus 3 resends, in all three runs.
        /// </remarks>
        public const int MaxResends = 3;

        /// <summary>
        /// How long after its first send an un-ACKed secure message is given up and returned to the
        /// sending port as XMTRE with XERNA.
        /// </summary>
        /// <remarks>
        /// MEASURED on lane 2, the same file, section 3: 79.7 s after the first send in runs C and D,
        /// about 20 s after the last resend; nothing goes on the wire then and the link stays up.
        /// </remarks>
        public static readonly TimeSpan GiveUpAfter = TimeSpan.FromMilliseconds(79700);

        /// <summary>
        /// Messages sent and not yet fully ACKed, secure or not, oldest first, for the resend check.
        /// Guarded by <see cref="_unacked"/>.
        /// </summary>
        /// <remarks>
        /// Non-secure messages are kept too: MEASURED on lane 2 (nd-lang
        /// <c>docs/measurements/xmsg-resend-lane2-2026-12-13.md</c>, section 3, run B) a non-secure
        /// XFSND is resent on the same timer as a secure one and only differs at the give-up, where it
        /// is dropped instead of returned.
        /// </remarks>
        private readonly List<SentMessage> _kept = new List<SentMessage>();

        /// <summary>
        /// Sends held back because the node they go to needs a reachability exchange first (after a
        /// give-up), in the order they were made. Guarded by <see cref="_unacked"/>.
        /// </summary>
        private readonly List<HeldSend> _held = new List<HeldSend>();

        /// <summary>
        /// Nodes whose next datagram must be preceded by our reachability request (19h FFFF): a
        /// message to them was given up. Guarded by <see cref="_unacked"/>.
        /// </summary>
        private readonly HashSet<ushort> _needsExchange = new HashSet<ushort>();

        /// <summary>
        /// Nodes our reachability request has gone to and whose answer is not in yet; sends to them
        /// are held. Guarded by <see cref="_unacked"/>.
        /// </summary>
        private readonly HashSet<ushort> _exchangeSent = new HashSet<ushort>();

        /// <summary>
        /// When our reachability request went to each node in <see cref="_exchangeSent"/>, on
        /// <see cref="Clock"/>, for <see cref="ExchangeGiveUpAfter"/>. Guarded by <see cref="_unacked"/>.
        /// </summary>
        private readonly Dictionary<ushort, long> _exchangeSentAt = new Dictionary<ushort, long>();

        /// <summary>
        /// How long our reachability request (19h, Flags 1 FFFF) waits for an answer before it is given
        /// up: 19.9 s.
        /// </summary>
        /// <remarks>
        /// MEASURED 2026-12-26 on lane 2 (SINTRAN III VSX/500 L on nd100x, new-planc
        /// <c>tools/image/lane2-innak.sh</c> with a peer that answers nothing): two letters typed 10 s
        /// apart behind lane 2's own 19h both came back as "Remote system is not accessible" (XERNA)
        /// at the same moment, 19.95 s after the 19h (seen to 0.05 s), and no frame went out for
        /// them; the 19h was not sent again in 240 s, and a letter typed after the give-up sent a new
        /// 19h first. The same 19.9 s as <see cref="ResendInterval"/>; whether lane 2 uses one timer
        /// for both is not known.
        /// </remarks>
        public static readonly TimeSpan ExchangeGiveUpAfter = TimeSpan.FromMilliseconds(19900);

        /// <summary>
        /// Secure messages sent and not yet ACKed, by <c>(node shifted left 16) | Flags 1</c> of each
        /// frame that carries them. A refusal of any of those frames returns the message; an ACK of
        /// a frame forgets that frame. Guarded by itself.
        /// </summary>
        private readonly Dictionary<uint, SentMessage> _unacked = new Dictionary<uint, SentMessage>();

        private readonly XmsgKernel _kernel;
        private long _unmeasuredRoleBytes;
        private readonly List<XmsgFrame> _outbound;
        private readonly HashSet<ushort> _ownedPorts;

        private IXmsgServerTransport? _transport;

        /// <summary>
        /// Where a datagram's trailer starts: 13-byte SINTRAN header plus 19-byte sub-header.
        /// </summary>
        /// <summary>
        /// Where a message's data starts in a data frame, and where an XROUT letter starts: after the
        /// SINTRAN header, the sub-header and the XMCSM word.
        /// </summary>
        private const int BodyOffset = 28;

        /// <summary>
        /// Initialises a bridge around a kernel.
        /// </summary>
        /// <param name="kernel">
        /// The kernel whose ports this server exposes to the node.
        /// </param>
        /// <param name="name">
        /// The name this server registers under in the node's registry.
        /// </param>
        /// <param name="logicalPort">
        /// The logical port the name resolves to.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="kernel"/> or <paramref name="name"/> is null.
        /// </exception>
        public XmsgKernelServer(XmsgKernel kernel, string name, int logicalPort)
            : this(kernel, name, logicalPort, DefaultWirePortSeed)
        {
        }

        /// <summary>
        /// Initialises a bridge around a kernel, with an explicit seed for the random part of the
        /// wire port.
        /// </summary>
        /// <param name="kernel">
        /// The kernel whose ports this server exposes to the node.
        /// </param>
        /// <param name="name">
        /// The name this server registers under in the node's registry.
        /// </param>
        /// <param name="logicalPort">
        /// The logical port the name resolves to.
        /// </param>
        /// <param name="wirePortSeed">
        /// The seed of the <see cref="XmsgRandomGenerator"/> that supplies the low seven bits of
        /// <see cref="WirePort"/>. It is drawn from once, here.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="kernel"/> or <paramref name="name"/> is null.
        /// </exception>
        public XmsgKernelServer(XmsgKernel kernel, string name, int logicalPort, ushort wirePortSeed)
        {
            if (kernel == null)
            {
                throw new ArgumentNullException(nameof(kernel));
            }

            if (name == null)
            {
                throw new ArgumentNullException(nameof(name));
            }

            _kernel = kernel;
            _outbound = new List<XmsgFrame>();
            _ownedPorts = new HashSet<ushort>();

            Name = name;
            LogicalPort = logicalPort;
            // The wire port is the low word of an XMSG magic number: the logical port in the high
            // nine bits and the kernel's random part (RNMAG, one ZRAND draw) in the low seven.
            // It is drawn once per registration, so it stays the same for the life of this object.
            WirePort = new XmsgPortWordAllocator(wirePortSeed).Next(logicalPort);

            FrameFlags = DefaultFrameFlags;
            Role = DefaultRole;
        }

        /// <summary>
        /// The generator seed used for the wire port's random part when the caller gives none.
        /// </summary>
        /// <remarks>
        /// The real kernel seeds from a SINTRAN cell whose content is unknown, so no value is the
        /// correct one; any seed is as faithful as any other.
        /// </remarks>
        public const ushort DefaultWirePortSeed = 0x2B67;

        /// <summary>
        /// The sub-header frame-flags byte used by default: <see cref="XmsgFrameFlags.ControlBare"/>, 0x82.
        /// </summary>
        /// <remarks>
        /// MEASURED. An ordinary port-to-port message from a SINTRAN task carries frame flags 0x82
        /// and role 0x84: D100's own chat Welcome, captured off the wire (RetroXmsg
        /// <c>ChatLoadRun.cs</c>), and every file-access message in the ND-to-ND capture. Until
        /// 2026-11-10 this was 0x86 with control service 0x01080000 and the data at offset 32, a
        /// layout of our own that no machine was seen to use.
        /// </remarks>
        public const byte DefaultFrameFlags = (byte)XmsgFrameFlags.ControlBare;

        /// <summary>
        /// The sub-header role byte used by default.
        /// </summary>
        /// <remarks>
        /// XFWTF together with XFROU, the composition observed on asker data frames.
        /// </remarks>
        public const byte DefaultRole = 0x84;

        /// <summary>
        /// Gets the kernel this server exposes.
        /// </summary>
        public XmsgKernel Kernel
        {
            get { return _kernel; }
        }

        /// <summary>
        /// Gets or sets the XROUT name table the tasks on this kernel claim their names in, or null.
        /// </summary>
        /// <remarks>
        /// With a table set, a letter from the wire to any name in it is handed to this server
        /// (<see cref="AnswersName"/>) and forwarded whole, XSLET header first, to the task that
        /// claimed the name - the same table the tasks' own letters to each other go through.
        /// </remarks>
        public XroutDirectory? Directory { get; set; }

        /// <inheritdoc/>
        public bool AnswersName(string name)
        {
            XroutDirectory? directory = Directory;
            return directory != null && directory.Contains(name);
        }

        /// <inheritdoc/>
        /// <remarks>
        /// One row per name in <see cref="Directory"/>, at the magic number it was claimed with. A
        /// connection port (a name with seats) reports its free seats as reply parameter 3; a plain
        /// name reports none, the same split D100's table shows.
        /// </remarks>
        public void AddNameRows(List<NameTableEntry> rows)
        {
            if (rows == null)
            {
                throw new ArgumentNullException(nameof(rows));
            }

            XroutDirectory? directory = Directory;
            if (directory == null)
            {
                return;
            }

            XroutNameEntry[] names = directory.CopyNames();
            for (int i = 0; i < names.Length; i++)
            {
                XroutNameEntry entry = names[i];
                if (entry.FreeConnections < 0)
                {
                    rows.Add(new NameTableEntry(entry.Magic.Value, entry.Name));
                }
                else
                {
                    int free = entry.FreeConnections > ushort.MaxValue ? ushort.MaxValue : entry.FreeConnections;
                    rows.Add(new NameTableEntry(entry.Magic.Value, entry.Name, (ushort)free));
                }
            }
        }

        /// <summary>
        /// Creates a kernel and the bridge that carries its traffic, already wired together.
        /// </summary>
        /// <param name="systemNumber">
        /// This system's number.
        /// </param>
        /// <param name="portSeed">
        /// The seed for the random part of minted port words.
        /// </param>
        /// <param name="name">
        /// The name to register in the node's registry.
        /// </param>
        /// <param name="logicalPort">
        /// The logical port the name resolves to.
        /// </param>
        /// <returns>
        /// The bridge, with its <see cref="Kernel"/> ready to use.
        /// </returns>
        /// <remarks>
        /// The two objects reference each other, so this does the wiring in the one order that
        /// works: build the kernel, build the bridge around it, then attach the bridge as the
        /// kernel's sink.
        /// </remarks>
        public static XmsgKernelServer Create(ushort systemNumber, ushort portSeed, string name, int logicalPort)
        {
            XmsgKernel kernel = new XmsgKernel(systemNumber, portSeed, null);
            XmsgKernelServer server = new XmsgKernelServer(kernel, name, logicalPort, portSeed);
            kernel.AttachSink(server);
            return server;
        }

        /// <summary>
        /// Creates a kernel and the bridge around it as SINTRAN starts: the kernel's port words take their random part
        /// from a generator seeded from the clock cell ATIM2 (<see cref="XmsgRandomGenerator"/>).
        /// </summary>
        /// <param name="systemNumber">
        /// The system number.
        /// </param>
        /// <param name="atim2">
        /// Reads ATIM2, the 20 ms time count since the node started (<see cref="XmsgSintranClock"/>).
        /// </param>
        /// <param name="name">
        /// The server name.
        /// </param>
        /// <param name="logicalPort">
        /// The bridge's logical port.
        /// </param>
        /// <returns>
        /// The bridge, with its <see cref="Kernel"/> ready to use.
        /// </returns>
        /// <remarks>
        /// The bridge's own wire port is drawn from a generator of its own, as in the other overload; its seed is the
        /// clock cell read now. That a SINTRAN server's port would come from the kernel's one generator instead is the
        /// shape of this class, not a measurement.
        /// </remarks>
        public static XmsgKernelServer Create(ushort systemNumber, XmsgClockCell atim2, string name, int logicalPort)
        {
            if (atim2 == null)
            {
                throw new ArgumentNullException(nameof(atim2));
            }

            XmsgKernel kernel = new XmsgKernel(systemNumber, atim2, null);
            XmsgKernelServer server = new XmsgKernelServer(kernel, name, logicalPort, atim2());
            kernel.AttachSink(server);
            return server;
        }

        /// <summary>
        /// Gets the name this server registers under in the node's registry, as given to the
        /// constructor.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Gets the logical port the name resolves to, as given to the constructor.
        /// </summary>
        public int LogicalPort { get; }

        /// <summary>
        /// Gets the wire port: the low word of this server's magic number.
        /// </summary>
        /// <remarks>
        /// The high nine bits are <see cref="LogicalPort"/>; the low seven bits are one draw from
        /// <see cref="XmsgRandomGenerator"/>, taken when the server is built and kept.
        /// </remarks>
        public ushort WirePort { get; }

        /// <summary>
        /// Gets the number of kernel ports currently registered with <see cref="RegisterPort"/>.
        /// </summary>
        public int SessionCount
        {
            get { return _ownedPorts.Count; }
        }

        /// <summary>
        /// Gets the maximum number of concurrent sessions, which is unlimited here:
        /// <see cref="int.MaxValue"/>.
        /// </summary>
        public int SessionCapacity
        {
            get { return int.MaxValue; }
        }


        /// <summary>
        /// Gets or sets the frame-flags byte stamped on outgoing application datagrams.
        /// </summary>
        public byte FrameFlags { get; set; }

        /// <summary>
        /// Gets or sets the role byte stamped on outgoing application datagrams.
        /// </summary>
        /// <remarks>
        /// No longer used by the datagram send: the role byte there follows the send options, as measured on a real
        /// SINTRAN (see <see cref="XmsgOptionConversion"/>). Whether this setting goes is Ronny's to decide.
        /// </remarks>
        public byte Role { get; set; }

        /// <summary>
        /// Gets how many datagrams arrived with a role byte that has no measured meaning; each was delivered as not
        /// secure (see <see cref="XmsgOptionConversion.TryFromRoleByte"/>).
        /// </summary>
        public long UnmeasuredRoleBytes
        {
            get { return Interlocked.Read(ref _unmeasuredRoleBytes); }
        }

        /// <summary>
        /// Gets the last role byte that had no measured meaning, or 0 when none came.
        /// </summary>
        public byte LastUnmeasuredRoleByte { get; private set; }


        /// <summary>
        /// Copies a letter frame's whole XROUT letter, from <see cref="BodyOffset"/> to the end.
        /// </summary>
        /// <param name="frame">
        /// The letter frame.
        /// </param>
        /// <returns>
        /// The letter: XSLET header, parameter blocks, then the sender's data.
        /// </returns>
        private static byte[] WholeLetter(XmsgFrame frame)
        {
            byte[]? raw = frame.RawBytes;
            if (raw != null && raw.Length > BodyOffset)
            {
                byte[] letter = new byte[raw.Length - BodyOffset];
                Array.Copy(raw, BodyOffset, letter, 0, letter.Length);
                return letter;
            }

            // A frame built in memory has no raw bytes; its letter is the parsed body plus
            // whatever followed the declared length.
            return frame.GetBodyBytes();
        }

        /// <summary>
        /// Takes an ordinary message's data out of a data frame.
        /// </summary>
        /// <param name="frame">
        /// The received frame.
        /// </param>
        /// <returns>
        /// The data, or an empty array when the frame carries none.
        /// </returns>
        /// <remarks>
        /// MEASURED, D100's own chat Welcome off the wire (RetroXmsg <c>ChatLoadRun.cs</c>):
        /// <c>2113000E4E1F0064047F000A8BD2 21 00 82 84 4E1F 0211 0064 0632 000A ...</c> - XMCSM at wire
        /// 26-27 is the data's length (0x000A, ten bytes), and the data starts at wire 28. The same rule
        /// holds for every file-access message in the 2026-08-04 captures
        /// (<see cref="IXmsgServerTransport.BuildFragmentedBodyDatagram"/>). A message that came in
        /// fragments has been put back together by the node before it gets here, so XMCSM is the
        /// whole length. A frame whose XMCSM claims more than it carries is cut to what it carries;
        /// that is a damaged frame, not a convention.
        /// </remarks>
        private static byte[] ExtractBody(XmsgFrame frame)
        {
            byte[] raw = frame.RawBytes ?? frame.ToArray();
            if (raw.Length <= BodyOffset || frame.SubHeader == null)
            {
                return Array.Empty<byte>();
            }

            int available = raw.Length - BodyOffset;
            int length = frame.SubHeader.Xmcsm;
            if (length > available)
            {
                length = available;
            }

            byte[] body = new byte[length];
            Array.Copy(raw, BodyOffset, body, 0, length);
            return body;
        }

        /// <summary>
        /// Attaches the node transport this server builds its outgoing datagrams with.
        /// </summary>
        /// <param name="transport">
        /// The transport, normally the <c>XmsgServerHost</c> this server is registered with.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="transport"/> is null.
        /// </exception>
        /// <remarks>
        /// Attach this at wiring time, right after registering with the host. Without it the
        /// server has no transport until the node happens to route it a datagram, so an
        /// application's very FIRST send would fail with XENRU even though the link was up - the
        /// kernel has somewhere to send to, but the bridge does not yet know how to build a frame.
        /// </remarks>
        public void AttachTransport(IXmsgServerTransport transport)
        {
            if (transport == null)
            {
                throw new ArgumentNullException(nameof(transport));
            }

            _transport = transport;
        }

        /// <summary>
        /// Tells the bridge that a kernel port should receive datagrams from the node.
        /// </summary>
        /// <param name="portWord">
        /// The wire port word of a port the kernel has open.
        /// </param>
        /// <remarks>
        /// The node routes session data by port, so a port has to be announced before traffic for
        /// it will arrive. Register the port word of every port an application opens.
        /// </remarks>
        public void RegisterPort(ushort portWord)
        {
            _ownedPorts.Add(portWord);
        }

        /// <summary>
        /// Stops routing datagrams for a port.
        /// </summary>
        /// <param name="portWord">
        /// The wire port word to forget.
        /// </param>
        public void UnregisterPort(ushort portWord)
        {
            _ownedPorts.Remove(portWord);
        }

        /// <summary>
        /// Returns whether a wire port was registered with <see cref="RegisterPort"/>, so the node
        /// routes datagrams for it here.
        /// </summary>
        /// <param name="port">
        /// The destination wire port of an incoming datagram.
        /// </param>
        /// <returns>
        /// <c>true</c> when the port is registered.
        /// </returns>
        public bool OwnsPort(ushort port)
        {
            return _ownedPorts.Contains(port);
        }

        /// <summary>
        /// Delivers a datagram routed to this server into the kernel, as a message from the sending
        /// port to the destination port named in its sub-header.
        /// </summary>
        /// <param name="incoming">
        /// The received datagram.
        /// </param>
        /// <param name="transport">
        /// The node transport; it is kept and used to build any datagrams the kernel sends.
        /// </param>
        /// <returns>
        /// Every datagram queued for sending, in order: those queued before this call and not yet
        /// taken by <see cref="DrainPending"/>, followed by those queued while the message was
        /// delivered. Empty when there were none or when <paramref name="incoming"/> has no
        /// sub-header (in that case the queue is left as it was).
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="incoming"/> is <c>null</c>.
        /// </exception>
        /// <remarks>
        /// The payload is the raw trailer of the frame, not a decoded view of it. The send options
        /// are taken back out of the sub-header role byte, so a secure message stays secure. The
        /// status the kernel returns for the delivery is not reported. The outgoing queue is
        /// not emptied before delivery, so no queued datagram is lost; the queue is emptied
        /// after delivery, because everything in it is handed back in the result.
        /// </remarks>
        public IReadOnlyList<XmsgFrame> Handle(XmsgFrame incoming, IXmsgServerTransport transport)
        {
            if (incoming == null)
            {
                throw new ArgumentNullException(nameof(incoming));
            }

            if (incoming.SubHeader == null)
            {
                return Array.Empty<XmsgFrame>();
            }

            _transport = transport;

            XmsgMagicNumber destination = XmsgMagicNumber.FromRegisterPair(
                incoming.SubHeader.DestinationSystem, incoming.SubHeader.DestinationPort);
            XmsgMagicNumber sender = XmsgMagicNumber.FromRegisterPair(
                incoming.SubHeader.SourceSystem, incoming.SubHeader.SourcePort);

            // Take the RAW trailer, not the decoded view. XmsgFrame.Parse interprets a trailer
            // according to the XMCSM class - as an XROUT letter or a TAD chain - and only leaves
            // TrailingBytes populated when it could not. Application payload is opaque to all of
            // that, so reading the decoded view would silently deliver nothing.
            byte[] payload = ExtractBody(incoming);

            // The options the sender used, from the role byte as a real SINTRAN sends it (measured,
            // see XmsgOptionConversion): this is how a secure message stays secure across the wire.
            // A byte that was never measured is delivered with no options and counted: it is not
            // known to be secure (BUGS.md, the role byte).
            XmsgSendFlags flags = XmsgSendFlags.None;
            if (XmsgOptionConversion.TryFromRoleByte(incoming.SubHeader.Role, out XmsgOption sent))
            {
                flags = (XmsgSendFlags)sent;
            }
            else
            {
                Interlocked.Increment(ref _unmeasuredRoleBytes);
                LastUnmeasuredRoleByte = incoming.SubHeader.Role;
            }

            XroutDirectory? directory = Directory;
            if (incoming.SubHeader.DestinationPort == 0 && directory != null)
            {
                // A letter to a NAME (XSLET to port 0, the XROUT port). XROUT forwards the whole
                // letter, header included, so the task gets exactly what a SINTRAN task gets
                // (XroutLetter). The letter starts at frame offset 28: serial, service, length,
                // the parameter blocks, then the sender's data (XroutLetterFramingTests).
                //
                // An unknown name never comes here; the node sends that letter back
                // (XmsgServerHost.ReturnLetter). NOT DONE: when the name is full, a SINTRAN XROUT
                // answers the sender with an XROUT error; this returns nothing. Listed in BUGS.md.
                directory.ForwardLetter(sender, WholeLetter(incoming));
            }
            else
            {
                _kernel.Deliver(destination, sender, payload, flags);
            }

            XmsgFrame[] result = _outbound.ToArray();
            _outbound.Clear();
            return result;
        }

        /// <summary>
        /// Hands over every datagram the kernel has queued for sending since the last drain.
        /// </summary>
        /// <param name="transport">
        /// The node transport; it is kept and used to build any datagrams the kernel sends later.
        /// </param>
        /// <returns>
        /// The queued datagrams, in order; empty when nothing is pending.
        /// </returns>
        /// <remarks>
        /// Also the resend check, on the <see cref="Clock"/>: an un-ACKed secure message is sent
        /// again every <see cref="ResendInterval"/> up to <see cref="MaxResends"/> times, the same
        /// frames each time, and given up after <see cref="GiveUpAfter"/> (see
        /// <see cref="CheckResends"/>).
        /// </remarks>
        public IReadOnlyList<XmsgFrame> DrainPending(IXmsgServerTransport transport)
        {
            _transport = transport;
            CheckResends();
            if (_outbound.Count == 0)
            {
                return Array.Empty<XmsgFrame>();
            }

            XmsgFrame[] result = _outbound.ToArray();
            _outbound.Clear();
            return result;
        }

        /// <summary>
        /// Called when a remote node acknowledged one of our frames: a secure message carried by
        /// that frame is no longer kept for a possible return (<see cref="NotifyRejected"/>).
        /// </summary>
        /// <param name="remoteNode">
        /// The node that acknowledged.
        /// </param>
        /// <param name="ackedFlags1">
        /// The Flags 1 the acknowledgement echoes.
        /// </param>
        /// <remarks>
        /// Output is not paced on it: the request-response layer paces itself on its own messages,
        /// not on the transport's acknowledgements, so no held-back frame is released here.
        /// </remarks>
        public void NotifyAck(ushort remoteNode, ushort ackedFlags1)
        {
            lock (_unacked)
            {
                uint key = SentKey(remoteNode, ackedFlags1);
                if (_unacked.Remove(key, out SentMessage? sent))
                {
                    sent.MarkAcked(key);
                    if (sent.AllAcked)
                    {
                        _kept.Remove(sent);
                    }
                }
            }
        }

        /// <summary>
        /// Gets or sets the clock the resends are timed on. The system clock unless a test sets
        /// another.
        /// </summary>
        public TimeProvider Clock { get; set; } = TimeProvider.System;

        /// <summary>
        /// Sends every un-ACKed secure message again that is due, and gives up the ones that have
        /// waited <see cref="GiveUpAfter"/>.
        /// </summary>
        /// <remarks>
        /// <para><b>The rule (lane 2, measured; see <see cref="ResendInterval"/>)</b></para>
        /// Resend number n (1 to <see cref="MaxResends"/>) goes out n times
        /// <see cref="ResendInterval"/> after the first send: the same frames, only those not ACKed
        /// yet. At <see cref="GiveUpAfter"/> the message is returned to the sending port as XMTRE with
        /// XERNA (-25, remote system not available), nothing goes on the wire, and the next datagram
        /// to that node is preceded by our reachability request (19h FFFF): lane 2's give-up cleared
        /// "reachability exchanged" and its next datagram started with a 19h.
        /// </remarks>
        private void CheckResends()
        {
            List<SentMessage>? givenUp = null;
            List<HeldSend>? heldGivenUp = null;
            lock (_unacked)
            {
                long now = Clock.GetTimestamp();

                // A reachability request of ours with no answer after ExchangeGiveUpAfter: every send held
                // behind it is given up at once, nothing goes on the wire, and the next send asks again
                // (lane 2, measured; see ExchangeGiveUpAfter).
                if (_exchangeSentAt.Count > 0)
                {
                    List<ushort>? expired = null;
                    foreach (KeyValuePair<ushort, long> asked in _exchangeSentAt)
                    {
                        if (Clock.GetElapsedTime(asked.Value, now) >= ExchangeGiveUpAfter)
                        {
                            expired ??= new List<ushort>();
                            expired.Add(asked.Key);
                        }
                    }

                    if (expired != null)
                    {
                        for (int e = 0; e < expired.Count; e++)
                        {
                            ushort node = expired[e];
                            _exchangeSentAt.Remove(node);
                            _exchangeSent.Remove(node);
                            _needsExchange.Add(node);
                            for (int h = _held.Count - 1; h >= 0; h--)
                            {
                                if (_held[h].Destination.SystemNumber == node)
                                {
                                    heldGivenUp ??= new List<HeldSend>();
                                    heldGivenUp.Insert(0, _held[h]);
                                    _held.RemoveAt(h);
                                }
                            }
                        }
                    }
                }

                for (int i = 0; i < _kept.Count; i++)
                {
                    SentMessage sent = _kept[i];
                    TimeSpan waited = Clock.GetElapsedTime(sent.SentAt, now);
                    if (waited >= GiveUpAfter)
                    {
                        givenUp ??= new List<SentMessage>();
                        givenUp.Add(sent);
                        continue;
                    }

                    while (sent.Resends < MaxResends && waited >= ResendInterval * (sent.Resends + 1))
                    {
                        sent.Resends++;
                        sent.AddUnackedFramesTo(_outbound);
                    }
                }

                if (givenUp != null)
                {
                    for (int i = 0; i < givenUp.Count; i++)
                    {
                        Forget(givenUp[i]);

                        // NOT MEASURED for a non-secure give-up: lane 2's run B sent nothing to 901
                        // afterwards, so whether its next datagram would start with a 19h is not seen.
                        // It is the same give-up, so it is treated the same (BUGS.md, our own resends).
                        _needsExchange.Add(givenUp[i].RemoteNode);
                    }
                }
            }

            ReturnSecure(givenUp);

            // A held NON-secure send is dropped, as a given-up non-secure message is. NOT MEASURED: lane 2's
            // letters in the measurement were secure.
            if (heldGivenUp != null)
            {
                for (int i = 0; i < heldGivenUp.Count; i++)
                {
                    if (heldGivenUp[i].Secure)
                    {
                        _kernel.DeliverReturned(heldGivenUp[i].Sender, heldGivenUp[i].Destination, heldGivenUp[i].Data, XmsgError.XERNA);
                    }
                }
            }
        }

        /// <summary>
        /// Returns every secure message in a list of given-up messages to its sending port as XMTRE
        /// with XERNA; a non-secure one is dropped in silence (lane 2, the 2026-12-13 resend
        /// measurement, section 3 run B). Called without the lock.
        /// </summary>
        /// <param name="givenUp">
        /// The given-up messages, or <c>null</c> for none.
        /// </param>
        private void ReturnSecure(List<SentMessage>? givenUp)
        {
            if (givenUp == null)
            {
                return;
            }

            for (int i = 0; i < givenUp.Count; i++)
            {
                if (givenUp[i].Secure)
                {
                    _kernel.DeliverReturned(givenUp[i].Sender, givenUp[i].Destination, givenUp[i].Data, XmsgError.XERNA);
                }
            }
        }

        /// <summary>
        /// Drops a kept message and every frame key that points at it. The caller holds the lock.
        /// </summary>
        /// <param name="sent">
        /// The message to drop.
        /// </param>
        private void Forget(SentMessage sent)
        {
            for (int i = 0; i < sent.Keys.Length; i++)
            {
                _unacked.Remove(sent.Keys[i]);
            }

            _kept.Remove(sent);
        }

        /// <inheritdoc/>
        /// <remarks>
        /// The node's own request (the start-up announcement) is already on the wire, so no second
        /// one is sent: sends to that node are held as after a give-up, and released when the
        /// exchange ends (<see cref="NotifyExchangeEnded"/>). Without this a letter sent at once was
        /// given up by the completed exchange and came back to the program as XERNA although the
        /// peer had served it (BUGS.md, the xmsg-sync pull test, CI build 51877091544).
        /// </remarks>
        public void NotifyExchangeStarted(ushort remoteNode)
        {
            lock (_unacked)
            {
                _needsExchange.Remove(remoteNode);
                _exchangeSent.Add(remoteNode);
                _exchangeSentAt[remoteNode] = Clock.GetTimestamp();
            }
        }

        /// <inheritdoc/>
        /// <remarks>
        /// <para><b>A completed exchange</b></para>
        /// Every secure message to that node still waiting for its ACK is given up at once and
        /// returned as XMTRE with XERNA; it is not resent. MEASURED on lane 2 (the resend measurement,
        /// section 4, runs B and E: the node's 19h answered while a datagram waited).
        /// <para><b>Either way</b></para>
        /// The node no longer needs our request, and sends held for it are built now, at the count
        /// the answer left: 0 after a completed exchange (lane 2's datagram after its own 19h went out
        /// after the 13h, at 0000), the saved count after an INNAK (measured 2026-12-12 on a D100
        /// copy: an INNAK keeps the count it expects from us).
        /// </remarks>
        public void NotifyExchangeEnded(ushort remoteNode, bool completed)
        {
            List<SentMessage>? givenUp = null;
            List<HeldSend>? release = null;
            lock (_unacked)
            {
                if (completed)
                {
                    for (int i = _kept.Count - 1; i >= 0; i--)
                    {
                        if (_kept[i].RemoteNode == remoteNode)
                        {
                            givenUp ??= new List<SentMessage>();
                            givenUp.Insert(0, _kept[i]);
                        }
                    }

                    if (givenUp != null)
                    {
                        for (int i = 0; i < givenUp.Count; i++)
                        {
                            Forget(givenUp[i]);
                        }
                    }
                }

                _needsExchange.Remove(remoteNode);
                _exchangeSent.Remove(remoteNode);
                _exchangeSentAt.Remove(remoteNode);
                for (int i = 0; i < _held.Count; i++)
                {
                    if (_held[i].Destination.SystemNumber == remoteNode)
                    {
                        release ??= new List<HeldSend>();
                        release.Add(_held[i]);
                    }
                }

                if (release != null)
                {
                    for (int i = 0; i < release.Count; i++)
                    {
                        _held.Remove(release[i]);
                    }
                }
            }

            // A non-secure message waiting here is dropped, not returned. NOT MEASURED: lane 2 was
            // seen ending the wait for a SECURE one only (BUGS.md, our own resends).
            ReturnSecure(givenUp);

            if (release != null && _transport != null)
            {
                for (int i = 0; i < release.Count; i++)
                {
                    HeldSend held = release[i];
                    BuildAndQueue(held.Destination, held.Sender, held.Data, held.Secure, held.FrameFlags, held.Role);
                }
            }
        }

        /// <inheritdoc/>
        /// <remarks>
        /// A refused frame of a SECURE message hands the message back to the port that sent it, as a
        /// returned message (XMTRE) whose sender names the port it could not reach - what a SINTRAN
        /// kernel does (see <see cref="XmsgKernel.DeliverReturned"/>). A message split over several
        /// frames comes back once. A non-secure message was not kept and is not returned, as on
        /// SINTRAN.
        /// </remarks>
        public void NotifyRejected(ushort remoteNode, ushort rejectedFlags1, XmsgError error)
        {
            SentMessage? sent;
            lock (_unacked)
            {
                if (!_unacked.Remove(SentKey(remoteNode, rejectedFlags1), out sent))
                {
                    return;
                }

                Forget(sent);
            }

            // A non-secure message is kept only for its resends; a refusal drops it, as before.
            if (sent.Secure)
            {
                _kernel.DeliverReturned(sent.Sender, sent.Destination, sent.Data, error);
            }
        }

        private static uint SentKey(ushort node, ushort flags1)
        {
            return ((uint)node << 16) | flags1;
        }

        /// <summary>
        /// A message on the wire, secure or not, kept until its frames are ACKed.
        /// </summary>
        private sealed class SentMessage
        {
            private readonly XmsgFrame[] _frames;
            private readonly bool[] _acked;
            private int _ackedCount;

            internal SentMessage(XmsgMagicNumber destination, XmsgMagicNumber sender, byte[] data, bool secure, uint[] keys, XmsgFrame[] frames, long sentAt)
            {
                Destination = destination;
                Secure = secure;
                Sender = sender;
                Data = data;
                Keys = keys;
                _frames = frames;
                _acked = new bool[frames.Length];
                SentAt = sentAt;
                RemoteNode = destination.SystemNumber;
            }

            internal XmsgMagicNumber Destination { get; }

            internal XmsgMagicNumber Sender { get; }

            internal byte[] Data { get; }

            /// <summary>
            /// Gets whether the message was sent secure: only then is it returned at a give-up or a
            /// refusal.
            /// </summary>
            internal bool Secure { get; }

            internal uint[] Keys { get; }

            /// <summary>
            /// Gets the node the message went to.
            /// </summary>
            internal ushort RemoteNode { get; }

            /// <summary>
            /// Gets the clock timestamp of the first send.
            /// </summary>
            internal long SentAt { get; }

            /// <summary>
            /// Gets or sets how many times the message has been sent again.
            /// </summary>
            internal int Resends { get; set; }

            /// <summary>
            /// Gets whether every frame of the message has been ACKed.
            /// </summary>
            internal bool AllAcked
            {
                get { return _ackedCount == _acked.Length; }
            }

            /// <summary>
            /// Marks the frame with this key as ACKed.
            /// </summary>
            /// <param name="key">
            /// The frame's key.
            /// </param>
            internal void MarkAcked(uint key)
            {
                for (int i = 0; i < Keys.Length; i++)
                {
                    if (Keys[i] == key && !_acked[i])
                    {
                        _acked[i] = true;
                        _ackedCount++;
                    }
                }
            }

            /// <summary>
            /// Adds every frame not ACKed yet to a send list, the same frames as the first send.
            /// </summary>
            /// <param name="outbound">
            /// The list to add to.
            /// </param>
            internal void AddUnackedFramesTo(List<XmsgFrame> outbound)
            {
                for (int i = 0; i < _frames.Length; i++)
                {
                    if (!_acked[i])
                    {
                        outbound.Add(_frames[i]);
                    }
                }
            }
        }

        /// <summary>
        /// A send held until a reachability exchange with its node has ended.
        /// </summary>
        private sealed class HeldSend
        {
            internal HeldSend(XmsgMagicNumber destination, XmsgMagicNumber sender, byte[] data, bool secure, byte frameFlags, byte role)
            {
                Destination = destination;
                Sender = sender;
                Data = data;
                Secure = secure;
                FrameFlags = frameFlags;
                Role = role;
            }

            internal byte FrameFlags { get; }

            internal XmsgMagicNumber Destination { get; }

            internal XmsgMagicNumber Sender { get; }

            internal byte[] Data { get; }

            internal bool Secure { get; }

            internal byte Role { get; }
        }

        /// <summary>
        /// Gets whether this server's output advances on the remote's acknowledgement. Always
        /// <c>false</c>.
        /// </summary>
        /// <remarks>
        /// False: this server queues an outgoing datagram the moment the kernel sends it, so an
        /// incoming acknowledgement never releases anything that was being held back.
        /// </remarks>
        public bool AdvancesOutputOnAck
        {
            get { return false; }
        }

        /// <summary>
        /// Builds a datagram for a message the kernel cannot deliver locally and queues it for the
        /// node to transmit.
        /// </summary>
        /// <param name="destination">
        /// The magic number of the receiving port. Its system number is used as both the
        /// destination node and the destination system.
        /// </param>
        /// <param name="sender">
        /// The magic number of the sending port, so the receiver can answer.
        /// </param>
        /// <param name="userData">
        /// The message buffer's user data; it is copied into the datagram.
        /// </param>
        /// <param name="flags">
        /// The send options, carried in the sub-header role byte. When they give an empty role
        /// byte, <see cref="Role"/> is used instead.
        /// </param>
        /// <returns>
        /// The completed status when the datagram was queued, or XENRU when no transport is
        /// attached yet.
        /// </returns>
        /// <remarks>
        /// The datagram is queued, not sent. Whichever of <see cref="Handle"/> or
        /// <see cref="DrainPending"/> is called next returns it, once. It is laid out as a SINTRAN task's
        /// ordinary message is on the wire: the data at offset 28, its length as XMCSM,
        /// <see cref="FrameFlags"/> (see <see cref="DefaultFrameFlags"/> for the measurement), split into
        /// fragments when it is too long for one frame. It is built as a fresh message, not an answer.
        /// </remarks>
        public XmsgStatus Send(
            XmsgMagicNumber destination,
            XmsgMagicNumber sender,
            ReadOnlySpan<byte> userData,
            XmsgSendFlags flags)
        {
            if (_transport == null)
            {
                // No transport attached and none learned from arriving traffic, so there is no
                // way to reach another system. See AttachTransport.
                return XmsgStatus.Failure(XmsgError.XENRU);
            }

            // SECURE IS NOT A WIRE BIT. It tells the SENDING machine to return the message (XMTRE)
            // when it cannot be delivered; the frame itself does not carry it. MEASURED: CHATSV.PLNC
            // sends every message with 2**XFSEC (its one xmpsend call), and D100's Welcome from that
            // server came off the wire with role 0x84, no 0x02 bit (RetroXmsg ChatLoadRun.cs). The
            // secure bit has never been seen set in any capture (see XmsgSendOptions.Secure).
            // Not proven: that the capture was made with exactly that build of CHATSV; its notes
            // date the secure change (2026-08-18) before the load run.
            //
            // CORRECTED 2026-12-06: the role byte is not the option word's high byte with XFSEC
            // removed. A real SINTRAN sends 84h for XFSEC, 10h for XFHIP, 94h for both and 00h for
            // none (XmsgOptionConversion, measured); the 84h above is the XFSEC byte itself. A set of
            // options with no measured byte is refused loudly rather than given a made-up byte.
            if (!XmsgOptionConversion.TryToRoleByte((XmsgOption)flags, out byte role))
            {
                throw new NotSupportedException(
                    "No role byte is measured for the send options " + flags + "; see XmsgOptionConversion for the measured ones.");
            }

            bool secure = (flags & XmsgSendFlags.Secure) != 0;
            SendOrHold(destination, sender, userData.ToArray(), secure, FrameFlags, role);
            return XmsgStatus.Completed;
        }

        /// <summary>
        /// Queues a message's frames, or holds it when its node needs a reachability exchange first.
        /// </summary>
        /// <param name="destination">
        /// The magic number of the port on the other system.
        /// </param>
        /// <param name="sender">
        /// The magic number of the sending port.
        /// </param>
        /// <param name="data">
        /// The body, already copied.
        /// </param>
        /// <param name="secure">
        /// Whether the message was sent secure.
        /// </param>
        /// <param name="frameFlags">
        /// The sub-header frame-flags byte.
        /// </param>
        /// <param name="role">
        /// The sub-header role byte.
        /// </param>
        private void SendOrHold(XmsgMagicNumber destination, XmsgMagicNumber sender, byte[] data, bool secure, byte frameFlags, byte role)
        {
            ushort node = destination.SystemNumber;
            lock (_unacked)
            {
                // After a give-up the node needs a reachability exchange first: our 19h goes out
                // once, and this send (and any after it) waits for the answer (NotifyExchangeEnded).
                // Lane 2 did the same: the datagram after its give-up was preceded by a 19h FFFF and
                // went out after the 13h (resend measurement, sections 3 and 4).
                if (_needsExchange.Contains(node) || _exchangeSent.Contains(node))
                {
                    if (_needsExchange.Remove(node))
                    {
                        _exchangeSent.Add(node);
                        _exchangeSentAt[node] = Clock.GetTimestamp();
                        _outbound.Add(XmsgFrameBuilder.ReachabilityRequest(node, _transport!.NodeNumber, 0x00));
                    }

                    _held.Add(new HeldSend(destination, sender, data, secure, frameFlags, role));
                    return;
                }
            }

            BuildAndQueue(destination, sender, data, secure, frameFlags, role);
        }

        /// <summary>
        /// Builds a message's frames, queues them, and keeps the message, secure or not, for its ACK.
        /// </summary>
        /// <param name="destination">
        /// The magic number of the port on the other system.
        /// </param>
        /// <param name="sender">
        /// The magic number of the sending port.
        /// </param>
        /// <param name="data">
        /// The user data.
        /// </param>
        /// <param name="secure">
        /// Whether the message was sent secure.
        /// </param>
        /// <param name="frameFlags">
        /// The sub-header frame-flags byte.
        /// </param>
        /// <param name="role">
        /// The sub-header role byte.
        /// </param>
        private void BuildAndQueue(XmsgMagicNumber destination, XmsgMagicNumber sender, byte[] data, bool secure, byte frameFlags, byte role)
        {
            IReadOnlyList<XmsgFrame> frames = _transport!.BuildFragmentedBodyDatagram(
                destination.SystemNumber,
                destination.SystemNumber,
                destination.PortWord,
                sender.PortWord,
                frameFlags,
                role,
                data,
                // ORIGINATED: the API's Send is a fresh message, not an answer to a received one.
                XmsgAnsweredFlags1.None);

            for (int i = 0; i < frames.Count; i++)
            {
                _outbound.Add(frames[i]);
            }

            // Keep every message until the far side ACKs it, so the resend check can send it again
            // (CheckResends) and a refusal or give-up can return a secure one. Lane 2 resends secure
            // and non-secure alike (2026-12-13 resend measurement, section 3).
            uint[] keys = new uint[frames.Count];
            XmsgFrame[] copy = new XmsgFrame[frames.Count];
            for (int i = 0; i < frames.Count; i++)
            {
                keys[i] = SentKey(frames[i].Header.DestinationNode, frames[i].Header.Flags1);
                copy[i] = frames[i];
            }

            SentMessage kept = new SentMessage(destination, sender, data, secure, keys, copy, Clock.GetTimestamp());
            lock (_unacked)
            {
                for (int i = 0; i < keys.Length; i++)
                {
                    _unacked[keys[i]] = kept;
                }

                _kept.Add(kept);
            }
        }

        /// <summary>
        /// The sub-header frame-flags byte of a letter sent to another system's XROUT.
        /// </summary>
        /// <remarks>
        /// MEASURED, one letter: D100's letter to <c>*FA-SERVER</c> on D102 (NDInsight
        /// <c>SINTRAN/XMSG/DOC/captures/XMSG-DEGRADE-2026-08-24/segment.pcap</c>, frame 146).
        /// </remarks>
        public const byte LetterFrameFlags = 0x86;

        /// <summary>
        /// The sub-header role byte of a letter sent to another system's XROUT.
        /// </summary>
        /// <remarks>
        /// MEASURED, the same one letter as <see cref="LetterFrameFlags"/>. Which send options the
        /// sending task gave to make this byte is not known; it is the byte a real letter carries.
        /// </remarks>
        public const byte LetterRole = 0xE4;

        /// <summary>
        /// Sends a letter to a name on another system, as XSLET with a system name does.
        /// </summary>
        /// <param name="system">
        /// The number of the system the name is on.
        /// </param>
        /// <param name="systemName">
        /// That system's name, written into the letter as string parameter 2.
        /// </param>
        /// <param name="name">
        /// The port or connection name on that system.
        /// </param>
        /// <param name="serial">
        /// The sender's own reference number, put in byte 0 of the letter. Not 0: see the remarks.
        /// </param>
        /// <param name="sender">
        /// The magic number of the sending port. The remote server answers this port directly.
        /// </param>
        /// <param name="userData">
        /// The sender's own data, put behind the XSLET header.
        /// </param>
        /// <returns>
        /// The completed status when the datagram was queued, or XENRU when no transport is
        /// attached yet.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="systemName"/> or <paramref name="name"/> is null.
        /// </exception>
        /// <exception cref="ArgumentOutOfRangeException">
        /// Thrown when <paramref name="serial"/> is 0.
        /// </exception>
        /// <remarks>
        /// <para><b>The wire form</b></para>
        /// MEASURED from frame 146 of the capture named at <see cref="LetterFrameFlags"/>: the letter
        /// goes to port 0 (XROUT) of the remote system, FROM THE SENDING TASK'S OWN PORT
        /// (<c>0064:0857</c>), and the server's answer comes straight back to that port (frame 150,
        /// <c>0066:0873 -&gt; 0064:0857</c>). The body is the whole letter with its 4-byte header, and
        /// XMCSM is its length.
        /// <para><b>Serial</b></para>
        /// The serial is the SENDER'S choice, as with XMPLET (ND-60.164.3, the XMPLET description:
        /// "serialNumber is put into byte 0 of the letter to allow the user task ... to distinguish
        /// this letter from other messages"). MEASURED 2026-12-09 on a copy of D100: the same letter
        /// to <c>*FA-SERVER</c> with serial <c>1B</c> was answered at once (<c>07D2 0002 0004
        /// 6400</c>), and with serial 0 it was acknowledged on the line and never answered, eleven
        /// times in two minutes. Why 0 is ignored is NOT known; the manual does not say. So 0 is
        /// refused here rather than sent into silence.
        /// <para><b>Answers</b></para>
        /// Both the remote server's answer and a refusal from the remote XROUT arrive at the
        /// sender's port as ordinary messages; nothing is waited for here.
        /// </remarks>
        public XmsgStatus SendLetterToSystem(
            ushort system,
            string systemName,
            string name,
            byte serial,
            XmsgMagicNumber sender,
            ReadOnlySpan<byte> userData)
        {
            return SendLetterToSystem(system, systemName, name, serial, sender, ReadOnlySpan<byte>.Empty, userData);
        }

        /// <summary>
        /// Sends a letter to a name on another system with more XROUT parameters in its header.
        /// </summary>
        /// <param name="system">
        /// The number of the system the name is on.
        /// </param>
        /// <param name="systemName">
        /// That system's name, written into the letter as string parameter 2.
        /// </param>
        /// <param name="name">
        /// The port or connection name on that system.
        /// </param>
        /// <param name="serial">
        /// The sender's own reference number, 1 to 255.
        /// </param>
        /// <param name="sender">
        /// The magic number of the sending port.
        /// </param>
        /// <param name="parameters">
        /// More parameter blocks for the header, already encoded, or empty (<see cref="XroutLetter.Build(byte, string, string?, ReadOnlySpan{byte}, ReadOnlySpan{byte})"/>).
        /// </param>
        /// <param name="userData">
        /// The sender's own data, put behind the header.
        /// </param>
        /// <returns>
        /// The completed status when the datagram was queued, or XENRU when no transport is attached yet.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="systemName"/> or <paramref name="name"/> is null.
        /// </exception>
        /// <exception cref="ArgumentOutOfRangeException">
        /// Thrown when <paramref name="serial"/> is 0.
        /// </exception>
        /// <remarks>
        /// The same wire form as the overload without parameters; the parameters only lengthen the header.
        /// </remarks>
        public XmsgStatus SendLetterToSystem(
            ushort system,
            string systemName,
            string name,
            byte serial,
            XmsgMagicNumber sender,
            ReadOnlySpan<byte> parameters,
            ReadOnlySpan<byte> userData)
        {
            if (systemName == null)
            {
                throw new ArgumentNullException(nameof(systemName));
            }

            if (name == null)
            {
                throw new ArgumentNullException(nameof(name));
            }

            if (serial == 0)
            {
                // Measured: serial 0 is never answered (see the remarks).
                throw new ArgumentOutOfRangeException(nameof(serial), "A letter to another system needs a serial from 1 to 255.");
            }

            if (_transport == null)
            {
                return XmsgStatus.Failure(XmsgError.XENRU);
            }

            byte[] letter = XroutLetter.Build(serial, name, systemName, parameters, userData);

            // Kept, resent and returned like any secure message: the letter's role byte E4h is
            // XFFWD with XFSEC (XmsgOptionConversion). MEASURED on lane 2 (nd-lang
            // docs/measurements/xmsg-resend-lane2-2026-12-13.md, section 3 run C, section 5): a
            // connect letter to 901's XROUT was resent 3 times and came back unchanged as XMTRE with
            // XERNA, its partner the address it was sent to, 901:0 (XFRCV's A 024000B). So the
            // destination kept is the other system's XROUT, port word 0.
            SendOrHold(XmsgMagicNumber.Create(system, 0, 0), sender, letter, true, LetterFrameFlags, LetterRole);
            return XmsgStatus.Completed;
        }
    }
}
