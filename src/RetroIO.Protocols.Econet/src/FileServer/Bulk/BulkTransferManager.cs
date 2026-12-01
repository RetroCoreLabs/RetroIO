//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Econet.FileServer.Handles;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Econet.Protocol.Aun;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Storage.Core;

namespace RetroIO.Protocols.Econet.FileServer.Bulk;

/// <summary>
/// One packet queued for sending during a bulk transfer.
/// </summary>
public sealed class BulkPacket
{
    /// <summary>
    /// Gets the Econet port the packet is sent to.
    /// </summary>
    public required byte EconetPort { get; init; }
    /// <summary>
    /// Gets the control byte of the packet.
    /// </summary>
    public required byte Control { get; init; }
    /// <summary>
    /// Gets the sequence number of the packet.
    /// </summary>
    public required uint Sequence { get; init; }
    /// <summary>
    /// Gets the data of the packet.
    /// </summary>
    public required byte[] Payload { get; init; }
}

/// <summary>
/// State of a file load in progress from the server to a client station.
/// </summary>
public sealed class OutboundLoadTransfer
{
    /// <summary>
    /// Gets the network number of the receiving station.
    /// </summary>
    public required byte ClientNet { get; init; }
    /// <summary>
    /// Gets the station number of the receiving station.
    /// </summary>
    public required byte ClientStation { get; init; }
    /// <summary>
    /// Gets the Econet port the file data is sent to.
    /// </summary>
    public required byte DataPort { get; init; }
    /// <summary>
    /// Gets the Econet port the final reply is sent to.
    /// </summary>
    public required byte ReplyPort { get; init; }
    /// <summary>
    /// Gets or sets the sequence number of the request that started the transfer.
    /// </summary>
    public required uint TriggerSequence { get; set; }
    /// <summary>
    /// Gets the packets that are still to be sent, in sending order.
    /// </summary>
    public required Queue<BulkPacket> Queue { get; init; }
    /// <summary>
    /// Gets the file name reported in the activity log for this transfer.
    /// </summary>
    public string FilePath { get; init; } = string.Empty;
    /// <summary>
    /// Gets the number of file bytes in the transfer.
    /// </summary>
    public long TotalBytes { get; init; }
    /// <summary>
    /// Gets the name of the user who requested the load.
    /// </summary>
    public string Username { get; init; } = string.Empty;
}

/// <summary>
/// State of a file save in progress from a client station to the server.
/// </summary>
public sealed class InboundSaveTransfer
{
    /// <summary>
    /// Gets the network number of the sending station.
    /// </summary>
    public required byte ClientNet { get; init; }
    /// <summary>
    /// Gets the station number of the sending station.
    /// </summary>
    public required byte ClientStation { get; init; }

    /// <summary>
    /// Who is asking: the user of the session that started the save, passed with the storage calls made when it completes.
    /// </summary>
    public ISecurityContext Caller { get; init; } = AnonymousSecurityContext.Instance;
    /// <summary>
    /// Gets the Econet port on the server that receives the file data.
    /// </summary>
    public required byte BulkPort { get; init; }
    /// <summary>
    /// Gets the Econet port the data acknowledgements are sent to.
    /// </summary>
    public required byte AckPort { get; init; }
    /// <summary>
    /// Gets the Econet port the final reply is sent to.
    /// </summary>
    public required byte ReplyPort { get; init; }
    /// <summary>
    /// Gets the open file stream that the received data is written to.
    /// </summary>
    public required FileStream Stream { get; init; }
    /// <summary>
    /// Gets or sets the number of bytes still to be received.
    /// </summary>
    public long Remaining { get; set; }
    /// <summary>
    /// Gets the total number of bytes the client announced.
    /// </summary>
    public long ExpectedBytes { get; init; }
    /// <summary>
    /// Gets the host path of the file being written.
    /// </summary>
    public string UnixPath { get; init; } = string.Empty;
    /// <summary>
    /// Gets the Acorn file name as sent by the client.
    /// </summary>
    public string AcornFilename { get; init; } = string.Empty;
    /// <summary>
    /// Gets the Acorn load address of the file.
    /// </summary>
    public uint LoadAddress { get; init; }
    /// <summary>
    /// Gets the Acorn execution address of the file.
    /// </summary>
    public uint ExecAddress { get; init; }
    /// <summary>
    /// Gets the name of the user who started the save.
    /// </summary>
    public string Username { get; init; } = string.Empty;
    /// <summary>
    /// Gets the user number of the user who started the save, who becomes the owner of the file.
    /// </summary>
    public ushort OwnerId { get; init; }
    /// <summary>
    /// Gets the user space of the open file a random access write (function 11) goes to, or null for
    /// a save. Each block of data that reaches past it grows it first, as Level 3 PBYTES (Uade19)
    /// calls RNDMAN.PUTBYTES once per block received.
    /// </summary>
    public RandomAccessSpace? Space { get; init; }
    /// <summary>
    /// Gets a value indicating whether the stream belongs to an open file handle, which stays open
    /// when the transfer ends. A save owns its stream and closes it.
    /// </summary>
    public bool StreamBelongsToHandle { get; init; }
    /// <summary>
    /// Gets the open file a random access write (function 11) goes to, or null for a save. Its pointer
    /// is moved past the data when the transfer ends, as Level 3 RDPBTS (Rman04) moves RTCSFP.
    /// </summary>
    public OpenFileHandle? Handle { get; init; }
    /// <summary>
    /// Gets the host path the data of a save is written to until all of it is in, or null when the
    /// data goes straight to <see cref="UnixPath"/>. Level 3 SAVE (Uade16) writes into new disc space
    /// and puts the file in its folder (PRESERVE) only after the data, so an old file of that name is
    /// kept until then.
    /// </summary>
    public string? WorkPath { get; init; }
    /// <summary>
    /// Gets what is done when the station's transfers are dropped before this one ended (a logoff):
    /// Level 3 SAVE label 90 frees the space it took.
    /// </summary>
    public Action<InboundSaveTransfer>? Abandoned { get; init; }
    /// <summary>
    /// Gets the user whose space a save took its length from, or null when no space was taken (the Pi
    /// Econet Bridge dialect, or a random access write). A save that fails gives the length back.
    /// </summary>
    public Guid? SpaceUser { get; init; }
    /// <summary>
    /// Gets or sets the error of the first block that could not be written, 0 for none. Level 3 PBYTES
    /// (Uade19) keeps it in DSCERR, takes the rest of the data without writing it, and sends it as
    /// the final reply.
    /// </summary>
    public byte ErrorCode { get; set; }
}

