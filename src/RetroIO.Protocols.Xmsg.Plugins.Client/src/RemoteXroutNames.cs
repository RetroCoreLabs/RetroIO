//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

using Google.Protobuf;

using RetroIO.Protocols.Xmsg.Api;
using RetroIO.Protocols.Xmsg.Plugins.Contracts;

namespace RetroIO.Protocols.Xmsg.Plugins.Client
{
    /// <summary>
    /// The XROUT name calls a plug-in's task code makes, carried to the node's name table.
    /// </summary>
    /// <remarks>
    /// A name claimed here is a name on the node: a SINTRAN machine sending a letter to it reaches
    /// this plug-in. When the plug-in's connection ends, the node clears every name it held.
    /// </remarks>
    public sealed class RemoteXroutNames : IXroutNames
    {
        private readonly PluginConnection _connection;
        private readonly RemoteXmsgKernel _kernel;

        internal RemoteXroutNames(PluginConnection connection, RemoteXmsgKernel kernel)
        {
            _connection = connection;
            _kernel = kernel;
        }

        /// <inheritdoc/>
        public XroutError RegisterName(string name, XmsgMagicNumber magic)
        {
            return Register(name, magic, false, 0, true);
        }

        /// <inheritdoc/>
        public XroutError RegisterConnectionPort(string name, XmsgMagicNumber magic, int maximumConnections, bool unique)
        {
            return Register(name, magic, true, maximumConnections, unique);
        }

        /// <inheritdoc/>
        public XroutError AdjustFreeConnections(string name, int delta)
        {
            if (name == null)
            {
                throw new ArgumentNullException(nameof(name));
            }

            return Status(_connection.Call(new PluginRequest { AdjustSeats = new AdjustSeats { Name = name, Delta = delta } }));
        }

        /// <inheritdoc/>
        public bool ClearName(string name)
        {
            if (name == null)
            {
                throw new ArgumentNullException(nameof(name));
            }

            return Status(_connection.Call(new PluginRequest { ClearName = new ClearName { Name = name } })) == XroutError.XRSOK;
        }

        /// <inheritdoc/>
        public XroutError SendLetter(string name, XmsgMagicNumber sender, ReadOnlySpan<byte> letter)
        {
            if (name == null)
            {
                throw new ArgumentNullException(nameof(name));
            }

            return Status(_connection.Call(new PluginRequest
            {
                SendLetter = new SendLetter { Name = name, FromMagic = sender.Value, Data = ByteString.CopyFrom(letter) },
            }));
        }

        /// <summary>
        /// Sends a letter to a name on another machine, as XSLET with a system name does.
        /// </summary>
        /// <param name="name">
        /// The port or connection name on that machine.
        /// </param>
        /// <param name="systemName">
        /// The machine's name as the node's XROUT knows it, for example <c>D100</c>.
        /// </param>
        /// <param name="serial">
        /// The program's own reference number, 1 to 255, put in byte 0 of the letter so the program
        /// can tell its answers apart (XMPLET's serial number). Not 0: a real SINTRAN never answers a
        /// letter with serial 0, and the node refuses it with XRIIV.
        /// </param>
        /// <param name="sender">
        /// The magic number of the sending port; the remote server answers it directly.
        /// </param>
        /// <param name="letter">
        /// The sender's own data. The node puts the XSLET header in front of it.
        /// </param>
        /// <returns>
        /// <see cref="XroutError.XRSOK"/> when the letter was sent on, or
        /// <see cref="XroutError.XRUNN"/> when the node knows no machine by that name, or
        /// <see cref="XroutError.XRIIV"/> when <paramref name="serial"/> is 0. The remote
        /// server's answer, or the remote XROUT's refusal, arrives later at the sending port.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="name"/> or <paramref name="systemName"/> is null.
        /// </exception>
        /// <remarks>
        /// Needs a node with the <c>remote-letters</c> feature (protocol revision 2). An older node
        /// ignores the machine name and looks the name up on itself.
        /// </remarks>
        public XroutError SendLetter(string name, string systemName, byte serial, XmsgMagicNumber sender, ReadOnlySpan<byte> letter)
        {
            if (name == null)
            {
                throw new ArgumentNullException(nameof(name));
            }

            if (systemName == null)
            {
                throw new ArgumentNullException(nameof(systemName));
            }

            return Status(_connection.Call(new PluginRequest
            {
                SendLetter = new SendLetter
                {
                    Name = name,
                    System = systemName,
                    Serial = serial,
                    FromMagic = sender.Value,
                    Data = ByteString.CopyFrom(letter),
                },
            }));
        }

