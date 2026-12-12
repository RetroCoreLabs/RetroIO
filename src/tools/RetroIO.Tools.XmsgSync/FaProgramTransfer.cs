//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Threading;

using RetroIO.Protocols.Xmsg;
using RetroIO.Protocols.Xmsg.Api;
using RetroIO.Protocols.Xmsg.Fa;

namespace RetroIO.Tools.XmsgSync
{
    /// <summary>
    /// One conversation with a SINTRAN machine's <c>*FA-SERVER</c>, carried through the node over the program port:
    /// the connect letter, the server's session port, the requests and answers, the goodbye.
    /// </summary>
    /// <remarks>
    /// <para><b>What the node does and what this does</b></para>
    /// The node owns the link: datagram sequence, link seed, LAPB, Flags 1, fragments (RetroServer
    /// <c>docs/XMSG-PLUGIN-SERVERS.md</c>, "Who does what"). This class opens one XMSG port, sends the connect letter
    /// with <c>SendLetter</c> to <c>*FA-SERVER</c> on the named machine, and from then on sends each file-server
    /// message with <c>Send</c> to the session port the server answered from. It never owns a link, so it can never
    /// end one: a link teardown (DISC) after a transfer is what killed the far machine's XMSG, fourteen times out of
    /// fourteen on 2026-08-22 (RetroIO <c>SyncDaemon</c>, the note on the pull side). Here the link stays the node's.
    /// <para><b>Ported from the frame-level clients</b></para>
    /// Every rule here comes from <c>FaWriteDriver</c>, <c>FaReadDriver</c> (RetroIO.Protocols.Xmsg.Servers) and
    /// <c>FaPushRun</c>, <c>FaPullRun</c> (RetroIO.Protocols.Xmsg.Hosting), each measured against a real machine; the
    /// measurement is named where the rule is applied. What changed is only where a message goes: to a port through the
    /// node instead of into a frame. The sequencing itself is RetroIO's <c>FaClientWriteSession</c> and
    /// <c>FaClientReadSession</c>, unchanged.
    /// <para><b>Frame flags and role byte</b></para>
    /// Every message is sent SECURE. The node then gives the frame flags <c>0x82</c> and the role <c>0x84</c>
    /// (<c>XmsgKernelServer.DefaultFrameFlags</c>, and <c>XmsgOptionConversion</c>: XFSEC is role 84h, measured), which is
    /// what a real ND puts on every file-server message (<c>FaWriteDriver</c>, the note at SendRelease). The frame-level
    /// driver sent its requests with <c>0x96</c>/<c>0x00</c> and only the goodbye with <c>0x82</c>/<c>0x84</c>; whether
    /// a real SINTRAN file server treats the two alike is NOT VERIFIED.
    /// </remarks>
    public abstract class FaProgramTransfer
    {
        /// <summary>
        /// The file server's name.
        /// </summary>
        /// <remarks>
        /// <c>FaServer.ServerName</c> in RetroIO.Protocols.Xmsg.Servers.
        /// </remarks>
        public const string FileServerName = "*FA-SERVER";

        /// <summary>
        /// How many connect letters are sent in all before giving up.
        /// </summary>
        /// <remarks>
        /// Bounded and said out loud: an unbounded retry against a peer that refuses for another reason turns one
        /// stall into a flood that buries the evidence (<c>FaPushRun.MaxConnectAttempts</c>).
        /// </remarks>
        public const int MaxConnectAttempts = 4;

        /// <summary>
        /// The serial the connect letter carries; the confirmation echoes it.
        /// </summary>
        /// <remarks>
        /// <c>1B</c>, as the frame-level drivers send. MEASURED 2026-12-09 on a copy of D100: a letter to
        /// <c>*FA-SERVER</c> with serial <c>1B</c> was answered and with serial 0 never was
        /// (<c>XmsgKernelServer.SendLetterToSystem</c> remarks).
        /// </remarks>
        public const byte LetterSerial = 0x1B;

        // Where the assigned connection number sits in a connection confirmation: the THIRD word of
        // {type, echoedRequestWord, connectionNumber, trailingWord} (FaWriteDriver.ConfirmConnectionNumberOffset).
        private const int ConfirmConnectionNumberOffset = 4;

