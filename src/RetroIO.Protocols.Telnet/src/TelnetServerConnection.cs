//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RetroIO.Protocols.Telnet
{
    /// <summary>
    /// The server end of one telnet connection: it negotiates, reads what the user types a line at a
    /// time and writes text back.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It works over any <see cref="Stream"/>, so the same code serves a TCP socket, a TLS stream later
    /// and a test harness. The bytes are split by <see cref="TelnetReader"/> and options are settled by
    /// <see cref="TelnetOptionNegotiator"/> (RFC 1143), so nothing here parses telnet itself.
    /// </para>
    /// <para>
    /// The server asks to do the echo (WILL ECHO) and to drop go-ahead (WILL SUPPRESS-GO-AHEAD), the
    /// usual pair for a character-at-a-time login (RFC 857, RFC 858). While the client agrees to the
    /// echo, every typed character is echoed here; a backspace (08) or delete (7F) takes the last one
    /// back with backspace, space, backspace.
    /// </para>
    /// <para>
    /// One task may read while another writes (a machine's output arriving while the user types); the
    /// output buffer is guarded. Two readers at once are not allowed.
    /// </para>
    /// </remarks>
    public sealed class TelnetServerConnection : IDisposable
    {
        private const byte CarriageReturn = 0x0D;
        private const byte LineFeed = 0x0A;
        private const byte Backspace = 0x08;
        private const byte Delete = 0x7F;

        /// <summary>
        /// Ctrl+] (GS, 1D). It is handed out as a line of its own, so a program can use it to leave a
        /// session, as telnet clients do.
        /// </summary>
        public const char EscapeCharacter = (char)0x1D;

        // What the echo sends for a line end, and for a character taken back.
        private static readonly byte[] LineEndEcho = { CarriageReturn, LineFeed };
        private static readonly byte[] RubOutEcho = { Backspace, (byte)' ', Backspace };

        private readonly Stream _stream;
        private readonly TelnetReader _reader;
        private readonly TelnetOptionNegotiator _negotiator;
        private readonly ArrayBufferWriter<byte> _output = new ArrayBufferWriter<byte>(256);
        private readonly StringBuilder _line = new StringBuilder(80);
        private readonly byte[] _receive = new byte[512];

        // Guards the output buffer and the stream writes: the echo made while reading and text written
        // by another task (a machine's output while the user's next line is awaited) share them.
        private readonly SemaphoreSlim _writeGate = new SemaphoreSlim(1, 1);

        // Lines finished by OnData but not yet handed out by ReadLineAsync.
        private readonly Queue<string> _readyLines = new Queue<string>();

        // True after a CR, so the LF or NUL that a telnet client sends after it is not a second line.
        private bool _afterCarriageReturn;
        private bool _ended;

        /// <summary>
        /// Initializes a new instance of the <see cref="TelnetServerConnection"/> class.
        /// </summary>
        /// <param name="stream">
        /// The connected stream. It is closed when this connection is disposed.
        /// </param>
        public TelnetServerConnection(Stream stream)
        {
            ArgumentNullException.ThrowIfNull(stream);
            _stream = stream;
            _reader = new TelnetReader(new Handler(this));
            _negotiator = new TelnetOptionNegotiator(new Policy(), SendNegotiation);
        }

        /// <summary>
        /// Gets the terminal type the client named, or an empty string until it has named one.
        /// </summary>
        public string TerminalType { get; private set; } = string.Empty;

        /// <summary>
        /// Gets or sets a value indicating whether typed characters are kept off the screen, for a
        /// password. The line end is still echoed.
        /// </summary>
        public bool HideInput { get; set; }

        /// <summary>
        /// Gets a value indicating whether this end echoes what the user types.
        /// </summary>
        public bool EchoesInput
        {
            get { return _negotiator.IsLocalEnabled(TelnetOption.Echo); }
        }

        /// <summary>
        /// Sends the opening negotiation: WILL ECHO, WILL SUPPRESS-GO-AHEAD, DO TERMINAL-TYPE.
        /// </summary>
        /// <param name="cancellationToken">
        /// Stops the write.
        /// </param>
        /// <returns>
        /// A task that completes when the bytes are sent.
        /// </returns>
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            _negotiator.RequestLocalEnable(TelnetOption.Echo);
            _negotiator.RequestLocalEnable(TelnetOption.SuppressGoAhead);
            _negotiator.RequestRemoteEnable(TelnetOption.TerminalType);
            await FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Reads the next line the user typed, without its line end.
        /// </summary>
        /// <param name="cancellationToken">
        /// Stops the wait.
        /// </param>
        /// <returns>
        /// The line, or null when the client has closed the connection.
        /// </returns>
        public async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            while (_readyLines.Count == 0)
            {
                if (_ended)
                {
                    return null;
                }

                int count = await _stream.ReadAsync(_receive.AsMemory(0, _receive.Length), cancellationToken)
                    .ConfigureAwait(false);
                if (count == 0)
                {
                    _ended = true;
                    return null;
                }

                await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    _reader.Feed(new ReadOnlySpan<byte>(_receive, 0, count));

                    // Echo and negotiation answers made while feeding go out at once.
                    await FlushAsync(cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _writeGate.Release();
                }
            }

            return _readyLines.Dequeue();
        }

        /// <summary>
        /// Writes text, with every line feed sent as CR LF and every 255 byte doubled.
        /// </summary>
        /// <param name="text">
        /// The text; characters above 255 are sent as '?'.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the write.
        /// </param>
        /// <returns>
        /// A task that completes when the bytes are sent.
        /// </returns>
        public async Task WriteAsync(string text, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(text);
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await WriteUnderGateAsync(text, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _writeGate.Release();
            }
        }

        private async Task WriteUnderGateAsync(string text, CancellationToken cancellationToken)
        {
            byte[] bytes = ArrayPool<byte>.Shared.Rent((text.Length * 2) + 1);
            try
            {
                int n = 0;
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    if (c == '\n' && (i == 0 || text[i - 1] != '\r'))
                    {
                        bytes[n++] = CarriageReturn;
                    }

                    bytes[n++] = c <= 0xFF ? (byte)c : (byte)'?';
                }

                TelnetEncoder.WriteData(_output, new ReadOnlySpan<byte>(bytes, 0, n));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(bytes);
            }

            await FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            _stream.Dispose();
            _writeGate.Dispose();
        }

        private async Task FlushAsync(CancellationToken cancellationToken)
        {
            if (_output.WrittenCount == 0)
            {
                return;
            }

            await _stream.WriteAsync(_output.WrittenMemory, cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            _output.Clear();
        }

        private void SendNegotiation(byte verb, byte option)
        {
            // A DO TERMINAL-TYPE goes out alone; the SEND request follows once the client says WILL
            // (RFC 1091), in OnOptionAgreed.
            TelnetEncoder.WriteNegotiation(_output, verb, option);
        }

        private void OnOptionAgreed(byte verb, byte option)
        {
            if (verb == TelnetCommand.Will && option == TelnetOption.TerminalType)
            {
                Span<byte> send = stackalloc byte[1];
                send[0] = TelnetOption.TerminalTypeSend;
                TelnetEncoder.WriteSubnegotiation(_output, TelnetOption.TerminalType, send);
            }
        }

        private void ReceiveData(ReadOnlySpan<byte> data)
        {
            bool echo = EchoesInput;
            for (int i = 0; i < data.Length; i++)
            {
                byte b = data[i];
                if (_afterCarriageReturn)
                {
                    _afterCarriageReturn = false;
                    if (b == LineFeed || b == 0x00)
                    {
                        continue;
                    }
                }

                if (b == CarriageReturn || b == LineFeed)
                {
                    _afterCarriageReturn = b == CarriageReturn;
                    _readyLines.Enqueue(_line.ToString());
                    _line.Clear();
                    if (echo)
                    {
                        TelnetEncoder.WriteData(_output, LineEndEcho);
                    }

                    continue;
                }

                if (b == Backspace || b == Delete)
                {
                    if (_line.Length > 0)
                    {
                        _line.Length--;
                        if (echo && !HideInput)
                        {
                            TelnetEncoder.WriteData(_output, RubOutEcho);
                        }
                    }

                    continue;
                }

                if (b == (byte)EscapeCharacter)
                {
                    // Handed out alone, ahead of anything typed after it; the half-typed line is kept.
                    _readyLines.Enqueue(EscapeCharacter.ToString());
                    continue;
                }

                if (b < 0x20)
                {
                    // Other control characters are not part of a typed line.
                    continue;
                }

                _line.Append((char)b);
                if (echo && !HideInput)
                {
                    TelnetEncoder.WriteData(_output, data.Slice(i, 1));
                }
            }
        }

        private void ReceiveTerminalType(ReadOnlySpan<byte> parameters)
        {
            // IS (0) followed by the name (RFC 1091).
            if (parameters.Length > 1 && parameters[0] == TelnetOption.TerminalTypeIs)
            {
                TerminalType = Encoding.ASCII.GetString(parameters.Slice(1));
            }
        }

        // Accepts the options this server works with and refuses the rest.
        private sealed class Policy : ITelnetOptionPolicy
        {
            public bool AcceptLocal(byte option)
            {
                return option == TelnetOption.Echo || option == TelnetOption.SuppressGoAhead;
            }

            public bool AcceptRemote(byte option)
            {
                return option == TelnetOption.TerminalType || option == TelnetOption.SuppressGoAhead;
            }
        }

        // Passes what the reader finds back to the connection.
        private sealed class Handler : ITelnetReaderHandler
        {
            private readonly TelnetServerConnection _owner;

            public Handler(TelnetServerConnection owner)
            {
                _owner = owner;
            }

            public void OnData(ReadOnlySpan<byte> data)
            {
                _owner.ReceiveData(data);
            }

            public void OnEndOfRecord()
            {
            }

            public void OnNegotiation(byte verb, byte option)
            {
                bool remoteWasOn = _owner._negotiator.IsRemoteEnabled(option);
                _owner._negotiator.Receive(verb, option);
                if (!remoteWasOn && _owner._negotiator.IsRemoteEnabled(option))
                {
                    _owner.OnOptionAgreed(TelnetCommand.Will, option);
                }
            }

            public void OnSubnegotiation(byte option, ReadOnlySpan<byte> parameters)
            {
                if (option == TelnetOption.TerminalType)
                {
                    _owner.ReceiveTerminalType(parameters);
                }
            }

            public void OnCommand(byte command)
            {
            }
        }
    }
}
