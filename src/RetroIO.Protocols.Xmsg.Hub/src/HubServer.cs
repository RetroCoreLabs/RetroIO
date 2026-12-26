//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;

namespace RetroIO.Protocols.Xmsg.Hub
{
    /// <summary>
    /// Reports a line worth logging.
    /// </summary>
    /// <param name="message">
    /// The message.
    /// </param>
    public delegate void HubLog(string message);

    /// <summary>
    /// A virtual Ethernet segment: every member that joins hears every frame any other member
    /// sends, exactly as a real hub repeats a frame out of every port but the one it arrived on.
    /// </summary>
    /// <remarks>
    /// <para><b>Why this exists</b></para>
    /// <para>
    /// A TCP link joins exactly TWO nodes, so it can carry traffic but leaves nowhere to watch
    /// from. Decoding the COSMOS protocol needs a third party on the same segment seeing every
    /// frame, and host-local traffic cannot be captured with Wireshark on this machine because
    /// npcap has no loopback adapter installed. A hub gives both: many machines, plus observers.
    /// </para>
    /// <para><b>Wire format - unchanged for machines</b></para>
    /// <para>
    /// A member speaks exactly what <c>TcpEthernetBackend</c> already speaks, so existing machines
    /// join with no change at all: a 5-byte hello of <c>'R' 'E' 'T' 'H'</c> plus a version byte,
    /// then each frame as a big-endian 2-byte length followed by that many bytes.
    /// </para>
    /// <para><b>Chaining hubs, and why frames need a marker</b></para>
    /// <para>
    /// Hubs can join each other so segments span the internet. That creates a way for a frame to
    /// travel in a circle forever if anyone ever wires two hubs to each other in a loop. Two
    /// cheap markers stop it, carried ONLY on hub-to-hub links so machine links stay untouched:
    /// </para>
    /// <para>
    /// - an ORIGIN ID, a random number chosen by whichever hub first put the frame on a hub link.
    ///   A hub drops any frame coming back with its own id, which kills a circle after one lap.
    /// - a TTL, decremented at each hub. Anything that survives the origin check still dies here.
    /// </para>
    /// <para>
    /// The version byte in the hello says which kind of member is connecting - <c>1</c> for a
    /// machine, <c>2</c> for a hub - so a hub knows whether to add those markers without an extra
    /// round trip, and an old machine that knows nothing about them still works.
    /// </para>
    /// <para><b>A slow member must not stall the segment</b></para>
    /// <para>
    /// Each member has its own bounded queue and its own sending thread. A member that stops
    /// reading fills its queue and then loses frames, and only that member loses them. Nothing on
    /// the receive path ever blocks on a send. This is deliberate: the same mistake in the UDP
    /// backend - delivering on the receive thread - is what let one stuck consumer silently stop
    /// all traffic.
    /// </para>
    /// </remarks>
    public sealed class HubServer
    {
        /// <summary>
        /// Handshake magic: 'R' 'E' 'T' 'H'.
        /// </summary>
        private static readonly byte[] Magic = { 0x52, 0x45, 0x54, 0x48 };

        /// <summary>
        /// Hello version announcing an emulated machine (what a machine already sends).
        /// </summary>
        public const byte RoleMachine = 0x01;

        /// <summary>
        /// Hello version announcing another hub, whose frames carry the loop markers.
        /// </summary>
        public const byte RoleHub = 0x02;

        /// <summary>
        /// Largest frame carried, matching the transport it interoperates with.
        /// </summary>
        public const int MaxFrameLength = 2048;

        /// <summary>
        /// Frames a member may fall behind by before it starts losing them.
        /// </summary>
        public const int MemberQueueDepth = 256;

        /// <summary>
        /// Hub hops a frame may make before it is discarded.
        /// </summary>
        public const byte InitialTtl = 8;

        /// <summary>
        /// Seconds a caller on the TLS port (and our own TLS uplink) has for TLS and the login before it is closed.
        /// </summary>
        public const int TlsSetupSeconds = 10;

        private readonly int _listenPort;
        private readonly IPAddress _bindAddress;
        private readonly string? _uplinkHost;
        private readonly int _uplinkPort;
        private readonly uint _originId;

        private readonly List<Member> _members = new List<Member>();
        private readonly object _membersLock = new object();

        // Held while one frame's copies are queued and its record is written to the frame buffer,
        // so the buffer lists frames in the order they passed through the hub. Without it, two
        // receive threads could queue their copies in one order and write their records in the
        // other (seen in CI, 2026-11-30: HubFrameLogTests found records 100 and 102 swapped).
        // Queueing never waits (Member.Enqueue uses TryAdd), so the lock is held only briefly.
        private readonly object _passageLock = new object();