        private readonly IXmsgKernel _kernel;
        private readonly LetterSender _letters;
        private readonly FaTarget _target;
        private readonly string _tag;
        private readonly byte[] _letter;
        private readonly byte[] _letterData;

        private XmsgPortNumber _port;
        private bool _portOpen;
        private bool _started;
        private bool _reported;
        private DateTime _deadlineUtc;

        private bool _letterSent;
        private bool _peerAnswered;
        private int _connectAttempts;
        private DateTime _letterSentUtc;
        private DateTime _nextLetterTryUtc;
        private bool _toldMachineUnknown;

        private XmsgMagicNumber _serverSession;
        private ushort _serverConversation;
        private FaClientConversation _conversation;

        private bool _releaseOwed;
        private ushort _sintranError;
        private string _ownFailure = string.Empty;

        // Why the ladder failed, kept when a write goes on to close its open file: closing clears the session's
        // failure so the close can run, and without this a failed push ended as "finished" and the sync recorded the
        // file as carried (FaPushRun, _failureBeforeClose).
        private string _failureBeforeContinue = string.Empty;

        /// <summary>
        /// Initializes a new instance of the <see cref="FaProgramTransfer"/> class.
        /// </summary>
        /// <param name="kernel">
        /// The XMSG calls, carried to the node.
        /// </param>
        /// <param name="letters">
        /// Sends a letter to a name on another machine (<c>RemoteXroutNames.SendLetter</c> with a system name).
        /// </param>
        /// <param name="target">
        /// Where the conversation goes.
        /// </param>
        /// <param name="tag">
        /// The word in front of each log line, such as <c>push</c>.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when an argument is null.
        /// </exception>
        protected FaProgramTransfer(IXmsgKernel kernel, LetterSender letters, FaTarget target, string tag)
        {
            _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
            _letters = letters ?? throw new ArgumentNullException(nameof(letters));
            _target = target ?? throw new ArgumentNullException(nameof(target));
            _tag = tag ?? throw new ArgumentNullException(nameof(tag));

            // The whole letter as the machine will receive it, built by RetroIO's FaConnectLetter (captured shape,
            // DOC/captures/ND-TO-ND-2026-08-08). The node writes the header and the two names itself
            // (XroutLetter.Build), so what is handed to SendLetter is only what follows them: the twelve bytes of
            // 07E2 0000 wwww 6400 A200 FF00. Taken out of the built letter rather than written a second time, and the
            // whole letter is kept to recognise it when XROUT hands it back refused (FaConnectLetter.TryReadReturnedStatus).
            _letter = FaConnectLetter.BuildBody(LetterSerial, FileServerName, target.Machine, target.LetterEchoWord);
            int dataAt = XroutLetter.UserDataOffset(_letter);
            _letterData = new byte[_letter.Length - dataAt];
            Array.Copy(_letter, dataAt, _letterData, 0, _letterData.Length);

            _serverConversation = target.Conversation;
            _conversation = new FaClientConversation(_serverConversation);
            Timeout = TimeSpan.FromSeconds(240);
            ConnectRetryAfter = TimeSpan.FromSeconds(5);
        }

        /// <summary>
        /// Sends a letter to a name on another machine.
        /// </summary>
        /// <param name="name">
        /// The name on that machine, here <c>*FA-SERVER</c>.
        /// </param>
        /// <param name="system">
        /// The machine's name.
        /// </param>
        /// <param name="serial">
        /// The serial, 1 to 255.
        /// </param>
        /// <param name="sender">
        /// The sending port's magic number; the server answers it.
        /// </param>
        /// <param name="data">
        /// What follows the letter header.
        /// </param>
        /// <returns>
        /// The node's XROUT status.
        /// </returns>
        public delegate XroutError LetterSender(string name, string system, byte serial, XmsgMagicNumber sender, ReadOnlySpan<byte> data);

        /// <summary>
        /// Takes one progress or failure line.
        /// </summary>
        /// <param name="line">
        /// The line.
        /// </param>
        public delegate void LogLine(string line);

