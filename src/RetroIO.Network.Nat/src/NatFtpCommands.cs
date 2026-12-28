//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Globalization;
using System.Net;
using System.Text;

namespace RetroIO.Network.Nat
{
    /// <summary>
    /// Changes the commands PORT and EPRT on their way from a guest's FTP client to the server, and passes every other byte as it is.
    /// </summary>
    /// <remarks>
    /// <para>
    /// In active mode the client tells the server where to connect for the data. A guest names its own address, which exists only inside
    /// the emulator. The command gets an address and a port of this computer in its place.
    /// </para>
    /// <list type="bullet">
    /// <item><description><c>PORT h1,h2,h3,h4,p1,p2</c>, the address and the port as decimal bytes (RFC 959, section 4.1.2)</description></item>
    /// <item><description><c>EPRT |1|address|port|</c>, where 1 is IPv4 and the sign between the parts can be another (RFC 2428, section 2)</description></item>
    /// </list>
    /// <para>
    /// TCP can split a command anywhere, so the start of a line is held back while it can still be one of the two.
    /// </para>
    /// </remarks>
    internal sealed class NatFtpCommands
    {
        /// <summary>
        /// The longest line that is held back; a real command has under 40 bytes. A longer one passes as it is.
        /// </summary>
        internal const int MostHeld = 128;

        private const int NameBytes = 5; // the name and a space

        private readonly uint _guest;
        private readonly PortOpener _open;
        private readonly byte[] _line = new byte[MostHeld];
        private int _held;
        private bool _inLine;

        /// <summary>
        /// Makes it for one control connection.
        /// </summary>
        /// <param name="guest">
        /// The guest's address. A command with another one is not changed: a guest may only open itself.
        /// </param>
        /// <param name="open">
        /// Opens a port of this computer.
        /// </param>
        internal NatFtpCommands(uint guest, PortOpener open)
        {
            _guest = guest;
            _open = open;
        }

        /// <summary>
        /// Opens a port of this computer that leads to a port of the guest; gives <c>null</c> when that is not possible.
        /// </summary>
        internal delegate IPEndPoint? PortOpener(ushort guestPort);

        /// <summary>
        /// Gives how many bytes from the guest can be taken so that the result fits.
        /// </summary>
        /// <param name="room">
        /// The free bytes for the result.
        /// </param>
        /// <returns>
        /// The number. A changed command is less than twice as long as the shortest one the guest can send.
        /// </returns>
        internal int Takes(int room) => Math.Max(0, room / 2 - _held);

        /// <summary>
        /// Takes bytes from the guest.
        /// </summary>
        /// <param name="data">
        /// The bytes, not more than <see cref="Takes"/> says.
        /// </param>
        /// <param name="output">
        /// Where the bytes for the server go.
        /// </param>
        /// <returns>
        /// How many bytes are in <paramref name="output"/>.
        /// </returns>
        internal int Pass(ReadOnlySpan<byte> data, Span<byte> output)
        {
            int count = 0;
            for (int i = 0; i < data.Length; i++)
            {
                byte b = data[i];
                if (_inLine)
                {
                    output[count++] = b;
                    _inLine = b != (byte)'\n';
                    continue;
                }

                _line[_held++] = b;
                if (_held <= NameBytes ? !CanBeCommand(_line.AsSpan(0, _held)) : _held == MostHeld && b != (byte)'\n')
                {
                    count += Release(output.Slice(count));
                    _inLine = b != (byte)'\n';
                }
                else if (b == (byte)'\n')
                {
                    count += Change(output.Slice(count));
                }
            }

            return count;
        }

        /// <summary>
        /// Gives what is held back as it is, when the guest sends no more.
        /// </summary>
        /// <param name="output">
        /// Where the bytes go.
        /// </param>
        /// <returns>
        /// How many there are.
        /// </returns>
        internal int Release(Span<byte> output)
        {
            int count = _held;
            _line.AsSpan(0, count).CopyTo(output);
            _held = 0;
            return count;
        }

        // Upper and lower case are the same in a command (RFC 959, section 5.3).
        private static bool CanBeCommand(ReadOnlySpan<byte> start)
        {
            return Ascii.EqualsIgnoreCase(start, "PORT "u8.Slice(0, start.Length)) || Ascii.EqualsIgnoreCase(start, "EPRT "u8.Slice(0, start.Length));
        }

        // The whole line is held.
        private int Change(Span<byte> output)
        {
            string line = Encoding.ASCII.GetString(_line, 0, _held);
            string values = line.Substring(NameBytes).TrimEnd();
            bool isLong = (line[0] | 0x20) == 'e';
            if (!(isLong ? ReadLong(values, out ushort port) : ReadShort(values, out port)) || _open(port) is not IPEndPoint place)
            {
                return Release(output);
            }

            string changed = isLong
                ? "EPRT |1|" + place.Address + "|" + place.Port.ToString(CultureInfo.InvariantCulture) + "|\r\n"
                : "PORT " + place.Address.ToString().Replace('.', ',') + "," + (place.Port >> 8).ToString(CultureInfo.InvariantCulture)
                    + "," + (place.Port & 0xFF).ToString(CultureInfo.InvariantCulture) + "\r\n";
            _held = 0;
            return Encoding.ASCII.GetBytes(changed, output);
        }

        private bool ReadShort(string values, out ushort port)
        {
            port = 0;
            string[] parts = values.Split(',');
            if (parts.Length != 6)
            {
                return false;
            }

            uint address = 0;
            int number = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                if (!byte.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out byte value))
                {
                    return false;
                }

                address = i < 4 ? address << 8 | value : address;
                number = i < 4 ? 0 : number << 8 | value;
            }

            port = (ushort)number;
            return address == _guest && port != 0;
        }

        private bool ReadLong(string values, out ushort port)
        {
            port = 0;
            string[] parts = values.Length == 0 ? Array.Empty<string>() : values.Split(values[0]);
            return parts.Length == 5 && parts[1] == "1" && parts[4].Length == 0
                && IPAddress.TryParse(parts[2], out IPAddress? address) && address.GetAddressBytes() is { Length: 4 } bytes && NatPacket.ReadAddress(bytes) == _guest
                && ushort.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out port) && port != 0;
        }
    }
}