/// <summary>
/// Keeps track of the file loads and saves in progress and hands out the Econet ports for incoming data.
/// </summary>
public sealed class BulkTransferManager
{
    /// <summary>
    /// The largest number of data bytes sent in one bulk packet.
    /// </summary>
    public const int MaxChunkSize = 1280;

    private static readonly byte[] ReservedPorts = [0x99, 0x9F, 0xD1, 0xDF];

    private readonly object _sync = new();
    private readonly Dictionary<ushort, OutboundLoadTransfer> _loadTransfers = new();
    private readonly InboundSaveTransfer?[] _saveTransfers = new InboundSaveTransfer[256];
    private readonly bool[] _allocatedPorts = new bool[256];

    /// <summary>
    /// Reserves the lowest free Econet port, skipping port 0 and the reserved ports.
    /// </summary>
    /// <param name="port">
    /// Receives the reserved port, or 0 when none is free.
    /// </param>
    /// <returns>
    /// True when a port was reserved, otherwise false.
    /// </returns>
    public bool TryAllocatePort(out byte port)
    {
        lock (_sync)
        {
            for (int candidate = 1; candidate < _allocatedPorts.Length; candidate++)
            {
                if (IsReserved((byte)candidate))
                    continue;

                if (_allocatedPorts[candidate])
                    continue;

                _allocatedPorts[candidate] = true;
                port = (byte)candidate;
                return true;
            }
        }

        port = 0;
        return false;
    }

    /// <summary>
    /// Marks an Econet port as free again.
    /// </summary>
    /// <param name="port">
    /// The port to release.
    /// </param>
    public void ReleasePort(byte port)
    {
        lock (_sync)
        {
            if (port < _allocatedPorts.Length)
                _allocatedPorts[port] = false;
        }
    }

    /// <summary>
    /// Builds the lookup key of a station.
    /// </summary>
    /// <param name="net">
    /// The network number.
    /// </param>
    /// <param name="station">
    /// The station number.
    /// </param>
    /// <returns>
    /// The network number in the high byte and the station number in the low byte.
    /// </returns>
    public static ushort StationKey(byte net, byte station) => (ushort)((net << 8) | station);

    /// <summary>
    /// Stores a load transfer under its station, replacing any earlier one for that station.
    /// </summary>
    /// <param name="transfer">
    /// The transfer to store.
    /// </param>
    public void RegisterLoadTransfer(OutboundLoadTransfer transfer)
    {
        lock (_sync)
            _loadTransfers[StationKey(transfer.ClientNet, transfer.ClientStation)] = transfer;
    }