        /// <summary>
        /// Gets or sets where progress and failure lines go; null drops them.
        /// </summary>
        public LogLine? Log { get; set; }

        /// <summary>
        /// Gets or sets how long the whole transfer may take before it gives up. 240 seconds by default.
        /// </summary>
        /// <remarks>
        /// A net, not a diagnosis (<c>--transfer-timeout</c> in xmsgrunner). Sized there against real transfers: a
        /// 107603-byte listing pulled in about 26 seconds and a 60355-byte push took about 50. A transfer that gives
        /// up still says goodbye when the server had answered, so its connection seat comes back.
        /// </remarks>
        public TimeSpan Timeout { get; set; }

        /// <summary>
        /// Gets or sets how long to wait for an answer to the connect letter before sending it again. 5 seconds.
        /// </summary>
        /// <remarks>
        /// The letter regularly went out before the peer was ready to answer it, and one letter sent once was a dead
        /// transfer with a healthy-looking log. MEASURED 2026-08-17 (<c>FaPushRun</c>, the connect-letter retry);
        /// the same for the pull, MEASURED 2026-08-21 (<c>FaPullRun</c>): a restart announcement from the machine
        /// orphaned the first letter. Only the connect letter is sent again; once the server has answered anything a
        /// lost message is a different problem.
        /// </remarks>
        public TimeSpan ConnectRetryAfter { get; set; }

        /// <summary>
        /// Gets the target.
        /// </summary>
        public FaTarget Target
        {
            get { return _target; }
        }

        /// <summary>
        /// Gets a value indicating whether the transfer is over, either way, and the goodbye it owed has gone.
        /// </summary>
        public bool Finished
        {
            get
            {
                // Not finished while a goodbye is still owed: stopping there would leave the server holding the
                // connection seat (FaPushRun.Finished).
                if (_releaseOwed)
                {
                    return false;
                }

                return _ownFailure.Length > 0 || SessionDone || SessionFailure.Length > 0;
            }
        }

        /// <summary>
        /// Gets a value indicating whether the transfer ended badly.
        /// </summary>
        /// <remarks>
        /// <see cref="Finished"/> says it is over, not that it worked; reading it as success is how a push the machine
        /// refused with SINTRAN error 39 came to exit 0 (MEASURED 2026-08-18, <c>FaPushRun.Failed</c>).
        /// </remarks>
        public bool Failed
        {
            get { return Failure.Length > 0; }
        }

        /// <summary>
        /// Gets why the transfer failed, in the server's own words where there are any; empty when it did not.
        /// </summary>
        public string Failure
        {
            get
            {
                if (_ownFailure.Length > 0)
                {
                    return _ownFailure;
                }

                return _failureBeforeContinue.Length > 0 ? _failureBeforeContinue : SessionFailure;
            }
        }

        /// <summary>
        /// Gets the SINTRAN error number the server refused with, or 0.
        /// </summary>
        /// <remarks>
        /// A number beside the words because a caller decides on it: the sync treats 62, "File already exists", as
        /// the answer to a question it could not otherwise ask (<c>FaWriteDriver.SintranError</c>).
        /// </remarks>
        public int SintranError
        {
            get { return _sintranError; }
        }

        /// <summary>
        /// Gets the conversation number in force: the target's until the server's confirmation names its own.
        /// </summary>
        protected ushort ServerConversation
        {
            get { return _serverConversation; }
        }

        /// <summary>
        /// Gets the request, content and short acknowledgement builder of this conversation.
        /// </summary>
        protected FaClientConversation Conversation
        {
            get { return _conversation; }
        }

        /// <summary>
        /// Gets what the ladder wants to do next.
        /// </summary>
        protected abstract FaClientAction SessionNextAction { get; }

        /// <summary>
        /// Gets a value indicating whether the server's confirmation has arrived.
        /// </summary>
        protected abstract bool SessionIsConnected { get; }

        /// <summary>
        /// Gets why the ladder failed, or empty.
        /// </summary>
        protected abstract string SessionFailure { get; }

        /// <summary>
        /// Gets the operation the current ladder step sends.
        /// </summary>
        protected abstract FaOperation SessionCurrentOperation { get; }

