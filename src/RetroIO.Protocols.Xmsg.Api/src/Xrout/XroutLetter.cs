//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

using RetroIO.Protocols.Xmsg;

namespace RetroIO.Protocols.Xmsg.Api
{
    /// <summary>
    /// Builds and takes apart a letter (XSLET) as XROUT forwards it: the letter header first, then
    /// the sender's own data.
    /// </summary>
    /// <remarks>
    /// <para><b>XROUT forwards the whole message, header included</b></para>
    /// ND-60.164.3 EN COSMOS Programmer Guide, appendix B, "XROUT Message Format": byte 0 is the
    /// serial number, byte 1 the service (XSLET = 65), bytes 2-3 the length of the parameter
    /// blocks that follow. "The remainder of the message will not be looked at by XROUT", so the
    /// sender's own data starts at <c>4 + that length</c>, and the server that receives the letter
    /// finds it there.
    /// <para><b>Measured</b></para>
    /// The SINTRAN chat server (NDInsight <c>SINTRAN/XMSG/SINTRAN-CHAT/CHATSV.PLNC</c>, receive
    /// loop) reads its data at exactly that offset. Its 25-byte join, measured on D100 on
    /// 2026-08-18: <c>123 65 0 12 | 255 10 'CHAT-LOBBY' | 1 5 'RONNY' 0 0</c>, data at 16.
    /// Until 2026-11-10 the in-process <see cref="XroutDirectory"/> handed the server the data
    /// alone, which no SINTRAN server ever receives.
    /// </remarks>
    public static class XroutLetter
    {
        /// <summary>
        /// Builds a letter to a name: the XSLET header with the name as string parameter 1, then
        /// the data.
        /// </summary>
        /// <param name="serial">
        /// The sender's serial number, echoed back by XROUT on a reply.
        /// </param>
        /// <param name="name">
        /// The port or connection name the letter is for.
        /// </param>
        /// <param name="userData">
        /// The sender's own data, which XROUT does not look at.
        /// </param>
        /// <returns>
        /// The whole letter, as the receiving server reads it.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="name"/> is null.
        /// </exception>
        public static byte[] Build(byte serial, string name, ReadOnlySpan<byte> userData)
        {
            return Build(serial, name, null, userData);
        }

        /// <summary>
        /// Builds a letter to a name on a named system: the XSLET header with the name as string
        /// parameter 1 and the system name as string parameter 2, then the data.
        /// </summary>
        /// <param name="serial">
        /// The sender's serial number, echoed back by XROUT on a reply.
        /// </param>
        /// <param name="name">
        /// The port or connection name the letter is for.
        /// </param>
        /// <param name="systemName">
        /// The name of the system the named port is on, or null for the local system.
        /// </param>
        /// <param name="userData">
        /// The sender's own data, which XROUT does not look at.
        /// </param>
        /// <returns>
        /// The whole letter, as the receiving server reads it.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="name"/> is null.
        /// </exception>
        /// <remarks>
        /// MEASURED: D100's letter to <c>*FA-SERVER</c> on D102 (NDInsight
        /// <c>SINTRAN/XMSG/DOC/captures/XMSG-DEGRADE-2026-08-24/segment.pcap</c>, frame 146) is
        /// <c>1B 41 0012 | FF 0A '*FA-SERVER' | FE 04 'D102'</c> and then the server's data: the
        /// system name is the DESTINATION system, and the declared length counts both parameters.
        /// </remarks>
        public static byte[] Build(byte serial, string name, string? systemName, ReadOnlySpan<byte> userData)
        {
            return Build(serial, name, systemName, ReadOnlySpan<byte>.Empty, userData);
        }

