//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

using RetroIO.Protocols.Xmsg;
using RetroIO.Protocols.Xmsg.Api;

namespace RetroIO.Tools.XmsgEcho
{
    /// <summary>
    /// XPING, the smallest XMSG client: sends <c>PING n</c> to XECHO and checks each answer is <c>PONG n</c>.
    /// </summary>
    /// <remarks>
    /// The spec is the one the ndchat repository's PLANC XPING follows (its <c>src/tests/README.md</c>):
    /// the first ping is a letter to the NAME, routed by XROUT; the answer's sender is the server's magic
    /// number, and the later pings go straight to it. Lines: <c>XPING n SENT</c>, <c>XPING n GOT text</c>, at the
    /// end <c>XPING DONE</c>.
    /// <para>
    /// Unlike the PLANC XPING, the number of pings and the name are arguments, and a wrong answer or no
    /// answer in time ends the run with <c>XPING ERROR</c> instead of waiting forever.
    /// </para>
    /// </remarks>
    public sealed class XpingClient
    {
        private readonly IXmsgKernel _kernel;
        private readonly IXroutNames _names;
        private readonly TextWriter _output;
        private readonly byte[] _in;

        /// <summary>
        /// Initializes a new instance of the <see cref="XpingClient"/> class.
        /// </summary>
        /// <param name="kernel">
        /// The XMSG calls.
        /// </param>
        /// <param name="names">
        /// The XROUT name calls, for the first letter.
        /// </param>
        /// <param name="output">
        /// Where the program's lines go.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when an argument is null.
        /// </exception>
        public XpingClient(IXmsgKernel kernel, IXroutNames names, TextWriter output)
        {
            _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
            _names = names ?? throw new ArgumentNullException(nameof(names));
            _output = output ?? throw new ArgumentNullException(nameof(output));
            _in = new byte[XechoServer.MaxMessage + 4];
        }

        /// <summary>
        /// A step the caller runs while XPING waits for an answer, such as polling an echo server in the
        /// same process. Called between looks at the port.
        /// </summary>
        public delegate void WaitStep();

        /// <summary>
        /// Gets the magic number of the server that answered, once one has.
        /// </summary>
        public XmsgMagicNumber Server { get; private set; }

        /// <summary>
        /// Sends the pings and checks the answers.
        /// </summary>
        /// <param name="name">
        /// The server's name; the spec's is <c>XECHO</c>.
        /// </param>
        /// <param name="count">
        /// How many pings, at least 1.
        /// </param>
        /// <param name="patience">
        /// How long to wait for each answer.
        /// </param>
        /// <param name="whileWaiting">
        /// Run between looks at the port, or null to sleep a few milliseconds instead.
        /// </param>
        /// <returns>
        /// True when every ping got its <c>PONG</c>.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="name"/> is null.
        /// </exception>
        /// <exception cref="ArgumentOutOfRangeException">
        /// Thrown when <paramref name="count"/> is less than 1.
        /// </exception>
        public bool Run(string name, int count, TimeSpan patience, WaitStep? whileWaiting)
        {
            if (name == null)
            {
                throw new ArgumentNullException(nameof(name));
            }

            if (count < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(count), "At least one ping.");
            }

            XmsgPortNumber port;
            XmsgStatus opened = _kernel.OpenPort(out port);
            if (opened.IsError)
            {
                return Fail("OPENPORT", opened.Value);
            }

            try
            {
                XmsgMagicNumber me;
                XmsgStatus converted = _kernel.ConvertPortToMagic(port, out me);
                if (converted.IsError)
                {
                    return Fail("CONVERTPORT", converted.Value);
                }

                bool haveServer = false;
                for (int n = 1; n <= count; n++)
                {
                    string ping = "PING " + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    byte[] data = Encoding.ASCII.GetBytes(ping);

                    if (!haveServer)
                    {
                        // The first message goes to the NAME: XROUT forwards it, header and all.
                        XroutError sent = _names.SendLetter(name, me, data);
                        if (sent != XroutError.XRSOK)
                        {
                            return Fail("SENDLETTER", (int)sent);
                        }
                    }
                    else if (!SendDirect(port, data))
                    {
                        return false;
                    }

                    _output.Write("XPING " + n + " SENT\r\n");

                    string? answer = WaitForAnswer(port, patience, whileWaiting, out XmsgMagicNumber from);
                    if (answer == null)
                    {
                        _output.Write("XPING ERROR NO ANSWER TO " + n + "\r\n");
                        return false;
                    }

                    _output.Write("XPING " + n + " GOT " + answer + "\r\n");
                    if (!string.Equals(answer, "PONG " + n, StringComparison.Ordinal))
                    {
                        _output.Write("XPING ERROR WRONG ANSWER TO " + n + "\r\n");
                        return false;
                    }

                    Server = from;
                    haveServer = true;
                }

                _output.Write("XPING DONE\r\n");
                return true;
            }
            finally
            {
                _kernel.ClosePort(port);
            }
        }

        private bool SendDirect(XmsgPortNumber port, byte[] data)
        {
            XmsgMessageIdentifier buffer;
            XmsgStatus reserved = _kernel.ReserveBuffer(data.Length, XmsgBufferOptions.None, out buffer);
            if (reserved.IsError)
            {
                return Fail("RESERVEBUFFER", reserved.Value);
            }

            int written;
            XmsgStatus wrote = _kernel.Write(buffer, data, 0, false, out written);
            if (wrote.IsError)
            {
                _kernel.ReleaseBuffer(buffer);
                return Fail("WRITE", wrote.Value);
            }

            XmsgStatus sent = _kernel.Send(Server, port, XmsgSendFlags.Secure);
            if (sent.IsError)
            {
                return Fail("SEND", sent.Value);
            }

            return true;
        }

        private string? WaitForAnswer(XmsgPortNumber port, TimeSpan patience, WaitStep? whileWaiting, out XmsgMagicNumber from)
        {
            from = default;
            Stopwatch waited = Stopwatch.StartNew();
            while (waited.Elapsed < patience)
            {
                XmsgReceiveResult arrived = _kernel.Receive(port, XmsgWaitOptions.None);
                if (arrived.Received)
                {
                    from = _kernel.GetMessageStatus(arrived.Message).Sender;
                    int read;
                    _kernel.Read(arrived.Message, _in, 0, out read);
                    _kernel.ReleaseBuffer(arrived.Message);

                    // A ping of ours that came back undelivered is not an answer.
                    if (arrived.MessageType == XmsgMessageType.XMTRE)
                    {
                        _output.Write("XPING ERROR PING RETURNED UNDELIVERED\r\n");
                        return null;
                    }

                    return Encoding.ASCII.GetString(_in, 0, read);
                }

                if (whileWaiting != null)
                {
                    whileWaiting();
                }
                else
                {
                    Thread.Sleep(5);
                }
            }

            return null;
        }

        private bool Fail(string function, int status)
        {
            _output.Write("XPING ERROR " + function + " " + Convert.ToString(status & 0xFFFF, 8) + "B\r\n");
            return false;
        }
    }
}