        /// <summary>
        /// Gets a value indicating whether the ladder has finished well.
        /// </summary>
        protected bool SessionDone
        {
            get { return SessionNextAction == FaClientAction.Done; }
        }

        /// <summary>
        /// Runs the transfer to its end: steps it, and waits a few milliseconds whenever nothing happened.
        /// </summary>
        /// <param name="cancel">
        /// Gives up early; the transfer still says goodbye when it owes one, within the timeout.
        /// </param>
        /// <returns>
        /// True when the transfer worked.
        /// </returns>
        public bool Run(CancellationToken cancel)
        {
            bool cancelled = false;
            while (!Finished)
            {
                if (cancel.IsCancellationRequested && !cancelled)
                {
                    cancelled = true;
                    GiveUp("stopped by the user");
                }

                if (!Step(DateTime.UtcNow))
                {
                    Thread.Sleep(5);
                }
            }

            Step(DateTime.UtcNow);
            return !Failed;
        }

        /// <summary>
        /// Does whatever can be done now: reads what arrived, sends what is next, sends the letter again when the
        /// server is silent, gives up when the time is out. Never blocks waiting for the server.
        /// </summary>
        /// <param name="nowUtc">
        /// The time now.
        /// </param>
        /// <returns>
        /// True when something arrived or was sent.
        /// </returns>
        public bool Step(DateTime nowUtc)
        {
            if (!_started)
            {
                if (!Start(nowUtc))
                {
                    ReportIfFinished();
                    return true;
                }
            }

            bool busy = ReadArrivals();

            if (!Finished && nowUtc >= _deadlineUtc)
            {
                GiveUp("did not finish within " + Timeout.TotalSeconds.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + " s");
            }

            if (!Finished)
            {
                busy |= SendNext(nowUtc);
            }

            ReportIfFinished();
            return busy;
        }

        /// <summary>
        /// Ends the transfer as failed for a reason found here, and owes the server its goodbye when it had answered.
        /// </summary>
        /// <param name="reason">
        /// Why, in words for a person.
        /// </param>
        /// <remarks>
        /// The seat belongs to the conversation and only the goodbye gives it back (<c>FaWriteDriver.GiveUp</c>,
        /// <c>DOC\CARVE-FA-SEAT-LEAK-2026-08-18.md</c>). Nothing is owed before the server has answered.
        /// </remarks>
        public void GiveUp(string reason)
        {
            if (reason == null)
            {
                throw new ArgumentNullException(nameof(reason));
            }

            if (Finished)
            {
                return;
            }

            bool connected = SessionIsConnected;
            bool done = SessionDone;
            SessionOnRejected(reason);
            _releaseOwed = connected && !done;
        }

        /// <summary>
        /// Tells the ladder the confirmation arrived.
        /// </summary>
        protected abstract void SessionOnConnectionConfirmed();

        /// <summary>
        /// Tells the ladder the connect letter went.
        /// </summary>
        protected abstract void SessionOnConnectLetterSent();

        /// <summary>
        /// Tells the ladder the request went.
        /// </summary>
        protected abstract void SessionOnRequestSent();

        /// <summary>
        /// Tells the ladder our short acknowledgement went.
        /// </summary>
        protected abstract void SessionOnShortAckSent();

        /// <summary>
        /// Tells the ladder the server's short acknowledgement arrived.
        /// </summary>
        protected abstract void SessionOnShortAckReceived();

        /// <summary>
        /// Tells the ladder a reply arrived.
        /// </summary>
        /// <param name="operation">
        /// The operation it answers.
        /// </param>
        /// <param name="sequence">
        /// Its exchange sequence.
        /// </param>
        protected abstract void SessionOnReplyReceived(FaOperation operation, ushort sequence);

        /// <summary>
        /// Tells the ladder the goodbye went.
        /// </summary>
        protected abstract void SessionOnReleaseSent();

        /// <summary>
        /// Ends the ladder as failed.
        /// </summary>
        /// <param name="reason">
        /// Why.
        /// </param>
        protected abstract void SessionOnRejected(string reason);

        /// <summary>
        /// Builds the request for the current ladder step.
        /// </summary>
        /// <returns>
        /// The whole message.
        /// </returns>
        protected abstract byte[] BuildRequestBody();

