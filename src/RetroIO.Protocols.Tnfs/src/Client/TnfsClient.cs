//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RetroIO.Protocols.Tnfs.Common;
using RetroIO.Protocols.Tnfs.Protocol;

namespace RetroIO.Protocols.Tnfs.Client;


/// <summary>
/// Low-level TNFS protocol client.
/// Implements TNFS 1.0 UDP protocol for communication with TNFS servers.
/// </summary>
/// <remarks>
/// TNFS (Trivial Network File System) is a simple network protocol designed
/// for retro computers. It uses UDP for transport and provides basic file
/// system operations similar to NFS but with much lower overhead.
///
/// Protocol details: https://github.com/FujiNetWIFI/fujinet-platformio/wiki/SIO-Command-$DC-Open-TNFS-Connection
/// </remarks>
public sealed class TnfsClient : IDisposable
{
    private readonly string _server;
    private readonly int _port;
    private readonly bool _useTcp;
    private readonly ILogger<TnfsClient> _logger;
    private UdpClient? _udpClient;
    private TcpClient? _tcpClient;
    private NetworkStream? _tcpStream;

    // Reads whole replies from the TCP stream; see TnfsTcpMessageReader.
    private readonly TnfsTcpMessageReader _tcpReader = new TnfsTcpMessageReader(requests: false, TnfsTcpFraming.MaxTcpReplyLength);
    private ushort _sessionId;
    private byte _sequenceNumber;
    private bool _isMounted;
    private bool _disposed;
    private bool _isConnected;
    private readonly Dictionary<byte, string> _dirHandlePaths = new Dictionary<byte, string>();

