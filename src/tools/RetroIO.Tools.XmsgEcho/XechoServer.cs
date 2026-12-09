//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.Text;

using RetroIO.Protocols.Xmsg;
using RetroIO.Protocols.Xmsg.Api;

namespace RetroIO.Tools.XmsgEcho
{
    /// <summary>
    /// XECHO, the smallest XMSG server: claims a name, answers every message, ends on <c>STOP</c>.
    /// </summary>
    /// <remarks>
    /// The spec is the one the ndchat repository's PLANC XECHO follows (its <c>src/tests/README.md</c>, agreed
    /// with the sintranx session on 2026-12-05):
    ///  - a message that starts with <c>PING </c> is answered with those 4 bytes replaced by <c>PONG</c>, the rest kept.
    ///  - <c>STOP</c> is answered <c>STOPPED</c>, then the port is closed and the server ends.
    ///  - anything else is sent back with <c>ERR </c> in front.
    /// A letter routed by XROUT (message type routed) still wears its XSLET header, so its text starts at
    /// 4 + the header's length word; a message sent port to port is the text alone. Answers go back to the
    /// sender's magic number as secure sends, as the PLANC XECHO does (XFSEC).
    /// <para>
    /// Written only against <see cref="IXmsgKernel"/> and <see cref="IXroutNames"/>, so the same class runs on a
    /// local kernel in a unit test and on RetroServer's node through a plug-in connection.
    /// </para>
    /// </remarks>
    public sealed class XechoServer
    {
        /// <summary>
        /// The largest message XECHO reads, in bytes; the PLANC XECHO's input buffer is the same size.
        /// </summary>
        public const int MaxMessage = 256;

        private readonly IXmsgKernel _kernel;
        private readonly IXroutNames _names;
        private readonly TextWriter _output;
        private readonly byte[] _in;
        private readonly byte[] _out;
        private XmsgPortNumber _port;
        private bool _open;

        /// <summary>
        /// Initializes a new instance of the <see cref="XechoServer"/> class.
        /// </summary>
        /// <param name="kernel">
        /// The XMSG calls: ports, buffers, send and receive.
        /// </param>
        /// <param name="names">
        /// The XROUT name calls.
        /// </param>
        /// <param name="output">
        /// Where the program's lines go (<c>XECHO READY</c>, <c>XECHO GOT ...</c>, <c>XECHO STOPPED</c>).
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when an argument is null.
        /// </exception>
        public XechoServer(IXmsgKernel kernel, IXroutNames names, TextWriter output)
        {
            _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
            _names = names ?? throw new ArgumentNullException(nameof(names));
            _output = output ?? throw new ArgumentNullException(nameof(output));
            _in = new byte[MaxMessage];
            _out = new byte[MaxMessage + 4];
        }

        /// <summary>
        /// Gets a value indicating whether the server answered <c>STOP</c> and closed its port.
        /// </summary>
        public bool Stopped { get; private set; }

        /// <summary>
        /// Gets the number of messages answered so far.
        /// </summary>
        public int Answered { get; private set; }

        /// <summary>
        /// Opens the port and claims the name.
        /// </summary>
        /// <param name="name">
        /// The name to claim; the spec's is <c>XECHO</c>.
        /// </param>
        /// <returns>
        /// <see cref="XroutError.XRSOK"/> when the server is ready; otherwise the error, and the line
        /// <c>XECHO ERROR function status</c> has been written.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="name"/> is null.
        /// </exception>
        public XroutError Open(string name)
        {
            if (name == null)
            {
                throw new ArgumentNullException(nameof(name));
            }

            XmsgStatus opened = _kernel.OpenPort(out _port);
            if (opened.IsError)
            {
                Fail("OPENPORT", opened.Value);
                return XroutError.XRNSP;
            }

            XmsgMagicNumber magic;
            XmsgStatus converted = _kernel.ConvertPortToMagic(_port, out magic);
            if (converted.IsError)
            {
                Fail("CONVERTPORT", converted.Value);
                _kernel.ClosePort(_port);
                return XroutError.XRUNM;
            }

            // A plain name, as XMPOPNM claims it - not a connection port, so a letter costs no seat.
            XroutError claimed = _names.RegisterName(name, magic);
            if (claimed != XroutError.XRSOK)
            {
                Fail("REGISTERNAME", (int)claimed);
                _kernel.ClosePort(_port);
                return claimed;
            }

            _open = true;
            _output.Write("XECHO READY\r\n");
            return XroutError.XRSOK;
        }