        /// <summary>
        /// Builds the content messages for the next block; only a write sends any.
        /// </summary>
        /// <returns>
        /// The messages, in order.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Always, unless a write overrides it.
        /// </exception>
        protected virtual byte[][] BuildContentMessages()
        {
            throw new InvalidOperationException("The " + _tag + " ladder asked to send content, which only a write does.");
        }

        /// <summary>
        /// Tells the ladder the content messages went; only a write sends any.
        /// </summary>
        protected virtual void SessionOnDataSent()
        {
        }

        /// <summary>
        /// Takes a request-type message before the reply check, for a read's content messages.
        /// </summary>
        /// <param name="body">
        /// The message.
        /// </param>
        /// <returns>
        /// True when it was taken.
        /// </returns>
        protected virtual bool TakeOtherMessage(byte[] body)
        {
            return false;
        }

        /// <summary>
        /// Reads what a reply carries before the ladder steps on: a read takes the file length and page count here.
        /// </summary>
        /// <param name="operation">
        /// The operation the reply answers.
        /// </param>
        /// <param name="body">
        /// The reply.
        /// </param>
        protected virtual void BeforeReply(FaOperation operation, byte[] body)
        {
        }

        /// <summary>
        /// Called once when the ladder failed: a write with its file still open on the machine goes on far enough to
        /// close it.
        /// </summary>
        /// <returns>
        /// True when the ladder has more to send.
        /// </returns>
        protected virtual bool ContinueAfterFailure()
        {
            return false;
        }

        /// <summary>
        /// Called once when the ladder finished well; a read writes its file here.
        /// </summary>
        /// <returns>
        /// Empty, or why the local side failed.
        /// </returns>
        protected virtual string Complete()
        {
            return string.Empty;
        }

        /// <summary>
        /// Says, once, how the transfer ended well.
        /// </summary>
        /// <returns>
        /// The line.
        /// </returns>
        protected abstract string DescribeSuccess();

        /// <summary>
        /// Writes one line to <see cref="Log"/>, with the tag in front.
        /// </summary>
        /// <param name="line">
        /// The line.
        /// </param>
        protected void Say(string line)
        {
            Log?.Invoke("[" + _tag + "] " + line);
        }

        private bool Start(DateTime nowUtc)
        {
            _started = true;
            _deadlineUtc = nowUtc + Timeout;
            XmsgStatus opened = _kernel.OpenPort(out _port);
            if (opened.IsError)
            {
                _ownFailure = "the node would not open a port: XMSG status " + opened.Explain();
                return false;
            }

            _portOpen = true;
            return true;
        }

        private bool ReadArrivals()
        {
            bool any = false;
            while (_portOpen)
            {
                XmsgReceiveResult arrived = _kernel.Receive(_port, XmsgWaitOptions.None);
                if (!arrived.Received)
                {
                    break;
                }

                any = true;
                XmsgMagicNumber sender = _kernel.GetMessageStatus(arrived.Message).Sender;
                byte[] body = new byte[arrived.Length ?? 0];
                int read = 0;
                if (body.Length > 0)
                {
                    _kernel.Read(arrived.Message, body, 0, out read);
                }

                _kernel.ReleaseBuffer(arrived.Message);
                if (read < body.Length)
                {
                    Array.Resize(ref body, read);
                }

                OnArrived(arrived, sender, body);
            }

            return any;
        }