    /// <summary>
    /// Initializes a new TNFS client.
    /// </summary>
    /// <param name="server">
    /// TNFS server hostname or IP address
    /// </param>
    /// <param name="port">
    /// TNFS server port (default 16384)
    /// </param>
    /// <param name="useTcp">
    /// Use TCP instead of UDP (default true for debugging)
    /// </param>
    /// <param name="logger">
    /// Logger instance (optional)
    /// </param>
    public TnfsClient(string server, int port = TnfsConstants.DEFAULT_PORT, bool useTcp = true, ILogger<TnfsClient>? logger = null)
    {
        if (string.IsNullOrEmpty(server))
        {
            throw new ArgumentException("Server cannot be null or empty.", nameof(server));
        }

        if (port <= 0 || port > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), "Port must be between 1 and 65535.");
        }

        _server = server;
        _port = port;
        _logger = logger ?? NullLogger<TnfsClient>.Instance;
        _useTcp = useTcp;
        _sessionId = 0;
        _sequenceNumber = 0;
        _isMounted = false;
        _isConnected = false;
    }

    /// <summary>
    /// Is the client currently connected and mounted?
    /// </summary>
    public bool IsMounted => _isMounted && _isConnected;

    /// <summary>
    /// Is the underlying network connection active?
    /// </summary>
    public bool IsConnected => _isConnected;

    /// <summary>
    /// Is using TCP transport?
    /// </summary>
    public bool UseTcp => _useTcp;

    /// <summary>
    /// Current session ID.
    /// </summary>
    public ushort SessionId => _sessionId;

    /// <summary>
    /// Establish network connection to TNFS server.
    /// </summary>
    private bool Connect()
    {
        try
        {
            // Check if already connected
            if (_useTcp && _tcpClient != null && _tcpClient.Connected)
            {
                return true;
            }

            if (!_useTcp && _udpClient != null)
            {
                return true;
            }

            // Close existing connection if any
            CloseConnection();

            // Create new connection
            if (_useTcp)
            {
                _tcpClient = new TcpClient();
                _tcpClient.ReceiveTimeout = TnfsConstants.DefaultTimeout;
                _tcpClient.SendTimeout = TnfsConstants.DefaultTimeout;
                _tcpClient.Connect(_server, _port);
                _tcpStream = _tcpClient.GetStream();
                _logger.LogInformation("Connected via TCP to {Server}:{Port}", _server, _port);
            }
            else
            {
                _udpClient = new UdpClient();
                _udpClient.Connect(_server, _port);
                _udpClient.Client.ReceiveTimeout = TnfsConstants.DefaultTimeout;
                _logger.LogInformation("Connected via UDP to {Server}:{Port}", _server, _port);
            }

            _isConnected = true;
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Connection failed to {Server}:{Port}", _server, _port);
            _isConnected = false;
            return false;
        }
    }

    /// <summary>
    /// Close network connection.
    /// </summary>
    private void CloseConnection()
    {
        _tcpStream?.Dispose();
        _tcpStream = null;
        _tcpClient?.Dispose();
        _tcpClient = null;
        _udpClient?.Dispose();
        _udpClient = null;
        _isConnected = false;
    }

    /// <summary>
    /// Ensure connection is active, reconnect if needed.
    /// </summary>
    private bool EnsureConnected()
    {
        if (_isConnected)
        {
            // Verify TCP connection is still alive
            if (_useTcp && _tcpClient != null)
            {
                if (!_tcpClient.Connected)
                {
                    _logger.LogWarning("TCP connection lost, reconnecting to {Server}:{Port}", _server, _port);
                    _isConnected = false;
                }
            }
        }

        if (!_isConnected)
        {
            return Connect();
        }

        return true;
    }

    /// <summary>
    /// Mount the TNFS filesystem.
    /// </summary>
    /// <param name="mountPath">
    /// Mount path on server (usually "/")
    /// </param>
    /// <param name="username">
    /// Username for authentication (optional)
    /// </param>
    /// <param name="password">
    /// Password for authentication (optional)
    /// </param>
    /// <returns>
    /// Result with success/error information
    /// </returns>
    public TnfsResult<bool> Mount(string mountPath = "/", string? username = null, string? password = null)
    {
        if (_isMounted)
        {
            return TnfsResult<bool>.CreateError(TnfsReturnCode.EINVAL, "Already mounted");
        }

        try
        {
            // Establish connection
            if (!Connect())
            {
                return TnfsResult<bool>.CreateError(TnfsReturnCode.EIO, "Failed to connect to server");
            }

            // Build mount packet
            byte[] packet = BuildMountPacket(mountPath, username, password);

            // Send mount request with retries
            byte[]? response = SendWithRetry(packet);
            if (response == null)
            {
                CloseConnection();
                return TnfsResult<bool>.CreateError(TnfsReturnCode.EIO, "No response from server");
            }

            // Parse response
            if (response.Length < 5)
            {
                CloseConnection();
                return TnfsResult<bool>.CreateError(TnfsReturnCode.EIO, "Invalid response length");
            }

            TnfsReturnCode returnCode = (TnfsReturnCode)response[4];
            if (returnCode != TnfsReturnCode.SUCCESS)
            {
                CloseConnection();
                return TnfsResult<bool>.CreateError(returnCode, $"Mount failed: {returnCode}");
            }

            // Extract session ID from response (little-endian)
            _sessionId = TnfsEndian.ReadUInt16(response, 0);
            _sequenceNumber = 0;
            _isMounted = true;

            return TnfsResult<bool>.CreateSuccess(true);
        }
        catch (SocketException ex)
        {
            CloseConnection();
            return TnfsResult<bool>.CreateError(TnfsReturnCode.EIO, $"Network error: {ex.Message}");
        }
        catch (Exception ex)
        {
            CloseConnection();
            return TnfsResult<bool>.CreateError(TnfsReturnCode.EIO, $"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Unmount the TNFS filesystem.
    /// </summary>
    public TnfsResult<bool> Unmount()
    {
        if (!_isMounted)
        {
            return TnfsResult<bool>.CreateSuccess(true);
        }

        try
        {
            byte[] packet = BuildPacket(TnfsCommand.Unmount);
            SendWithRetry(packet);

            _isMounted = false;
            _sessionId = 0;
            _sequenceNumber = 0;

            // Close the connection
            CloseConnection();

            return TnfsResult<bool>.CreateSuccess(true);
        }
        catch (Exception ex)
        {
            CloseConnection();
            return TnfsResult<bool>.CreateError(TnfsReturnCode.EIO, $"Unmount error: {ex.Message}");
        }
    }

    /// <summary>
    /// Open directory for reading, with OPENDIR (0x10); entries are then read with READDIR.
    /// </summary>
    /// <param name="path">
    /// Directory path
    /// </param>
    /// <returns>
    /// Result with directory handle (single byte 0-15)
    /// </returns>
    public TnfsResult<byte> OpenDir(string path)
    {
        if (!_isMounted)
        {
            return TnfsResult<byte>.CreateError(TnfsReturnCode.EINVAL, "Not mounted");
        }

        if (!EnsureConnected())
        {
            return TnfsResult<byte>.CreateError(TnfsReturnCode.EIO, "Connection failed");
        }

        try
        {
            // Try standard OPENDIR first (simpler, more compatible)
            byte[] pathBytes = Encoding.ASCII.GetBytes(path + '\0');
            byte[] packet = BuildPacket(TnfsCommand.OpenDir, pathBytes);
            byte[]? response = SendWithRetry(packet);

            // An error answer is the 5-byte header with its status and nothing else, so the status
            // is read before the length the success answer needs.
            if (response == null || response.Length < 5)
            {
                return TnfsResult<byte>.CreateError(TnfsReturnCode.EIO, "Invalid response");
            }

            _logger.LogDebug("OpenDir response: {Response}", BitConverter.ToString(response));

            TnfsReturnCode returnCode = (TnfsReturnCode)response[4];
            if (returnCode != TnfsReturnCode.SUCCESS)
            {
                return TnfsResult<byte>.CreateError(returnCode, $"OpenDir failed: {returnCode}");
            }

            if (response.Length < 6)
            {
                return TnfsResult<byte>.CreateError(TnfsReturnCode.EIO, "Invalid response length");
            }

            byte handle = response[5];
            _logger.LogDebug("OpenDir handle: {Handle}", handle);

            // Store directory path for lazy loading
            _dirHandlePaths[handle] = path.TrimEnd('/');

            return TnfsResult<byte>.CreateSuccess(handle);
        }
        catch (Exception ex)
        {
            return TnfsResult<byte>.CreateError(TnfsReturnCode.EIO, $"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Read directory entry using standard READDIR command.
    /// Works with directories opened with OPENDIR or OPENDIRX.
    /// </summary>
    /// <param name="handle">
    /// Directory handle from OpenDir (single byte)
    /// </param>
    /// <returns>
    /// Result with directory entry or null at end
    /// </returns>
    public TnfsResult<TnfsDirectoryEntry?> ReadDir(byte handle)
    {
        if (!_isMounted)
        {
            return TnfsResult<TnfsDirectoryEntry?>.CreateError(TnfsReturnCode.EINVAL, "Not mounted");
        }

        if (!EnsureConnected())
        {
            return TnfsResult<TnfsDirectoryEntry?>.CreateError(TnfsReturnCode.EIO, "Connection failed");
        }

        try
        {
            // READDIR (0x11): the handle comes from OPENDIR, and the TNFS protocol text says READDIRX
            // needs a handle from OPENDIRX ("OPENDIRX must be used to initiate the directory read,
            // otherwise READDIRX may not return any results"). Both tnfsd (directory.c
            // tnfs_readdirx) and our server answer READDIRX on an OPENDIR handle with end-of-folder.
            // This client used to send READDIRX here with the handle only, without the count byte
            // the text requires; both servers answered EBADF, and the listing always came from the
            // READDIR below. Over TCP, where the end of a request is found from its bytes, that
            // short request would leave the server waiting for the missing byte.
            byte[] handleBytes = new byte[1] { handle };
            byte[] packet = BuildPacket(TnfsCommand.ReadDir, handleBytes);
            byte[]? response = SendWithRetry(packet);

            if (response == null || response.Length < 5)
            {
                return TnfsResult<TnfsDirectoryEntry?>.CreateError(TnfsReturnCode.EIO, "Invalid response");
            }

            TnfsReturnCode returnCode = (TnfsReturnCode)response[4];

            if (returnCode == TnfsReturnCode.EOF)
            {
                return TnfsResult<TnfsDirectoryEntry?>.CreateSuccess(null);
            }

            if (returnCode != TnfsReturnCode.SUCCESS)
            {
                return TnfsResult<TnfsDirectoryEntry?>.CreateError(returnCode, $"ReadDir failed: {returnCode}");
            }

            // Parse standard READDIR response (no size/timestamps)
            TnfsDirectoryEntry? entry = ParseDirectoryEntry(response, 5);

            // Enable lazy loading of metadata via STAT (metadata NOT loaded from READDIR)
            if (entry != null && _dirHandlePaths.TryGetValue(handle, out string? dirPath))
            {
                string fullPath = string.IsNullOrEmpty(dirPath) || dirPath == "/"
                    ? "/" + entry.Name
                    : dirPath + "/" + entry.Name;

                entry.EnableLazyLoad(fullPath, path =>
                {
                    var statResult = Stat(path);
                    return statResult.Success ? statResult.Data : null;
                }, metadataAlreadyLoaded: false); // READDIR doesn't provide metadata
            }

            return TnfsResult<TnfsDirectoryEntry?>.CreateSuccess(entry);
        }
        catch (Exception ex)
        {
            return TnfsResult<TnfsDirectoryEntry?>.CreateError(TnfsReturnCode.EIO, $"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Open a folder for reading with OPENDIRX (0x17); its entries are then read with <see cref="ReadDirX"/>.
    /// </summary>
    /// <param name="path">
    /// The folder, an absolute path with "/" between the parts.
    /// </param>
    /// <param name="directoryOptions">
    /// TNFS_DIROPT bits (TnfsConstants.TNFS_DIROPT_*). 0 is the server's default: hidden and special entries
    /// left out, folders first.
    /// </param>
    /// <param name="sortOptions">
    /// TNFS_DIRSORT bits (TnfsConstants.TNFS_DIRSORT_*). 0 is the server's default: by name, A to Z, case ignored.
    /// </param>
    /// <param name="maxResults">
    /// The most entries the server should load, or 0 for no limit.
    /// </param>
    /// <param name="pattern">
    /// A wildcard pattern for the names, or null for none.
    /// </param>
    /// <returns>
    /// The handle and the number of entries the server found.
    /// </returns>
    /// <remarks>
    /// Request layout from the TNFS protocol text (OPENDIRX) and tnfsd src/directory.c tnfs_opendirx: options (1),
    /// sort (1), max results (2, little-endian), the pattern with its 0, the path with its 0. An empty pattern
    /// (a lone 0) is no pattern. The reply is the handle (1) and the entry count (2, little-endian).
    /// </remarks>
    public TnfsResult<TnfsOpenDirXResult> OpenDirX(string path, byte directoryOptions, byte sortOptions, ushort maxResults, string? pattern)
    {
        if (!_isMounted)
        {
            return TnfsResult<TnfsOpenDirXResult>.CreateError(TnfsReturnCode.EINVAL, "Not mounted");
        }

        if (!EnsureConnected())
        {
            return TnfsResult<TnfsOpenDirXResult>.CreateError(TnfsReturnCode.EIO, "Connection failed");
        }

        try
        {
            byte[] patternBytes = Encoding.ASCII.GetBytes((pattern ?? string.Empty) + '\0');
            byte[] pathBytes = Encoding.ASCII.GetBytes(path + '\0');
            byte[] payload = new byte[4 + patternBytes.Length + pathBytes.Length];
            payload[0] = directoryOptions;
            payload[1] = sortOptions;
            payload[2] = (byte)(maxResults & 0xFF);
            payload[3] = (byte)(maxResults >> 8);
            patternBytes.CopyTo(payload, 4);
            pathBytes.CopyTo(payload, 4 + patternBytes.Length);

            byte[]? response = SendWithRetry(BuildPacket(TnfsCommand.OpenDirX, payload));

            // An error answer is the 5-byte header with its status and nothing else.
            if (response == null || response.Length < 5)
            {
                return TnfsResult<TnfsOpenDirXResult>.CreateError(TnfsReturnCode.EIO, "Invalid response");
            }

            TnfsReturnCode returnCode = (TnfsReturnCode)response[4];
            if (returnCode != TnfsReturnCode.SUCCESS)
            {
                return TnfsResult<TnfsOpenDirXResult>.CreateError(returnCode, $"OpenDirX failed: {returnCode}");
            }

            if (response.Length < 8)
            {
                return TnfsResult<TnfsOpenDirXResult>.CreateError(TnfsReturnCode.EIO, "Invalid response length");
            }

            TnfsOpenDirXResult result = new TnfsOpenDirXResult
            {
                DirHandle = response[5],
                EntryCount = (ushort)(response[6] | (response[7] << 8)),
            };
            _dirHandlePaths[result.DirHandle] = path.TrimEnd('/');
            return TnfsResult<TnfsOpenDirXResult>.CreateSuccess(result);
        }
        catch (Exception ex)
        {
            return TnfsResult<TnfsOpenDirXResult>.CreateError(TnfsReturnCode.EIO, $"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Read the next entries of a folder opened with <see cref="OpenDirX"/>, with READDIRX (0x18).
    /// </summary>
    /// <param name="handle">
    /// The handle OpenDirX gave.
    /// </param>
    /// <param name="count">
    /// The most entries wanted, or 0 for as many as fit in one reply.
    /// </param>
    /// <returns>
    /// The entries, with size and times. At the end of the folder <see cref="TnfsReadDirXResult.IsEndOfDirectory"/>
    /// is set; an EOF status from the server (asked again after the end) gives no entries and the same flag.
    /// </returns>
    /// <remarks>
    /// Reply layout from the TNFS protocol text (READDIRX) and tnfsd src/directory.c tnfs_readdirx: count (1),
    /// status (1, TNFS_DIRSTATUS_EOF set with the last entries), position of the first entry (2), then each entry:
    /// flags (1), size (4), modified time (4), created time (4), all little-endian, then the name and its 0. The
    /// field order is tnfsd's packed struct _dir_entry (src/tnfs.h).
    /// </remarks>
    public TnfsResult<TnfsReadDirXResult> ReadDirX(byte handle, byte count)
    {
        if (!_isMounted)
        {
            return TnfsResult<TnfsReadDirXResult>.CreateError(TnfsReturnCode.EINVAL, "Not mounted");
        }

        if (!EnsureConnected())
        {
            return TnfsResult<TnfsReadDirXResult>.CreateError(TnfsReturnCode.EIO, "Connection failed");
        }

        try
        {
            byte[]? response = SendWithRetry(BuildPacket(TnfsCommand.ReadDirX, new byte[2] { handle, count }));
            if (response == null || response.Length < 5)
            {
                return TnfsResult<TnfsReadDirXResult>.CreateError(TnfsReturnCode.EIO, "Invalid response");
            }

            TnfsReturnCode returnCode = (TnfsReturnCode)response[4];
            if (returnCode == TnfsReturnCode.EOF)
            {
                return TnfsResult<TnfsReadDirXResult>.CreateSuccess(new TnfsReadDirXResult { IsEndOfDirectory = true });
            }

            if (returnCode != TnfsReturnCode.SUCCESS)
            {
                return TnfsResult<TnfsReadDirXResult>.CreateError(returnCode, $"ReadDirX failed: {returnCode}");
            }

            if (response.Length < 9)
            {
                return TnfsResult<TnfsReadDirXResult>.CreateError(TnfsReturnCode.EIO, "Invalid response length");
            }

            int entryCount = response[5];
            TnfsDirEntryExtended[] entries = new TnfsDirEntryExtended[entryCount];
            int offset = 9;
            for (int i = 0; i < entryCount; i++)
            {
                // flags (1) + size (4) + mtime (4) + ctime (4), then at least the name's 0.
                if (offset + 14 > response.Length)
                {
                    return TnfsResult<TnfsReadDirXResult>.CreateError(TnfsReturnCode.EIO,
                        $"ReadDirX reply ends inside entry {i} of {entryCount}");
                }

                TnfsDirEntryExtended entry = new TnfsDirEntryExtended
                {
                    Flags = (TnfsDirEntryFlags)response[offset],
                    Size = TnfsEndian.ReadUInt32(response, offset + 1),
                    ModifiedTime = TnfsEndian.ReadUInt32(response, offset + 5),
                    CreatedTime = TnfsEndian.ReadUInt32(response, offset + 9),
                };
                offset += 13;

                int nameEnd = Array.IndexOf(response, (byte)0, offset);
                if (nameEnd < 0)
                {
                    return TnfsResult<TnfsReadDirXResult>.CreateError(TnfsReturnCode.EIO,
                        $"ReadDirX reply: the name of entry {i} has no ending 0");
                }

                entry.Name = Encoding.ASCII.GetString(response, offset, nameEnd - offset);
                offset = nameEnd + 1;
                entries[i] = entry;
            }

            TnfsReadDirXResult result = new TnfsReadDirXResult
            {
                Entries = entries,
                IsEndOfDirectory = (response[6] & TnfsConstants.TNFS_DIRSTATUS_EOF) != 0,
            };
            return TnfsResult<TnfsReadDirXResult>.CreateSuccess(result);
        }
        catch (Exception ex)
        {
            return TnfsResult<TnfsReadDirXResult>.CreateError(TnfsReturnCode.EIO, $"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Close directory.
    /// </summary>
    /// <param name="handle">
    /// Directory handle (single byte)
    /// </param>
    public TnfsResult<bool> CloseDir(byte handle)
    {
        if (!_isMounted)
        {
            return TnfsResult<bool>.CreateSuccess(true);
        }

        if (!EnsureConnected())
        {
            return TnfsResult<bool>.CreateError(TnfsReturnCode.EIO, "Connection failed");
        }

        try
        {
            byte[] handleBytes = new byte[1] { handle };
            byte[] packet = BuildPacket(TnfsCommand.CloseDir, handleBytes);
            SendWithRetry(packet);

            // Clean up directory path mapping
            _dirHandlePaths.Remove(handle);

            return TnfsResult<bool>.CreateSuccess(true);
        }
        catch (Exception ex)
        {
            return TnfsResult<bool>.CreateError(TnfsReturnCode.EIO, $"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Open file for reading/writing.
    /// </summary>
    /// <param name="path">
    /// File path
    /// </param>
    /// <param name="flags">
    /// Open flags (read, write, etc)
    /// </param>
    /// <param name="mode">
    /// Unix file permissions (default 0x01A4 = 0644 octal)
    /// </param>
    /// <returns>
    /// Result with file handle
    /// </returns>
    public TnfsResult<ushort> Open(string path, TnfsOpenFlags flags = TnfsOpenFlags.O_RDONLY, ushort mode = 0x01A4)
    {
        if (!_isMounted)
        {
            return TnfsResult<ushort>.CreateError(TnfsReturnCode.EINVAL, "Not mounted");
        }

        if (!EnsureConnected())
        {
            return TnfsResult<ushort>.CreateError(TnfsReturnCode.EIO, "Connection failed");
        }

        try
        {
            using (System.IO.MemoryStream ms = new System.IO.MemoryStream())
            {
                // Flags (little-endian ushort)
                byte[] flagsBytes = new byte[2];
                TnfsEndian.WriteUInt16(flagsBytes, 0, (ushort)flags);
                ms.Write(flagsBytes, 0, 2);

                // Mode (little-endian ushort)
                byte[] modeBytes = new byte[2];
                TnfsEndian.WriteUInt16(modeBytes, 0, mode);
                ms.Write(modeBytes, 0, 2);

                // Filename (null-terminated)
                byte[] pathBytes = Encoding.ASCII.GetBytes(path);
                ms.Write(pathBytes, 0, pathBytes.Length);
                ms.WriteByte(0);

                byte[] payload = ms.ToArray();
                byte[] packet = BuildPacket(TnfsCommand.Open, payload);
                byte[]? response = SendWithRetry(packet);

                // An error answer is the 5-byte header with its status and nothing else, so the status
                // is read before the length the success answer needs.
                if (response == null || response.Length < 5)
                {
                    return TnfsResult<ushort>.CreateError(TnfsReturnCode.EIO, "Invalid response");
                }

                TnfsReturnCode returnCode = (TnfsReturnCode)response[4];
                if (returnCode != TnfsReturnCode.SUCCESS)
                {
                    return TnfsResult<ushort>.CreateError(returnCode, $"Open failed: {returnCode}");
                }

                if (response.Length < 6)
                {
                    return TnfsResult<ushort>.CreateError(TnfsReturnCode.EIO, "Invalid response length");
                }

                // File handle is 1 byte (0-255), same as directory handles
                ushort fileHandle = response[5];
                return TnfsResult<ushort>.CreateSuccess(fileHandle);
            }
        }
        catch (Exception ex)
        {
            return TnfsResult<ushort>.CreateError(TnfsReturnCode.EIO, $"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Read from file.
    /// </summary>
    /// <param name="handle">
    /// File handle
    /// </param>
    /// <param name="length">
    /// Number of bytes to read
    /// </param>
    /// <returns>
    /// Result with read data
    /// </returns>
    public TnfsResult<byte[]> Read(ushort handle, ushort length)
    {
        if (!_isMounted)
        {
            return TnfsResult<byte[]>.CreateError(TnfsReturnCode.EINVAL, "Not mounted");
        }

        try
        {
            // TNFS READ: handle(1) + length(2) = 3 bytes
            byte[] payload = new byte[3];
            payload[0] = (byte)handle;  // File handle is 1 byte
            TnfsEndian.WriteUInt16(payload, 1, length);

            byte[] packet = BuildPacket(TnfsCommand.Read, payload);
            byte[]? response = SendWithRetry(packet);

            // Check minimum response size (header only = 5 bytes)
            if (response == null || response.Length < 5)
            {
                return TnfsResult<byte[]>.CreateError(TnfsReturnCode.EIO, "Invalid response");
            }

            // Check status code first (error responses may only be 5 bytes)
            TnfsReturnCode returnCode = (TnfsReturnCode)response[4];
            if (returnCode == TnfsReturnCode.EOF)
            {
                return TnfsResult<byte[]>.CreateSuccess(Array.Empty<byte>());
            }

            if (returnCode != TnfsReturnCode.SUCCESS)
            {
                return TnfsResult<byte[]>.CreateError(returnCode, $"Read failed: {returnCode}");
            }

            // For SUCCESS responses, check we have the bytesRead field
            if (response.Length < 7)
            {
                return TnfsResult<byte[]>.CreateError(TnfsReturnCode.EIO, "Invalid response payload");
            }

            ushort bytesRead = TnfsEndian.ReadUInt16(response, 5);
            byte[] data = new byte[bytesRead];
            Array.Copy(response, 7, data, 0, bytesRead);

            return TnfsResult<byte[]>.CreateSuccess(data);
        }
        catch (Exception ex)
        {
            return TnfsResult<byte[]>.CreateError(TnfsReturnCode.EIO, $"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Close file.
    /// </summary>
    /// <param name="handle">
    /// File handle
    /// </param>
    public TnfsResult<bool> Close(ushort handle)
    {
        if (!_isMounted)
        {
            return TnfsResult<bool>.CreateSuccess(true);
        }

        try
        {
            // TNFS CLOSE: handle(1) = 1 byte
            byte[] handleBytes = new byte[1] { (byte)handle };
            byte[] packet = BuildPacket(TnfsCommand.Close, handleBytes);
            SendWithRetry(packet);

            return TnfsResult<bool>.CreateSuccess(true);
        }
        catch (Exception ex)
        {
            return TnfsResult<bool>.CreateError(TnfsReturnCode.EIO, $"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Get file status information.
    /// </summary>
    /// <param name="path">
    /// File path
    /// </param>
    /// <returns>
    /// Result with file status
    /// </returns>
    public TnfsResult<TnfsFileStat> Stat(string path)
    {
        if (!_isMounted)
        {
            return TnfsResult<TnfsFileStat>.CreateError(TnfsReturnCode.EINVAL, "Not mounted");
        }

        try
        {
            byte[] pathBytes = Encoding.ASCII.GetBytes(path + '\0');
            byte[] packet = BuildPacket(TnfsCommand.Stat, pathBytes);
            byte[]? response = SendWithRetry(packet);

            // An error answer is the 5-byte header with its status and nothing else, so the status
            // is read before the length the success answer needs.
            if (response == null || response.Length < 5)
            {
                return TnfsResult<TnfsFileStat>.CreateError(TnfsReturnCode.EIO, "Invalid response");
            }

            TnfsReturnCode returnCode = (TnfsReturnCode)response[4];
            if (returnCode != TnfsReturnCode.SUCCESS)
            {
                return TnfsResult<TnfsFileStat>.CreateError(returnCode, $"Stat failed: {returnCode}");
            }

            if (response.Length < 20)
            {
                return TnfsResult<TnfsFileStat>.CreateError(TnfsReturnCode.EIO, "Invalid response length");
            }

            TnfsFileStat stat = ParseFileStat(response, 5);
            return TnfsResult<TnfsFileStat>.CreateSuccess(stat);
        }
        catch (Exception ex)
        {
            return TnfsResult<TnfsFileStat>.CreateError(TnfsReturnCode.EIO, $"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Write data to an open file.
    /// </summary>
    /// <param name="handle">
    /// File handle from Open()
    /// </param>
    /// <param name="data">
    /// Data to write
    /// </param>
    /// <returns>
    /// Result with number of bytes written
    /// </returns>
    public TnfsResult<ushort> Write(ushort handle, byte[] data)
    {
        if (!_isMounted)
        {
            return TnfsResult<ushort>.CreateError(TnfsReturnCode.EINVAL, "Not mounted");
        }

        if (data == null || data.Length == 0)
        {
            return TnfsResult<ushort>.CreateError(TnfsReturnCode.EINVAL, "No data to write");
        }

        try
        {
            // BUGFIX: C server expects: fd(1) + size(2) + data(N)
            byte[] payload = new byte[1 + 2 + data.Length];
            payload[0] = (byte)handle;  // File handle is single byte
            TnfsEndian.WriteUInt16(payload, 1, (ushort)data.Length);  // Size field
            Array.Copy(data, 0, payload, 3, data.Length);  // Data starts at offset 3

            byte[] packet = BuildPacket(TnfsCommand.Write, payload);
            byte[]? response = SendWithRetry(packet);

            // An error answer is the 5-byte header with its status and nothing else, so the status
            // is read before the length the success answer needs.
            if (response == null || response.Length < 5)
            {
                return TnfsResult<ushort>.CreateError(TnfsReturnCode.EIO, "Invalid response");
            }

            TnfsReturnCode returnCode = (TnfsReturnCode)response[4];
            if (returnCode != TnfsReturnCode.SUCCESS)
            {
                return TnfsResult<ushort>.CreateError(returnCode, $"Write failed: {returnCode}");
            }

            if (response.Length < 7)
            {
                return TnfsResult<ushort>.CreateError(TnfsReturnCode.EIO, "Invalid response length");
            }

            ushort bytesWritten = TnfsEndian.ReadUInt16(response, 5);
            return TnfsResult<ushort>.CreateSuccess(bytesWritten);
        }
        catch (Exception ex)
        {
            return TnfsResult<ushort>.CreateError(TnfsReturnCode.EIO, $"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Seek to a position in an open file.
    /// </summary>
    /// <param name="handle">
    /// File handle from Open()
    /// </param>
    /// <param name="offset">
    /// Offset in bytes
    /// </param>
    /// <param name="whence">
    /// Seek mode (0=SEEK_SET, 1=SEEK_CUR, 2=SEEK_END)
    /// </param>
    /// <returns>
    /// Result with success status
    /// </returns>
    public TnfsResult<bool> Lseek(ushort handle, int offset, byte whence)
    {
        if (!_isMounted)
        {
            return TnfsResult<bool>.CreateError(TnfsReturnCode.EINVAL, "Not mounted");
        }

        try
        {
            // BUGFIX: Handle is 1 byte, not 2 bytes
            byte[] payload = new byte[6];  // 1 (handle) + 1 (whence) + 4 (offset)
            payload[0] = (byte)handle;  // File handle is single byte
            payload[1] = whence;
            TnfsEndian.WriteInt32(payload, 2, offset);

            byte[] packet = BuildPacket(TnfsCommand.Seek, payload);
            byte[]? response = SendWithRetry(packet);

            if (response == null || response.Length < 5)
            {
                return TnfsResult<bool>.CreateError(TnfsReturnCode.EIO, "Invalid response");
            }

            TnfsReturnCode returnCode = (TnfsReturnCode)response[4];
            if (returnCode != TnfsReturnCode.SUCCESS)
            {
                return TnfsResult<bool>.CreateError(returnCode, $"Lseek failed: {returnCode}");
            }

            return TnfsResult<bool>.CreateSuccess(true);
        }
        catch (Exception ex)
        {
            return TnfsResult<bool>.CreateError(TnfsReturnCode.EIO, $"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Create a new directory.
    /// </summary>
    /// <param name="path">
    /// Directory path
    /// </param>
    /// <param name="mode">
    /// Permission mode (default 0755)
    /// </param>
    /// <returns>
    /// Result with success status
    /// </returns>
    public TnfsResult<bool> MkDir(string path, ushort mode = 0x01ED)
    {
        if (!_isMounted)
        {
            return TnfsResult<bool>.CreateError(TnfsReturnCode.EINVAL, "Not mounted");
        }

        try
        {
            // BUGFIX: C server expects ONLY path, no mode parameter (uses hardcoded 0755)
            byte[] pathBytes = Encoding.ASCII.GetBytes(path + '\0');

            byte[] packet = BuildPacket(TnfsCommand.MkDir, pathBytes);
            byte[]? response = SendWithRetry(packet);

            if (response == null || response.Length < 5)
            {
                return TnfsResult<bool>.CreateError(TnfsReturnCode.EIO, "Invalid response");
            }

            TnfsReturnCode returnCode = (TnfsReturnCode)response[4];
            if (returnCode != TnfsReturnCode.SUCCESS)
            {
                return TnfsResult<bool>.CreateError(returnCode, $"MkDir failed: {returnCode}");
            }

            return TnfsResult<bool>.CreateSuccess(true);
        }
        catch (Exception ex)
        {
            return TnfsResult<bool>.CreateError(TnfsReturnCode.EIO, $"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Remove a directory.
    /// </summary>
    /// <param name="path">
    /// Directory path
    /// </param>
    /// <returns>
    /// Result with success status
    /// </returns>
    public TnfsResult<bool> RmDir(string path)
    {
        if (!_isMounted)
        {
            return TnfsResult<bool>.CreateError(TnfsReturnCode.EINVAL, "Not mounted");
        }

        try
        {
            byte[] pathBytes = Encoding.ASCII.GetBytes(path + '\0');
            byte[] packet = BuildPacket(TnfsCommand.RmDir, pathBytes);
            byte[]? response = SendWithRetry(packet);

            if (response == null || response.Length < 5)
            {
                return TnfsResult<bool>.CreateError(TnfsReturnCode.EIO, "Invalid response");
            }

            TnfsReturnCode returnCode = (TnfsReturnCode)response[4];
            if (returnCode != TnfsReturnCode.SUCCESS)
            {
                return TnfsResult<bool>.CreateError(returnCode, $"RmDir failed: {returnCode}");
            }

            return TnfsResult<bool>.CreateSuccess(true);
        }
        catch (Exception ex)
        {
            return TnfsResult<bool>.CreateError(TnfsReturnCode.EIO, $"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Delete a file.
    /// </summary>
    /// <param name="path">
    /// File path
    /// </param>
    /// <returns>
    /// Result with success status
    /// </returns>
    public TnfsResult<bool> Unlink(string path)
    {
        if (!_isMounted)
        {
            return TnfsResult<bool>.CreateError(TnfsReturnCode.EINVAL, "Not mounted");
        }

        try
        {
            byte[] pathBytes = Encoding.ASCII.GetBytes(path + '\0');
            byte[] packet = BuildPacket(TnfsCommand.Unlink, pathBytes);
            byte[]? response = SendWithRetry(packet);

            if (response == null || response.Length < 5)
            {
                return TnfsResult<bool>.CreateError(TnfsReturnCode.EIO, "Invalid response");
            }

            TnfsReturnCode returnCode = (TnfsReturnCode)response[4];
            if (returnCode != TnfsReturnCode.SUCCESS)
            {
                return TnfsResult<bool>.CreateError(returnCode, $"Unlink failed: {returnCode}");
            }

            return TnfsResult<bool>.CreateSuccess(true);
        }
        catch (Exception ex)
        {
            return TnfsResult<bool>.CreateError(TnfsReturnCode.EIO, $"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Change file permissions.
    /// </summary>
    /// <param name="path">
    /// File path
    /// </param>
    /// <param name="mode">
    /// Permission mode
    /// </param>
    /// <returns>
    /// Result with success status
    /// </returns>
    public TnfsResult<bool> Chmod(string path, ushort mode)
    {
        // BUGFIX: CHMOD is NOT implemented in C TNFS server (tnfsd/src/tnfs_file.c:340-342)
        // The function exists but has an empty body and never sends a response.
        // Return ENOSYS (function not implemented) immediately instead of hanging.
        return TnfsResult<bool>.CreateError(TnfsReturnCode.ENOSYS, "CHMOD not implemented in TNFS server");
    }

    /// <summary>
    /// Rename a file or directory.
    /// </summary>
    /// <param name="sourcePath">
    /// Source path
    /// </param>
    /// <param name="destPath">
    /// Destination path
    /// </param>
    /// <returns>
    /// Result with success status
    /// </returns>
    public TnfsResult<bool> Rename(string sourcePath, string destPath)
    {
        if (!_isMounted)
        {
            return TnfsResult<bool>.CreateError(TnfsReturnCode.EINVAL, "Not mounted");
        }

        try
        {
            byte[] sourceBytes = Encoding.ASCII.GetBytes(sourcePath + '\0');
            byte[] destBytes = Encoding.ASCII.GetBytes(destPath + '\0');
            byte[] payload = new byte[sourceBytes.Length + destBytes.Length];
            Array.Copy(sourceBytes, 0, payload, 0, sourceBytes.Length);
            Array.Copy(destBytes, 0, payload, sourceBytes.Length, destBytes.Length);

            byte[] packet = BuildPacket(TnfsCommand.Rename, payload);
            byte[]? response = SendWithRetry(packet);

            if (response == null || response.Length < 5)
            {
                return TnfsResult<bool>.CreateError(TnfsReturnCode.EIO, "Invalid response");
            }

            TnfsReturnCode returnCode = (TnfsReturnCode)response[4];
            if (returnCode != TnfsReturnCode.SUCCESS)
            {
                return TnfsResult<bool>.CreateError(returnCode, $"Rename failed: {returnCode}");
            }

            return TnfsResult<bool>.CreateSuccess(true);
        }
        catch (Exception ex)
        {
            return TnfsResult<bool>.CreateError(TnfsReturnCode.EIO, $"Error: {ex.Message}");
        }
    }

    // Helper methods

    private byte[] BuildMountPacket(string path, string? username = null, string? password = null)
    {
        byte[] pathBytes = Encoding.ASCII.GetBytes(path + '\0');
        byte[] userBytes = string.IsNullOrEmpty(username) ? new byte[] { 0 } : Encoding.ASCII.GetBytes(username + '\0');
        byte[] passBytes = string.IsNullOrEmpty(password) ? new byte[] { 0 } : Encoding.ASCII.GetBytes(password + '\0');

        byte[] packet = new byte[6 + pathBytes.Length + userBytes.Length + passBytes.Length];

        // Header: Session ID (0 for mount) - little-endian
        packet[0] = 0;
        packet[1] = 0;

        // Header: Sequence number
        packet[2] = 0;

        // Header: Command
        packet[3] = (byte)TnfsCommand.Mount;

        // Payload: Protocol version (little-endian: LSB, MSB)
        packet[4] = TnfsConstants.PROTOVERSION_LSB; // 0x02
        packet[5] = TnfsConstants.PROTOVERSION_MSB; // 0x01

        // Payload: Mount path (null-terminated)
        int offset = 6;
        Array.Copy(pathBytes, 0, packet, offset, pathBytes.Length);
        offset += pathBytes.Length;

        // Payload: Username (null-terminated or just null)
        Array.Copy(userBytes, 0, packet, offset, userBytes.Length);
        offset += userBytes.Length;

        // Payload: Password (null-terminated or just null)
        Array.Copy(passBytes, 0, packet, offset, passBytes.Length);

        return packet;
    }

    private byte[] BuildPacket(TnfsCommand command, byte[]? payload = null)
    {
        int payloadLen = payload?.Length ?? 0;
        byte[] packet = new byte[4 + payloadLen];

        // Header: Session ID (little-endian)
        TnfsEndian.WriteUInt16(packet, 0, _sessionId);

        // Header: Sequence number (pre-increment to start at 1 after mount)
        packet[2] = ++_sequenceNumber;

        // Header: Command
        packet[3] = (byte)command;

        // Payload
        if (payload != null && payloadLen > 0)
        {
            Array.Copy(payload, 0, packet, 4, payloadLen);
        }

        return packet;
    }

    private byte[]? SendWithRetry(byte[] packet)
    {
        if (_useTcp)
        {
            return SendTcp(packet);
        }
        else
        {
            return SendUdp(packet);
        }
    }

    private byte[]? SendTcp(byte[] packet)
    {
        if (_tcpStream == null)
        {
            return null;
        }

        try
        {
            // TCP carries the bare TNFS message, the same bytes as a UDP datagram, with no length in
            // front (TNFS protocol text; tnfsd datagram.c; FujiNet tnfslib.cpp _tnfs_tcp_send).
            // Bytes left over from an earlier exchange that failed are dropped first, so a late reply
            // to an old request is not taken as the answer to this one.
            _tcpReader.Clear();
            _logger.LogDebug("TCP sending {Bytes} bytes: {Packet}", packet.Length, BitConverter.ToString(packet));
            _tcpStream.Write(packet, 0, packet.Length);
            _tcpStream.Flush();

            // The reply's end is worked out from its own bytes; it may arrive in several reads.
            TnfsTcpRead read = _tcpReader.Read(_tcpStream);
            if (read.EndOfStream)
            {
                _logger.LogError("TCP error: the server closed the connection before a whole reply arrived");
                return null;
            }

            if (read.Result != TnfsFrameResult.Complete)
            {
                _logger.LogError("TCP error: the reply cannot be read ({Result}): {Bytes}", read.Result, BitConverter.ToString(read.Message.ToArray()));
                _tcpReader.Clear();
                return null;
            }

            byte[] buffer = read.Message.ToArray();
            _logger.LogDebug("TCP received {ResponseLength} bytes: {Response}", buffer.Length, BitConverter.ToString(buffer));
            return buffer;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "TCP error");
            return null;
        }
    }

    private byte[]? SendUdp(byte[] packet)
    {
        if (_udpClient == null)
        {
            return null;
        }

        for (int retry = 0; retry < TnfsConstants.MaxRetries; retry++)
        {
            try
            {
                _udpClient.Send(packet, packet.Length);

                IPEndPoint? remoteEp = null;
                byte[] response = _udpClient.Receive(ref remoteEp);

                return response;
            }
            catch (SocketException)
            {
                if (retry == TnfsConstants.MaxRetries - 1)
                {
                    throw;
                }
            }
        }

        return null;
    }

    private TnfsDirectoryEntry? ParseDirectoryEntry(byte[] data, int offset)
    {
        // Standard READDIR response format:
        // Bytes 0-4: Header (Session ID, Seq, Cmd, ReturnCode)
        // Byte 5+:   Null-terminated filename (NO attributes, NO size, NO timestamps)

        if (offset >= data.Length)
        {
            return null;
        }

        TnfsDirectoryEntry entry = new TnfsDirectoryEntry();

        // Standard READDIR has NO attributes byte - filename starts immediately
        entry.Attributes = TnfsFileAttributes.None;

        // Read null-terminated filename
        List<byte> nameBytes = new List<byte>();
        while (offset < data.Length && data[offset] != 0)
        {
            nameBytes.Add(data[offset]);
            offset++;
        }
        entry.Name = Encoding.ASCII.GetString(nameBytes.ToArray());

        // Standard READDIR does NOT include size or timestamps
        // Use STAT command to get file metadata if needed
        entry.Size = 0;
        entry.ModifiedTime = 0;

        return entry;
    }

    // Not called at present: ReadDir reads with READDIR (see there). Note before using it again: a
    // READDIRX reply has count (1), status (1) and dirpos (2) after the status byte, before the first
    // entry (TNFS protocol text, READDIRX), so the first entry starts at offset 9, not 5.
    private TnfsDirectoryEntry? ParseDirectoryEntryExtended(byte[] data, int offset)
    {
        // READDIRX entry format:
        // 1 byte:  flags (TNFS_DIRENTRY)
        // 4 bytes: size (little-endian uint32)
        // 4 bytes: mtime (little-endian uint32)
        // 4 bytes: ctime (little-endian uint32)
        // N bytes: null-terminated filename

        if (offset + 13 >= data.Length)  // Minimum: 1 + 4 + 4 + 4 + 1 (null)
        {
            return null;
        }

        TnfsDirectoryEntry entry = new TnfsDirectoryEntry();

        // Flags byte
        byte flags = data[offset];
        offset++;

        // Convert TNFS_DIRENTRY flags to TnfsFileAttributes
        // TNFS_DIRENTRY_DIR (0x01) = Directory
        // TNFS_DIRENTRY_HIDDEN (0x02) = Hidden
        TnfsFileAttributes attributes = TnfsFileAttributes.None;
        if ((flags & 0x01) != 0)
        {
            attributes |= TnfsFileAttributes.Directory;
        }
        if ((flags & 0x02) != 0)
        {
            attributes |= TnfsFileAttributes.Hidden;
        }
        entry.Attributes = attributes;

        // Size (4 bytes little-endian)
        entry.Size = TnfsEndian.ReadUInt32(data, offset);
        offset += 4;

        // Modified time (4 bytes little-endian)
        entry.ModifiedTime = TnfsEndian.ReadUInt32(data, offset);
        offset += 4;

        // Creation/change time (4 bytes little-endian) - we ignore this for now
        offset += 4;

        // Read null-terminated filename
        List<byte> nameBytes = new List<byte>();
        while (offset < data.Length && data[offset] != 0)
        {
            nameBytes.Add(data[offset]);
            offset++;
        }
        entry.Name = Encoding.ASCII.GetString(nameBytes.ToArray());

        _logger.LogDebug("Parsed entry: name='{Name}', size={Size}, isDir={IsDirectory}",
            entry.Name, entry.Size, entry.IsDirectory);

        return entry;
    }

    private TnfsFileStat ParseFileStat(byte[] data, int offset)
    {
        TnfsFileStat stat = new TnfsFileStat();

        // TNFS 1.2 spec format: mode(2) + uid(2) + gid(2) + size(4) + atime(4) + mtime(4) + ctime(4) + uidstring + gidstring
        stat.Permissions = TnfsEndian.ReadUInt16(data, offset);
        offset += 2;

        // Extract file type from Unix mode bits (S_IFDIR = 0x4000, S_IFLNK = 0xA000)
        const ushort S_IFMT = 0xF000;   // File type mask
        const ushort S_IFDIR = 0x4000;  // Directory
        const ushort S_IFLNK = 0xA000;  // Symbolic link
        ushort fileType = (ushort)(stat.Permissions & S_IFMT);

        stat.Attributes = TnfsFileAttributes.None;
        if (fileType == S_IFDIR)
            stat.Attributes |= TnfsFileAttributes.Directory;
        if (fileType == S_IFLNK)
            stat.Attributes |= TnfsFileAttributes.SymbolicLink;

        // Skip uid(2) + gid(2) - not needed for 8-bit systems
        offset += 4;

        stat.Size = TnfsEndian.ReadUInt32(data, offset);
        offset += 4;

        stat.AccessTime = TnfsEndian.ReadUInt32(data, offset);
        offset += 4;

        stat.ModifiedTime = TnfsEndian.ReadUInt32(data, offset);
        offset += 4;

        stat.CreationTime = TnfsEndian.ReadUInt32(data, offset);
        offset += 4;

        // Note: uidstring and gidstring are optional and typically not present

        return stat;
    }

    /// <summary>
    /// Dispose resources.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (_isMounted)
        {
            Unmount();
        }
        else
        {
            CloseConnection();
        }

        _disposed = true;
    }
}