        /// <summary>
        /// Builds a letter to a name on a named system with more XROUT parameters in its header: the name as string
        /// parameter 1, the system name as string parameter 2, then the given parameter blocks, all counted in the
        /// header's length; then the data.
        /// </summary>
        /// <param name="serial">
        /// The sender's serial number, echoed back by XROUT on a reply.
        /// </param>
        /// <param name="name">
        /// The port or connection name the letter is for.
        /// </param>
        /// <param name="systemName">
        /// The name of the system the named port is on, or null for the local system.
        /// </param>
        /// <param name="parameters">
        /// More parameter blocks, already encoded (tag, length, value, and any pad the sender counts), or empty.
        /// </param>
        /// <param name="userData">
        /// The sender's own data, after the header.
        /// </param>
        /// <returns>
        /// The whole letter, as the receiving server reads it.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="name"/> is null.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// Thrown when the header would be longer than its 16-bit length can say.
        /// </exception>
        /// <remarks>
        /// A server that reads its request from tagged parameters needs them inside the header: <c>*XFTRA</c>'s
        /// APPEND-REMOTE-BATCH letter carries its user, files and operation as parameters 12, 13, 8 to 11 and 16 after
        /// the name and system, and the captured letter's length counts them all (<see cref="XftraRequests"/>,
        /// <c>DOC/XMSG-APPEND-REMOTE-BATCH-CAPTURED-2026-07-31.md</c>). The name and system blocks are built exactly as
        /// for an ordinary letter, so a letter built here from <see cref="XftraRequests"/>' own parameters is byte for
        /// byte the letter <see cref="XftraRequests"/> builds.
        /// </remarks>
        public static byte[] Build(byte serial, string name, string? systemName, ReadOnlySpan<byte> parameters, ReadOnlySpan<byte> userData)
        {
            if (name == null)
            {
                throw new ArgumentNullException(nameof(name));
            }

            byte[] header = XroutRequests.SendLetter(serial, name, systemName, null)
                .ToArray(XroutMessageFraming.WithHeader);

            int declared = ((header[2] << 8) | header[3]) + parameters.Length;
            if (declared > 0xFFFF)
            {
                throw new ArgumentException("The letter header would be " + declared + " bytes; its length is one 16-bit word.", nameof(parameters));
            }

            byte[] letter = new byte[header.Length + parameters.Length + userData.Length];
            header.CopyTo(letter, 0);
            parameters.CopyTo(new Span<byte>(letter, header.Length, parameters.Length));
            userData.CopyTo(new Span<byte>(letter, header.Length + parameters.Length, userData.Length));
            NdEndian.PutBe16(letter, 2, (ushort)declared);
            return letter;
        }

        /// <summary>
        /// Finds where the sender's data starts in a letter that XROUT forwarded.
        /// </summary>
        /// <param name="letter">
        /// The letter as received, header first.
        /// </param>
        /// <returns>
        /// The offset of the data: <c>4 + the header's length word</c>. It equals or passes the
        /// letter's length when the letter carries no data. -1 when the letter is shorter than the
        /// four header bytes.
        /// </returns>
        public static int UserDataOffset(ReadOnlySpan<byte> letter)
        {
            if (letter.Length < XroutMessage.HeaderSize)
            {
                return -1;
            }

            return XroutMessage.HeaderSize + ((letter[2] << 8) | letter[3]);
        }

        /// <summary>
        /// Reads the name a letter is addressed to: string parameter 1 of its header.
        /// </summary>
        /// <param name="letter">
        /// The letter, header first.
        /// </param>
        /// <param name="name">
        /// The name, or an empty string when there is none.
        /// </param>
        /// <returns>
        /// True when the letter has a string parameter 1.
        /// </returns>
        public static bool TryReadName(ReadOnlySpan<byte> letter, out string name)
        {
            name = string.Empty;
            if (letter.Length < XroutMessage.HeaderSize)
            {
                return false;
            }

            XroutMessage message = XroutMessage.Parse(letter, XroutMessageFraming.WithHeader);
            for (int i = 0; i < message.Parameters.Count; i++)
            {
                XroutParameter parameter = message.Parameters[i];
                if (parameter.ParameterNumber == 1 && parameter.IsString)
                {
                    name = parameter.AsText();
                    return true;
                }
            }

            return false;
        }
    }
}