        private void OnArrived(XmsgReceiveResult arrived, XmsgMagicNumber sender, byte[] body)
        {
            // One of OUR secure messages came back undelivered (XMTRE): the server's session port is gone. Nothing
            // more can be said to it, so no goodbye is owed.
            if (arrived.MessageType == XmsgMessageType.XMTRE)
            {
                Fail("a message to the file server came back undelivered: "
                    + (arrived.ReturnReason.HasValue ? XmsgCodeText.Explain(arrived.ReturnReason.Value) : "no reason given"));
                return;
            }

            // A REFUSED LETTER COMES BACK WHOLE, with XROUT's status over the service byte. MEASURED on D100
            // 2026-12-01: XRUNN after its XMSG had restarted and *FA-SERVER was not registered again; the old clients
            // waited out their whole ceiling on it (FaConnectLetter.TryReadReturnedStatus remarks).
            XroutError refused;
            if (!SessionIsConnected && FaConnectLetter.TryReadReturnedStatus(_letter, body, out refused))
            {
                Fail(_target.Machine + "'s XROUT refused the connect letter to " + FileServerName + ": " + XmsgCodeText.Explain(refused));
                return;
            }

            // Everything that arrives here came to OUR port: the node delivers by port, so another conversation's
            // traffic (a machine listing our own file server, measured 2026-08-10, FaReadDriver.OnFrame) never reaches
            // this conversation. Every message the peer sends us is shown, matched or not: a driver that drops what it
            // does not expect cannot be debugged from its own log (FaPushRun.OnFrame, the XRUNN answer that was read as
            // silence).
            if (_letterSent)
            {
                _peerAnswered = true;
            }

            int show = body.Length < 16 ? body.Length : 16;
            Say("<- " + body.Length + " byte(s) from " + sender + ": " + Convert.ToHexString(body, 0, show) + (body.Length > show ? "..." : string.Empty));

            if (Finished || body.Length < FaExchangeCodec.QformOffset)
            {
                return;
            }

            FaMessageType type = (FaMessageType)NdEndian.GetBe16(body, 0);
            if (type == FaMessageType.ConnectionConfirm)
            {
                // A RETRANSMITTED CONFIRM MUST NOT RESTART THE CONVERSATION: rebuilding the conversation resets the
                // message counter and the session token. MEASURED 2026-08-10 against D100, which sent its confirmation
                // twice; the rebuild made OpenFile go out stamped with a used counter and D100 refused it until the
                // push died (FaWriteDriver.OnFrame).
                if (SessionIsConnected)
                {
                    return;
                }

                // The confirmation's SENDER is the session port the server opened for us; requests go there, not to
                // *FA-SERVER, which takes letters. Its third word is the conversation number the SERVER assigned.
                // MEASURED: D100 answered 07D2 0002 003F 6400 and refused requests that used our own number or its
                // well-known port with XEIMA (2026-08-09, FaWriteDriver.OnFrame).
                _serverSession = sender;
                _serverConversation = NdEndian.GetBe16(body, ConfirmConnectionNumberOffset);
                _conversation = new FaClientConversation(_serverConversation);
                SessionOnConnectionConfirmed();
                return;
            }

            if (type == FaMessageType.ShortAck)
            {
                SessionOnShortAckReceived();
                return;
            }

            if (type == FaMessageType.Close)
            {
                SessionOnRejected("the server closed the conversation.");
                return;
            }

            if (type != FaMessageType.Request)
            {
                return;
            }

            if (TakeOtherMessage(body))
            {
                return;
            }

            // A REPLY is 0x07F0 like a request; the CONVERSATION WORD tells them apart. The server stamps the word it
            // echoed in its confirmation on everything it sends, and a client knows it because it chose it
            // (FaWriteDriver.OnFrame: FaExchangeCodec.IsReply compares against the usual 0x0002, which hung a live
            // terminal once).
            if (NdEndian.GetBe16(body, FaExchangeCodec.ConversationOffset) != _target.LetterEchoWord)
            {
                return;
            }

            FaOperation operation;
            ushort sequence;
            if (!FaExchangeCodec.TryReadOperation(body, out operation, out sequence))
            {
                return;
            }

            // A REFUSAL ENDS THE LADDER, and the conversation still says goodbye. The server says no with QFORM
            // selector 1 carrying a SINTRAN error number. MEASURED 2026-08-18: a push to a user that does not exist
            // was refused on the open with error 39 and the old driver reported 10 bytes written; three refused
            // creates took *FA-SERVER from 30 free seats to 27 until the goodbye was sent after a refusal too
            // (FaWriteDriver.OnFrame, DOC\CARVE-FA-READ-REFUSAL-2026-08-18.md).
            ushort refusal;
            if (FaRefusalCodec.TryReadStatus(body, out refusal))
            {
                _sintranError = refusal;
                _releaseOwed = true;
                SessionOnRejected(operation + " was refused: SINTRAN error " + refusal + FaSintranError.Describe(refusal));
                return;
            }

            BeforeReply(operation, body);
            SessionOnReplyReceived(operation, sequence);
        }