        // The TLS port (2026-12-12, RetroServer plan Phase F: "TLS on the Ethernet hub (own port and switch, off by
        // default), and a login before joining it"). A port of its own beside the plain one, so the plain port and every
        // machine that uses it are not changed at all. Null certificate means the TLS port is off.
        private X509Certificate2? _tlsCertificate;
        private IPAddress _tlsBindAddress = IPAddress.Loopback;
        private int _tlsListenPort = -1;
        private HubLoginCheck? _loginCheck;

        /// <summary>
        /// Gets or sets a login check that gives the answer code itself; when set it is used instead of the yes-or-no
        /// check given to <see cref="EnableTls"/>.
        /// </summary>
        public HubLoginAnswerCheck? LoginAnswerCheck { get; set; }

        // TLS and login on the uplink, when the far hub takes members only on its TLS port.
        private bool _uplinkTls;
        private string? _uplinkPin;
        private string? _uplinkUser;
        private string _uplinkPassword = string.Empty;

        // Connections on the TLS port that are still in TLS or the login, closed by Stop.
        private readonly List<TcpClient> _settingUp = new List<TcpClient>();
        private readonly object _settingUpLock = new object();

        private TcpListener? _tlsListener;
        private Thread? _tlsAcceptThread;

        private TcpListener? _listener;
        private Thread? _acceptThread;
        private Thread? _uplinkThread;
        private volatile bool _stopRequested;

        private long _framesIn;
        private long _framesForwarded;
        private long _framesDroppedSlow;
        private long _framesDroppedLoop;
        private long _framesDroppedTtl;

        /// <summary>
        /// Where every repeated frame is stored, or null when capture is off.
        /// </summary>
        /// <remarks>
        /// Set through <see cref="StartCapture"/> before the hub is started. Frames are written in
        /// <see cref="Repeat"/>, which every frame passes through exactly once - a frame is stored
        /// as it ARRIVES, before the loop and TTL checks drop it, because a frame that got dropped
        /// is often the one worth looking at.
        /// </remarks>
        private PcapWriter? _capture;

        /// <summary>
        /// Where every frame is kept for looking at later, or null for none.
        /// </summary>
        /// <remarks>
        /// Set before <see cref="Start"/>. Each frame goes in ONCE, as it arrived from its sender,
        /// with what the hub then did with it. See <see cref="HubFrameRecord"/> for why only that
        /// direction.
        /// </remarks>
        public HubFrameRing? FrameLog { get; set; }

        /// <summary>
        /// Occurs when the hub has something worth printing.
        /// </summary>
        public event HubLog? Log;

        /// <summary>
        /// Initialises the hub.
        /// </summary>
        /// <param name="listenPort">
        /// The TCP port members connect to. Zero picks a free port; negative means do not listen at
        /// all, which is only useful for a hub that exists purely to join another one.
        /// </param>
        /// <param name="uplinkHost">
        /// A remote hub to join as a member, or null for a hub that is the root.
        /// </param>
        /// <param name="uplinkPort">
        /// The remote hub's port. Ignored when <paramref name="uplinkHost"/> is null.
        /// </param>
        public HubServer(int listenPort, string? uplinkHost = null, int uplinkPort = 0)
            : this(IPAddress.Any, listenPort, uplinkHost, uplinkPort)
        {
        }

        /// <summary>
        /// Initialises the hub on one local address.
        /// </summary>
        /// <param name="bindAddress">
        /// The local address to listen on. <see cref="IPAddress.Loopback"/> keeps the hub to this
        /// computer; <see cref="IPAddress.Any"/> is what the standalone xmsghub has always used.
        /// </param>
        /// <param name="listenPort">
        /// The TCP port members connect to. Zero picks a free port; negative means do not listen at
        /// all, which is only useful for a hub that exists purely to join another one.
        /// </param>
        /// <param name="uplinkHost">
        /// A remote hub to join as a member, or null for a hub that is the root.
        /// </param>
        /// <param name="uplinkPort">
        /// The remote hub's port. Ignored when <paramref name="uplinkHost"/> is null.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="bindAddress"/> is null.
        /// </exception>
        /// <remarks>
        /// Added 2026-11-10, when the hub moved into RetroIO so RetroServer could host it: a
        /// service must be able to keep the hub off the network, which the old constructor could
        /// not.
        /// </remarks>
        public HubServer(IPAddress bindAddress, int listenPort, string? uplinkHost = null, int uplinkPort = 0)
        {
            _bindAddress = bindAddress ?? throw new ArgumentNullException(nameof(bindAddress));
            _listenPort = listenPort;
            _uplinkHost = uplinkHost;
            _uplinkPort = uplinkPort;

            // Identifies frames this hub has already put on a hub link. Random so two hubs that
            // have never met cannot pick the same one; it means nothing beyond "this hub".
            _originId = (uint)Environment.TickCount ^ (uint)(Guid.NewGuid().GetHashCode());
        }

