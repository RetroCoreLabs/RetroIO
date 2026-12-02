//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using RetroIO.Protocols.Xmsg.Fa;
using RetroIO.Protocols.Xmsg.Node.Services;
using RetroIO.Protocols.Xmsg.Packet;

namespace RetroIO.Protocols.Xmsg.Servers.Fa
{
    /// <summary>
    /// What a <see cref="FaCommandDriver"/> does once the user is reserved.
    /// </summary>
    public enum FaCommandKind
    {
        /// <summary>
        /// Walks a directory, one entry per request, until the server says the walk has ended.
        /// </summary>
        ListFiles = 0,

        /// <summary>
        /// Deletes one file.
        /// </summary>
        DeleteFile,
    }

    /// <summary>
    /// Runs one file-access conversation that moves no file content: a directory walk (the
    /// client half of a remote <c>LIST-FILES</c>) or a delete.
    /// </summary>
    /// <remarks>
    /// <para><b>The same conversation shape as a read and a write</b></para>
    /// <para>
    /// Built like <see cref="FaReadDriver"/>, with the same pieces: the connect letter, the
    /// conversation number and session port the confirmation hands us, the reserve request that
    /// says who is asking, one short acknowledgement each way per exchange, and the goodbye. The
    /// steps:
    /// </para>
    /// <code>
    /// connect letter            -> confirmation (session port, conversation number)
    /// ReserveFileEntry          -> short ack, reply, our short ack
    /// SiiiSpecial walk request  -> short ack, reply with one entry, our short ack   (repeated)
    ///   or DeleteFile
    /// ReleaseFileEntry          -> short ack, reply, our short ack
    /// 0782 session finished     -> 07C0 close
    /// </code>
    /// <para><b>How a walk ends</b></para>
    /// <para>
    /// The server answers the request after the last entry with a refusal carrying SINTRAN error
    /// 197, end of directory (<see cref="FaSintranError"/>). That is not a failure: the walk is
    /// complete and the ladder goes on to <see cref="FaOperation.ReleaseFileEntry"/>, as the real
    /// client does in <c>DOC\captures\FA-READ-WRITE-2026-08-04\capture-list-files.txt</c>.
    /// </para>
    /// <para><b>The cursor</b></para>
    /// <para>
    /// The first walk request carries <see cref="FaListFilesCodec.FirstEntryCursor"/>. What the
    /// later requests carry is set by <see cref="NextCursor"/>, see there for what was measured.
    /// </para>
    /// <para><b>Any other refusal</b></para>
    /// <para>
    /// Ends the conversation with the goodbye only, the same as the read and write drivers, and
    /// leaves the SINTRAN error number in <see cref="SintranError"/> with the step it came on in
    /// <see cref="RefusedOperation"/>.
    /// </para>
    /// </remarks>
    public sealed class FaCommandDriver
    {
        /// <summary>
        /// SINTRAN's end-of-directory number, 197 (305 octal), which ends a walk.
        /// </summary>
        public const ushort EndOfDirectory = 197;

        /// <summary>
        /// The serial the connect letter carries, as the read driver sends it.
        /// </summary>
        private const byte LetterSerial = 0x1B;

        /// <summary>
        /// Where the assigned conversation number sits in a connection confirmation (the third word).
        /// </summary>
        private const int ConfirmConnectionNumberOffset = 4;

        /// <summary>
        /// XROUT's well-known port, where a letter is addressed.
        /// </summary>
        private const ushort XroutRequestPort = 0x0000;

        private readonly FaReadSource _endpoint;
        private readonly FaCommandKind _kind;
        private readonly byte[] _specBlock;
        private readonly string _deleteName;
        private readonly List<byte[]> _records = new List<byte[]>();
        private readonly List<ushort> _positions = new List<ushort>();
        private readonly List<ushort> _versions = new List<ushort>();
        private ushort _area;

        private FaClientConversation _conversation;
        private ushort _serverConversation;
        private ushort _serverSessionPort;
        private ushort _ourPort;

        private Phase _phase;
        private bool _letterSent;
        private bool _requestSent;
        private bool _requestAcknowledged;
        private bool _replyReceived;
        private int _acksOwed;
        private ushort _currentSerial;
        private ushort _previousSerial;
        private bool _releaseOwed;
        private bool _finishedSent;
        private bool _closed;
        private string _failure = string.Empty;
        private ushort _sintranError;
        private FaOperation _refusedOperation;