        private bool SendNext(DateTime nowUtc)
        {
            // The owed goodbye goes FIRST and outside the ladder: the ladder has failed and would send nothing, and
            // the seat belongs to the conversation (FaWriteDriver.BuildNext).
            if (_releaseOwed)
            {
                _releaseOwed = false;
                SendToServer(BuildReleaseBody(), "Release");
                return true;
            }

            FaClientAction action = SessionNextAction;
            switch (action)
            {
                case FaClientAction.SendConnectLetter:
                    return SendLetter(nowUtc);

                case FaClientAction.Wait:
                    return RetryLetterIfSilent(nowUtc);

                case FaClientAction.SendRequest:
                    {
                        string operation = SessionCurrentOperation.ToString();
                        if (SendToServer(BuildRequestBody(), operation))
                        {
                            SessionOnRequestSent();
                        }

                        return true;
                    }

                case FaClientAction.SendData:
                    {
                        byte[][] messages = BuildContentMessages();
                        for (int i = 0; i < messages.Length; i++)
                        {
                            if (!SendToServer(messages[i], "content"))
                            {
                                return true;
                            }
                        }

                        SessionOnDataSent();
                        return true;
                    }

                case FaClientAction.SendShortAck:
                    // ORIGINATED like any other message: an FA short acknowledgement travels as an ordinary data
                    // message and spends one of our own numbers. MEASURED against D100 2026-08-10 (FaWriteDriver.BuildNext).
                    // Over the program port every Send is a fresh message, so the node numbers it as one.
                    if (SendToServer(BuildShortAckBody(), "ShortAck"))
                    {
                        SessionOnShortAckSent();
                    }

                    return true;

                case FaClientAction.SendRelease:
                    if (SendToServer(BuildReleaseBody(), "Release"))
                    {
                        SessionOnReleaseSent();
                    }

                    return true;

                default:
                    // Done and Failed send nothing.
                    return false;
            }
        }

        private bool SendLetter(DateTime nowUtc)
        {
            if (nowUtc < _nextLetterTryUtc)
            {
                return false;
            }

            XmsgMagicNumber me;
            _kernel.ConvertPortToMagic(_port, out me);
            XroutError sent = _letters(FileServerName, _target.Machine, LetterSerial, me, _letterData);
            if (sent == XroutError.XRUNN)
            {
                // The node does not know the machine yet: its line may still be coming up (the live test
                // ProgramLetterToFaServerOnD100_IsAnswered sees XRUNN until D100 is known). Tried again, within the
                // transfer's timeout, and said once.
                if (!_toldMachineUnknown)
                {
                    _toldMachineUnknown = true;
                    Say("the node knows no machine called " + _target.Machine + " yet; trying again every "
                        + ConnectRetryAfter.TotalSeconds.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + " s");
                }

                _nextLetterTryUtc = nowUtc + ConnectRetryAfter;
                return false;
            }

            if (sent != XroutError.XRSOK)
            {
                Fail("the node refused the connect letter: " + sent + " (" + (int)sent + ")");
                return true;
            }

            _letterSent = true;
            _connectAttempts = 1;
            _letterSentUtc = nowUtc;
            Say("connect letter to " + FileServerName + " on " + _target.Machine + " sent, " + Describe());
            SessionOnConnectLetterSent();
            return true;
        }

        private bool RetryLetterIfSilent(DateTime nowUtc)
        {
            if (_peerAnswered || !_letterSent || nowUtc - _letterSentUtc < ConnectRetryAfter)
            {
                return false;
            }

            if (_connectAttempts >= MaxConnectAttempts)
            {
                // Say what is known, not what is assumed (FaPushRun.RetryConnectLetterIfSilent): the node took every
                // letter, so they left this program; whether they reached the machine is not known here.
                Fail(_target.Machine + " did not answer any of " + MaxConnectAttempts + " connect letters. The node accepted "
                    + "every one; whether the machine saw them is NOT known here - check the node's frame log.");
                return true;
            }

            XmsgMagicNumber me;
            _kernel.ConvertPortToMagic(_port, out me);
            XroutError sent = _letters(FileServerName, _target.Machine, LetterSerial, me, _letterData);
            _connectAttempts++;
            _letterSentUtc = nowUtc;
            Say("no answer to the connect letter - sent again (attempt " + _connectAttempts + " of " + MaxConnectAttempts + "): " + sent);
            return true;
        }