        /// <summary>
        /// Starts storing every frame into a pcap file.
        /// </summary>
        /// <remarks>
        /// Call before <c>Start</c>. The file is classic pcap with link type Ethernet, so
        /// Wireshark and the dissectors in this repository read it directly.
        /// </remarks>
        /// <param name="path">
        /// Where to write. An existing file is replaced.
        /// </param>
        /// <exception cref="IOException">
        /// Thrown when the file cannot be created.
        /// </exception>
        public void StartCapture(string path)
        {
            PcapWriter? previous = _capture;
            _capture = new PcapWriter(path);
            if (previous != null)
            {
                previous.Dispose();
            }
        }

        /// <summary>
        /// Gets how many frames the capture has stored, or zero when capture is off.
        /// </summary>
        public long FramesCaptured
        {
            get
            {
                PcapWriter? capture = _capture;
                return capture == null ? 0 : capture.FramesWritten;
            }
        }

        /// <summary>
        /// Gets the certificate the TLS port was switched on with, or null. The hub does not close it.
        /// </summary>
        public X509Certificate2? TlsCertificate => _tlsCertificate;

        /// <summary>
        /// Switches the TLS port on. Call before <see cref="Start"/>.
        /// </summary>
        /// <param name="bindAddress">
        /// The local address the TLS port listens on.
        /// </param>
        /// <param name="port">
        /// The TLS port; zero picks a free port.
        /// </param>
        /// <param name="certificate">
        /// The hub's certificate, with its private key. The hub does not close it; whoever gave it does.
        /// </param>
        /// <param name="loginCheck">
        /// Checks a member's login, or null when there are no users (then only members from loopback can join, and a
        /// member that sends a login is refused).
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="bindAddress"/> or <paramref name="certificate"/> is null.
        /// </exception>
        public void EnableTls(IPAddress bindAddress, int port, X509Certificate2 certificate, HubLoginCheck? loginCheck)
        {
            _tlsBindAddress = bindAddress ?? throw new ArgumentNullException(nameof(bindAddress));
            _tlsCertificate = certificate ?? throw new ArgumentNullException(nameof(certificate));
            _tlsListenPort = port;
            _loginCheck = loginCheck;
        }

        /// <summary>
        /// Makes the uplink run TLS, and log in when a user is given. Call before <see cref="Start"/>.
        /// </summary>
        /// <param name="pin">
        /// The SHA-256 thumbprint the far hub's certificate must have, or null to trust the operating system's check.
        /// </param>
        /// <param name="user">
        /// The user to log in as on the far hub, or null for no login.
        /// </param>
        /// <param name="password">
        /// The password of <paramref name="user"/>.
        /// </param>
        public void UseTlsOnUplink(string? pin, string? user, string? password)
        {
            _uplinkTls = true;
            _uplinkPin = string.IsNullOrEmpty(pin) ? null : pin;
            _uplinkUser = string.IsNullOrEmpty(user) ? null : user;
            _uplinkPassword = password ?? string.Empty;
        }

        /// <summary>
        /// Gets the TLS port actually bound, once started, or zero when the TLS port is off.
        /// </summary>
        public int TlsPort { get; private set; }

        /// <summary>
        /// Gets the port actually bound, once started.
        /// </summary>
        public int Port { get; private set; }

        /// <summary>
        /// Gets this hub's origin id, the value it refuses to accept back.
        /// </summary>
        public uint OriginId
        {
            get { return _originId; }
        }

        /// <summary>
        /// Gets a short description of what this hub is.
        /// </summary>
        public string Description
        {
            get
            {
                string tlsPort = _tlsCertificate == null ? string.Empty : $" tls:{TlsPort}";
                return _uplinkHost == null
                    ? $"hub:{Port}{tlsPort}"
                    : $"hub:{Port}{tlsPort} uplink {_uplinkHost}:{_uplinkPort}{(_uplinkTls ? " tls" : string.Empty)}";
            }
        }

        /// <summary>
        /// Gets the number of members currently joined.
        /// </summary>
        public int MemberCount
        {
            get { lock (_membersLock) { return _members.Count; } }
        }

