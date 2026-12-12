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
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace RetroIO.Protocols.Xmsg.Hub
{
    /// <summary>
    /// Checks a user name and password for a member that logs in before joining the hub.
    /// </summary>
    /// <param name="user">
    /// The user name the member sent.
    /// </param>
    /// <param name="password">
    /// The password the member sent.
    /// </param>
    /// <returns>
    /// True when the member may join.
    /// </returns>
    /// <remarks>
    /// A plain yes or no: a no is answered "wrong user name or password". RetroServer passes
    /// <see cref="HubLoginAnswerCheck"/> instead, so a login without the right is answered "not allowed".
    /// </remarks>
    public delegate bool HubLoginCheck(string user, string password);

    /// <summary>
    /// Checks a member's login on the hub's TLS port and gives the answer code to send back.
    /// </summary>
    /// <param name="user">
    /// The user name the member sent.
    /// </param>
    /// <param name="password">
    /// The password the member sent.
    /// </param>
    /// <returns>
    /// <see cref="HubLogin.Accepted"/>, <see cref="HubLogin.WrongNameOrPassword"/> or <see cref="HubLogin.NotAllowed"/>.
    /// </returns>
    /// <remarks>
    /// C6 (Ronny, 2026-12-12): RetroServer checks its own users for the right "may join the Ethernet hub", so a good
    /// password without that right is told apart from a wrong password.
    /// </remarks>
    public delegate byte HubLoginAnswerCheck(string user, string password);

    /// <summary>
    /// The login a member sends on the hub's TLS port before its hello, and the reading of it on the hub.
    /// </summary>
    /// <remarks>
    /// <para><b>The bytes, in order</b></para>
    /// <code>
    /// member to hub:  58 4C 47 31          "XLG1", the login's mark and version
    ///                 NN                   user name length, 1 to 64
    ///                 ...                  user name, UTF-8, NN bytes
    ///                 MM                   password length, 0 to 128
    ///                 ...                  password, UTF-8, MM bytes
    /// hub to member:  00                   accepted: the 5-byte hello ('R' 'E' 'T' 'H' + role) follows in both directions
    ///                 01                   refused: the hub closes the connection
    /// </code>
    /// <para>
    /// These are the same bytes the XMSG node reads before the first HDLC byte of a TLS line
    /// (<c>XmsgHdlcLogin</c> in RetroIO.Protocols.Xmsg.Plugins, RetroIO commit 92a62ce2), so one login format serves both.
    /// The hub keeps its own copy because the hub package does not depend on the node package. Our own design, 2026-12-09;
    /// nothing on a real ND machine sends it.
    /// </para>
    /// <para>
    /// The hub reads the first byte of every member on its TLS port. 0x58 starts a login; anything else (a member's
    /// hello always starts with 'R', 0x52) means no login, and the byte is kept as the first byte of the hello. A member
    /// from 127.0.0.1 (or ::1) may send no login; a member from any other address must, and is closed without one. A login
    /// that is sent is always checked, also from 127.0.0.1. The login is only ever sent inside TLS, so the password never
    /// crosses a network in the clear. The plain port takes no login at all, exactly as before.
    /// </para>
    /// </remarks>
    public static class HubLogin
    {
        /// <summary>
        /// The first byte of a login: 'X'.
        /// </summary>
        public const byte Mark = 0x58;

        /// <summary>
        /// The hub's answer when the login is accepted.
        /// </summary>
        public const byte Accepted = 0x00;

        /// <summary>
        /// The hub's answer when the login is refused; the connection is closed after it.
        /// </summary>
        public const byte Refused = 0x01;

        /// <summary>
        /// Refused: the user name or the password is wrong (the same code as <see cref="Refused"/>).
        /// </summary>
        public const byte WrongNameOrPassword = 0x01;

        /// <summary>
        /// Refused: this hub has no login set up, so no login can be accepted.
        /// </summary>
        public const byte NoLoginSetUp = 0x02;

        /// <summary>
        /// Refused: the hub is full.
        /// </summary>
        public const byte ServerFull = 0x03;

        /// <summary>
        /// Refused: the name and password are right, but the user may not join.
        /// </summary>
        public const byte NotAllowed = 0x04;

        /// <summary>
        /// Refused: the login's version (the fourth byte of "XLG1") is not one the hub knows.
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
        /// The bytes, in the order the remarks of <see cref="HubLogin"/> give.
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
                    return "the user is not allowed to join";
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
        /// as refused; the connection is closed after a refusal, so such a reader never reads the bytes after it.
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
        /// Reads the hub's answer to a login: the code and, after a refusal, its words when the hub sent them.
        /// </summary>
        /// <param name="stream">
        /// The connection.
        /// </param>
        /// <param name="reason">
        /// The hub's words, or the code's own words when the hub sent only the code (a hub from before the reason codes),
        /// or "the connection closed before an answer".
        /// </param>
        /// <returns>
        /// The code, or <see cref="Refused"/> when the connection closed first.
        /// </returns>
        public static byte ReadAnswer(Stream stream, out string reason)
        {
            byte[] one = new byte[1];
            if (stream.Read(one, 0, 1) != 1)
            {
                reason = "the connection closed before an answer";
                return Refused;
            }

            byte code = one[0];
            reason = Describe(code);
            if (code == Accepted)
            {
                return code;
            }

            try
            {
                byte[] length = new byte[1];
                if (stream.Read(length, 0, 1) == 1 && length[0] > 0)
                {
                    byte[] words = new byte[length[0]];
                    if (ReadExactly(stream, words, words.Length))
                    {
                        reason = Encoding.UTF8.GetString(words);
                    }
                }
            }
            catch (IOException)
            {
                // A hub from before the reason codes closes after the one byte; its code's words stand.
            }

            return code;
        }

        /// <summary>
        /// Sends the login and waits for the hub's answer.
        /// </summary>
        /// <param name="stream">
        /// The connection, after TLS is up.
        /// </param>
        /// <param name="user">
        /// The user name.
        /// </param>
        /// <param name="password">
        /// The password.
        /// </param>
        /// <returns>
        /// True when the hub accepted it.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown when the name or the password does not fit (see <see cref="Encode"/>).
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when the connection fails.
        /// </exception>
        public static bool Send(Stream stream, string user, string password)
        {
            byte[] login = Encode(user, password);
            stream.Write(login, 0, login.Length);
            stream.Flush();
            string reason;
            return ReadAnswer(stream, out reason) == Accepted;
        }

        /// <summary>
        /// Reads the rest of a login whose first byte (<see cref="Mark"/>) was already read.
        /// </summary>
        /// <param name="stream">
        /// The connection.
        /// </param>
        /// <param name="user">
        /// Receives the user name, or empty when the bytes are not a login.
        /// </param>
        /// <param name="password">
        /// Receives the password, or empty when the bytes are not a login.
        /// </param>
        /// <returns>
        /// True when the bytes are a login; false when they are not, or the connection ended part way.
        /// </returns>
        public static bool ReadAfterMark(Stream stream, out string user, out string password)
        {
            bool versionKnown;
            return ReadAfterMark(stream, out user, out password, out versionKnown);
        }

        /// <summary>
        /// Reads the rest of a login whose first byte was already read, and says whether its version is known.
        /// </summary>
        /// <param name="stream">
        /// The connection.
        /// </param>
        /// <param name="user">
        /// The user name, or empty.
        /// </param>
        /// <param name="password">
        /// The password, or empty.
        /// </param>
        /// <param name="versionKnown">
        /// False when the bytes start "XLG" but the version byte is not '1'.
        /// </param>
        /// <returns>
        /// True when the bytes are a login.
        /// </returns>
        public static bool ReadAfterMark(Stream stream, out string user, out string password, out bool versionKnown)
        {
            user = string.Empty;
            password = string.Empty;
            versionKnown = true;
            byte[] rest = new byte[3];
            if (!ReadExactly(stream, rest, 3) || rest[0] != Header[1] || rest[1] != Header[2])
            {
                return false;
            }

            if (rest[2] != Header[3])
            {
                versionKnown = false;
                return false;
            }

            byte[] length = new byte[1];
            if (!ReadExactly(stream, length, 1) || length[0] < 1 || length[0] > MaxUserBytes)
            {
                return false;
            }

            byte[] name = new byte[length[0]];
            if (!ReadExactly(stream, name, name.Length) || !ReadExactly(stream, length, 1) || length[0] > MaxPasswordBytes)
            {
                return false;
            }

            byte[] secret = new byte[length[0]];
            if (!ReadExactly(stream, secret, secret.Length))
            {
                return false;
            }

            user = Encoding.UTF8.GetString(name);
            password = Encoding.UTF8.GetString(secret);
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
        private static bool ReadExactly(Stream stream, byte[] buffer, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = stream.Read(buffer, got, count - got);
                if (n <= 0)
                {
                    return false;
                }

                got += n;
            }

            return true;
        }
    }

    /// <summary>
    /// The certificate work for TLS on the hub: its own certificate, and the check of the far hub's certificate on a TLS
    /// uplink.
    /// </summary>
    /// <remarks>
    /// The same rules as the XMSG node's TLS lines (<c>XmsgTls</c> in RetroIO.Protocols.Xmsg.Plugins): a pin is the
    /// certificate's SHA-256 thumbprint as 64 hex digits, and without a pin only a certificate the operating system finds
    /// nothing wrong with is accepted.
    /// </remarks>
    public static class HubTls
    {
        /// <summary>
        /// Loads the hub's certificate, with its private key, from a PKCS#12 (.pfx) file.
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
        /// Decides whether a far hub's certificate is accepted.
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
    }

    /// <summary>
    /// The uplink setting of a hub, read from its text form: <c>HOST:PORT</c>, <c>HOST:PORT tls</c> or
    /// <c>HOST:PORT tls:PIN</c>.
    /// </summary>
    /// <remarks>
    /// <c>tls</c> brings TLS up on the uplink and checks the far hub's certificate with the operating system;
    /// <c>tls:PIN</c> accepts exactly the certificate whose SHA-256 thumbprint is PIN (64 hex digits), for a self-signed
    /// one. The same words as a dial-out entry in the XMSG node's HdlcLinks. With no word the uplink is plain TCP, as it
    /// always was.
    /// </remarks>
    public sealed class HubUplink
    {
        /// <summary>
        /// Initialises the uplink setting.
        /// </summary>
        /// <param name="host">
        /// The far hub's host.
        /// </param>
        /// <param name="port">
        /// The far hub's port.
        /// </param>
        /// <param name="tls">
        /// True when the uplink runs TLS.
        /// </param>
        /// <param name="pin">
        /// The pinned SHA-256 thumbprint, or null.
        /// </param>
        public HubUplink(string host, int port, bool tls, string? pin)
        {
            Host = host;
            Port = port;
            Tls = tls;
            Pin = pin;
        }

        /// <summary>
        /// Gets the far hub's host.
        /// </summary>
        public string Host { get; }

        /// <summary>
        /// Gets the far hub's port.
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// Gets a value indicating whether the uplink runs TLS.
        /// </summary>
        public bool Tls { get; }

        /// <summary>
        /// Gets the SHA-256 thumbprint the far hub's certificate must have, or null to trust the operating system's check.
        /// </summary>
        public string? Pin { get; }

        /// <summary>
        /// Reads an uplink setting.
        /// </summary>
        /// <param name="text">
        /// The setting: <c>HOST:PORT</c>, <c>HOST:PORT tls</c> or <c>HOST:PORT tls:PIN</c>.
        /// </param>
        /// <param name="uplink">
        /// Receives the setting, or null when it is wrong.
        /// </param>
        /// <param name="error">
        /// Receives what is wrong in plain words, or empty.
        /// </param>
        /// <returns>
        /// True when the text is a usable uplink.
        /// </returns>
        public static bool TryParse(string? text, out HubUplink? uplink, out string error)
        {
            uplink = null;
            error = string.Empty;
            string all = (text ?? string.Empty).Trim();
            string address = all;
            string security = string.Empty;
            int space = all.IndexOf(' ');
            if (space > 0)
            {
                address = all.Substring(0, space);
                security = all.Substring(space + 1).Trim();
            }

            int colon = address.LastIndexOf(':');
            int port;
            if (colon <= 0 || !int.TryParse(address.AsSpan(colon + 1), out port) || port <= 0 || port > 65535)
            {
                error = $"Uplink must be host:port, host:port tls or host:port tls:PIN, not '{all}'.";
                return false;
            }

            string host = address.Substring(0, colon);
            if (security.Length == 0 || string.Equals(security, "plain", StringComparison.OrdinalIgnoreCase))
            {
                uplink = new HubUplink(host, port, false, null);
                return true;
            }

            if (string.Equals(security, "tls", StringComparison.OrdinalIgnoreCase))
            {
                uplink = new HubUplink(host, port, true, null);
                return true;
            }

            if (security.StartsWith("tls:", StringComparison.OrdinalIgnoreCase))
            {
                string pin = security.Substring(4);
                if (pin.Length != 64 || !IsHex(pin))
                {
                    error = $"The pin in the uplink '{all}' must be a SHA-256 thumbprint, 64 hex digits.";
                    return false;
                }

                uplink = new HubUplink(host, port, true, pin.ToUpperInvariant());
                return true;
            }

            error = $"The uplink '{all}' ends with '{security}'; only plain, tls and tls:PIN are known.";
            return false;
        }

        /// <summary>
        /// Tells whether every character is a hex digit.
        /// </summary>
        /// <param name="text">
        /// The text.
        /// </param>
        /// <returns>
        /// True when it is all hex digits.
        /// </returns>
        private static bool IsHex(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (!Uri.IsHexDigit(text[i]))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
