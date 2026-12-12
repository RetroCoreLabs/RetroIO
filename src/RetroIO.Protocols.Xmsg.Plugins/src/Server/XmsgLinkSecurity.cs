//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//
using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using RetroIO.Protocols.Xmsg.Live;

namespace RetroIO.Protocols.Xmsg.Plugins.Server
{
    /// <summary>
    /// How one HDLC line over TCP is carried.
    /// </summary>
    public enum XmsgLinkSecurity
    {
        /// <summary>
        /// Raw HDLC bytes over plain TCP, what nd100x's <c>--hdlc</c> line speaks. Loopback only on the listener.
        /// </summary>
        Plain,

        /// <summary>
        /// The same HDLC bytes inside TLS. The listener needs a certificate (<see cref="XmsgNodeServiceOptions.TlsCertificatePath"/>);
        /// the dialling side checks the far end's certificate, or compares it with a pinned SHA-256 thumbprint.
        /// </summary>
        Tls,
    }

    /// <summary>
    /// The login a line sends before its first HDLC byte (RetroServer PLAN-XMSG-X25.md, Phase F: "login before the first
    /// 7E"), and the reading of it on the node.
    /// </summary>
    /// <remarks>
    /// <para><b>The bytes, in order (our own design, 2026-12-09; nothing on a real ND machine sends them)</b></para>
    /// <code>
    /// line to node:  58 4C 47 31          "XLG1", the login's mark and version
    ///                NN                   user name length, 1 to 64
    ///                ...                  user name, UTF-8, NN bytes
    ///                MM                   password length, 0 to 128
    ///                ...                  password, UTF-8, MM bytes
    /// node to line:  00                   accepted: HDLC bytes (the first 7E) follow in both directions
    ///                01                   refused: the node closes the connection
    /// </code>
    /// <para>
    /// The node reads the first byte of every line. 0x58 starts a login; anything else (on an HDLC line always 0x7E,
    /// the flag) means no login, and the byte is kept as the first HDLC byte. A line from 127.0.0.1 (or ::1) may send no
    /// login; a line from any other address must, and is closed without one. A login that is sent is always checked,
    /// also from 127.0.0.1. Inside TLS only: a listener that takes other addresses runs TLS (the node refuses to start
    /// otherwise), so the password never crosses a network in the clear.
    /// </para>
    /// </remarks>
    public static class XmsgHdlcLogin
    {
        /// <summary>
        /// The first byte of a login: 'X'.
        /// </summary>
        public const byte Mark = 0x58;

        /// <summary>
        /// The node's answer when the login is accepted.
        /// </summary>
        public const byte Accepted = 0x00;

        /// <summary>
        /// The node's answer when the login is refused; the connection is closed after it.
        /// </summary>
        public const byte Refused = 0x01;

        /// <summary>
        /// Refused: the user name or the password is wrong (the same code as <see cref="Refused"/>).
        /// </summary>
        public const byte WrongNameOrPassword = 0x01;

        /// <summary>
        /// Refused: this node has no login set up, so no login can be accepted.
        /// </summary>
        public const byte NoLoginSetUp = 0x02;

        /// <summary>
        /// Refused: the node is full.
        /// </summary>
        public const byte ServerFull = 0x03;

        /// <summary>
        /// Refused: the name and password are right, but the user may not use this line.
        /// </summary>
        public const byte NotAllowed = 0x04;

        /// <summary>
        /// Refused: the login's version (the fourth byte of "XLG1") is not one the node knows.
        /// </summary>
        public const byte VersionNotKnown = 0x05;

        /// <summary>
        /// The longest user name, in UTF-8 bytes.
        /// </summary>
        public const int MaxUserBytes = 64;

        /// <summary>
        /// The longest password, in UTF-8 bytes.
        /// </summary>
        public const int MaxPasswordBytes = 128;

        /// <summary>
        /// The four bytes a login starts with: "XLG1".
        /// </summary>
        private static readonly byte[] Header = { 0x58, 0x4C, 0x47, 0x31 };