        /// <summary>
        /// Gets how many of the members are machines rather than other hubs.
        /// </summary>
        public int MachineMemberCount
        {
            get
            {
                lock (_membersLock)
                {
                    int n = 0;
                    for (int i = 0; i < _members.Count; i++)
                    {
                        if (_members[i].Role == RoleMachine)
                        {
                            n++;
                        }
                    }

                    return n;
                }
            }
        }

        /// <summary>
        /// Gets the number of frames received from members.
        /// </summary>
        public long FramesIn
        {
            get { return Interlocked.Read(ref _framesIn); }
        }

        /// <summary>
        /// Gets the number of frame copies sent on to other members.
        /// </summary>
        public long FramesForwarded
        {
            get { return Interlocked.Read(ref _framesForwarded); }
        }

        /// <summary>
        /// Gets the number of copies dropped because a member had fallen behind.
        /// </summary>
        public long FramesDroppedSlow
        {
            get { return Interlocked.Read(ref _framesDroppedSlow); }
        }

        /// <summary>
        /// Gets the number of frames dropped because they had been round a loop.
        /// </summary>
        public long FramesDroppedLoop
        {
            get { return Interlocked.Read(ref _framesDroppedLoop); }
        }

        /// <summary>
        /// Gets the number of frames dropped because their hop count ran out.
        /// </summary>
        public long FramesDroppedTtl
        {
            get { return Interlocked.Read(ref _framesDroppedTtl); }
        }

        /// <summary>
        /// Starts listening and, when configured, joins the remote hub.
        /// </summary>
        /// <exception cref="SocketException">
        /// Thrown when the port cannot be bound.
        /// </exception>
        public void Start()
        {
            _stopRequested = false;

            if (_listenPort >= 0)
            {
                _listener = new TcpListener(_bindAddress, _listenPort);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;

                _acceptThread = new Thread(AcceptLoop) { Name = "XmsgHubAccept", IsBackground = true };
                _acceptThread.Start();
            }

            if (_tlsCertificate != null && _tlsListenPort >= 0)
            {
                try
                {
                    _tlsListener = new TcpListener(_tlsBindAddress, _tlsListenPort);
                    _tlsListener.Start();
                }
                catch (SocketException)
                {
                    // The plain port is already open; close it again so a failed start leaves nothing listening.
                    try { _listener?.Stop(); } catch (Exception) { }
                    _listener = null;
                    _tlsListener = null;
                    throw;
                }

                TlsPort = ((IPEndPoint)_tlsListener.LocalEndpoint).Port;
                _tlsAcceptThread = new Thread(TlsAcceptLoop) { Name = "XmsgHubAcceptTls", IsBackground = true };
                _tlsAcceptThread.Start();
            }

            if (_uplinkHost != null)
            {
                _uplinkThread = new Thread(UplinkLoop) { Name = "XmsgHubUplink", IsBackground = true };
                _uplinkThread.Start();
            }
        }

        /// <summary>
        /// Stops the hub and disconnects every member. Idempotent.
        /// </summary>
        public void Stop()
        {
            _stopRequested = true;

            try { _listener?.Stop(); } catch (Exception) { }
            _listener = null;
            try { _tlsListener?.Stop(); } catch (Exception) { }
            _tlsListener = null;

            // Connections still in TLS or the login are not members yet; close them so their threads end.
            TcpClient[] settingUp;
            lock (_settingUpLock)
            {
                settingUp = _settingUp.ToArray();
                _settingUp.Clear();
            }

            for (int i = 0; i < settingUp.Length; i++)
            {
                try { settingUp[i].Close(); } catch (Exception) { }
            }

            Member[] members;
            lock (_membersLock)
            {
                members = _members.ToArray();
                _members.Clear();
            }

            for (int i = 0; i < members.Length; i++)
            {
                members[i].Close();
            }

            _acceptThread?.Join(2000);
            _tlsAcceptThread?.Join(2000);
            _uplinkThread?.Join(2000);
            _acceptThread = null;
            _tlsAcceptThread = null;
            _uplinkThread = null;
            TlsPort = 0;

            // Close the capture LAST, once no member thread can still be writing into it.
            PcapWriter? capture = _capture;
            _capture = null;
            if (capture != null)
            {
                capture.Dispose();
            }
        }

        /// <summary>
        /// Returns a snapshot of every member joined now.
        /// </summary>
        /// <returns>
        /// One entry per member, in the order they joined.
        /// </returns>
        public HubMemberInfo[] GetMembers()
        {
            Member[] members;
            lock (_membersLock)
            {
                members = _members.ToArray();
            }

            HubMemberInfo[] result = new HubMemberInfo[members.Length];
            for (int i = 0; i < members.Length; i++)
            {
                result[i] = members[i].Snapshot();
            }

            return result;
        }

