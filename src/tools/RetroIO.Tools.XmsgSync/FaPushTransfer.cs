//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

using RetroIO.Protocols.Xmsg;
using RetroIO.Protocols.Xmsg.Api;
using RetroIO.Protocols.Xmsg.Fa;

namespace RetroIO.Tools.XmsgSync
{
    /// <summary>
    /// Writes one file into a SINTRAN user's directory through the machine's <c>*FA-SERVER</c>.
    /// </summary>
    /// <remarks>
    /// <para><b>Create or replace: the quotes are the whole difference</b></para>
    /// A quoted name asks SINTRAN to CREATE the file, a bare one opens what is there. Confirmed on the wire: a quoted
    /// push at a name that exists is refused with SINTRAN error 62, "File already exists" (MEASURED 2026-08-18, pushing
    /// CHATSV:PLNC over itself; xmsgrunner <c>TryCreatePush</c>).
    /// <para><b>The ladder</b></para>
    /// RetroIO's <c>FaClientWriteSession</c>: reserve, open, block size, a write request and two content messages per
    /// block, end of file, close, release, then the goodbye. The request fields are <c>FaWriteDriver.BuildRequestBody</c>'s.
    /// </remarks>
    public sealed class FaPushTransfer : FaProgramTransfer
    {
        private readonly byte[] _content;
        private readonly int _blockCount;
        private readonly bool _create;
        private readonly FaClientWriteSession _session;
        private int _nextBlock;

        /// <summary>
        /// Initializes a new instance of the <see cref="FaPushTransfer"/> class.
        /// </summary>
        /// <param name="kernel">
        /// The XMSG calls, carried to the node.
        /// </param>
        /// <param name="letters">
        /// Sends the connect letter.
        /// </param>
        /// <param name="target">
        /// Where the file goes; its <see cref="FaTarget.FileName"/> is unquoted.
        /// </param>
        /// <param name="content">
        /// The whole file.
        /// </param>
        /// <param name="create">
        /// True to create the file (the name is sent quoted, and an existing file is refused with error 62); false to
        /// replace a file that is there.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when an argument is null.
        /// </exception>
        public FaPushTransfer(IXmsgKernel kernel, LetterSender letters, FaTarget target, byte[] content, bool create)
            : base(kernel, letters, target, "push")
        {
            _content = content ?? throw new ArgumentNullException(nameof(content));
            _create = create;

            // A zero-length file still needs one block: the ladder has no way to say "no content" (FaWriteDriver).
            _blockCount = (content.Length + FaWriteLadder.ContentBytesPerBlock - 1) / FaWriteLadder.ContentBytesPerBlock;
            if (_blockCount == 0)
            {
                _blockCount = 1;
            }

            _session = new FaClientWriteSession(_blockCount);
        }

        /// <summary>
        /// Gets how many blocks the push sends.
        /// </summary>
        public int BlockCount
        {
            get { return _blockCount; }
        }

        /// <inheritdoc/>
        protected override FaClientAction SessionNextAction
        {
            get { return _session.NextAction(); }
        }

        /// <inheritdoc/>
        protected override bool SessionIsConnected
        {
            get { return _session.IsConnected; }
        }

        /// <inheritdoc/>
        protected override string SessionFailure
        {
            get { return _session.Failure; }
        }

        /// <inheritdoc/>
        protected override FaOperation SessionCurrentOperation
        {
            get { return _session.CurrentOperation; }
        }

        /// <inheritdoc/>
        protected override void SessionOnConnectionConfirmed()
        {
            _session.OnConnectionConfirmed();
        }

        /// <inheritdoc/>
        protected override void SessionOnConnectLetterSent()
        {
            _session.OnConnectLetterSent();
        }

        /// <inheritdoc/>
        protected override void SessionOnRequestSent()
        {
            _session.OnRequestSent();
        }

        /// <inheritdoc/>
        protected override void SessionOnShortAckSent()
        {
            _session.OnShortAckSent();
        }