        /// <summary>
        /// Builds the login bytes.
        /// </summary>
        /// <param name="user">
        /// The user name, 1 to 64 UTF-8 bytes.
        /// </param>
        /// <param name="password">
        /// The password, 0 to 128 UTF-8 bytes.
        /// </param>
        /// <returns>
        /// The bytes, in the order the remarks of <see cref="XmsgHdlcLogin"/> give.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown when the name or the password is too long, or the name is empty.
        /// </exception>
        public static byte[] Encode(string user, string password)
        {
            byte[] name = Encoding.UTF8.GetBytes(user ?? string.Empty);
            byte[] secret = Encoding.UTF8.GetBytes(password ?? string.Empty);
            if (name.Length < 1 || name.Length > MaxUserBytes)
            {
                throw new ArgumentException("The user name must be 1 to " + MaxUserBytes + " bytes.", nameof(user));
            }

            if (secret.Length > MaxPasswordBytes)
            {
                throw new ArgumentException("The password must be at most " + MaxPasswordBytes + " bytes.", nameof(password));
            }

            byte[] bytes = new byte[Header.Length + 1 + name.Length + 1 + secret.Length];
            Header.CopyTo(bytes, 0);
            bytes[4] = (byte)name.Length;
            name.CopyTo(bytes, 5);
            bytes[5 + name.Length] = (byte)secret.Length;
            secret.CopyTo(bytes, 6 + name.Length);
            return bytes;
        }

        /// <summary>
        /// Sends the login and waits for the node's answer.
        /// </summary>
        /// <param name="stream">
        /// The line, after TLS is up.
        /// </param>
        /// <param name="user">
        /// The user name.
        /// </param>
        /// <param name="password">
        /// The password.
        /// </param>
        /// <param name="token">
        /// Stops the wait.
        /// </param>
        /// <returns>
        /// True when the node accepted it.
        /// </returns>
        public static async Task<bool> SendAsync(Stream stream, string user, string password, CancellationToken token)
        {
            byte[] login = Encode(user, password);
            await stream.WriteAsync(login, token);
            await stream.FlushAsync(token);
            Tuple<byte, string> answer = await ReadAnswerAsync(stream, token);
            return answer.Item1 == Accepted;
        }