        /// <summary>
        /// Accepts members until stopped.
        /// </summary>
        private void AcceptLoop()
        {
            Raise($"listening on port {Port}");

            while (!_stopRequested)
            {
                TcpClient client;
                try
                {
                    client = _listener!.AcceptTcpClient();
                }
                catch (Exception)
                {
                    if (_stopRequested)
                    {
                        break;
                    }

                    Thread.Sleep(50);
                    continue;
                }

                NetworkStream stream;
                try
                {
                    stream = client.GetStream();
                }
                catch (Exception)
                {
                    try { client.Close(); } catch (Exception) { }
                    continue;
                }

                AddMember(client, stream, isUplink: false, firstByte: -1, tls: false);
            }
        }

        /// <summary>
        /// Accepts members on the TLS port until stopped. Each connection is set up (TLS, then the login) on a thread of
        /// its own, so one slow or silent caller cannot hold up the next.
        /// </summary>
        private void TlsAcceptLoop()
        {
            Raise($"listening for TLS on {_tlsBindAddress}:{TlsPort}, certificate {_tlsCertificate!.Subject}, "
                + $"SHA-256 {HubTls.Sha256Thumbprint(_tlsCertificate)} (the pin for 'host:port tls:PIN')");

            while (!_stopRequested)
            {
                TcpClient client;
                try
                {
                    client = _tlsListener!.AcceptTcpClient();
                }
                catch (Exception)
                {
                    if (_stopRequested)
                    {
                        break;
                    }

                    Thread.Sleep(50);
                    continue;
                }

                lock (_settingUpLock)
                {
                    _settingUp.Add(client);
                }

                Thread setup = new Thread(() => SetUpTlsMember(client)) { Name = "XmsgHubTlsSetup", IsBackground = true };
                setup.Start();
            }
        }

        /// <summary>
        /// Takes one call to the TLS port: brings TLS up, reads the login when one is sent or needed, and then joins the
        /// caller as a member.
        /// </summary>
        /// <param name="client">
        /// The call.
        /// </param>
        /// <remarks>
        /// <para>
        /// The hub reads the caller's first byte (see <see cref="HubLogin"/>): a login is checked and answered; any other
        /// byte is kept as the first byte of the hello, which only a caller from 127.0.0.1 may do. A caller from any other
        /// address must log in, and is closed without one.
        /// </para>
        /// <para>
        /// TLS and the login must be done within <see cref="TlsSetupSeconds"/> seconds, so a caller that connects and says
        /// nothing does not keep a thread for ever.
        /// </para>
        /// </remarks>
        private void SetUpTlsMember(TcpClient client)
        {
            string where = "unknown";
            IPAddress? from = null;
            try
            {
                IPEndPoint? remote = client.Client.RemoteEndPoint as IPEndPoint;
                if (remote != null)
                {
                    where = remote.ToString();
                    from = remote.Address;
                }
            }
            catch (Exception)
            {
                // The caller has gone already; the TLS step below fails and says so.
            }

            bool fromOtherComputer = !HubTls.IsLoopback(from);
            SslStream? tls = null;
            string? refused = null;
            int firstByte = -1;
            try
            {
                client.NoDelay = true;
                client.ReceiveTimeout = TlsSetupSeconds * 1000;
                client.SendTimeout = TlsSetupSeconds * 1000;
                tls = new SslStream(client.GetStream(), false);
                tls.AuthenticateAsServer(_tlsCertificate!, false, SslProtocols.None, false);

                byte[] first = new byte[1];
                int got = tls.Read(first, 0, 1);
                if (got == 0)
                {
                    refused = "closed before its first byte";
                }
                else if (first[0] == HubLogin.Mark)
                {
                    string user;
                    string password;
                    bool versionKnown;
                    bool isLogin = HubLogin.ReadAfterMark(tls, out user, out password, out versionKnown);
                    HubLoginCheck? check = _loginCheck;
                    HubLoginAnswerCheck? answerCheck = LoginAnswerCheck;

                    // C7 (Ronny, 2026-12-12): the answer says which reason it is. Sent only here, after the caller sent
                    // the login mark: a caller on this computer may send the hub hello instead, and gets no answer byte.
                    byte answer;
                    if (!versionKnown)
                    {
                        answer = HubLogin.VersionNotKnown;
                    }
                    else if (!isLogin)
                    {
                        answer = HubLogin.Refused;
                    }
                    else if (answerCheck != null)
                    {
                        answer = answerCheck(user, password);
                    }
                    else if (check == null)
                    {
                        answer = HubLogin.NoLoginSetUp;
                    }
                    else
                    {
                        answer = check(user, password) ? HubLogin.Accepted : HubLogin.WrongNameOrPassword;
                    }

                    byte[] reply = HubLogin.EncodeAnswer(answer);
                    tls.Write(reply, 0, reply.Length);
                    tls.Flush();
                    if (answer == HubLogin.Accepted)
                    {
                        Raise($"TLS member {where} logged in as '{user}'");
                    }
                    else
                    {
                        refused = !isLogin && versionKnown ? "sent bytes that are not a login"
                            : $"login as '{user}' refused: {HubLogin.Describe(answer)}";
                    }
                }
                else if (fromOtherComputer)
                {
                    refused = "is from another computer and did not log in before its hello";
                }
                else
                {
                    firstByte = first[0];
                }
            }
            catch (Exception ex) when (ex is IOException || ex is AuthenticationException || ex is SocketException || ex is ObjectDisposedException || ex is InvalidOperationException)
            {
                refused = _stopRequested ? string.Empty : "failed in TLS or the login: " + ex.Message;
            }

            lock (_settingUpLock)
            {
                _settingUp.Remove(client);
            }

            if (refused != null || _stopRequested)
            {
                if (!string.IsNullOrEmpty(refused))
                {
                    Raise($"TLS member {where} {refused}; the connection is closed");
                }

                try { tls?.Dispose(); } catch (Exception) { }
                try { client.Close(); } catch (Exception) { }
                return;
            }

            // Set up: from here the member waits on its frames for as long as it likes, as on the plain port.
            client.ReceiveTimeout = 0;
            client.SendTimeout = 0;
            AddMember(client, tls!, isUplink: false, firstByte: firstByte, tls: true);
        }