        /// <inheritdoc/>
        protected override void SessionOnShortAckReceived()
        {
            _session.OnShortAckReceived();
        }

        /// <inheritdoc/>
        protected override void SessionOnReplyReceived(FaOperation operation, ushort sequence)
        {
            _session.OnReplyReceived(operation, sequence);
        }

        /// <inheritdoc/>
        protected override void SessionOnReleaseSent()
        {
            _session.OnReleaseSent();
        }

        /// <inheritdoc/>
        protected override void SessionOnRejected(string reason)
        {
            _session.OnRejected(reason);
        }

        /// <inheritdoc/>
        protected override void SessionOnDataSent()
        {
            _session.OnDataSent();
        }

        /// <inheritdoc/>
        protected override byte[] BuildRequestBody()
        {
            FaOperation operation = _session.CurrentOperation;
            switch (operation)
            {
                case FaOperation.ReserveFileEntry:
                    return Conversation.BuildRequest(
                        operation,
                        FaWriteRequests.ReserveFileEntry(Target.BackgroundProgram, Target.LocalUser, Target.User, Target.PasswordWord));

                case FaOperation.OpenFile:
                    return Conversation.BuildRequest(
                        operation, FaWriteRequests.OpenFile(_create ? "\"" + Target.FileName + "\"" : Target.FileName, 'W'));

                case FaOperation.SetBlockSize:
                    return Conversation.BuildRequest(
                        operation, FaWriteRequests.SetBlockSize((ushort)FaWriteLadder.ContentBytesPerBlock));

                case FaOperation.WriteFile:
                    return Conversation.BuildRequest(operation, FaWriteRequests.WriteFile((uint)_nextBlock));

                case FaOperation.SiiiSpecial:
                    {
                        // The TRUE length, not the padded one; a write closed early ends where its content ended
                        // (FaWriteDriver.BuildRequestBody).
                        long sent = (long)_nextBlock * FaWriteLadder.ContentBytesPerBlock;
                        return Conversation.BuildRequest(
                            operation, FaWriteRequests.SetEndOfFile(sent > 0 && sent < _content.Length ? sent : _content.Length));
                    }

                case FaOperation.CloseFile:
                    return Conversation.BuildRequest(operation, FaWriteRequests.CloseFile());

                case FaOperation.ReleaseFileEntry:
                    return Conversation.BuildRequest(operation, FaWriteRequests.ReleaseFileEntry());

                default:
                    throw new InvalidOperationException("The write ladder asked for " + operation + ", which has no request fields here.");
            }
        }

        /// <inheritdoc/>
        protected override byte[][] BuildContentMessages()
        {
            int from = _nextBlock * FaWriteLadder.ContentBytesPerBlock;
            int length = _content.Length - from;
            if (length < 0)
            {
                length = 0;
            }

            if (length > FaWriteLadder.ContentBytesPerBlock)
            {
                length = FaWriteLadder.ContentBytesPerBlock;
            }

            byte[] block = new byte[length];
            Array.Copy(_content, from, block, 0, length);
            _nextBlock++;
            return Conversation.BuildContentMessages(block);
        }

        /// <inheritdoc/>
        /// <remarks>
        /// A FAILED PUSH MUST STILL PUT THE FILE DOWN. From the answered open the machine holds the file open, and
        /// walking away leaves it so for good: it cannot be rewritten or deleted (FILE ALREADY OPEN) and does not show
        /// in LIST-OPEN-FILES. Measured on D100 2026-08-17 after a stalled push of CHAT:PLNC; only a file-server restart
        /// cleared it (FaPushRun.ReportIfFinished).
        /// </remarks>
        protected override bool ContinueAfterFailure()
        {
            return _session.FileOpenOnPeer && _session.AbandonAfterOpenFile();
        }

        /// <inheritdoc/>
        protected override string DescribeSuccess()
        {
            return "finished: " + _content.Length + " bytes written to " + Target.FileName + " of user " + Target.User
                + " on " + Target.Machine + ".";
        }
    }
}