        /// <summary>
        /// Gets the words for an answer code.
        /// </summary>
        /// <param name="code">
        /// The answer's first byte.
        /// </param>
        /// <returns>
        /// The words, for example "wrong user name or password".
        /// </returns>
        public static string Describe(byte code)
        {
            switch (code)
            {
                case Accepted:
                    return "accepted";
                case WrongNameOrPassword:
                    return "wrong user name or password";
                case NoLoginSetUp:
                    return "no login is set up on this server";
                case ServerFull:
                    return "the server is full";
                case NotAllowed:
                    return "the user is not allowed to use this line";
                case VersionNotKnown:
                    return "the login version is not known to this server";
                default:
                    return "refused with code " + code.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        /// <summary>
        /// Builds an answer: the code, and after a refusal a length byte and the code's words in UTF-8.
        /// </summary>
        /// <remarks>
        /// C7 (Ronny, 2026-12-12). A reader from before the reason codes reads one byte and treats every non-zero byte
        /// as refused; the line is closed after a refusal, so such a reader never reads the bytes after it. The same
        /// format as the hub's login answer (HubLogin in the hub package).
        /// </remarks>
        /// <param name="code">
        /// The answer code.
        /// </param>
        /// <returns>
        /// The bytes to send.
        /// </returns>
        public static byte[] EncodeAnswer(byte code)
        {
            if (code == Accepted)
            {
                return new byte[] { Accepted };
            }

            byte[] words = Encoding.UTF8.GetBytes(Describe(code));
            int length = Math.Min(words.Length, 255);
            byte[] bytes = new byte[2 + length];
            bytes[0] = code;
            bytes[1] = (byte)length;
            Array.Copy(words, 0, bytes, 2, length);
            return bytes;
        }

        /// <summary>
        /// Reads the node's answer to a login: the code and, after a refusal, its words when the node sent them.
        /// </summary>
        /// <param name="stream">
        /// The line.
        /// </param>
        /// <param name="token">
        /// Stops the read.
        /// </param>
        /// <returns>
        /// The code (<see cref="Refused"/> when the line closed first) and the words.
        /// </returns>
        public static async Task<Tuple<byte, string>> ReadAnswerAsync(Stream stream, CancellationToken token)
        {
            byte[] one = new byte[1];
            if (await stream.ReadAsync(one, token) != 1)
            {
                return Tuple.Create(Refused, "the line closed before an answer");
            }

            byte code = one[0];
            string reason = Describe(code);
            if (code == Accepted)
            {
                return Tuple.Create(code, reason);
            }

            try
            {
                byte[] length = new byte[1];
                if (await stream.ReadAsync(length, token) == 1 && length[0] > 0)
                {
                    byte[] words = new byte[length[0]];
                    await stream.ReadExactlyAsync(words, token);
                    reason = Encoding.UTF8.GetString(words);
                }
            }
            catch (IOException)
            {
                // A node from before the reason codes closes after the one byte; its code's words stand.
            }

            return Tuple.Create(code, reason);
        }

        /// <summary>
        /// Says whether the three bytes after the mark are a login version this node knows ("LG1").
        /// </summary>
        /// <param name="rest">
        /// The three bytes.
        /// </param>
        /// <returns>
        /// 1 for a known login, 0 for "XLG" with another version, -1 for bytes that are not a login.
        /// </returns>
        internal static int CheckVersion(byte[] rest)
        {
            if (rest[0] != Header[1] || rest[1] != Header[2])
            {
                return -1;
            }

            return rest[2] == Header[3] ? 1 : 0;
        }

        /// <summary>
        /// Reads the rest of a login whose first byte (<see cref="Mark"/>) was already read.
        /// </summary>
        /// <param name="stream">
        /// The line.
        /// </param>
        /// <param name="token">
        /// Stops the read.
        /// </param>
        /// <returns>
        /// The user name and password, or null when the bytes are not a login.
        /// </returns>
        public static async Task<Tuple<string, string>?> ReadAfterMarkAsync(Stream stream, CancellationToken token)
        {
            Tuple<int, string, string>? read = await ReadLoginAfterMarkAsync(stream, token);
            return read != null && read.Item1 == 1 ? Tuple.Create(read.Item2, read.Item3) : null;
        }

        /// <summary>
        /// Reads the rest of a login whose first byte (<see cref="Mark"/>) was already read, and says whether its version
        /// is known.
        /// </summary>
        /// <param name="stream">
        /// The line.
        /// </param>
        /// <param name="token">
        /// Stops the read.
        /// </param>
        /// <returns>
        /// The version state (1 known, 0 "XLG" with another version, the name and password then empty) with the user
        /// name and password, or null when the bytes are not a login.
        /// </returns>
        public static async Task<Tuple<int, string, string>?> ReadLoginAfterMarkAsync(Stream stream, CancellationToken token)
        {
            byte[] rest = new byte[3];
            await stream.ReadExactlyAsync(rest, token);
            int version = CheckVersion(rest);
            if (version < 0)
            {
                return null;
            }

            if (version == 0)
            {
                return Tuple.Create(0, string.Empty, string.Empty);
            }

            byte[] length = new byte[1];
            await stream.ReadExactlyAsync(length, token);
            if (length[0] < 1 || length[0] > MaxUserBytes)
            {
                return null;
            }

            byte[] name = new byte[length[0]];
            await stream.ReadExactlyAsync(name, token);
            await stream.ReadExactlyAsync(length, token);
            if (length[0] > MaxPasswordBytes)
            {
                return null;
            }

            byte[] secret = new byte[length[0]];
            await stream.ReadExactlyAsync(secret, token);
            return Tuple.Create(1, Encoding.UTF8.GetString(name), Encoding.UTF8.GetString(secret));
        }
    }

    /// <summary>
    /// The certificate work for TLS on the node's lines and its program port.
    /// </summary>
    public static class XmsgTls
    {
        /// <summary>
        /// Loads the node's certificate, with its private key, from a PKCS#12 (.pfx) file.
        /// </summary>
        /// <param name="path">
        /// The file.
        /// </param>
        /// <param name="password">
        /// The file's password, or null or empty for none.
        /// </param>
        /// <returns>
        /// The certificate.
        /// </returns>
        /// <exception cref="CryptographicException">
        /// Thrown when the file is not a certificate the password opens.
        /// </exception>
        public static X509Certificate2 LoadCertificate(string path, string? password)
        {
            return X509CertificateLoader.LoadPkcs12FromFile(path, string.IsNullOrEmpty(password) ? null : password);
        }

        /// <summary>
        /// Gives a certificate's SHA-256 thumbprint as it is written in a pin: 64 hex digits, upper case.
        /// </summary>
        /// <param name="certificate">
        /// The certificate.
        /// </param>
        /// <returns>
        /// The thumbprint.
        /// </returns>
        public static string Sha256Thumbprint(X509Certificate certificate)
        {
            return certificate.GetCertHashString(HashAlgorithmName.SHA256).ToUpperInvariant();
        }

        /// <summary>
        /// Decides whether a far end's certificate is accepted.
        /// </summary>
        /// <param name="certificate">
        /// The far end's certificate, or null when it sent none.
        /// </param>
        /// <param name="errors">
        /// What the operating system found wrong with it.
        /// </param>
        /// <param name="pin">
        /// The SHA-256 thumbprint it must have, or null or empty to trust the operating system's check.
        /// </param>
        /// <returns>
        /// True with a pin when the thumbprints are the same (a self-signed certificate is then fine); true without a pin
        /// only when the operating system found nothing wrong (trusted issuer, right name, in date).
        /// </returns>
        public static bool CheckServer(X509Certificate? certificate, SslPolicyErrors errors, string? pin)
        {
            if (certificate == null)
            {
                return false;
            }

            if (string.IsNullOrEmpty(pin))
            {
                return errors == SslPolicyErrors.None;
            }

            byte[] expected = Encoding.ASCII.GetBytes(pin.ToUpperInvariant());
            byte[] given = Encoding.ASCII.GetBytes(Sha256Thumbprint(certificate));
            return CryptographicOperations.FixedTimeEquals(expected, given);
        }

        /// <summary>
        /// Tells whether an address is this machine's own loopback (127.0.0.0/8, ::1, or an IPv4 loopback mapped to IPv6).
        /// </summary>
        /// <param name="address">
        /// The address, or null.
        /// </param>
        /// <returns>
        /// True for a loopback address.
        /// </returns>
        public static bool IsLoopback(IPAddress? address)
        {
            if (address == null)
            {
                return false;
            }

            if (address.IsIPv4MappedToIPv6)
            {
                address = address.MapToIPv4();
            }

            return IPAddress.IsLoopback(address);
        }

        /// <summary>
        /// Dials a host and brings TLS up on the connection, checking the far end's certificate.
        /// </summary>
        /// <param name="host">
        /// The host; also the name the certificate must carry when no pin is given.
        /// </param>
        /// <param name="port">
        /// The TCP port.
        /// </param>
        /// <param name="pin">
        /// The SHA-256 thumbprint the far end's certificate must have, or null to trust the operating system's check.
        /// </param>
        /// <param name="token">
        /// Stops the dial.
        /// </param>
        /// <returns>
        /// The line, TLS up.
        /// </returns>
        /// <exception cref="System.Security.Authentication.AuthenticationException">
        /// Thrown when the certificate is refused.
        /// </exception>
        public static async Task<XmsgStreamLine> DialAsync(string host, int port, string? pin, CancellationToken token)
        {
            TcpClient client = new TcpClient();
            try
            {
                await client.ConnectAsync(host, port, token);
                SslStream tls = new SslStream(client.GetStream(), false);
                SslClientAuthenticationOptions options = new SslClientAuthenticationOptions
                {
                    TargetHost = host,
                    RemoteCertificateValidationCallback = delegate (object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
                    {
                        return CheckServer(certificate, errors, pin);
                    },
                };
                await tls.AuthenticateAsClientAsync(options, token);
                return new XmsgStreamLine(tls, client);
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
    }

    /// <summary>
    /// An HDLC line on any byte stream (plain TCP or TLS), with room to give back the one byte the node read to see
    /// whether a login comes first.
    /// </summary>
    public sealed class XmsgStreamLine : IByteDuplex, IDisposable
    {
        private readonly Stream _stream;
        private readonly TcpClient? _client;
        private int _keptByte = -1;

        /// <summary>
        /// Initializes a new instance of the <see cref="XmsgStreamLine"/> class.
        /// </summary>
        /// <param name="stream">
        /// The stream; disposed with the line.
        /// </param>
        /// <param name="client">
        /// The TCP connection under it, disposed with the line, or null.
        /// </param>
        public XmsgStreamLine(Stream stream, TcpClient? client)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
            _client = client;
        }

        /// <summary>
        /// Gets the stream the line runs on, for the login before the first HDLC byte.
        /// </summary>
        public Stream Stream
        {
            get { return _stream; }
        }

        /// <summary>
        /// Gives a byte back, so the next read returns it first.
        /// </summary>
        /// <param name="value">
        /// The byte.
        /// </param>
        public void KeepByte(byte value)
        {
            _keptByte = value;
        }

        /// <inheritdoc/>
        public Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (_keptByte >= 0 && count > 0)
            {
                buffer[offset] = (byte)_keptByte;
                _keptByte = -1;
                return Task.FromResult(1);
            }

            return _stream.ReadAsync(buffer, offset, count, cancellationToken);
        }

        /// <inheritdoc/>
        public async Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            await _stream.WriteAsync(data, cancellationToken);

            // TLS holds written bytes until a flush; an HDLC frame must leave at once.
            await _stream.FlushAsync(cancellationToken);
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            _stream.Dispose();
            _client?.Dispose();
        }
    }
}