        /// <summary>
        /// Answers everything waiting on the port.
        /// </summary>
        /// <returns>
        /// The number of messages answered in this call.
        /// </returns>
        /// <remarks>
        /// Never blocks: an empty port returns zero. Call it from the program's own loop.
        /// </remarks>
        public int Poll()
        {
            int handled = 0;
            while (_open)
            {
                XmsgReceiveResult arrived = _kernel.Receive(_port, XmsgWaitOptions.None);
                if (!arrived.Received)
                {
                    break;
                }

                XmsgMagicNumber sender = _kernel.GetMessageStatus(arrived.Message).Sender;
                int read;
                _kernel.Read(arrived.Message, _in, 0, out read);
                _kernel.ReleaseBuffer(arrived.Message);

                // One of OUR answers came back undelivered: the asker has gone. Answering it would send
                // our own text back into the void (and, between two echo servers, round and round), so it
                // is dropped. RetroIO's own rule; the PLANC XECHO does not single this case out.
                if (arrived.MessageType == XmsgMessageType.XMTRE)
                {
                    continue;
                }

                int textAt = 0;
                if (arrived.MessageType == XmsgMessageType.XMROU)
                {
                    textAt = XroutLetter.UserDataOffset(new ReadOnlySpan<byte>(_in, 0, read));
                    if (textAt < 0 || textAt > read)
                    {
                        textAt = read;
                    }
                }

                ReadOnlySpan<byte> text = new ReadOnlySpan<byte>(_in, textAt, read - textAt);
                _output.Write("XECHO GOT " + Encoding.ASCII.GetString(text) + "\r\n");

                bool stopping;
                int length = MakeAnswer(text, _out, out stopping);
                if (!SendAnswer(sender, length))
                {
                    return handled;
                }

                Answered++;
                handled++;

                if (stopping)
                {
                    _kernel.ClosePort(_port);
                    _open = false;
                    Stopped = true;
                    _output.Write("XECHO STOPPED\r\n");
                }
            }

            return handled;
        }

        /// <summary>
        /// Builds XECHO's answer to one message.
        /// </summary>
        /// <param name="text">
        /// The message text, without any letter header.
        /// </param>
        /// <param name="answer">
        /// Receives the answer; at least 4 bytes longer than <paramref name="text"/>.
        /// </param>
        /// <param name="stopping">
        /// Set when the text was <c>STOP</c>.
        /// </param>
        /// <returns>
        /// The answer's length in bytes.
        /// </returns>
        public static int MakeAnswer(ReadOnlySpan<byte> text, Span<byte> answer, out bool stopping)
        {
            stopping = false;
            if (text.Length == 4 && StartsWith(text, "STOP"))
            {
                stopping = true;
                return Put(answer, 0, "STOPPED");
            }

            if (StartsWith(text, "PING "))
            {
                Put(answer, 0, "PONG");
                text.Slice(4).CopyTo(answer.Slice(4));
                return text.Length;
            }

            Put(answer, 0, "ERR ");
            text.CopyTo(answer.Slice(4));
            return text.Length + 4;
        }

        private static bool StartsWith(ReadOnlySpan<byte> text, string word)
        {
            if (text.Length < word.Length)
            {
                return false;
            }

            for (int i = 0; i < word.Length; i++)
            {
                if (text[i] != (byte)word[i])
                {
                    return false;
                }
            }

            return true;
        }

        private static int Put(Span<byte> target, int at, string word)
        {
            for (int i = 0; i < word.Length; i++)
            {
                target[at + i] = (byte)word[i];
            }

            return at + word.Length;
        }

        private bool SendAnswer(XmsgMagicNumber sender, int length)
        {
            XmsgMessageIdentifier buffer;
            XmsgStatus reserved = _kernel.ReserveBuffer(length, XmsgBufferOptions.None, out buffer);
            if (reserved.IsError)
            {
                Fail("RESERVEBUFFER", reserved.Value);
                return false;
            }

            int written;
            XmsgStatus wrote = _kernel.Write(buffer, new ReadOnlySpan<byte>(_out, 0, length), 0, false, out written);
            if (wrote.IsError)
            {
                Fail("WRITE", wrote.Value);
                _kernel.ReleaseBuffer(buffer);
                return false;
            }

            XmsgStatus sent = _kernel.Send(sender, _port, XmsgSendFlags.Secure);
            if (sent.IsError)
            {
                Fail("SEND", sent.Value);
                return false;
            }

            return true;
        }

        private void Fail(string function, int status)
        {
            // The spec's error line: the function and the status in octal, B after it as SINTRAN writes octal.
            _output.Write("XECHO ERROR " + function + " " + Convert.ToString(status & 0xFFFF, 8) + "B\r\n");
        }
    }
}
