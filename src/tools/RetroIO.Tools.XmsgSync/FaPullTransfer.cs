//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;

using RetroIO.Protocols.Xmsg;
using RetroIO.Protocols.Xmsg.Api;
using RetroIO.Protocols.Xmsg.Fa;
using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Storage.Ndfs.Elements;

namespace RetroIO.Tools.XmsgSync
{
    /// <summary>
    /// Reads one file from a SINTRAN user's directory through the machine's <c>*FA-SERVER</c> and writes it here.
    /// </summary>
    /// <remarks>
    /// <para><b>The name goes bare</b></para>
    /// A read opens a file that exists, and the captured reader sends the name unquoted (xmsgrunner
    /// <c>TryCreatePull</c>).
    /// <para><b>The ladder</b></para>
    /// RetroIO's <c>FaClientReadSession</c>, with the request fields, the file length, the page count and the content
    /// placement of <c>FaReadDriver</c>.
    /// </remarks>
    public sealed class FaPullTransfer : FaProgramTransfer
    {
        private readonly string _localPath;
        private readonly FaClientReadSession _session;
        private long _fileLength;
        private bool _lengthLearned;
        private byte[] _collected = Array.Empty<byte>();
        private int _blockBeingRead;

        /// <summary>
        /// Initializes a new instance of the <see cref="FaPullTransfer"/> class.
        /// </summary>
        /// <param name="kernel">
        /// The XMSG calls, carried to the node.
        /// </param>
        /// <param name="letters">
        /// Sends the connect letter.
        /// </param>
        /// <param name="target">
        /// The file on the machine.
        /// </param>
        /// <param name="localPath">
        /// Where the file is written once it has all arrived.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when an argument is null.
        /// </exception>
        public FaPullTransfer(IXmsgKernel kernel, LetterSender letters, FaTarget target, string localPath)
            : base(kernel, letters, target, "pull")
        {
            _localPath = localPath ?? throw new ArgumentNullException(nameof(localPath));

            // The captured READ came from BAK05 (FaReadSource constructor).
            target.BackgroundProgram = "BAK05";

            // A one-block ladder as a placeholder; the real count replaces it from the open reply, before any block
            // request is built (FaReadDriver constructor).
            _session = new FaClientReadSession(1);
        }

