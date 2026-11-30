//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Net;
using System.Net.Sockets;
using System.Text;
using RetroIO.Protocols.Econet.Common;
using RetroIO.Protocols.Econet.Protocol;
using RetroIO.Protocols.Econet.Protocol.Aun;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Protocols.Econet.Server.Transport;

namespace RetroIO.Protocols.Econet.Client;

/// <summary>
/// UDP AUN client for Level-3 Econet file server operations.
/// Supports <c>*I AM</c> login, directory examine, and file load (read).
/// </summary>
public sealed class AunFileServerClient : IDisposable
{
  private const int ReceiveTimeoutMs = 5000;
  private const int MaxDatagramSize = 4096;

  /// <summary>
  /// The most entries one Examine request asks for. 20 was measured to work on Acorn's Level 3
  /// file server 1.25, where 255 gave "F.S. Error 4E".
  /// </summary>
  public const byte ExamineEntriesPerRequest = 20;

  // Bit 5 of the access byte in an Examine entry: a directory (RISC OS PRM volume 2, chapter 48).
  // Not measured on a real server yet (BUGS.md).
  private const byte DirectoryAccessBit = 0x20;

  // How long a data block of a Save waits for its answer before it is sent again, and how many
  // times it is sent in all. A real Level 3 1.25 server did not answer the first block sent at
  // once after the Save's first reply, and took the same block sent again (measured under BeebEm,
  // 2026-11-30). These two numbers are our choice; no source gives them.
  private const int DataBlockAnswerWaitMs = 500;
  private const int DataBlockSendTries = 10;

  // The size, in 256-byte pages, asked for with Create directory (function 27). The Level 3
  // source (FileServer 1.33, CDIRFN) refuses 0 with DRERRP, error 41 "cdir too big", and its
  // own *CDIR uses 2.
  private const byte CreateDirectoryPages = 2;

  private readonly InMemoryAunTransport? _inMemoryTransport;
  private readonly Socket? _udpSocket;
  private readonly IPEndPoint? _serverEndPoint;
  private readonly IPAddress _clientAddress;
  private readonly int _clientPort;
  private readonly byte _clientNet;
  private readonly byte _clientStation;

  private uint _sequence;
  private byte _replyPort = EconetClientConstants.DefaultReplyPort;
  private byte _dataPort = EconetClientConstants.DefaultDataPort;
  private byte _urd;
  private byte _cwd;
  private byte _lib;
  private bool _loggedIn;
  private bool _disposed;
  private EconetMessage? _lastReply;

  /// <summary>
  /// Creates a client that talks to a file server over a UDP socket bound to the loopback address.
  /// </summary>
  /// <param name="host">
  /// Host name or address of the file server. Must resolve to an IPv4 address.
  /// </param>
  /// <param name="port">
  /// UDP port of the file server.
  /// </param>
  /// <param name="clientNet">
  /// Network number used as the client address.
  /// </param>
  /// <param name="clientStation">
  /// Station number used as the client address. The AUN header has no field for the sending net or
  /// station: the far end finds them from the IP address and UDP port the datagram came from (BeebEm
  /// looks the pair up in its AUNMap and drops a datagram from a pair it does not know), so over UDP
  /// it is <paramref name="clientPort"/> that must match.
  /// </param>
  /// <param name="clientPort">
  /// Local UDP port the client socket binds to; every datagram is sent from it.
  /// </param>
  /// <exception cref="System.ArgumentException">
  /// Thrown when <paramref name="host"/> is empty or cannot be resolved to an IPv4 address.
  /// </exception>
  public AunFileServerClient(
    string host,
    int port = EconetClientConstants.DefaultAunUdpPort,
    byte clientNet = 1,
    byte clientStation = 1,
    int clientPort = EconetClientConstants.DefaultClientPort)
  {
    if (string.IsNullOrWhiteSpace(host))
      throw new ArgumentException("Host cannot be null or empty.", nameof(host));

    _clientNet = clientNet;
    _clientStation = clientStation;
    _clientPort = clientPort;
    _clientAddress = IPAddress.Loopback;

    // Bound to every interface: a socket bound to loopback can only reach a server on this
    // computer, so a file server elsewhere on the network never answered.
    _udpSocket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    _udpSocket.Bind(new IPEndPoint(IPAddress.Any, _clientPort));
    _udpSocket.ReceiveTimeout = ReceiveTimeoutMs;

    IPAddress[] addresses = Dns.GetHostAddresses(host);
    IPAddress? serverAddress = null;
    for (int i = 0; i < addresses.Length; i++)
    {
      if (addresses[i].AddressFamily == AddressFamily.InterNetwork)
      {
        serverAddress = addresses[i];
        break;
      }
    }

    if (serverAddress == null)
      throw new ArgumentException($"Could not resolve host '{host}'.", nameof(host));

    _serverEndPoint = new IPEndPoint(serverAddress, port);
  }