    /// <summary>
    /// Looks up the load transfer of a station.
    /// </summary>
    /// <param name="net">
    /// The network number.
    /// </param>
    /// <param name="station">
    /// The station number.
    /// </param>
    /// <returns>
    /// The transfer, or null when the station has none.
    /// </returns>
    public OutboundLoadTransfer? GetLoadTransfer(byte net, byte station)
    {
        lock (_sync)
        {
            _loadTransfers.TryGetValue(StationKey(net, station), out OutboundLoadTransfer? transfer);
            return transfer;
        }
    }

    /// <summary>
    /// Takes the next packet from the load transfer of a station.
    /// </summary>
    /// <param name="net">
    /// The network number.
    /// </param>
    /// <param name="station">
    /// The station number.
    /// </param>
    /// <param name="ackSequence">
    /// The sequence number of the acknowledgement. Not used.
    /// </param>
    /// <param name="completedTransfer">
    /// Receives the transfer when the packet taken was its last one, otherwise null.
    /// </param>
    /// <returns>
    /// The next packet, or null when the station has no transfer or its queue is empty. An empty transfer is removed.
    /// </returns>
    public BulkPacket? DequeueLoadPacket(byte net, byte station, uint ackSequence, out OutboundLoadTransfer? completedTransfer)
    {
        completedTransfer = null;
        lock (_sync)
        {
            ushort key = StationKey(net, station);
            if (!_loadTransfers.TryGetValue(key, out OutboundLoadTransfer? transfer))
                return null;

            if (transfer.Queue.Count == 0)
            {
                _loadTransfers.Remove(key);
                return null;
            }

            BulkPacket packet = transfer.Queue.Dequeue();
            if (transfer.Queue.Count == 0)
            {
                completedTransfer = transfer;
                _loadTransfers.Remove(key);
            }

            return packet;
        }
    }

    /// <summary>
    /// Removes the load transfer of a station.
    /// </summary>
    /// <param name="net">
    /// The network number.
    /// </param>
    /// <param name="station">
    /// The station number.
    /// </param>
    public void AbortLoad(byte net, byte station)
    {
        lock (_sync)
            _loadTransfers.Remove(StationKey(net, station));
    }

    /// <summary>
    /// Stores a save transfer under its bulk port and marks that port as in use.
    /// </summary>
    /// <param name="transfer">
    /// The transfer to store.
    /// </param>
    public void RegisterSaveTransfer(InboundSaveTransfer transfer)
    {
        lock (_sync)
        {
            _saveTransfers[transfer.BulkPort] = transfer;
            _allocatedPorts[transfer.BulkPort] = true;
        }
    }

    /// <summary>
    /// Looks up the save transfer that receives data on a port.
    /// </summary>
    /// <param name="bulkPort">
    /// The Econet port the data arrives on.
    /// </param>
    /// <returns>
    /// The transfer, or null when the port has none.
    /// </returns>
    public InboundSaveTransfer? GetSaveTransfer(byte bulkPort)
    {
        lock (_sync)
            return _saveTransfers[bulkPort];
    }

    /// <summary>
    /// Ends the save transfer on a port: closes its file stream, removes it and frees the port.
    /// </summary>
    /// <param name="bulkPort">
    /// The Econet port the data arrived on.
    /// </param>
    /// <returns>
    /// The transfer that was removed, or null when the port had none.
    /// </returns>
    public InboundSaveTransfer? CompleteSave(byte bulkPort)
    {
        lock (_sync)
        {
            InboundSaveTransfer? transfer = _saveTransfers[bulkPort];
            if (transfer != null)
            {
                if (!transfer.StreamBelongsToHandle)
                    transfer.Stream.Dispose();
                _saveTransfers[bulkPort] = null;
                ReleasePort(bulkPort);
            }

            return transfer;
        }
    }

    /// <summary>
    /// Drops all transfers of a station: removes its load transfer and closes and removes its save transfers.
    /// </summary>
    /// <param name="net">
    /// The network number.
    /// </param>
    /// <param name="station">
    /// The station number.
    /// </param>
    public void ReleaseStation(byte net, byte station)
    {
        lock (_sync)
        {
            _loadTransfers.Remove(StationKey(net, station));
            for (int port = 0; port < _saveTransfers.Length; port++)
            {
                InboundSaveTransfer? transfer = _saveTransfers[port];
                if (transfer != null && transfer.ClientNet == net && transfer.ClientStation == station)
                {
                    if (!transfer.StreamBelongsToHandle)
                        transfer.Stream.Dispose();
                    _saveTransfers[port] = null;
                    ReleasePort((byte)port);
                    transfer.Abandoned?.Invoke(transfer);
                }
            }
        }
    }

    private static bool IsReserved(byte port)
    {
        for (int i = 0; i < ReservedPorts.Length; i++)
        {
            if (ReservedPorts[i] == port)
                return true;
        }

        return false;
    }
}
