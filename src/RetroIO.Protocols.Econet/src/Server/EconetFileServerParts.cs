//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Econet.FileServer;
using RetroIO.Protocols.Econet.FileServer.Handlers;
using RetroIO.Protocols.Econet.FileServer.Sessions;
using RetroIO.Protocols.Econet.Server.Transport;

namespace RetroIO.Protocols.Econet.Server;

/// <summary>
/// The parts of the Econet file server that are made at its start: the transports, the two handlers and the
/// sessions. Made at the start, not when RetroServer starts, so a mistake in the disc settings fails only the
/// Econet start (Ronny, 2026-12-26).
/// </summary>
public sealed class EconetFileServerParts
{
    /// <summary>
    /// Creates the parts.
    /// </summary>
    /// <param name="transports">
    /// The transports that deliver AUN messages.
    /// </param>
    /// <param name="commandHandler">
    /// The handler for file server commands.
    /// </param>
    /// <param name="bulkHandler">
    /// The handler for bulk data transfers.
    /// </param>
    /// <param name="sessions">
    /// The session manager.
    /// </param>
    public EconetFileServerParts(
        ITransport[] transports,
        FileServerCommandHandler commandHandler,
        BulkTransferHandler bulkHandler,
        FileServerSessionManager sessions)
    {
        Transports = transports ?? throw new ArgumentNullException(nameof(transports));
        CommandHandler = commandHandler ?? throw new ArgumentNullException(nameof(commandHandler));
        BulkHandler = bulkHandler ?? throw new ArgumentNullException(nameof(bulkHandler));
        Sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
    }

    /// <summary>
    /// Gets the transports.
    /// </summary>
    public ITransport[] Transports { get; }

    /// <summary>
    /// Gets the handler for file server commands.
    /// </summary>
    public FileServerCommandHandler CommandHandler { get; }

    /// <summary>
    /// Gets the handler for bulk data transfers.
    /// </summary>
    public BulkTransferHandler BulkHandler { get; }

    /// <summary>
    /// Gets the session manager.
    /// </summary>
    public FileServerSessionManager Sessions { get; }
}