        /// <summary>
        /// Starts a directory walk.
        /// </summary>
        /// <param name="endpoint">
        /// The server and the users; its file specification is not used by a walk, give any
        /// non-empty text such as <c>"*"</c>.
        /// </param>
        /// <param name="specBlock">
        /// The 62-byte block, from <see cref="FaListSpecBlock.Build"/>.
        /// </param>
        /// <returns>
        /// The driver.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when an argument is null.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// Thrown when the block is not 62 bytes.
        /// </exception>
        public static FaCommandDriver ForListing(FaReadSource endpoint, byte[] specBlock)
        {
            ArgumentNullException.ThrowIfNull(specBlock);
            if (specBlock.Length != FaListFilesCodec.SpecBlockLength)
            {
                throw new ArgumentException("The walk block is " + FaListFilesCodec.SpecBlockLength + " bytes.", nameof(specBlock));
            }

            return new FaCommandDriver(endpoint, FaCommandKind.ListFiles, specBlock, string.Empty);
        }

        /// <summary>
        /// Starts a delete.
        /// </summary>
        /// <param name="endpoint">
        /// The server and the users; <see cref="FaFileEndpoint.FileSpec"/> is the file, for
        /// example <c>XFERTEST:DATA</c>, as the server's own machine names it.
        /// </param>
        /// <returns>
        /// The driver.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="endpoint"/> is null.
        /// </exception>
        public static FaCommandDriver ForDelete(FaReadSource endpoint)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            return new FaCommandDriver(endpoint, FaCommandKind.DeleteFile, Array.Empty<byte>(), endpoint.FileSpec);
        }