  /// <summary>
  /// Creates a client bound to an in-memory transport for unit tests.
  /// </summary>
  public AunFileServerClient(
    InMemoryAunTransport transport,
    byte clientNet = 1,
    byte clientStation = 1,
    int clientPort = EconetClientConstants.DefaultClientPort)
  {
    _inMemoryTransport = transport ?? throw new ArgumentNullException(nameof(transport));
    _clientNet = clientNet;
    _clientStation = clientStation;
    _clientPort = clientPort;
    _clientAddress = IPAddress.Loopback;
  }

  /// <summary>
  /// Gets a value indicating whether a login has completed successfully.
  /// </summary>
  public bool IsLoggedIn => _loggedIn;

  /// <summary>
  /// Gets the user root directory handle received at login.
  /// </summary>
  public byte UrdHandle => _urd;

  /// <summary>
  /// Gets the current directory handle received at login.
  /// </summary>
  public byte CwdHandle => _cwd;

  /// <summary>
  /// Gets the library directory handle received at login.
  /// </summary>
  public byte LibHandle => _lib;

  /// <summary>
  /// Performs <c>*I AM username password</c> login on the file server.
  /// </summary>
  public void Login(string username, string? password = null)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);

    string paddedUser = AcornPath.PadUsername(username.Trim());
    string paddedPass = AcornPath.PadPassword(password ?? string.Empty);
    string command = "I AM " + paddedUser + " " + paddedPass + "\r";
    byte[] parameters = Encoding.ASCII.GetBytes(command);

    EconetMessage response = SendFileServerCommand(FileServerOpcodes.OsCli, parameters, loggedIn: false);
    ValidateFsResponse(response);

    if (response.Payload[0] != FileServerOpcodes.LoginSuccessReturnCode)
    {
      byte errorCode = response.Payload.Length > 1 ? response.Payload[1] : FileServerErrors.BadCommand;
      throw new IOException($"Econet login failed (0x{errorCode:X2}).");
    }

    if (response.Payload.Length < 6)
      throw new IOException("Econet login response was too short.");

    _urd = response.Payload[2];
    _cwd = response.Payload[3];
    _lib = response.Payload[4];
    _loggedIn = true;
  }

  /// <summary>
  /// Logs out the current session (<c>*BYE</c>).
  /// </summary>
  public void Logout()
  {
    if (!_loggedIn || _disposed)
      return;

    byte[] parameters = Encoding.ASCII.GetBytes("BYE\r");
    try
    {
      EconetMessage response = SendFileServerCommand(FileServerOpcodes.OsCli, parameters, loggedIn: true);
      ValidateFsResponse(response);
    }
    catch (IOException)
    {
      // Best-effort logout.
    }

    _loggedIn = false;
    _urd = 0;
    _cwd = 0;
    _lib = 0;
  }

  /// <summary>
  /// Lists directory contents via examine (opcode <c>0x03</c>).
  /// </summary>
  /// <remarks>
  /// The entries are asked for in pages of <see cref="ExamineEntriesPerRequest"/>, from entry 0 on,
  /// until a page comes back short. Acorn's Level 3 file server 1.25 answered a request for 255
  /// entries with "F.S. Error 4E" and one for 20 with the entries (measured under BeebEm,
  /// 2026-11-30). The Level 3 source (FileServer 1.33, CHKENS) refuses more than LGBFSZ / 27 = 56
  /// entries for argument 0 with DRERRN, "client asks for too many entries", which is 4E.
  /// </remarks>
  public AunDirectoryEntry[] ListDirectory(string path)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);
    EnsureLoggedIn();

    string acornPath = ToAcornPath(path);
    byte[] pathBytes = Encoding.ASCII.GetBytes(acornPath + "\r");
    byte[] parameters = new byte[3 + pathBytes.Length];
    parameters[0] = 0;
    parameters[2] = ExamineEntriesPerRequest;
    for (int i = 0; i < pathBytes.Length; i++)
      parameters[3 + i] = pathBytes[i];

    List<AunDirectoryEntry> all = new List<AunDirectoryEntry>();
    // The first entry number is one byte, so a directory is read up to entry 255.
    while (all.Count <= 255)
    {
      parameters[1] = (byte)all.Count;
      EconetMessage response = SendFileServerCommand(FileServerOpcodes.Examine, parameters, loggedIn: true);
      ValidateFsResponse(response);

      if (response.Payload[1] != 0)
        throw new IOException($"Econet examine failed (0x{response.Payload[1]:X2}).");

      AunDirectoryEntry[] page = ParseExamineReply(response.Payload);
      for (int i = 0; i < page.Length; i++)
        all.Add(page[i]);

      if (page.Length < ExamineEntriesPerRequest)
        break;
    }

    return all.ToArray();
  }

  /// <summary>
  /// Reads the entries of an Examine reply asked for with argument 0 (all information, machine
  /// readable).
  /// </summary>
  /// <remarks>
  /// Reply layout, from a real Level 3 1.25 reply (test fixture level3-1.25-examine.bin): command
  /// code, return code, number of entries, one byte not used here, then 27 bytes per entry, then
  /// 80h. An entry is a 10-byte name padded with spaces, the load address (4 bytes), the execute
  /// address (4 bytes), the access byte, 2 date bytes, 3 bytes the server uses for itself, and the
  /// length (3 bytes), all low byte first.
  /// </remarks>
  /// <param name="payload">
  /// The reply as it came from the server.
  /// </param>
  /// <returns>
  /// The entries; none when the reply holds none.
  /// </returns>
  public static AunDirectoryEntry[] ParseExamineReply(byte[] payload)
  {
    ArgumentNullException.ThrowIfNull(payload);
    if (payload.Length < 4)
      return Array.Empty<AunDirectoryEntry>();

    int entryCount = payload[2];
    int entryBytes = payload.Length - 4;
    if (payload[^1] == 0x80)
      entryBytes--;

    return ParseCatalogEntries(payload.AsSpan(4, entryBytes), entryCount);
  }

  /// <summary>
  /// Reads an entire file via load (opcode <c>0x02</c>) including bulk transfer.
  /// </summary>
  public byte[] ReadFile(string path)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);
    EnsureLoggedIn();

    string acornPath = ToAcornFilePath(path);
    byte[] nameBytes = Encoding.ASCII.GetBytes(acornPath + "\r");
    byte[] body = new byte[3 + nameBytes.Length];
    body[0] = _dataPort;
    body[1] = _cwd;
    body[2] = 0;
    nameBytes.CopyTo(body, 3);

    EconetMessage metadata = SendBulkFileServerCommand(FileServerOpcodes.Load, body);
    ValidateFsResponse(metadata);

    if (metadata.Payload.Length > 1 && metadata.Payload[1] != 0)
      throw new FileNotFoundException($"Econet file not found: {path}", path);

    int expectedLength = 0;
    if (metadata.Payload.Length >= 13)
    {
      expectedLength = metadata.Payload[10]
        | (metadata.Payload[11] << 8)
        | (metadata.Payload[12] << 16);
    }

    // The metadata reply was acknowledged as it was taken (TakeReply); that ACK starts the data.

    List<byte> fileData = new List<byte>(expectedLength > 0 ? expectedLength : 256);
    bool loadComplete = false;

    while (!loadComplete)
    {
      EconetMessage packet = ReceiveMessage();
      if (packet.PacketType == AunPacketType.Ack)
        continue;

      if (packet.EconetPort == _dataPort)
      {
        if (packet.Payload.Length > 0)
        {
          for (int i = 0; i < packet.Payload.Length; i++)
            fileData.Add(packet.Payload[i]);
        }

        SendAck(packet.Sequence);
        continue;
      }

      if (packet.EconetPort == _replyPort)
      {
        if (!TakeReply(packet))
          continue;

        if (packet.Payload.Length >= 2 && packet.Payload[0] == 0 && packet.Payload[1] == 0)
        {
          loadComplete = true;
          continue;
        }

        ValidateFsResponse(packet);
        if (packet.Payload.Length > 1 && packet.Payload[1] != 0)
          throw new IOException($"Econet load failed (0x{packet.Payload[1]:X2}).");
      }
    }

    return fileData.ToArray();
  }

  /// <summary>
  /// Saves a whole file (Save, function 1), sending its data in blocks.
  /// </summary>
  /// <remarks>
  /// RISC OS PRM volume 2, chapter 48, Save:
  ///  - Request: reply port, function, the port the server acknowledges data on, CSD, LIB, load
  ///    address (4 bytes), execute address (4 bytes), length (3 bytes), all low byte first, then
  ///    the name ending in CR.
  ///  - First reply: the Rx header, the port to send data to (byte 3), the largest block (bytes
  ///    4-5).
  ///  - Each data block goes to that port; the server acknowledges every block but the last on the
  ///    acknowledge port, and answers the last with the final reply on the reply port.
  ///  - A file of no bytes has no data phase. The page does not say what follows then. Acorn's
  ///    Level 3 1.25 sends the first reply and then the final reply (03 00 70 3C 6D measured under
  ///    BeebEm, 2026-11-30); its source (FileServer 1.33, SAVE) goes straight to the final reply
  ///    for a zero length. So the client reads both.
  ///  - A data block with no answer is sent again, with the same sequence number: Level 3 1.25
  ///    did not answer the first block sent at once after the first reply, and took it when sent
  ///    again.
  /// </remarks>
  /// <param name="path">
  /// The file, as a path from the user's root directory.
  /// </param>
  /// <param name="data">
  /// The whole content, at most 16 MB less one byte (the length is three bytes).
  /// </param>
  /// <param name="loadAddress">
  /// The load address stored with the file.
  /// </param>
  /// <param name="execAddress">
  /// The execute address stored with the file.
  /// </param>
  /// <exception cref="AunFileServerException">
  /// Thrown with the server's error number and text when it refuses.
  /// </exception>
  public void WriteFile(string path, ReadOnlySpan<byte> data, uint loadAddress = 0, uint execAddress = 0)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);
    EnsureLoggedIn();
    if (data.Length > 0xFFFFFF)
      throw new ArgumentException("An Econet file holds at most 16777215 bytes.", nameof(data));

    byte[] name = Encoding.ASCII.GetBytes(ToAcornFilePath(path) + "\r");
    byte[] body = new byte[14 + name.Length];
    body[0] = _dataPort;
    body[1] = _cwd;
    body[2] = _lib;
    WriteUInt32(body, 3, loadAddress);
    WriteUInt32(body, 7, execAddress);
    body[11] = (byte)data.Length;
    body[12] = (byte)(data.Length >> 8);
    body[13] = (byte)(data.Length >> 16);
    name.CopyTo(body, 14);

    EconetMessage first = SendBulkFileServerCommand(FileServerOpcodes.Save, body);
    CheckReply(first, "Save " + path);
    if (data.Length == 0)
    {
      // The final reply follows the first one with no data in between.
      CheckReply(ReceiveFsResponse(), "Save " + path);
      return;
    }

    if (first.Payload.Length < 5)
      throw new IOException("The Econet save reply was too short.");

    byte dataPort = first.Payload[2];
    int block = first.Payload[3] | (first.Payload[4] << 8);
    if (block <= 0)
      throw new IOException("The Econet server gave a block size of 0.");

    int sent = 0;
    while (sent < data.Length)
    {
      int size = Math.Min(block, data.Length - sent);
      // An acknowledgement on our port, or a refusal; after the last block, the final reply.
      EconetMessage answer = SendDataBlock(dataPort, data.Slice(sent, size), path);
      sent += size;
      CheckReply(answer, "Save " + path);
    }
  }

  // Sends one data block of a Save and waits for its answer, sending the same block again (same
  // sequence number) when none comes in DataBlockAnswerWaitMs.
  private EconetMessage SendDataBlock(byte dataPort, ReadOnlySpan<byte> block, string path)
  {
    _sequence++;
    uint sequence = _sequence;
    for (int attempt = 0; attempt < DataBlockSendTries; attempt++)
    {
      SendData(dataPort, block, sequence);
      if (TryReceiveFsResponse(DataBlockAnswerWaitMs, out EconetMessage? answer))
        return answer!;
    }

    throw new IOException("Save " + path + ": the server did not answer a data block sent " + DataBlockSendTries.ToString(System.Globalization.CultureInfo.InvariantCulture) + " times.");
  }

  /// <summary>
  /// Deletes a file or an empty directory (Delete object, function 20).
  /// </summary>
  /// <remarks>
  /// Request: the Tx header, then the object name ending in CR (RISC OS PRM volume 2, chapter 48,
  /// Delete object). The reply's return code (byte 2) is 0 when it worked.
  /// </remarks>
  /// <param name="path">
  /// The object, as a path from the user's root directory.
  /// </param>
  /// <exception cref="AunFileServerException">
  /// Thrown with the server's error number and text when it refuses.
  /// </exception>
  public void Delete(string path)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);
    EnsureLoggedIn();
    byte[] name = Encoding.ASCII.GetBytes(ToAcornFilePath(path) + "\r");
    CheckReply(SendFileServerCommand(FileServerOpcodes.Delete, name, loggedIn: true), "Delete " + path);
  }

  /// <summary>
  /// Makes a directory (Create directory, function 27).
  /// </summary>
  /// <remarks>
  /// Request: the Tx header, the size in 256-byte pages (byte 6), then the name ending in CR
  /// (RISC OS PRM volume 2, chapter 48). The size sent is 2, as the Level 3 server's own *CDIR
  /// uses; Level 3 1.25 answered 0 with "F.S. Error 41" (measured under BeebEm, 2026-11-30), and
  /// its source (CDIRFN) refuses 0 as error 41, "cdir too big".
  /// </remarks>
  /// <param name="path">
  /// The new directory, as a path from the user's root directory.
  /// </param>
  /// <exception cref="AunFileServerException">
  /// Thrown with the server's error number and text when it refuses.
  /// </exception>
  public void CreateDirectory(string path)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);
    EnsureLoggedIn();
    byte[] name = Encoding.ASCII.GetBytes(ToAcornFilePath(path) + "\r");
    byte[] parameters = new byte[1 + name.Length];
    parameters[0] = CreateDirectoryPages;
    name.CopyTo(parameters, 1);
    CheckReply(SendFileServerCommand(FileServerOpcodes.CreateDir, parameters, loggedIn: true), "Create directory " + path);
  }

  /// <summary>
  /// Renames or moves an object with the <c>*RENAME</c> command line (function 0).
  /// </summary>
  /// <param name="fromPath">
  /// The object, as a path from the user's root directory.
  /// </param>
  /// <param name="toPath">
  /// Its new path.
  /// </param>
  /// <exception cref="AunFileServerException">
  /// Thrown with the server's error number and text when it refuses (for example Bad rename, B0h).
  /// </exception>
  public void Rename(string fromPath, string toPath)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);
    EnsureLoggedIn();
    byte[] command = Encoding.ASCII.GetBytes("RENAME " + ToAcornFilePath(fromPath) + " " + ToAcornFilePath(toPath) + "\r");
    CheckReply(SendFileServerCommand(FileServerOpcodes.OsCli, command, loggedIn: true), "Rename " + fromPath);
  }

  /// <summary>
  /// Sets the access of a file or folder with the <c>*ACCESS</c> command line (function 0).
  /// </summary>
  /// <remarks>
  /// <para>
  /// The access byte uses the layout Examine gives back: b0 public read, b1 public write, b2 owner
  /// read, b3 owner write, b4 locked (measured on Acorn's Level 3 file server 1.25 under BeebEm,
  /// 2026-11-30; the same layout is in the Level 3 1.33 source, DRSACC). b5 (directory) and the
  /// bits above are not sent: the server keeps them itself. The command line is built by
  /// <see cref="FormatAccess"/>.
  /// </para>
  /// <para>
  /// What Level 3 does with it (1.33 source, SETACC and DRSACC): owner write without owner read is
  /// refused with CFh, "Bad attribute"; on a folder only the locked bit is kept, read and write are
  /// dropped. Only the owner of the object may change it.
  /// </para>
  /// </remarks>
  /// <param name="path">
  /// The object, as a path from the user's root directory.
  /// </param>
  /// <param name="access">
  /// The new access byte; bits 5 to 7 are ignored.
  /// </param>
  /// <exception cref="AunFileServerException">
  /// Thrown with the server's error number and text when it refuses (for example Bad attribute, CFh).
  /// </exception>
  public void SetAccess(string path, byte access)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);
    EnsureLoggedIn();
    byte[] command = Encoding.ASCII.GetBytes("ACCESS " + ToAcornFilePath(path) + " " + FormatAccess(access) + "\r");
    CheckReply(SendFileServerCommand(FileServerOpcodes.OsCli, command, loggedIn: true), "Access " + path);
  }

  /// <summary>
  /// Writes an access byte as the letters <c>*ACCESS</c> takes: the owner's letters, a slash,
  /// then the public letters, for example <c>LWR/R</c>.
  /// </summary>
  /// <remarks>
  /// The Level 3 1.33 source (SETACC) reads L, W and R before the slash and only W and R after it;
  /// any other letter, L after the slash included, is refused with CFh, "Bad attribute". There is
  /// no letter for "directory" (D): that bit is the server's own. The slash is always written, so
  /// "no public access" is written as nothing after it.
  /// </remarks>
  /// <param name="access">
  /// The access byte: b0 public read, b1 public write, b2 owner read, b3 owner write, b4 locked.
  /// </param>
  /// <returns>
  /// The access letters.
  /// </returns>
  public static string FormatAccess(byte access)
  {
    StringBuilder text = new StringBuilder(6);
    if ((access & 0x10) != 0)
      text.Append('L');
    if ((access & 0x08) != 0)
      text.Append('W');
    if ((access & 0x04) != 0)
      text.Append('R');
    text.Append('/');
    if ((access & 0x02) != 0)
      text.Append('W');
    if ((access & 0x01) != 0)
      text.Append('R');
    return text.ToString();
  }

  /// <summary>
  /// Sends one file server function with the logged-in handles and returns the server's reply
  /// exactly as it came (command code, return code, then the function's own bytes).
  /// </summary>
  /// <remarks>
  /// Request layout: reply port, function, URD, CSD, LIB handles, then <paramref name="parameters"/>
  /// (RISC OS PRM volume 2, chapter 48). Used to capture real server replies byte for byte.
  /// </remarks>
  /// <param name="function">
  /// The file server function number (for example 3 for Examine, 0 for a command line).
  /// </param>
  /// <param name="parameters">
  /// The bytes after the three handles.
  /// </param>
  /// <returns>
  /// The reply payload, unparsed.
  /// </returns>
  public byte[] SendRawCommand(byte function, byte[] parameters)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);
    EnsureLoggedIn();
    return SendFileServerCommand(function, parameters, loggedIn: true).Payload;
  }

  /// <summary>
  /// Logs out and releases the UDP socket. Does nothing if the client is already disposed.
  /// </summary>
  public void Dispose()
  {
    if (_disposed)
      return;

    Logout();
    _udpSocket?.Dispose();
    _disposed = true;
  }

  private void EnsureLoggedIn()
  {
    if (!_loggedIn)
      throw new InvalidOperationException("Not logged in. Call Login() first.");
  }

  private EconetMessage SendFileServerCommand(byte opcode, byte[] parameters, bool loggedIn)
  {
    byte[] fsPayload = new byte[5 + parameters.Length];
    fsPayload[0] = _replyPort;
    fsPayload[1] = opcode;
    if (loggedIn)
    {
      fsPayload[2] = _urd;
      fsPayload[3] = _cwd;
      fsPayload[4] = _lib;
    }

    for (int i = 0; i < parameters.Length; i++)
      fsPayload[5 + i] = parameters[i];

    return SendFileServerPayload(fsPayload);
  }

  /// <summary>
  /// SAVE/LOAD opcodes repurpose bytes 2–4; body is written from offset 2.
  /// </summary>
  private EconetMessage SendBulkFileServerCommand(byte opcode, ReadOnlySpan<byte> bodyFromByte2)
  {
    byte[] fsPayload = new byte[2 + bodyFromByte2.Length];
    fsPayload[0] = _replyPort;
    fsPayload[1] = opcode;
    bodyFromByte2.CopyTo(fsPayload.AsSpan(2));
    return SendFileServerPayload(fsPayload);
  }

  private EconetMessage SendFileServerPayload(byte[] fsPayload)
  {
    _sequence++;
    EconetMessage request = new EconetMessage
    {
      PacketType = AunPacketType.Unicast,
      EconetPort = EconetPorts.FileServer,
      Control = 0x80,
      Sequence = _sequence,
      Payload = fsPayload,
      ClientAddress = _clientAddress,
      ClientPort = _clientPort,
      ClientNet = _clientNet,
      ClientStation = _clientStation,
    };

    SendMessage(request);
    return ReceiveFsResponse();
  }

  private void SendData(byte port, ReadOnlySpan<byte> block, uint sequence)
  {
    SendMessage(new EconetMessage
    {
      PacketType = AunPacketType.Unicast,
      EconetPort = port,
      Control = 0x80,
      Sequence = sequence,
      Payload = block.ToArray(),
      ClientAddress = _clientAddress,
      ClientPort = _clientPort,
      ClientNet = _clientNet,
      ClientStation = _clientStation,
    });
  }

  private static void WriteUInt32(byte[] buffer, int offset, uint value)
  {
    buffer[offset] = (byte)value;
    buffer[offset + 1] = (byte)(value >> 8);
    buffer[offset + 2] = (byte)(value >> 16);
    buffer[offset + 3] = (byte)(value >> 24);
  }

  private void SendMessage(EconetMessage message)
  {
    if (_inMemoryTransport != null)
    {
      _inMemoryTransport.SendTestMessageAsync(message).GetAwaiter().GetResult();
      return;
    }

    byte[] buffer = new byte[AunPacket.HeaderSize + message.Payload.Length];
    AunPacket.Encode(
      buffer,
      message.PacketType,
      message.EconetPort,
      message.Control,
      message.Sequence,
      message.Payload);

    int sent = _udpSocket!.SendTo(buffer, _serverEndPoint!);
    if (sent != buffer.Length)
      throw new IOException("Failed to send complete AUN datagram.");
  }

  private EconetMessage ReceiveFsResponse()
  {
    while (true)
    {
      EconetMessage message = ReceiveMessage();
      if (TakeReply(message))
        return message;
    }
  }

  // Every reply is acknowledged with an AUN ACK that quotes its sequence number (RISC OS PRM
  // volume 5a, chapter 122): a server sends a reply again until it is acknowledged (RetroIO's own
  // server every second, up to 5 times), and without the ACK a resent reply was read as the answer
  // to the next request. A reply that is the same as the one taken just before (same sequence,
  // same bytes) is such a resend: it is acknowledged again and skipped. False for an AUN ACK and
  // for a resend.
  private bool TakeReply(EconetMessage message)
  {
    if (message.PacketType == AunPacketType.Ack)
      return false;

    SendAck(message.EconetPort, message.Sequence);
    if (_lastReply != null && _lastReply.Sequence == message.Sequence && _lastReply.Payload.AsSpan().SequenceEqual(message.Payload))
      return false;

    _lastReply = message;
    return true;
  }

  // Waits up to timeoutMs for a message that is not an AUN acknowledgement. False when none came.
  private bool TryReceiveFsResponse(int timeoutMs, out EconetMessage? message)
  {
    long deadline = Environment.TickCount64 + timeoutMs;
    while (true)
    {
      int left = (int)(deadline - Environment.TickCount64);
      if (left <= 0)
      {
        message = null;
        return false;
      }

      if (_inMemoryTransport != null)
      {
        using CancellationTokenSource wait = new CancellationTokenSource(left);
        try
        {
          message = _inMemoryTransport.ReceiveResponseAsync(wait.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
          // The wait ran out with nothing sent.
          message = null;
          return false;
        }
      }
      else
      {
        if (!_udpSocket!.Poll(TimeSpan.FromMilliseconds(left), SelectMode.SelectRead))
        {
          message = null;
          return false;
        }

        message = ReceiveMessage();
      }

      if (TakeReply(message))
        return true;
    }
  }

  private EconetMessage ReceiveMessage()
  {
    if (_inMemoryTransport != null)
    {
      using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
      return _inMemoryTransport.ReceiveResponseAsync(timeout.Token).GetAwaiter().GetResult();
    }

    byte[] buffer = new byte[MaxDatagramSize];
    EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
    int received = _udpSocket!.ReceiveFrom(buffer, ref remote);

    if (!AunPacket.TryDecode(
          buffer.AsSpan(0, received),
          out AunPacketType type,
          out byte port,
          out byte control,
          out uint sequence,
          out int payloadOffset))
    {
      throw new IOException("Invalid AUN datagram received.");
    }

    int payloadLength = received - payloadOffset;
    byte[] payload = new byte[payloadLength];
    buffer.AsSpan(payloadOffset, payloadLength).CopyTo(payload);

    return new EconetMessage
    {
      PacketType = type,
      EconetPort = port,
      Control = control,
      Sequence = sequence,
      Payload = payload,
      ClientAddress = _clientAddress,
      ClientPort = _clientPort,
      ClientNet = _clientNet,
      ClientStation = _clientStation,
    };
  }

  private void SendAck(uint sequence) => SendAck(_dataPort, sequence);

  private void SendAck(byte port, uint sequence)
  {
    EconetMessage ack = new EconetMessage
    {
      PacketType = AunPacketType.Ack,
      EconetPort = port,
      Control = 0x80,
      Sequence = sequence,
      Payload = Array.Empty<byte>(),
      ClientAddress = _clientAddress,
      ClientPort = _clientPort,
      ClientNet = _clientNet,
      ClientStation = _clientStation,
    };

    SendMessage(ack);
  }

  // The Rx header: command code (byte 1), return code (byte 2), then on an error its text ending in CR.
  private static void CheckReply(EconetMessage response, string what)
  {
    ValidateFsResponse(response);
    byte code = response.Payload[1];
    if (code == 0)
      return;

    int end = 2;
    while (end < response.Payload.Length && response.Payload[end] != 0x0D)
      end++;
    string text = Encoding.ASCII.GetString(response.Payload, 2, end - 2);
    throw new AunFileServerException(code, what + ": " + text + " (" + code.ToString("X2", System.Globalization.CultureInfo.InvariantCulture) + "h)");
  }

  private static void ValidateFsResponse(EconetMessage response)
  {
    if (response.Payload == null || response.Payload.Length < 2)
      throw new IOException("Empty Econet file server response.");
  }

  private static AunDirectoryEntry[] ParseCatalogEntries(ReadOnlySpan<byte> entryData, int entryCount)
  {
    if (entryCount <= 0 || entryData.Length < 27)
      return Array.Empty<AunDirectoryEntry>();

    AunDirectoryEntry[] entries = new AunDirectoryEntry[entryCount];
    int offset = 0;

    int parsed = 0;
    for (int i = 0; i < entryCount; i++)
    {
      if (offset + 27 > entryData.Length)
        break;

      ReadOnlySpan<byte> entry = entryData.Slice(offset, 27);
      string name = Encoding.ASCII.GetString(entry.Slice(0, 10)).TrimEnd();
      uint load = (uint)(entry[10] | (entry[11] << 8) | (entry[12] << 16) | (entry[13] << 24));
      uint exec = (uint)(entry[14] | (entry[15] << 8) | (entry[16] << 16) | (entry[17] << 24));

      // The access byte (entry byte 18) in the layout a real Level 3 1.25 server sends, measured
      // under BeebEm on 2026-11-30: b0 others read, b1 others write, b2 owner read, b3 owner
      // write, b4 locked (default file 0Ch, locked 1Ch, others read and write 0Fh). That is the
      // RISC OS PRM layout (volume 2, chapter 48), which also gives b5 as "directory". b5 is
      // measured too: in the Examine of $ (fixture level3-1.25-examine-root.bin) every folder has
      // 30h (b5 directory, b4 locked) and the one file, Passwords, has 00h. The length bytes are a
      // length only, never a folder flag (Level 3 gave its folders lengths FCh, 200h, 2EAh, 6FAh).
      byte access = entry[18];
      bool isDirectory = (access & DirectoryAccessBit) != 0;
      long size = isDirectory ? 0 : entry[24] | (entry[25] << 8) | (entry[26] << 16);

      entries[i] = new AunDirectoryEntry
      {
        Name = name,
        IsDirectory = isDirectory,
        Size = size,
        Access = access,
        LoadAddress = load,
        ExecAddress = exec,
      };

      offset += 27;
      parsed++;
    }

    if (parsed < entries.Length)
      Array.Resize(ref entries, parsed);

    return entries;
  }

  // The user's root folder is sent as "&". Acorn's Level 3 file server 1.25 answered an Examine of
  // "." with error CCh, "Bad file name" (DRERRA in the Level 3 1.33 source, "invalid separator in
  // file title"), and listed the root for "&", "$", "@" and an empty name (measured under BeebEm,
  // 2026-11-30, logged in as SYST). In the Level 3 source "&" is the user's root folder (UMHUFD),
  // which is what "/" means to this client; "$" is the disc root, a different folder for any user
  // whose home is not $.
  private const string UserRootName = "&";

  private static string ToAcornPath(string path)
  {
    if (string.IsNullOrWhiteSpace(path) || path == "/" || path == ".")
      return UserRootName;

    string normalized = path.Replace('\\', '/').Trim('/');
    if (normalized.Length == 0)
      return UserRootName;

    return normalized.Replace('/', '.');
  }

  private static string ToAcornFilePath(string path)
  {
    if (string.IsNullOrWhiteSpace(path))
      throw new ArgumentException("Path cannot be empty.", nameof(path));

    string normalized = path.Replace('\\', '/').TrimStart('/');
    if (normalized.StartsWith("$.", StringComparison.Ordinal))
      return normalized;

    if (normalized.StartsWith('$'))
      return "$." + normalized.Substring(1).Replace('/', '.');

    return normalized.Replace('/', '.');
  }
}