        /// <summary>
        /// Brings TLS up on the uplink, checking the far hub's certificate, and logs in when a user is set.
        /// </summary>
        /// <param name="client">
        /// The connected uplink.
        /// </param>
        /// <returns>
        /// The stream, TLS up and logged in.
        /// </returns>
        /// <exception cref="AuthenticationException">
        /// Thrown when the far certificate is refused.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when the far hub refuses the login or the connection fails.
        /// </exception>
        private Stream OpenTlsUplink(TcpClient client)
        {
            string? pin = _uplinkPin;
            client.ReceiveTimeout = TlsSetupSeconds * 1000;
            client.SendTimeout = TlsSetupSeconds * 1000;
            SslStream tls = new SslStream(
                client.GetStream(),
                false,
                delegate (object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
                {
                    return HubTls.CheckServer(certificate, errors, pin);
                });
            try
            {
                tls.AuthenticateAsClient(_uplinkHost!);
                if (_uplinkUser != null)
                {
                    byte[] login = HubLogin.Encode(_uplinkUser, _uplinkPassword ?? string.Empty);
                    tls.Write(login, 0, login.Length);
                    tls.Flush();
                    string reason;
                    if (HubLogin.ReadAnswer(tls, out reason) != HubLogin.Accepted)
                    {
                        throw new IOException($"the far hub refused the login as '{_uplinkUser}': {reason}");
                    }
                }
            }
            catch
            {
                tls.Dispose();
                throw;
            }

            client.ReceiveTimeout = 0;
            client.SendTimeout = 0;
            return tls;
        }

        /// <summary>
        /// Keeps a connection to the remote hub, redialling when it drops.
        /// </summary>
        private void UplinkLoop()
        {
            // C7 (Ronny, 2026-12-12): the reason the last try failed. A failure is logged when its reason is new, so a far
            // hub that is down is told once, not every 2 s, and a change (down, then refusing the login) is told again.
            string lastFailure = string.Empty;
            while (!_stopRequested)
            {
                Interlocked.Increment(ref _uplinkAttempts);
                TcpClient client = new TcpClient();
                try
                {
                    client.Connect(_uplinkHost!, _uplinkPort);
                    if (lastFailure.Length > 0)
                    {
                        Raise($"uplink: reached the far hub at {_uplinkHost}:{_uplinkPort} again");
                        lastFailure = string.Empty;
                    }
                }
                catch (Exception ex)
                {
                    string reason = $"uplink: cannot reach the far hub at {_uplinkHost}:{_uplinkPort}: {ex.Message}; trying again every 2 s";
                    if (reason != lastFailure)
                    {
                        Raise(reason);
                        lastFailure = reason;
                    }

                    try { client.Close(); } catch (Exception) { }
                    if (_stopRequested)
                    {
                        break;
                    }

                    Thread.Sleep(2000);   // the remote hub may not be up yet
                    continue;
                }

                Stream stream;
                try
                {
                    stream = _uplinkTls ? OpenTlsUplink(client) : client.GetStream();
                }
                catch (Exception ex) when (ex is IOException || ex is AuthenticationException || ex is SocketException || ex is ArgumentException)
                {
                    // A refused certificate or login is told every time: it does not mend itself by redialling.
                    Raise($"uplink failed in TLS or the login: {ex.Message}; redialling in 2 s");
                    try { client.Close(); } catch (Exception) { }
                    if (_stopRequested)
                    {
                        break;
                    }

                    Thread.Sleep(2000);
                    continue;
                }

                Member? member = AddMember(client, stream, isUplink: true, firstByte: -1, tls: _uplinkTls);
                if (member == null)
                {
                    Thread.Sleep(2000);
                    continue;
                }

                // Hold here until that member's reader ends, then redial.
                member.WaitForClose();
                if (!_stopRequested)
                {
                    Raise("uplink dropped, redialling");
                    Thread.Sleep(1000);
                }
            }
        }

        /// <summary>
        /// Completes the handshake on a new connection and starts serving it.
        /// </summary>
        /// <param name="client">
        /// The connected socket.
        /// </param>
        /// <param name="stream">
        /// The stream the member speaks on: the socket's own stream, or TLS on top of it.
        /// </param>
        /// <param name="isUplink">
        /// True when this is our outgoing connection to another hub.
        /// </param>
        /// <param name="firstByte">
        /// The first byte of the peer's hello when the TLS setup already read it, or -1.
        /// </param>
        /// <param name="tls">
        /// True when the member speaks TLS, for its name in the log and the member list.
        /// </param>
        /// <returns>
        /// The member, or null when the handshake failed.
        /// </returns>
        private Member? AddMember(TcpClient client, Stream stream, bool isUplink, int firstByte, bool tls)
        {
            byte peerRole;

            try
            {
                client.NoDelay = true;

                // We always announce ourselves as a hub. The peer's byte tells us what it is.
                if (!Handshake(stream, RoleHub, firstByte, out peerRole))
                {
                    try { client.Close(); } catch (Exception) { }
                    Raise("a connection failed the handshake and was dropped");
                    return null;
                }
            }
            catch (Exception)
            {
                try { client.Close(); } catch (Exception) { }
                return null;
            }

            Member member = new Member(this, client, stream, peerRole, isUplink, tls);

            lock (_membersLock)
            {
                _members.Add(member);
            }

            Raise($"member joined: {member.Name} ({(peerRole == RoleHub ? "hub" : "machine")}), {MemberCount} total");
            member.Start();
            return member;
        }

        /// <summary>
        /// Removes a member that has disconnected.
        /// </summary>
        /// <param name="member">
        /// The member to remove.
        /// </param>
        internal void RemoveMember(Member member)
        {
            bool removed;
            lock (_membersLock)
            {
                removed = _members.Remove(member);
            }

            if (removed)
            {
                Raise($"member left: {member.Name}, {MemberCount} remain");
            }
        }

        /// <summary>
        /// Repeats one frame to every member except the one it came from.
        /// </summary>
        /// <param name="from">
        /// The member the frame arrived on.
        /// </param>
        /// <param name="frame">
        /// The frame bytes, without any hub markers.
        /// </param>
        /// <param name="length">
        /// The number of valid bytes.
        /// </param>
        /// <param name="ttl">
        /// Remaining hub hops.
        /// </param>
        /// <param name="originId">
        /// The hub that first put this frame on a hub link, or this hub when it arrived from a
        /// machine.
        /// </param>
        internal void Repeat(Member from, byte[] frame, int length, byte ttl, uint originId)
        {
            Interlocked.Increment(ref _framesIn);

            // Store it BEFORE any of the checks below can drop it. A dropped frame is exactly the
            // kind of thing a capture exists to show, and leaving it out would make the pcap agree
            // with whatever the hub already believes.
            PcapWriter? capture = _capture;
            if (capture != null)
            {
                capture.Write(frame, length);
            }

            // The buffer of recent frames is written once per frame, AFTER the hub has decided what
            // to do with it, so each entry can say what happened (forwarded, or dropped and why).
            HubFrameRing? frameLog = FrameLog;
            DateTime arrivedUtc = frameLog == null ? default : DateTime.UtcNow;

            if (originId == _originId && from.Role == RoleHub)
            {
                // It has been round a circle and come back to us.
                Interlocked.Increment(ref _framesDroppedLoop);
                frameLog?.Add(arrivedUtc, from.Name, new ReadOnlySpan<byte>(frame, 0, length), HubFrameOutcome.DroppedLoop, 0, 0);
                return;
            }

            if (ttl == 0)
            {
                Interlocked.Increment(ref _framesDroppedTtl);
                frameLog?.Add(arrivedUtc, from.Name, new ReadOnlySpan<byte>(frame, 0, length), HubFrameOutcome.DroppedTtl, 0, 0);
                return;
            }

            byte outgoingTtl = (byte)(ttl - 1);

            Member[] targets;
            lock (_membersLock)
            {
                targets = _members.ToArray();
            }

            lock (_passageLock)
            {
                ForwardAndRecord(from, frame, length, outgoingTtl, originId, targets, frameLog, arrivedUtc);
            }
        }

        // Queues one frame to every member but the one it came from, then writes its record.
        // Called under _passageLock: the record's place in the buffer is the frame's place in the
        // order of passage.
        private void ForwardAndRecord(
            Member from,
            byte[] frame,
            int length,
            byte outgoingTtl,
            uint originId,
            Member[] targets,
            HubFrameRing? frameLog,
            DateTime arrivedUtc)
        {
            int sent = 0;
            int dropped = 0;
            for (int i = 0; i < targets.Length; i++)
            {
                Member target = targets[i];
                if (ReferenceEquals(target, from))
                {
                    continue;   // never back out of the port it came in on
                }

                if (target.Enqueue(frame, length, outgoingTtl, originId))
                {
                    Interlocked.Increment(ref _framesForwarded);
                    sent++;
                }
                else
                {
                    Interlocked.Increment(ref _framesDroppedSlow);
                    dropped++;
                }
            }

            frameLog?.Add(arrivedUtc, from.Name, new ReadOnlySpan<byte>(frame, 0, length), HubFrameOutcome.Forwarded, sent, dropped);
        }

        /// <summary>
        /// Exchanges the 5-byte hello and reads the peer's role.
        /// </summary>
        /// <param name="stream">
        /// The connected stream.
        /// </param>
        /// <param name="ourRole">
        /// The role byte we announce.
        /// </param>
        /// <param name="firstByte">
        /// The first byte of the peer's hello when it was already read (on the TLS port, to see whether a login came
        /// first), or -1.
        /// </param>
        /// <param name="peerRole">
        /// Receives the peer's role byte.
        /// </param>
        /// <returns>
        /// True when the peer sent the expected magic.
        /// </returns>
        private static bool Handshake(Stream stream, byte ourRole, int firstByte, out byte peerRole)
        {
            peerRole = RoleMachine;

            byte[] hello = new byte[5];
            hello[0] = Magic[0];
            hello[1] = Magic[1];
            hello[2] = Magic[2];
            hello[3] = Magic[3];
            hello[4] = ourRole;

            stream.Write(hello, 0, hello.Length);
            stream.Flush();

            byte[] peer = new byte[5];
            if (firstByte >= 0)
            {
                peer[0] = (byte)firstByte;
                byte[] rest = new byte[4];
                if (!ReadExactly(stream, rest, 4))
                {
                    return false;
                }

                Buffer.BlockCopy(rest, 0, peer, 1, 4);
            }
            else if (!ReadExactly(stream, peer, 5))
            {
                return false;
            }

            for (int i = 0; i < Magic.Length; i++)
            {
                if (peer[i] != Magic[i])
                {
                    return false;
                }
            }

            peerRole = peer[4];
            return true;
        }

        /// <summary>
        /// Reads exactly the requested number of bytes.
        /// </summary>
        /// <param name="stream">
        /// The stream to read.
        /// </param>
        /// <param name="buffer">
        /// The destination.
        /// </param>
        /// <param name="count">
        /// How many bytes are needed.
        /// </param>
        /// <returns>
        /// True when all of them arrived.
        /// </returns>
        internal static bool ReadExactly(Stream stream, byte[] buffer, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n;
                try
                {
                    n = stream.Read(buffer, got, count - got);
                }
                catch (Exception)
                {
                    return false;
                }

                if (n <= 0)
                {
                    return false;
                }

                got += n;
            }

            return true;
        }

        /// <summary>
        /// Gets how many times the uplink has tried to reach the far hub since the hub started.
        /// </summary>
        public int UplinkAttempts => Volatile.Read(ref _uplinkAttempts);

        private int _uplinkAttempts;

        /// <summary>
        /// Raises the log event.
        /// </summary>
        /// <param name="message">
        /// The message.
        /// </param>
        internal void Raise(string message)
        {
            Log?.Invoke(message);
        }
    }
}