        /// <summary>
        /// Gets the file's length as the server reported it, or 0 before the open reply.
        /// </summary>
        public long FileLength
        {
            get { return _fileLength; }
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
        protected override byte[] BuildRequestBody()
        {
            FaOperation operation = _session.CurrentOperation;
            switch (operation)
            {
                case FaOperation.ReserveFileEntry:
                    // Identical to a write's: the reserve says who is asking, not what for.
                    return Conversation.BuildRequest(
                        operation,
                        FaWriteRequests.ReserveFileEntry(Target.BackgroundProgram, Target.LocalUser, Target.User, Target.PasswordWord));

                case FaOperation.OpenFile:
                    // A read's open carries no access selector and no quotes (FaReadRequests.OpenFile).
                    return Conversation.BuildRequest(operation, FaReadRequests.OpenFile(Target.FileName));

                case FaOperation.SetBlockSize:
                    return Conversation.BuildRequest(
                        operation, FaWriteRequests.SetBlockSize((ushort)FaWriteLadder.ContentBytesPerBlock));

                case FaOperation.SiiiSpecial:
                    // A read asks for the file information; the write's sub-function here would truncate the file.
                    return Conversation.BuildRequest(operation, FaReadRequests.FileInformation());

                case FaOperation.ReadFile:
                    // Remember WHICH block this asks for: its content arrives after the ladder has stepped on.
                    _blockBeingRead = _session.CurrentBlock;
                    return Conversation.BuildRequest(operation, FaReadRequests.ReadFile((uint)_blockBeingRead));

                case FaOperation.CloseFile:
                    return Conversation.BuildRequest(operation, FaWriteRequests.CloseFile());

                case FaOperation.ReleaseFileEntry:
                    return Conversation.BuildRequest(operation, FaWriteRequests.ReleaseFileEntry());

                default:
                    throw new InvalidOperationException("The read ladder asked for " + operation + ", which has no request fields here.");
            }
        }

        /// <inheritdoc/>
        /// <remarks>
        /// A content message and a reply are both <c>0x07F0</c>; a content message is exactly 1032 bytes and no reply
        /// comes close, and it carries the same conversation word, so it is taken before the reply check
        /// (FaReadDriver.OnFrame).
        /// </remarks>
        protected override bool TakeOtherMessage(byte[] body)
        {
            if (body.Length != FaFileDataCodec.DataMessageLength)
            {
                return false;
            }

            // Which half of the block, read off the message: bit 7 of the session-header counter is set on every
            // message except the first of a pair. Placing by the outstanding request's block rather than by a count of
            // arrivals keeps a repeated pair in its place; MEASURED 2026-08-11, D100 re-sent content and the counting
            // version overran (FaReadDriver.CollectContent).
            bool secondHalf = (body[FaExchangeCodec.SessionHeaderOffset] & FaFileDataCodec.LastDataMessageFlag) != 0;
            long at = ((long)_blockBeingRead * FaWriteLadder.ContentBytesPerBlock) + (secondHalf ? FaFileDataCodec.BlockLength : 0);
            if (at + FaFileDataCodec.BlockLength > _collected.Length)
            {
                _session.OnRejected("the server sent more content than the " + _fileLength + " bytes its open reply declared.");
                return true;
            }

            Array.Copy(body, FaExchangeCodec.QformOffset, _collected, at, FaFileDataCodec.BlockLength);
            _session.OnContentReceived();
            return true;
        }

        /// <inheritdoc/>
        protected override void BeforeReply(FaOperation operation, byte[] body)
        {
            if (operation == FaOperation.OpenFile)
            {
                LearnFileLength(body);
            }
            else if (operation == FaOperation.SiiiSpecial)
            {
                LearnPageCount(body);
            }
        }

        /// <inheritdoc/>
        protected override string Complete()
        {
            long length = _fileLength < _collected.Length ? _fileLength : _collected.Length;
            if (length < 0)
            {
                length = 0;
            }

            byte[] content = new byte[length];
            Array.Copy(_collected, content, length);
            try
            {
                File.WriteAllBytes(_localPath, content);
            }
            catch (IOException ex)
            {
                return "read " + content.Length + " bytes but could not write " + _localPath + ": " + ex.Message;
            }
            catch (UnauthorizedAccessException ex)
            {
                return "read " + content.Length + " bytes but could not write " + _localPath + ": " + ex.Message;
            }

            return string.Empty;
        }

        /// <inheritdoc/>
        protected override string DescribeSuccess()
        {
            return "finished: " + _fileLength + " bytes read from " + Target.FileName + " of user " + Target.User
                + " on " + Target.Machine + " into " + _localPath + ".";
        }

        /// <summary>
        /// Takes the file's length from the open reply and sizes the read from it, once.
        /// </summary>
        /// <param name="body">
        /// The reply.
        /// </param>
        /// <remarks>
        /// Zero is a real length. D100 answers the read of an empty file as of a short one: block 0 comes as two full
        /// messages, and only the declared length says none of it is the file. MEASURED 2026-12-05 with RONNY-R:TXT
        /// (FaReadDriver.LearnFileLength).
        /// </remarks>
        private void LearnFileLength(byte[] body)
        {
            if (_lengthLearned)
            {
                return;
            }

            ushort serial;
            ushort fileNumber;
            long byteLength;
            if (!FaOpenFileCodec.TryReadReply(
                    new ReadOnlySpan<byte>(body, FaExchangeCodec.QformOffset, body.Length - FaExchangeCodec.QformOffset),
                    out serial, out fileNumber, out byteLength)
                || byteLength < 0)
            {
                return;
            }

            _lengthLearned = true;
            _fileLength = byteLength;
            int blocks = FaReadLadder.BlockCountForLength(byteLength);
            _session.SetBlockCount(blocks);
            _collected = new byte[(long)blocks * FaWriteLadder.ContentBytesPerBlock];
        }

        /// <summary>
        /// Reads no blocks at all from a file the server reports as 0 pages and 0 bytes.
        /// </summary>
        /// <param name="body">
        /// The file information reply.
        /// </param>
        /// <remarks>
        /// A file made by CREATE-FILE and never written has no block 0: D100 refused the request for it with SINTRAN
        /// error 18, "No such page". MEASURED 2026-12-06 with RCVER:DATA;2, and SINTRAN itself calls such a file empty
        /// (FaReadDriver.LearnPageCount).
        /// </remarks>
        private void LearnPageCount(byte[] body)
        {
            if (!_lengthLearned || _fileLength != 0)
            {
                return;
            }

            ushort serial;
            byte[] record;
            if (!FaListFilesCodec.TryReadReply(
                    new ReadOnlySpan<byte>(body, FaExchangeCodec.QformOffset, body.Length - FaExchangeCodec.QformOffset),
                    out serial, out record))
            {
                return;
            }

            ObjectEntry? entry = FaDirectoryListing.ParseRecord(record);
            if (entry == null || entry.PagesInFile != 0)
            {
                return;
            }

            _session.SetBlockCount(0);
            _collected = Array.Empty<byte>();
        }
    }
}