        private FaCommandDriver(FaReadSource endpoint, FaCommandKind kind, byte[] specBlock, string deleteName)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            _endpoint = endpoint;
            _kind = kind;
            _specBlock = specBlock;
            _deleteName = deleteName;
            _serverConversation = endpoint.Conversation;
            _serverSessionPort = endpoint.ServerPort;
            _conversation = new FaClientConversation(_serverConversation);
            _phase = Phase.Reserve;
        }

        private enum Phase
        {
            Reserve,
            Command,
            Release,
            Finished,
        }

        /// <summary>
        /// Gets what this driver does.
        /// </summary>
        public FaCommandKind Kind => _kind;

        /// <summary>
        /// Gets the 64-byte object entries a walk has collected, in the order they came.
        /// </summary>
        public IReadOnlyList<byte[]> Records => _records;

        /// <summary>
        /// Gets our session port, zero until the first frame is built.
        /// </summary>
        public ushort OurPort => _ourPort;

        /// <summary>
        /// Gets the reason the conversation failed, or empty.
        /// </summary>
        public string Failure => _failure;

        /// <summary>
        /// Gets the SINTRAN error number of a refusal, or zero.
        /// </summary>
        public ushort SintranError => _sintranError;

        /// <summary>
        /// Gets the step a refusal came on; only meaningful when <see cref="SintranError"/> is set.
        /// </summary>
        public FaOperation RefusedOperation => _refusedOperation;

        /// <summary>
        /// Gets a value indicating whether the server has confirmed the connection.
        /// </summary>
        public bool IsConnected { get; private set; }

        /// <summary>
        /// Gets a value indicating whether the goodbye is still to be sent after a failure.
        /// </summary>
        public bool ReleasePending => _releaseOwed;

        /// <summary>
        /// Gets a value indicating whether the conversation has ended well: the goodbye is sent.
        /// </summary>
        /// <remarks>
        /// The server's 07C0 close that answers the goodbye is not waited for; the read and write
        /// drivers end the same way.
        /// </remarks>
        public bool Done => _failure.Length == 0 && _finishedSent;

        /// <summary>
        /// Gets the walk positions the server gave each entry, in the order they came.
        /// </summary>
        public IReadOnlyList<ushort> Positions => _positions;

        /// <summary>
        /// Gets the version number the server gave each entry (see
        /// <see cref="FaListFilesCodec.TryReadReplyPosition"/>), in the order they came.
        /// </summary>
        public IReadOnlyList<ushort> Versions => _versions;

        /// <summary>
        /// Gets the cursor the next walk request carries.
        /// </summary>
        /// <param name="entriesReceived">
        /// How many entries have arrived so far.
        /// </param>
        /// <param name="lastPosition">
        /// The position the server gave the last entry (<see cref="FaListFilesCodec.TryReadReplyPosition"/>).
        /// The request carries the last entry's first value back beside it.
        /// </param>
        /// <returns>
        /// <see cref="FaListFilesCodec.FirstEntryCursor"/> for the first request, then the last
        /// entry's position plus one.
        /// </returns>
        /// <remarks>
        /// <para>
        /// MEASURED 2026-11-29 on D100 as the server. Asking with 0 after the first request (as the
        /// 2026-08-04 capture of a walk on our server seemed to show) returns the same entry for
        /// ever: 976 entries of SYSTEM in 120 seconds, never ending. Asking with the number of
        /// entries received (1, 2, 3, what D100 as a client sent to our server, whose positions
        /// count 0, 1, 2) repeated RONNY:TXT 38 times in a walk of <c>(SYSTEM)RON</c> and ran a
        /// walk of <c>(UTILITY)</c> on into SYSTEM's files. The position plus one is the rule that
        /// gives each file once; the live test checks that no name comes twice.
        /// </para>
        /// </remarks>
        public static ushort NextCursor(int entriesReceived, ushort lastPosition)
        {
            return entriesReceived == 0 ? FaListFilesCodec.FirstEntryCursor : (ushort)(lastPosition + 1);
        }

        /// <summary>
        /// Gives up with a reason, for example when the connect letter is never answered.
        /// </summary>
        /// <param name="reason">
        /// Why.
        /// </param>
        public void Abandon(string reason)
        {
            ArgumentNullException.ThrowIfNull(reason);
            Fail(reason);
        }

        /// <summary>
        /// Gives up with a reason while the server is still there, and owes it the goodbye.
        /// </summary>
        /// <param name="reason">
        /// Why, for example that the caller stopped waiting.
        /// </param>
        /// <remarks>
        /// The seat belongs to the conversation, so it is given back with the goodbye as after a
        /// refusal (DOC\CARVE-FA-SEAT-LEAK-2026-08-18.md). Nothing is owed before the server has
        /// answered the connect letter. <c>ReleasePending</c> says the goodbye is still to be sent.
        /// </remarks>
        public void GiveUp(string reason)
        {
            Abandon(reason);
            _releaseOwed = IsConnected && !_finishedSent && !_closed;
        }

        /// <summary>
        /// Says what is to be sent next.
        /// </summary>
        /// <returns>
        /// The action.
        /// </returns>
        public FaClientAction NextAction()
        {
            if (_failure.Length != 0)
            {
                return FaClientAction.Failed;
            }

            if (_finishedSent || _closed)
            {
                return FaClientAction.Done;
            }

            if (!IsConnected)
            {
                return _letterSent ? FaClientAction.Wait : FaClientAction.SendConnectLetter;
            }

            // Anything owed an acknowledgement goes first, before the next request.
            if (_acksOwed > 0)
            {
                return FaClientAction.SendShortAck;
            }

            if (_phase == Phase.Finished)
            {
                return FaClientAction.SendRelease;
            }

            if (!_requestSent)
            {
                return FaClientAction.SendRequest;
            }

            return FaClientAction.Wait;
        }

        /// <summary>
        /// Builds the next frames to send, if any.
        /// </summary>
        /// <param name="transport">
        /// The node's server host, which owns Flags 1 and builds every datagram.
        /// </param>
        /// <returns>
        /// The frames; empty when there is nothing to send.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="transport"/> is null.
        /// </exception>
        public IReadOnlyList<XmsgFrame> BuildNext(IXmsgServerTransport transport)
        {
            ArgumentNullException.ThrowIfNull(transport);
            if (_ourPort == 0)
            {
                _ourPort = transport.AllocateSessionPort();
            }

            List<XmsgFrame> frames = new List<XmsgFrame>(2);

            // Outside the ladder: once failed, NextAction says Failed, but the seat on the server
            // still has to be given back with the goodbye (DOC\CARVE-FA-SEAT-LEAK-2026-08-18.md).
            if (_releaseOwed)
            {
                _releaseOwed = false;
                AddBody(frames, transport, BuildFinishedBody(), (byte)XmsgFrameFlags.ControlBare, 0x84);
                return frames;
            }

            switch (NextAction())
            {
                case FaClientAction.SendConnectLetter:
                    frames.Add(BuildConnectLetter(transport));
                    _letterSent = true;
                    break;

                case FaClientAction.SendRequest:
                    AddBody(frames, transport, BuildRequestBody(), (byte)XmsgFrameFlags.DataA, 0x00);
                    _requestSent = true;
                    break;

                case FaClientAction.SendShortAck:
                    // Originated: an FA short ack spends one of OUR Flags 1 numbers.
                    byte[] ack = new byte[FaExchangeCodec.QformOffset];
                    FaExchangeCodec.WriteEnvelope(
                        ack,
                        FaMessageType.ShortAck,
                        _serverConversation,
                        _conversation.NextAckCounter(),
                        FaServerConversation.AskerShortAckConstant);
                    AddBody(frames, transport, ack, (byte)XmsgFrameFlags.DataA, 0x00);
                    _acksOwed--;
                    TryCompleteStep();
                    break;

                case FaClientAction.SendRelease:
                    AddBody(frames, transport, BuildFinishedBody(), (byte)XmsgFrameFlags.ControlBare, 0x84);
                    _finishedSent = true;
                    break;

                default:
                    break;
            }

            return frames;
        }

        /// <summary>
        /// Takes one received frame; frames for other conversations are ignored.
        /// </summary>
        /// <param name="incoming">
        /// The frame, already put together from its fragments.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="incoming"/> is null.
        /// </exception>
        public void OnFrame(XmsgFrame incoming)
        {
            ArgumentNullException.ThrowIfNull(incoming);

            // Nothing can be ours before we have a port, and only frames to our port are.
            if (_ourPort == 0 || incoming.SubHeader == null || incoming.SubHeader.DestinationPort != _ourPort)
            {
                return;
            }

            byte[] body = incoming.GetBodyBytes();
            if (body.Length < FaExchangeCodec.QformOffset)
            {
                return;
            }

            FaMessageType type = (FaMessageType)NdEndian.GetBe16(body, 0);
            if (type == FaMessageType.ConnectionConfirm)
            {
                // A repeated confirmation must not restart the conversation (it would rewind the
                // message counter; see FaReadDriver).
                if (IsConnected)
                {
                    return;
                }

                _serverSessionPort = incoming.SubHeader.SourcePort;
                _serverConversation = NdEndian.GetBe16(body, ConfirmConnectionNumberOffset);
                _conversation = new FaClientConversation(_serverConversation);
                IsConnected = true;
                return;
            }

            if (type == FaMessageType.ShortAck)
            {
                // A repeat for a finished step arrives with no request outstanding; ignore it.
                if (_requestSent)
                {
                    _requestAcknowledged = true;
                }

                return;
            }

            if (type == FaMessageType.Close)
            {
                if (_finishedSent)
                {
                    _closed = true;
                    return;
                }

                Fail("the server closed the conversation.");
                return;
            }

            if (type != FaMessageType.Request)
            {
                return;
            }

            // A reply carries the word the confirmation echoed back to us.
            if (NdEndian.GetBe16(body, FaExchangeCodec.ConversationOffset) != _endpoint.LetterEchoWord)
            {
                return;
            }

            if (!FaExchangeCodec.TryReadOperation(body, out FaOperation operation, out ushort sequence))
            {
                return;
            }

            // A repeat of the reply to the step before: already answered, nothing owed.
            if (!_requestSent || sequence == _previousSerial && sequence != _currentSerial)
            {
                return;
            }

            if (!_requestAcknowledged)
            {
                Fail("A reply to " + operation + " arrived before our request was acknowledged.");
                return;
            }

            if (sequence != _currentSerial)
            {
                Fail("Expected the reply to request " + _currentSerial + " but got " + operation + " " + sequence + ".");
                return;
            }

            if (_replyReceived)
            {
                return;
            }

            _replyReceived = true;
            _acksOwed++;

            if (FaRefusalCodec.TryReadStatus(body, out ushort refusal))
            {
                if (_phase == Phase.Command && _kind == FaCommandKind.ListFiles && refusal == EndOfDirectory)
                {
                    // The walk is complete; the ladder goes on to the release.
                    _phase = Phase.Release;
                    _stepAfterAck = true;
                    return;
                }

                _sintranError = refusal;
                _refusedOperation = operation;
                _releaseOwed = true;
                Fail(operation + " was refused: SINTRAN error " + refusal + FaSintranError.Describe(refusal));
                return;
            }

            if (_phase == Phase.Command && _kind == FaCommandKind.ListFiles)
            {
                ReadOnlySpan<byte> qform = new ReadOnlySpan<byte>(body, FaExchangeCodec.QformOffset, body.Length - FaExchangeCodec.QformOffset);
                if (!FaListFilesCodec.TryReadReply(qform, out _, out byte[] record))
                {
                    Fail("A walk reply carried no 64-byte entry: " + Convert.ToHexString(body));
                    return;
                }

                if (!FaListFilesCodec.TryReadReplyPosition(qform, out ushort area, out ushort position, out ushort version))
                {
                    Fail("A walk reply carried no position ahead of its entry: " + Convert.ToHexString(body));
                    return;
                }

                _records.Add(record);
                _positions.Add(position);
                _versions.Add(version);
                _area = area;
                _stepAfterAck = true;
                return;
            }

            _phase = _phase switch
            {
                Phase.Reserve => Phase.Command,
                Phase.Command => Phase.Release,
                _ => Phase.Finished,
            };
            _stepAfterAck = true;
        }

        // Set when a reply has moved the ladder on; the move happens once our ack has gone out.
        private bool _stepAfterAck;

        private void TryCompleteStep()
        {
            if (!_stepAfterAck || _acksOwed > 0)
            {
                return;
            }

            _stepAfterAck = false;
            _previousSerial = _currentSerial;
            _requestSent = false;
            _requestAcknowledged = false;
            _replyReceived = false;
        }

        private byte[] BuildRequestBody()
        {
            switch (_phase)
            {
                case Phase.Reserve:
                    return Build(
                        FaOperation.ReserveFileEntry,
                        FaWriteRequests.ReserveFileEntry(
                            _endpoint.BackgroundProgram, _endpoint.LocalUser, _endpoint.User, _endpoint.PasswordWord));

                case Phase.Command:
                    if (_kind == FaCommandKind.DeleteFile)
                    {
                        // FaDeleteFileCodec writes the operation and serial itself, so only its
                        // fields after the serial are handed to the conversation.
                        ushort serial = (ushort)(_conversation.ExchangesBuilt + 1);
                        byte[] whole = FaDeleteFileCodec.BuildRequest(serial, _deleteName);
                        return Build(FaOperation.DeleteFile, new ReadOnlySpan<byte>(whole, 6, whole.Length - 6));
                    }
                    else
                    {
                        ushort serial = (ushort)(_conversation.ExchangesBuilt + 1);
                        ushort cursor = NextCursor(_records.Count, _positions.Count == 0 ? (ushort)0 : _positions[_positions.Count - 1]);
                        byte[] whole = FaListFilesCodec.BuildRequest(serial, _area, cursor, _specBlock);
                        return Build(FaListFilesCodec.OperationDirectoryEnquiry, new ReadOnlySpan<byte>(whole, 6, whole.Length - 6));
                    }

                default:
                    return Build(FaOperation.ReleaseFileEntry, FaWriteRequests.ReleaseFileEntry());
            }
        }

        private byte[] Build(FaOperation operation, ReadOnlySpan<byte> fields)
        {
            byte[] body = _conversation.BuildRequest(operation, fields);
            _currentSerial = (ushort)_conversation.ExchangesBuilt;
            return body;
        }

        private byte[] BuildFinishedBody()
        {
            // The same ten bytes as the read driver's goodbye: our conversation first, then the
            // word the server stamps on its messages.
            byte[] body = new byte[10];
            NdEndian.PutBe16(body, 0, (ushort)FaMessageType.SessionFinished);
            NdEndian.PutBe16(body, 2, _serverConversation);
            NdEndian.PutBe16(body, 4, _endpoint.LetterEchoWord);
            NdEndian.PutBe16(body, 6, 0x8000);
            NdEndian.PutBe16(body, 8, 0x0000);
            return body;
        }

        private XmsgFrame BuildConnectLetter(IXmsgServerTransport transport)
        {
            byte[] body = FaConnectLetter.BuildBody(LetterSerial, FaServer.ServerName, _endpoint.ServerSystemName, _endpoint.LetterEchoWord);
            return transport.BuildBodyDatagram(
                _endpoint.ServerNode,
                _endpoint.ServerSystem,
                clientPort: XroutRequestPort,
                sourcePort: _ourPort,
                xmcsm: (ushort)body.Length,
                frameFlags: (byte)XmsgFrameFlags.Setup,
                role: (byte)(XmsgSendOptions.WaitForTransfer | XmsgSendOptions.WakeOnStatus
                    | XmsgSendOptions.HighPriority | XmsgSendOptions.RoutedLetter),
                body: body,
                answeredFlags1: XmsgAnsweredFlags1.None);
        }

        private void AddBody(List<XmsgFrame> frames, IXmsgServerTransport transport, byte[] body, byte frameFlags, byte role)
        {
            IReadOnlyList<XmsgFrame> built = transport.BuildFragmentedBodyDatagram(
                _endpoint.ServerNode,
                _endpoint.ServerSystem,
                _serverSessionPort,
                _ourPort,
                frameFlags: frameFlags,
                role: role,
                body: body,
                answeredFlags1: XmsgAnsweredFlags1.None);
            for (int i = 0; i < built.Count; i++)
            {
                frames.Add(built[i]);
            }
        }

        private void Fail(string reason)
        {
            if (_failure.Length == 0)
            {
                _failure = reason;
            }
        }
    }
}