        private bool SendToServer(byte[] body, string what)
        {
            XmsgMessageIdentifier buffer;
            XmsgStatus reserved = _kernel.ReserveBuffer(body.Length, XmsgBufferOptions.None, out buffer);
            if (reserved.IsError)
            {
                Fail("the node would not give a buffer for " + what + ": XMSG status " + reserved.Explain());
                return false;
            }

            int written;
            XmsgStatus wrote = _kernel.Write(buffer, body, 0, false, out written);
            if (wrote.IsError)
            {
                _kernel.ReleaseBuffer(buffer);
                Fail("writing " + what + " into the buffer failed: XMSG status " + wrote.Explain());
                return false;
            }

            XmsgStatus sent = _kernel.Send(_serverSession, _port, XmsgSendFlags.Secure);
            if (sent.IsError)
            {
                Fail("the node refused to send " + what + ": XMSG status " + sent.Explain());
                return false;
            }

            Say("-> " + what + ", " + body.Length + " byte(s)");
            return true;
        }

        private byte[] BuildShortAckBody()
        {
            byte[] body = new byte[FaExchangeCodec.QformOffset];
            FaExchangeCodec.WriteEnvelope(
                body,
                FaMessageType.ShortAck,
                _serverConversation,
                _conversation.NextAckCounter(),
                FaServerConversation.AskerShortAckConstant);
            return body;
        }

        /// <summary>
        /// The client's goodbye, the ten-byte Release that makes the server close its session port and so give the
        /// connection seat back.
        /// </summary>
        /// <remarks>
        /// <c>FaWriteDriver.BuildReleaseBody</c>, carved end to end 2026-08-18
        /// (<c>DOC\COSMOS-RE\CARVE-ANSWER-FA-SEAT-RETURN-2026-08-18.md</c>): type <c>0x0782</c>, the server's
        /// conversation first, then the word it echoes. Sending the server's own Close (<c>0x07C0</c>), or the two
        /// numbers swapped, stranded the seat or took the file server down.
        /// </remarks>
        private byte[] BuildReleaseBody()
        {
            byte[] body = new byte[10];
            NdEndian.PutBe16(body, 0, (ushort)FaMessageType.SessionFinished);
            NdEndian.PutBe16(body, 2, _serverConversation);
            NdEndian.PutBe16(body, 4, _target.LetterEchoWord);
            NdEndian.PutBe16(body, 6, 0x8000);
            NdEndian.PutBe16(body, 8, 0x0000);
            return body;
        }

        private void Fail(string reason)
        {
            if (_ownFailure.Length == 0)
            {
                _ownFailure = reason;
            }
        }

        private void ReportIfFinished()
        {
            if (_reported || !Finished)
            {
                return;
            }

            if (SessionFailure.Length > 0 && _ownFailure.Length == 0 && _failureBeforeContinue.Length == 0)
            {
                string why = SessionFailure;
                if (ContinueAfterFailure())
                {
                    // The ladder has more to send (a write closing its open file); not over yet.
                    _failureBeforeContinue = why;
                    Say("*** FAILED *** " + why);
                    Say("the file is open on the machine - closing it anyway, because an abandoned write leaves it stuck "
                        + "until the file server is restarted.");
                    return;
                }
            }

            if (!Failed)
            {
                string local = Complete();
                if (local.Length > 0)
                {
                    Fail(local);
                }
            }

            _reported = true;
            if (_portOpen)
            {
                _kernel.ClosePort(_port);
                _portOpen = false;
            }

            Say(Failed ? "*** FAILED *** " + Failure : DescribeSuccess());
        }

        private string Describe()
        {
            return "user " + _target.User + ", file " + _target.FileName;
        }
    }
}