        /// <summary>
        /// Sends a letter to a name on another machine with more XROUT parameters inside the letter header, for a
        /// server that reads its request from tagged parameters, such as <c>*XFTRA</c>.
        /// </summary>
        /// <param name="name">
        /// The port or connection name on that machine.
        /// </param>
        /// <param name="systemName">
        /// The machine's name as the node's XROUT knows it.
        /// </param>
        /// <param name="serial">
        /// The program's own reference number, 1 to 255.
        /// </param>
        /// <param name="sender">
        /// The magic number of the sending port.
        /// </param>
        /// <param name="parameters">
        /// Parameter blocks, already encoded (tag, length, value), that the node puts after the name and the system
        /// name inside the header, counted in its length.
        /// </param>
        /// <param name="letter">
        /// The sender's own data, after the header; may be empty.
        /// </param>
        /// <returns>
        /// As <see cref="SendLetter(string, string, byte, XmsgMagicNumber, ReadOnlySpan{byte})"/>.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="name"/> or <paramref name="systemName"/> is null.
        /// </exception>
        /// <remarks>
        /// Needs a node with the <c>letter-parameters</c> feature (protocol revision 4). An older node leaves the
        /// parameters out without saying so, so check <see cref="PluginConnection.NodeFeatures"/> first.
        /// </remarks>
        public XroutError SendLetter(
            string name, string systemName, byte serial, XmsgMagicNumber sender, ReadOnlySpan<byte> parameters, ReadOnlySpan<byte> letter)
        {
            if (name == null)
            {
                throw new ArgumentNullException(nameof(name));
            }

            if (systemName == null)
            {
                throw new ArgumentNullException(nameof(systemName));
            }

            return Status(_connection.Call(new PluginRequest
            {
                SendLetter = new SendLetter
                {
                    Name = name,
                    System = systemName,
                    Serial = serial,
                    FromMagic = sender.Value,
                    Parameters = ByteString.CopyFrom(parameters),
                    Data = ByteString.CopyFrom(letter),
                },
            }));
        }

        /// <inheritdoc/>
        /// <exception cref="NotSupportedException">
        /// Always: listing the node's names is not part of the plug-in contract yet.
        /// </exception>
        public XroutNameEntry[] CopyNames()
        {
            throw new NotSupportedException(
                "Listing the node's names is not carried by the plug-in contract (docs/XMSG-PLUGIN-SERVERS.md in RetroServer).");
        }

        private XroutError Register(string name, XmsgMagicNumber magic, bool connectionPort, int seats, bool unique)
        {
            if (name == null)
            {
                throw new ArgumentNullException(nameof(name));
            }

            if (!_kernel.OwnsMagic(magic))
            {
                return XroutError.XRUNM;
            }

            return Status(_connection.Call(new PluginRequest
            {
                RegisterName = new RegisterName
                {
                    Name = name,
                    Magic = magic.Value,
                    ConnectionPort = connectionPort,
                    Seats = seats,
                    Unique = unique,
                },
            }));
        }

        private static XroutError Status(Result? answer)
        {
            // No answer means the node is gone or did not reply in time. XRUNM ("unknown magic
            // number") is not exact, but it is an error, never a success.
            return answer == null ? XroutError.XRUNM : (XroutError)answer.Status;
        }
    }
}
