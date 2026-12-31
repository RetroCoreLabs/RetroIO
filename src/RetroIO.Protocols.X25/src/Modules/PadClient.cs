//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Microsoft.Extensions.Logging;
using RetroIO.Protocols.Link.Models;
using RetroIO.Protocols.X25.Models;
using RetroIO.Protocols.X25.Protocols;

namespace RetroIO.Protocols.X25.Modules
{
    /// <summary>
    /// PAD (Packet Assembler/Disassembler) Client according to ITU-T X.3, X.28, X.29
    /// Provides telnet-style terminal access over X.25 networks
    /// Connects to remote TAD servers for interactive sessions
    /// </summary>
    public class PadClient : IProtocolModule, IDisposable
    {
        private readonly ILogger _logger;
        private readonly IPadTransport _transport;
        private readonly X3 _x3Protocol;
        private readonly X28 _x28Protocol;
        private readonly X29 _x29Protocol;
        private readonly X121 _x121Protocol;
        
        // Connection state
        private ushort _currentLCN = 0;
        private DateTime _callStartUtc;

        // A reset the PAD itself asked for (the RESET command, SendX25Reset) and the channel it is on, until the packet
        // layer reports it complete. Every transport reports that completion through the same reset event as a reset from
        // the far end (X25Layer.OnResetConfirmation), and X.28 shows no reset service signal for it (4.9.2.3, 4.7.2).
        private bool _ownResetOutstanding;
        private ushort _ownResetLcn;

        /// <summary>
        /// Which network's PAD texts to use. PSS: the clear line carries the call time and packet counts.
        /// </summary>
        public Protocols.PadStyle Style { get; set; } = Protocols.PadStyle.X28;
        private PadState _state = PadState.Disconnected;
        private string _remoteAddress = "";
        private readonly StringBuilder _inputBuffer = new StringBuilder();
        private readonly StringBuilder _outputBuffer = new StringBuilder();
        
        // Configuration
        /// <summary>
        /// Gets or sets the local X.121 address used as the calling address when a call is placed without one.
        /// </summary>
        public string LocalAddress { get; set; } = "";
        /// <summary>
        /// Gets or sets the text encoding used to turn text into bytes and bytes into text.
        /// </summary>
        public Encoding TextEncoding { get; set; } = Encoding.ASCII;
        
        // IProtocolModule Properties
        /// <summary>
        /// Gets or sets the module name; <c>PAD Client</c> unless changed.
        /// </summary>
        public string Name { get; set; } = "PAD Client";
        /// <summary>
        /// Gets the module description.
        /// </summary>
        public string Description { get; } = "X.3/X.28/X.29 PAD Client for terminal access over X.25";
        /// <summary>
        /// Gets the module version, <c>1.0.0</c>.
        /// </summary>
        public string Version { get; } = "1.0.0";

        // Protocol Access Properties (for GUI display)
        /// <summary>
        /// Gets the X.28 protocol object that handles the command line and data forwarding.
        /// </summary>
        public X28 X28Protocol => _x28Protocol;
        /// <summary>
        /// Gets the X.3 protocol object that holds the PAD parameters.
        /// </summary>
        public X3 X3Protocol => _x3Protocol;

        // Events
        /// <summary>
        /// Raised when the connection state changes.
        /// </summary>
        public event EventHandler<PadConnectionEventArgs>? ConnectionStateChanged;

        /// <summary>
        /// Raised when the user types EXIT (or QUIT) at the <c>*</c> prompt, after any call has been cleared. The program
        /// hosting the PAD ends the session (x25pad ends; a telnet PAD closes that user's connection).
        /// </summary>
        public event EventHandler? ExitRequested;
        /// <summary>
        /// Raised when text arrives for the terminal, including the prompt and echo.
        /// </summary>
        public event EventHandler<PadDataEventArgs>? DataReceived;
        /// <summary>
        /// Raised when text is sent to the remote side.
        /// </summary>
        public event EventHandler<PadDataEventArgs>? DataSent;
        /// <summary>
        /// Raised when an X.29 message is received.
        /// </summary>
        public event EventHandler<X29MessageEventArgs>? X29MessageReceived;

        /// <summary>
        /// Creates a PAD client over the concrete protocol runtime (used by the GUI and the runtime's
        /// managed-PAD factory). The runtime binds this instance as an <see cref="IProtocolModule"/> and
        /// delivers received packets through <see cref="OnX25Event"/>.
        /// </summary>
        /// <param name="logger">
        /// Diagnostics logger.
        /// </param>
        /// <param name="runtime">
        /// The protocol runtime that carries the calls.
        /// </param>
        public PadClient(ILogger logger, IProtocolRuntime runtime)
            : this(logger, new RuntimePadTransport(runtime))
        {
            // The runtime adapter needs a back-reference to this module so outgoing calls bind to it.
            ((RuntimePadTransport)_transport).Module = this;
        }

        /// <summary>
        /// Creates a PAD client over an arbitrary <see cref="IPadTransport"/> (used by the console PAD on
        /// the clean X.25 layer). Received events are delivered through the public delivery methods rather
        /// than through <see cref="IProtocolModule"/>.
        /// </summary>
        /// <param name="logger">
        /// Diagnostics logger.
        /// </param>
        /// <param name="transport">
        /// The transport that carries the calls.
        /// </param>
        public PadClient(ILogger logger, IPadTransport transport)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));

            _x3Protocol = new X3(_logger);
            _x28Protocol = new X28(_x3Protocol, _logger);
            _x29Protocol = new X29(_logger);
            _x121Protocol = new X121(_logger);
            
            // Subscribe to X.28 events for proper delegation
            _x28Protocol.DataForwarded += OnX28DataForwarded;
            _x28Protocol.CommandReceived += OnX28CommandReceived;
            _x28Protocol.ModeChanged += OnX28ModeChanged;
            
            // Subscribe to NEW event-based architecture events
            _x28Protocol.CharacterEcho += OnX28CharacterEcho;
            _x28Protocol.CommandResponse += OnX28CommandResponse;
            _x28Protocol.ErrorMessage += OnX28ErrorMessage;
            
            // Subscribe to X.3 events for parameter updates
            _x3Protocol.ParametersChanged += OnX3ParametersChanged;
            
            _logger.LogInformation("PAD Client initialized with protocol handlers");
        }

        #region IProtocolModule Implementation

        /// <summary>
        /// Called when the module is bound to a logical channel; makes it the client's current
        /// channel.
        /// </summary>
        /// <param name="lcn">
        /// The logical channel number the client is now bound to.
        /// </param>
        public void OnBound(ushort lcn)
        {
            _currentLCN = lcn;
            _ownResetOutstanding = false;
            _logger.LogDebug("PAD Client bound to LCN {LCN}", lcn);
        }

        /// <summary>
        /// Called when the module is unbound from a logical channel.
        /// </summary>
        /// <param name="lcn">
        /// The logical channel number being unbound. When it is the client's current channel, the
        /// client stops its idle timer, goes to the disconnected state, empties its buffers and
        /// switches X.28 back to command mode; any other channel is ignored.
        /// </param>
        public void OnUnbound(ushort lcn)
        {
            if (lcn == _currentLCN)
            {
                _logger.LogInformation("PAD Client unbound from LCN {LCN}", lcn);
                _currentLCN = 0; // Reset current LCN
                HandleDisconnection();
            }
        }

        /// <summary>
        /// Called when an X.25 packet arrives for the module.
        /// </summary>
        /// <param name="args">
        /// The packet event. Packets on any channel other than the client's current one are
        /// ignored.
        /// </param>
        /// <remarks>
        /// Handled packet types:
        ///  - Call Accepted goes to <see cref="NotifyCallAccepted"/>.
        ///  - Data goes to <see cref="DeliverData"/> with its Q bit.
        ///  - Clear Request goes to <see cref="DeliverClear(ushort, byte, byte)"/>.
        ///  - Interrupt goes to <see cref="DeliverInterrupt"/>.
        /// Other packet types are only logged. An exception thrown while handling a packet is
        /// logged and not passed on.
        /// </remarks>
        public void OnX25Event(X25PacketEventArgs args)
        {
            _logger.LogDebug("PAD Client received X25 event: PacketType={PacketType}, LCN={LCN}, Current LCN={CurrentLCN}", 
                           args.Packet.PacketType, args.Packet.LCN, _currentLCN);
            
            if (args.Packet.LCN != _currentLCN) 
            {
                _logger.LogDebug("PAD Client ignoring event - LCN mismatch");
                return;
            }

            try
            {
                switch (args.Packet.PacketType)
                {
                    case X25PacketType.CallAccepted:
                        _logger.LogDebug("PAD Client handling Call Accepted");
                        NotifyCallAccepted(args.Packet.LCN);
                        break;
                    case X25PacketType.Data:
                        DeliverData(args.Packet.LCN, args.Packet.Data, args.Packet.QBit);
                        break;
                    case X25PacketType.ClearRequest:
                        {
                            // Clear packet: cause in Data[0], diagnostic in Data[1] (absent = 0).
                            var cd = args.Packet.Data;
                            byte clearCause = cd != null && cd.Length > 0 ? cd[0] : (byte)0;
                            byte clearDiag = cd != null && cd.Length > 1 ? cd[1] : (byte)0;
                            DeliverClear(args.Packet.LCN, clearCause, clearDiag);
                        }
                        break;
                    case X25PacketType.Interrupt:
                        DeliverInterrupt(args.Packet.LCN);
                        break;
                    case X25PacketType.ResetRequest:
                        {
                            // Reset indication (the layer below has confirmed it): cause in Data[0], diagnostic in Data[1].
                            var rd = args.Packet.Data;
                            byte resetCause = rd != null && rd.Length > 0 ? rd[0] : (byte)0;
                            byte resetDiag = rd != null && rd.Length > 1 ? rd[1] : (byte)0;
                            DeliverReset(args.Packet.LCN, resetCause, resetDiag);
                        }
                        break;
                    default:
                        _logger.LogDebug("PAD Client received unhandled packet type: {PacketType}", args.Packet.PacketType);
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error handling X.25 event in PAD Client");
            }
        }

        #endregion

        #region Public API

        /// <summary>
        /// Starts the PAD with a NUI already given, as if the user had typed <c>ID</c> and the NUI (X.28 5.2); see
        /// <see cref="X28.SetNui"/>. <c>IDOFF</c> still takes it away.
        /// </summary>
        /// <param name="nui">
        /// The NUI.
        /// </param>
        /// <returns>
        /// False when the NUI is not a valid one.
        /// </returns>
        public bool SetNui(string nui)
        {
            return _x28Protocol.SetNui(nui);
        }

        /// <summary>
        /// Connect to remote TAD server
        /// </summary>
        public bool Connect(string remoteAddress, string callingAddress = "")
        {
            return Connect(remoteAddress, callingAddress, null);
        }

        /// <summary>
        /// Connect to a remote TAD server, with a NUI given for this one call (X.28 3.5.15.1.1, <c>N</c>, the NUI, <c>-</c>) that is
        /// used instead of the one given with <c>ID</c>; null uses the <c>ID</c> one, if any.
        /// </summary>
        public bool Connect(string remoteAddress, string callingAddress, string? callNui)
        {
            if (_state != PadState.Disconnected)
            {
                _logger.LogWarning("PAD Client already connected or connecting");
                return false;
            }

            _remoteAddress = remoteAddress;
            _state = PadState.Connecting;

            // What the parameters are now (the defaults plus anything the person SET at the prompt) is what the PAD
            // goes back to when this call ends (RestorePreCallParameters).
            _preCallParameters = _x3Protocol.GetAllParameters();
            
            var callUserData = CreateInitialX29Message();
            
            _logger.LogInformation("PAD Client connecting to {RemoteAddress}", remoteAddress);
            
            // X.28 5.2: the NUI given with ID "will apply for all subsequent calls until either the access path is
            // disconnected or a NUI OFF PAD command signal is received". It goes in the Call Request as the NUI selection
            // facility; the network reads it for billing and does not pass it on (X.25 6.21).
            string? nui = callNui ?? _x28Protocol.Nui;
            byte[] facilities = nui == null
                ? Array.Empty<byte>()
                : RetroIO.Protocols.X25.PacketLayer.X25CallParameters.NuiSelectionElement(System.Text.Encoding.ASCII.GetBytes(nui));

            var success = _transport.PlaceCall(
                remoteAddress,
                callingAddress.Length > 0 ? callingAddress : LocalAddress,
                callUserData,
                facilities
            );

            if (!success)
            {
                _state = PadState.Disconnected;
                RestorePreCallParameters();
                _logger.LogError("Failed to initiate X.25 call to {RemoteAddress}", remoteAddress);
            }

            return success;
        }
        /// <summary>
        /// Disconnect from remote server. The terminal is told "CLR CONF" (X.28: the PAD confirms the
        /// clear the person asked for) and gets the "PAD> " prompt back.
        /// </summary>
        public void Disconnect()
        {
            if (ClearCallFromTerminal())
            {
                SendPrompt();
            }
        }

        /// <summary>
        /// The RESET command (X.28 4.9.2.3): a Reset Request on the call, then the acknowledgement; ERR when the
        /// transport could not send it.
        /// </summary>
        private void ResetCallFromTerminal()
        {
            // X.28 4.9.2.3: reset the call; acknowledge with a format effector (3.5.3) when parameter 6 is not 0. With
            // no call X28 has already answered ERR. A transport that could not send the reset answers ERR (3.5.19)
            // too: the person is never told a reset went out that did not.
            if (_currentLCN == 0 || _state != PadState.DataTransfer)
            {
                return;
            }

            if (!_transport.ResetCall(_currentLCN, 0, 0))
            {
                _logger.LogWarning("PAD could not send a reset on LCN {LCN}", _currentLCN);
                OnDataReceived("ERR\r\n");
                return;
            }

            _ownResetOutstanding = true;
            _ownResetLcn = _currentLCN;

            if (_x3Protocol.GetParameter(X3.ParameterNumber.CONTROL_PAD_SERVICE_SIGNALS) != 0)
            {
                OnDataReceived("\r\n");
            }
        }

        /// <summary>
        /// Clears the call at the person's request and tells the terminal "CLR CONF". Returns false when
        /// there was no call to clear. It does not write the prompt: a caller that is in the middle of a
        /// typed line (the CLR command) gets its prompt when the line ends.
        /// </summary>
        private bool ClearCallFromTerminal() => ClearCall(invitedByHost: false);

        /// <summary>
        /// Clears the call. The person's own clear is confirmed with CLR CONF (X.28 3.5.9). A clear the host asked for
        /// with the X.29 invitation to clear is told with the clear indication signal and the cause PAD, "Call cleared,
        /// remote request" (X.28 Table 6) - the PSS session in docs/research-os.md 1.2 shows CLR PAD at that point.
        /// Until 2026-11-19 both printed CLR CONF.
        /// </summary>
        /// <param name="invitedByHost">
        /// The host sent an invitation to clear.
        /// </param>
        /// <returns>
        /// False when there was no call to clear.
        /// </returns>
        private bool ClearCall(bool invitedByHost)
        {
            if (_currentLCN == 0 || _state == PadState.Disconnected)
                return false;

            _logger.LogInformation("PAD Client disconnecting from {RemoteAddress}", _remoteAddress);

            // The PAD is put back to "no call" and command mode BEFORE the clear goes out. If the built-in
            // TAD server answers the clear on the same call stack, at once, with a clear event for this
            // very channel; if the PAD still thought the call was up, it would take that echo for a clear
            // from the far end, print "CLR DTE", draw a second prompt and report the disconnect twice.
            var clearedLCN = _currentLCN;
            // PSS: the invited clear's line, made while the transport still knows the circuit's counts.
            string? pssLine = invitedByHost && Style == Protocols.PadStyle.Pss ? PssClear(clearedLCN, "PAD", 0, 0) : null;
            _state = PadState.Disconnected;
            _currentLCN = 0;

            // Switch X.28 protocol back to command mode
            _x28Protocol.SwitchToCommandMode();
            RestorePreCallParameters();

            // The X.29 "invitation to clear" PAD message goes from the HOST to the PAD (X.29 3.2.1: it
            // asks the PAD to clear). A PAD never sends it, so it is not sent here: the PAD just clears.
            // Send the X.25 Clear Request to clean up the call
            _logger.LogDebug("PAD sending X.25 Clear Request on LCN {LCN}", clearedLCN);
            _transport.ClearCall(clearedLCN, 0, 0);

            bool extended = X28.IsExtendedDialogue(_x3Protocol.GetParameter(X3.ParameterNumber.CONTROL_PAD_SERVICE_SIGNALS));
            OnDataReceived("\r\n" + (pssLine ?? (invitedByHost ? X28.PadClearSignal(extended) : X28.ClearConfirmation(extended))) + "\r\n");
            OnConnectionStateChanged(PadConnectionState.Disconnected, invitedByHost ? "Invitation to clear" : "User initiated");
            return true;
        }

        /// <summary>
        /// Send text data to remote terminal
        /// </summary>
        public bool SendText(string text)
        {
            if (_state != PadState.DataTransfer)
            {
                _logger.LogWarning("Cannot send text: PAD not in data transfer state");
                return false;
            }

            try
            {
                var processedText = ProcessOutgoingText(text);
                var data = TextEncoding.GetBytes(processedText);
                
                // Send as X.25 data packet through the transport
                var success = _transport.SendData(
                    _currentLCN,
                    data,
                    false, // M-bit
                    false, // Q-bit (regular data)
                    false  // D-bit
                );

                if (!success)
                {
                    _logger.LogError("Failed to send X.25 data packet");
                    return false;
                }

                _logger.LogDebug("PAD Client sent {Length} bytes of text data", data.Length);
                
                OnDataSent(text);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending text data");
                return false;
            }
        }

        /// <summary>
        /// Send command to remote PAD/TAD
        /// </summary>
        public bool SendCommand(string command)
        {
            if (_state != PadState.DataTransfer)
                return false;

            // Process X.28 commands (PAD user commands)
            var result = ProcessPadCommand(command);
            // Command processing and responses now handled via X28 events
            return result == CommandResult.Success;
        }

        /// <summary>
        /// True when the last character handed to the PAD was a CR, so that an LF straight after it
        /// is known to be the second half of a CR LF pair.
        /// </summary>
        private bool _lastKeyWasCr;

        /// <summary>
        /// Process single character input by delegating to X.28 terminal interface
        /// X.28 handles both command mode (when disconnected) and data transfer mode (when connected)
        /// </summary>
        public bool ProcessCharacter(byte character)
        {
            try
            {
                char ch = (char)character;

                // Was this line typed in command mode? Read BEFORE the character is processed. The
                // prompt at the end of a line belongs to a line that was a PAD command. A line typed in
                // a call is data for the host, and the host may answer it by clearing the call (typing
                // QUIT at the built-in TAD does): the clear arrives while this very character is still
                // being processed, the clear handler already prints the prompt, and the PAD is back in
                // command mode when this method looks again. Looking only afterwards printed a second
                // prompt ("PAD> PAD> ") after a host clear but not after the user's own CLR.
                bool wasInCommandMode = _x28Protocol.CurrentMode == X28.PadMode.Command || _x28Protocol.CurrentMode == X28.PadMode.Escape;

                // Always delegate character processing to X.28 protocol
                // X.28 will handle command mode when disconnected and data transfer mode when connected
                bool processed = _x28Protocol.ProcessCharacter(ch);
                
                // Character processing now handled via events from X.28
                if (processed)
                {
                    // All character echoing and responses now handled via X28 events
                    // No need to manually handle echo here anymore

                    // A line ends on CR (X.28 4.15: a terminal sends CR alone). An LF right after a CR is
                    // the second half of a CR LF pair and must not print a second prompt.
                    bool endOfLine = ch == '\r' || (ch == '\n' && !_lastKeyWasCr);
                    // While a call is being set up the prompt waits: COM or CLR comes first.
                    if (endOfLine && wasInCommandMode && _state != PadState.Connecting)
                    {
                        if ((_x28Protocol.CurrentMode == X28.PadMode.Command) || (_x28Protocol.CurrentMode == X28.PadMode.Escape))
                        {
                            SendPrompt();
                        }
                    }
                }

                _lastKeyWasCr = ch == '\r';
                
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing character {Character}", character);
                return false;
            }
        }

        /// <summary>
        /// Set X.3 parameter
        /// </summary>
        public bool SetParameter(byte parameterNumber, byte value)
        {
            if (!_x3Protocol.SetParameter(parameterNumber, value))
                return false;

            if (_state == PadState.DataTransfer)
            {
                // The user changed a parameter of this PAD: tell the host with an X.29 PARAMETER INDICATION
                // (PAD to host). A SET PARAMETERS message goes the other way, from host to PAD.
                var parameters = new Dictionary<byte, byte> { [parameterNumber] = value };
                var message = _x29Protocol.CreateParameterIndication(parameters);
                SendX29Message(message);
            }

            _logger.LogDebug("PAD parameter {ParamNum} set to {Value}", parameterNumber, value);
            
            // Notify that parameters have changed
            OnParametersChanged();
            
            return true;
        }

        /// <summary>
        /// Get X.3 parameter value
        /// </summary>
        public byte GetParameter(byte parameterNumber)
        {
            return _x3Protocol.GetParameter(parameterNumber);
        }

        /// <summary>
        /// Get current connection state
        /// </summary>
        public PadConnectionState ConnectionState => MapPadState(_state);

        /// <summary>
        /// Get current X.3 parameters
        /// </summary>
        public Dictionary<byte, byte> Parameters => _x3Protocol.GetAllParameters();

        #endregion

        #region Private Methods

        /// <summary>
        /// Notifies the PAD that its outgoing call was accepted, moving the session to data transfer. This
        /// is the single connected handler for both the runtime path (via <see cref="OnX25Event"/>) and a
        /// transport driving the clean X.25 layer.
        /// </summary>
        /// <param name="lcn">
        /// The logical channel the call was accepted on.
        /// </param>
        public void NotifyCallAccepted(ushort lcn)
        {
            _currentLCN = lcn;
            _ownResetOutstanding = false;
            _state = PadState.DataTransfer;
            _callStartUtc = DateTime.UtcNow;   // the call time on a PSS clear line

            // Switch X.28 protocol to data transfer mode.
            _x28Protocol.SwitchToDataTransferMode();

            _logger.LogInformation("PAD connection established to {RemoteAddress} on LCN {LCN}",
                                 _remoteAddress, _currentLCN);

            // X.28 service signal COM: the call is connected.
            OnDataReceived("COM\r\n");

            OnConnectionStateChanged(PadConnectionState.Connected, "Call accepted");
        }

        /// <summary>
        /// Delivers received data to the PAD (called from the runtime's <see cref="OnX25Event"/> or from a
        /// transport driving the clean X.25 layer). Qualified data is treated as an X.29 control message.
        /// </summary>
        /// <param name="lcn">
        /// Logical channel the data arrived on.
        /// </param>
        /// <param name="data">
        /// Received payload bytes.
        /// </param>
        /// <param name="qBit">
        /// Qualifier bit: true for an X.29 control message, false for terminal data.
        /// </param>
        public void DeliverData(ushort lcn, byte[] data, bool qBit)
        {
            if (data == null || data.Length == 0)
                return;


            if (qBit)
            {
                // X.29 control message
                HandleX29Message(data);
            }
            else
            {
                // Regular text data
                var text = TextEncoding.GetString(data);
                var processedText = ProcessIncomingText(text);

                _logger.LogDebug("PAD received {Length} bytes of text data", data.Length);
                OnDataReceived(processedText);
            }
        }

        /// <summary>
        /// Delivers a remote clear to the PAD, disconnecting the session.
        /// </summary>
        /// <param name="lcn">
        /// Logical channel that was cleared.
        /// </param>
        public void DeliverClear(ushort lcn)
        {
            DeliverClear(lcn, "CLR");
        }

        /// <summary>
        /// Delivers a remote clear with its cause and diagnostic; the terminal sees the X.28 signal
        /// <c>CLR MNEMONIC C:CAUSE D:DIAGNOSTIC</c>.
        /// </summary>
        /// <param name="lcn">
        /// Logical channel that was cleared.
        /// </param>
        /// <param name="cause">
        /// Cause octet of the clear packet.
        /// </param>
        /// <param name="diagnostic">
        /// Diagnostic octet of the clear packet.
        /// </param>
        public void DeliverClear(ushort lcn, byte cause, byte diagnostic)
        {
            // The extended dialogue text when parameter 6 asks for it (X.28 (12/97) 3.5).
            bool extended = X28.IsExtendedDialogue(_x3Protocol.GetParameter(X3.ParameterNumber.CONTROL_PAD_SERVICE_SIGNALS));
            DeliverClear(lcn, Style == Protocols.PadStyle.Pss
                ? PssClear(lcn, X28.ClearMnemonic(cause), cause, diagnostic)
                : X28.ClearSignal(cause, diagnostic, extended));
        }

        /// <summary>
        /// The PSS clear line for this call: the time since the call was connected, and the packet counts when the
        /// transport knows them. Read before the transport is told to clear, which forgets the circuit.
        /// </summary>
        private string PssClear(ushort lcn, string? mnemonic, byte cause, byte diagnostic)
        {
            TimeSpan callTime = DateTime.UtcNow - _callStartUtc;
            return _transport.TryGetPacketCounts(lcn, out long sent, out long received)
                ? X28.PssClearSignal(mnemonic, cause, diagnostic, callTime, sent, received)
                : X28.PssClearSignal(mnemonic, cause, diagnostic, callTime);
        }

        private void DeliverClear(ushort lcn, string signal)
        {
            _logger.LogInformation("PAD connection cleared by remote on LCN {LCN}: {Signal}", lcn, signal);
            HandleDisconnection();

            // The far end (or the network) cleared the call: tell the terminal, and give the prompt back.
            OnDataReceived("\r\n" + signal + "\r\n");
            SendPrompt();

            var reason = "Remote disconnect";
            OnConnectionStateChanged(PadConnectionState.Disconnected, reason);
        }

        /// <summary>
        /// The call was reset by the other end or the network: the terminal is told with the X.28 reset service signal
        /// (3.5.7) and the call stays up. X.25 (10/96) 4.4.3: a reset removes the data in the network but does not
        /// end the call.
        /// </summary>
        /// <param name="lcn">
        /// The logical channel that was reset.
        /// </param>
        /// <param name="cause">
        /// The resetting cause octet.
        /// </param>
        /// <param name="diagnostic">
        /// The diagnostic octet.
        /// </param>
        public void DeliverReset(ushort lcn, byte cause, byte diagnostic)
        {
            // The PAD's own reset is complete: X.28 4.9.2.3 has already acknowledged the command, and 4.7.2 sends the reset
            // signal only for a reset by the packet mode DTE, the remote DTE or the network. A reset collision (X.25
            // 4.4.3.3) is reported once, with our cause, and ends here too: whether a PAD shows the far end's reset in a
            // collision is NOT CHECKED against a real PAD.
            if (_ownResetOutstanding && lcn == _ownResetLcn && lcn == _currentLCN)
            {
                _ownResetOutstanding = false;
                _logger.LogInformation("PAD's own reset on LCN {LCN} is complete", lcn);
                return;
            }

            bool extended = X28.IsExtendedDialogue(_x3Protocol.GetParameter(X3.ParameterNumber.CONTROL_PAD_SERVICE_SIGNALS));
            string signal = X28.ResetSignal(cause, diagnostic, extended);
            _logger.LogInformation("PAD call reset on LCN {LCN}: {Signal}", lcn, signal);
            OnDataReceived("\r\n" + signal + "\r\n");
        }

        /// <summary>
        /// Delivers an interrupt (break) indication to the PAD.
        /// </summary>
        /// <param name="lcn">
        /// Logical channel the interrupt arrived on.
        /// </param>
        public void DeliverInterrupt(ushort lcn)
        {
            _logger.LogDebug("PAD received interrupt signal");
            // Could be break signal or other urgent notification
            // TODO: Process based on X.3 parameter 7 (break handling)
        }

        /// <summary>
        /// Handle X.29 control messages
        /// </summary>
        private void HandleX29Message(byte[] data)
        {
            try
            {
                var message = _x29Protocol.ParseMessage(data);

                _logger.LogDebug("PAD received X.29 message: {MessageType}", message.ToString());

                byte code = data[0];
                if (code == (byte)X29MessageType.SetParameters
                    || code == (byte)X29MessageType.SetAndReadParameters
                    || code == (byte)X29MessageType.ReadParameters)
                {
                    // X.29 (12/97) 3.1.2: "The PAD will also consider the arrival of such a PAD message as a data
                    // forwarding condition." What the person has typed so far goes to the host first, with the
                    // parameters it was typed under.
                    _x28Protocol.ForceForwardData();
                }

                // X.29 3.1 and 3.5, PAD side: the HOST changes (set) or asks for (read) the PAD's OWN X.3 parameters,
                // and the PAD applies them to the parameters it really uses - the host's set with echo (parameter 2) = 0
                // makes the PAD stop echoing; the Altos chat's set turns echo, forward on CR and line editing on. The
                // answer (a parameter indication, or an error PAD message) is what X.29 Table 1 and 3.5 say, or nothing.
                byte[]? answer = _x29Protocol.AnswerHostPadMessage(data, _x3Protocol, ResetX3ToDefaults);
                if (answer != null)
                {
                    SendX29Message(answer);
                }

                switch (code)
                {
                    case (byte)X29MessageType.InvitationToClear:
                        // Remote wants to disconnect
                        _logger.LogInformation("Received invitation to clear from remote PAD");
                        System.Threading.ThreadPool.QueueUserWorkItem((_) =>
                        {
                            if (ClearCall(invitedByHost: true))
                            {
                                SendPrompt();
                            }
                        });
                        break;

                    case (byte)X29MessageType.IndicationOfBreak:
                        // Break signal received
                        _logger.LogDebug("Break indication received from remote PAD");
                        break;

                    case (byte)X29MessageType.Error:
                        _logger.LogWarning("X.29 error received");
                        break;
                }

                OnX29MessageReceived(message);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing X.29 message");
            }
        }

        /// <summary>
        /// Process outgoing text according to X.3 parameters
        /// </summary>
        private string ProcessOutgoingText(string text)
        {
            return _x3Protocol.ProcessOutgoingText(text);
        }

        /// <summary>
        /// Process incoming text according to X.3 parameters
        /// </summary>
        private string ProcessIncomingText(string text)
        {
            return _x3Protocol.ProcessIncomingText(text);
        }

        /// <summary>
        /// Process X.28 PAD commands
        /// </summary>
        private CommandResult ProcessPadCommand(string command)
        {
            return _x28Protocol.ProcessCommand(command);
        }

        /// <summary>
        /// Create PAD Call User Data according to X.25 specification
        /// PAD protocol identification: CUD = 0x01000000 (4 bytes)
        /// </summary>
        private byte[] CreateInitialX29Message()
        {
            return _x29Protocol.CreatePadCallUserData();
        }

        /// <summary>
        /// Send X.29 control message
        /// </summary>
        private void SendX29Message(byte[] messageData)
        {
            if (_currentLCN == 0 || _state != PadState.DataTransfer)
                return;

            // Send as an X.25 data packet with the Q bit set (qualified data = control message).
            bool sent = _transport.SendData(_currentLCN, messageData, false, true, false);
            if (!sent)
            {
                _logger.LogWarning("PAD could not send X.29 message ({Length} bytes) on LCN {LCN}", messageData.Length, _currentLCN);
                return;
            }

            _logger.LogDebug("PAD sent X.29 message: {Length} bytes", messageData.Length);
        }

        /// <summary>
        /// Handle disconnection cleanup
        /// </summary>
        private void HandleDisconnection()
        {
            _state = PadState.Disconnected;
            _currentLCN = 0;
            _inputBuffer.Clear();
            _outputBuffer.Clear();

            // Switch X.28 protocol back to command mode
            _x28Protocol.SwitchToCommandMode();

            RestorePreCallParameters();
        }

        /// <summary>
        /// The X.3 parameters as they were when the call now up (or being set up) was placed; null when no call has
        /// been placed since the last restore.
        /// </summary>
        private Dictionary<byte, byte>? _preCallParameters;

        /// <summary>
        /// Puts the X.3 parameters back to what they were when the call was placed. Called whenever a call ends,
        /// whichever way it ended (the host cleared, the person cleared, Disconnect, the call failed), and nothing is
        /// sent to the host: the call is over.
        /// </summary>
        /// <remarks>
        /// OUR CHOICE, NOT A STANDARD RULE. X.3, X.28 and X.29 were searched and no
        /// text says what a PAD's parameters are after a call. Values the person SET at the prompt before the call
        /// survive; everything changed during the call - an X.29 set from the host (the TAD's echo = 0, the Altos
        /// chat's editing and LF insertion), or a SET typed after a PAD recall - is dropped. Before this the PAD went
        /// back to the defaults after every call, which also dropped what the person had set on purpose.
        /// </remarks>
        private void RestorePreCallParameters()
        {
            Dictionary<byte, byte>? saved = _preCallParameters;
            _preCallParameters = null;
            if (saved == null)
            {
                return;
            }

            _x3Protocol.LoadAll(saved);
            OnParametersChanged();
        }

        /// <summary>
        /// Puts the whole X.3 parameter table back to its default values, the PAD's initial profile. Used for an X.29
        /// set or set and read with no parameter field (X.29 Table 1, "Reset all implemented Recommendation X.3
        /// parameters to their initial values corresponding to the initial profile").
        /// </summary>
        private void ResetX3ToDefaults()
        {
            _x3Protocol.SetDefaultProfile();
            OnParametersChanged();
        }

        // X.3 parameter 4 (idle timer delay) is a DATA FORWARDING timer: when the person stops typing for
        // that long, the characters collected so far are sent to the host. X28 does that. It never ends
        // the call. This class used to run a second timer from the same parameter that cleared the call
        // when it ran out, so SET 4:10 followed by a new CALL dropped the call 0.2 s after it was
        // answered, and the window went back to PAD> without anyone pressing Disconnect.


        /// <summary>
        /// Map internal state to public connection state
        /// </summary>
        private PadConnectionState MapPadState(PadState state)
        {
            return state switch
            {
                PadState.Disconnected => PadConnectionState.Disconnected,
                PadState.Connecting => PadConnectionState.Connecting,
                PadState.DataTransfer => PadConnectionState.Connected,
                _ => PadConnectionState.Disconnected
            };
        }

        /// <summary>
        /// Get description for clearing cause
        /// </summary>
        private string GetClearingCauseDescription(byte cause)
        {
            return cause switch
            {
                X25ClearingCause.DTE_ORIGINATED => "Remote disconnect",
                X25ClearingCause.NUMBER_BUSY => "Number busy",
                X25ClearingCause.NETWORK_CONGESTION => "Network congestion", 
                X25ClearingCause.ACCESS_BARRED => "Access barred",
                X25ClearingCause.LOCAL_PROCEDURE_ERROR => "Protocol error",
                _ => $"Unknown cause ({cause})"
            };
        }

        /// <summary>
        /// Fire connection state changed event
        /// </summary>
        private void OnConnectionStateChanged(PadConnectionState state, string reason)
        {
            ConnectionStateChanged?.Invoke(this, new PadConnectionEventArgs(state, reason));
        }

        /// <summary>
        /// Fire data received event
        /// </summary>
        private void OnDataReceived(string data)
        {
            DataReceived?.Invoke(this, new PadDataEventArgs(data, PadDataDirection.Received));
        }

        /// <summary>
        /// Fire data sent event
        /// </summary>
        private void OnDataSent(string data)
        {
            DataSent?.Invoke(this, new PadDataEventArgs(data, PadDataDirection.Sent));
        }

        /// <summary>
        /// Fire X.29 message received event
        /// </summary>
        private void OnX29MessageReceived(RetroIO.Protocols.X25.Protocols.X29Message message)
        {
            X29MessageReceived?.Invoke(this, new X29MessageEventArgs(message));
        }

        #endregion

        #region X.28 Event Handlers

        /// <summary>
        /// Event for character echo (from X.28 terminal interface)  
        /// </summary>
        public event EventHandler<PadCharacterEventArgs>? CharacterEcho;

        /// <summary>
        /// Event for X.3 parameter changes
        /// </summary>
        public event EventHandler? ParametersChanged;

        /// <summary>
        /// Fire character echo event
        /// </summary>
        private void OnCharacterEcho(byte character)
        {
            CharacterEcho?.Invoke(this, new PadCharacterEventArgs(character));
        }

        /// <summary>
        /// Fire parameters changed event
        /// </summary>
        private void OnParametersChanged()
        {
            ParametersChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Handle data forwarded from X.28 terminal interface
        /// </summary>
        private void OnX28DataForwarded(object? sender, X28DataEventArgs e)
        {
            try
            {
                _logger.LogInformation("PAD: *** DATA FORWARDED *** State: {State}, LCN: {LCN}, Data: '{Data}', Condition: {Condition}",
                    _state, _currentLCN, e.Data, e.Condition);
                    
                if (_state == PadState.DataTransfer && _currentLCN > 0)
                {
                    // Convert forwarded data to bytes and send via the transport.
                    byte[] data = TextEncoding.GetBytes(e.Data);

                    _logger.LogInformation("PAD: Forwarding {Length} bytes to LCN {LCN}: '{Data}'",
                        data.Length, _currentLCN, e.Data);

                    // The transport routes XOT-mapped channels through XOT and others through the packet layer.
                    _transport.ForwardData(_currentLCN, data, data.Length);

                    _logger.LogDebug("PAD forwarded {Length} bytes from X.28: '{Data}' (Condition: {Condition})",
                                   data.Length, e.Data, e.Condition);
                    OnDataSent(e.Data);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error handling X.28 data forwarded event");
            }
        }

        /// <summary>
        /// Handle commands from X.28 terminal interface
        /// </summary>
        private void OnX28CommandReceived(object? sender, X28CommandEventArgs e)
        {
            try
            {
                _logger.LogDebug("PAD received X.28 command: {Command}", e.Command.Verb);
                
                // Process PAD commands (CALL, CLR, SET, PAR, etc.)
                ProcessX28Command(e.Command);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error handling X.28 command event");
            }
        }

        /// <summary>
        /// Handle mode changes from X.28 terminal interface
        /// </summary>
        private void OnX28ModeChanged(object? sender, X28ModeChangedEventArgs e)
        {
            _logger.LogDebug("PAD X.28 mode changed: {OldMode} → {NewMode}", e.OldMode, e.NewMode);
            
            // Update PAD state based on X.28 mode
            if (e.NewMode == X28.PadMode.DataTransfer)
            {
                // Ensure we're in data transfer state for X.25 communication
                if (_state != PadState.DataTransfer && _currentLCN > 0)
                {
                    _state = PadState.DataTransfer;
                }
            }
        }

        /// <summary>
        /// Handle X.3 parameters changed event
        /// </summary>
        private void OnX3ParametersChanged(object? sender, EventArgs e)
        {
            _logger.LogDebug("PAD X.3 parameters changed, notifying listeners");
            OnParametersChanged();
        }

        /// <summary>
        /// Handle character echo from X.28 protocol - forwards to UI for display
        /// </summary>
        private void OnX28CharacterEcho(object? sender, CharacterEchoEventArgs e)
        {
            try
            {
                _logger.LogDebug("PAD received X.28 character echo: '{Character}' type: {Type}", e.Character, e.Type);
                
                // Forward character echo to UI
                byte characterByte = (byte)e.Character;
                OnCharacterEcho(characterByte);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error handling X.28 character echo event");
            }
        }

        /// <summary>
        /// Handle command response from X.28 protocol - forwards to UI as data
        /// </summary>
        private void OnX28CommandResponse(object? sender, CommandResponseEventArgs e)
        {
            try
            {
                _logger.LogDebug("PAD received X.28 command response: '{Response}' type: {Type} immediate: {IsImmediate}", 
                    e.Response, e.Type, e.IsImmediate);
                
                // Forward command response to UI as received data
                OnDataReceived(e.Response);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error handling X.28 command response event");
            }
        }

        /// <summary>
        /// Handle error messages from X.28 protocol - forwards to UI as data
        /// </summary>
        private void OnX28ErrorMessage(object? sender, ErrorMessageEventArgs e)
        {
            try
            {
                _logger.LogError("PAD received X.28 error: {ErrorMessage}", e.ErrorMessage);
                
                // Forward error message to UI as received data
                OnDataReceived($"ERROR: {e.ErrorMessage}\r\n");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error handling X.28 error message event");
            }
        }

        /// <summary>
        /// Process X.28 PAD commands (CALL, CLR, SET, PAR, etc.)
        /// </summary>
        private void ProcessX28Command(X28Command command)
        {
            try
            {
                switch (command.Verb.ToUpper())
                {
                    case "C":
                    case "CALL":
                        if (command.Arguments.Count > 0)
                        {
                            string address = command.Arguments[0];
                            if (!Connect(address, LocalAddress, command.CallNui))
                            {
                                // The call never left: no route, or the link to the next node is down.
                                // The terminal must be told, or it waits for a connection forever.
                                OnDataReceived("CLR  (the call could not be placed: no route, or the link is down)\r\n");
                            }
                        }
                        break;
                        
                    case "CLR":
                    case "CLEAR":
                        ClearCallFromTerminal();
                        break;
                        
                    case "RESET":
                        ResetCallFromTerminal();
                        break;

                    case "SET":
                    case X28.SetAndRead:
                        ProcessSetParameterCommand(command);
                        break;
                        
                    case "PAR":
                        ProcessParameterCommand(command);
                        break;

                    case X28.Commands.EXIT:
                        // Clear a call first, so the far end hears a clear and not a dropped line (does nothing
                        // when there is no call).
                        ClearCallFromTerminal();

                        ExitRequested?.Invoke(this, EventArgs.Empty);
                        break;

                    default:
                        _logger.LogWarning("Unknown X.28 command: {Command}", command.Verb);
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing X.28 command {Command}", command.Verb);
            }
        }

        /// <summary>
        /// Process SET parameter command (e.g., "SET 2:0,12:5")
        /// </summary>
        private void ProcessSetParameterCommand(X28Command command)
        {
            // X28 has already read the line and set the valid entries (names included); these are the ones it set.
            // SetParameter sets them again (no change) and, during a call, tells the host.
            if (command.Parameters == null)
                return;

            foreach (var param in command.Parameters)
            {
                SetParameter(param.Key, param.Value);
            }
        }

        /// <summary>
        /// Process PAR command to display current parameters
        /// </summary>
        private void ProcessParameterCommand(X28Command command)
        {
            // This would typically display parameters to terminal
            // For now, just log the current parameters
            var parameters = _x3Protocol.GetAllParameters();
            foreach (var kvp in parameters)
            {
                _logger.LogInformation("Parameter {Number}: {Value}", kvp.Key, kvp.Value);
            }
        }

        #endregion

        #region IProtocolModule Implementation

        /// <summary>
        /// Called when X.25 data packet is received (legacy interface - now unused)
        /// </summary>
        public void OnX25Data(ushort lcn, byte[] data)
        {
            // Legacy interface - no longer used, data processing now handled via OnX25Event
            // This method is kept only for interface compatibility
        }

        /// <summary>
        /// Called when X.25 reset is requested
        /// </summary>
        public void OnX25Reset(ushort lcn, byte cause, byte diagnostic)
        {
            // A reset does not end the call (X.25 4.4.3); until 2026-11-19 this said Disconnected.
            if (_currentLCN == lcn)
            {
                DeliverReset(lcn, cause, diagnostic);
            }
        }

        /// <summary>
        /// Called when X.25 clear is requested
        /// </summary>
        public void OnX25Clear(ushort lcn, byte cause, byte diagnostic)
        {
            if (_currentLCN == lcn)
            {
                _logger.LogInformation("PAD Client received X.25 clear: cause={Cause}, diagnostic={Diagnostic}", cause, diagnostic);
                OnConnectionStateChanged(PadConnectionState.Disconnected, $"Cleared: {cause}/{diagnostic}");
                _state = PadState.Disconnected;
                _currentLCN = 0;
                RestorePreCallParameters();
            }
        }

        /// <summary>
        /// Called when X.25 interrupt is received
        /// </summary>
        public void OnX25Interrupt(ushort lcn, byte[] data)
        {
            if (_currentLCN == lcn)
            {
                _logger.LogDebug("PAD Client received X.25 interrupt with {Length} bytes", data.Length);
                // Handle interrupt data - could be X.29 control messages
                if (data.Length > 0 && data[0] <= 6)
                {
                    var x29Message = _x29Protocol.ParseMessage(data);
                    if (x29Message != null)
                    {
                        OnX29MessageReceived(x29Message);
                    }
                }
            }
        }

        /// <summary>
        /// Send X.25 data packet
        /// </summary>
        public void SendX25Data(ushort lcn, byte[] data)
        {
            if (_currentLCN == lcn)
            {
                _ = _transport.SendData(lcn, data, false, false, false);
            }
        }

        /// <summary>
        /// Send X.25 reset request
        /// </summary>
        public void SendX25Reset(ushort lcn, byte cause, byte diagnostic)
        {
            if (_currentLCN != lcn)
            {
                return;
            }

            if (!_transport.ResetCall(lcn, cause, diagnostic))
            {
                _logger.LogWarning("PAD could not send a reset on LCN {LCN}", lcn);
                return;
            }

            _ownResetOutstanding = true;
            _ownResetLcn = lcn;
        }

        /// <summary>
        /// Send X.25 clear request
        /// </summary>
        public void SendX25Clear(ushort lcn, byte cause, byte diagnostic)
        {
            // TODO: Implement when ProtocolRuntime supports clear sending
            _logger.LogWarning("PAD Client SendX25Clear not yet implemented");
        }

        /// <summary>
        /// Send X.25 interrupt
        /// </summary>
        public void SendX25Interrupt(ushort lcn, byte[] data)
        {
            // TODO: Implement when ProtocolRuntime supports interrupt sending
            _logger.LogWarning("PAD Client SendX25Interrupt not yet implemented");
        }

        /// <summary>
        /// Get module status
        /// </summary>
        public ModuleStatus GetStatus()
        {
            return new ModuleStatus
            {
                IsActive = _state != PadState.Disconnected,
                ActiveConnections = _currentLCN > 0 ? 1 : 0,
                TotalDataReceived = 0, // TODO: Track statistics
                TotalDataTransmitted = 0, // TODO: Track statistics
                LastActivity = DateTime.UtcNow,
                ErrorCount = 0, // TODO: Track errors
                StatusMessage = $"State: {_state}, LCN: {_currentLCN}, Remote: {_remoteAddress}"
            };
        }

        /// <summary>
        /// Initialize module
        /// </summary>
        public void Initialize()
        {
            _logger.LogInformation("PAD Client module initialized");
        }

        /// <summary>
        /// Shutdown module
        /// </summary>
        public void Shutdown()
        {
            Disconnect();
            _logger.LogInformation("PAD Client module shutdown");
        }

        #endregion

        #region IDisposable

        /// <summary>
        /// Unsubscribes from the X.28 and X.3 events and clears the input and output buffers.
        /// </summary>
        public void Dispose()
        {
            
            // Unsubscribe from X.28 events
            if (_x28Protocol != null)
            {
                _x28Protocol.DataForwarded -= OnX28DataForwarded;
                _x28Protocol.CommandReceived -= OnX28CommandReceived;
                _x28Protocol.ModeChanged -= OnX28ModeChanged;
                
                // Unsubscribe from NEW event-based architecture events
                _x28Protocol.CharacterEcho -= OnX28CharacterEcho;
                _x28Protocol.CommandResponse -= OnX28CommandResponse;
                _x28Protocol.ErrorMessage -= OnX28ErrorMessage;
            }
            
            // Unsubscribe from X.3 events
            if (_x3Protocol != null)
            {
                _x3Protocol.ParametersChanged -= OnX3ParametersChanged;
            }
            
            _inputBuffer.Clear();
            _outputBuffer.Clear();
        }

        /// <summary>
        /// Passes one typed character to the PAD character processing.
        /// </summary>
        /// <param name="keyChar">
        /// The typed character; it is cast to a byte.
        /// </param>
        public void OnKey(char keyChar)
        {
            // Delegate to the existing ProcessCharacter method with direct char conversion
            ProcessCharacter((byte)keyChar);
        }

        /// <summary>
        /// Sends the PAD prompt to the terminal output.
        /// </summary>
        public void Start()
        {
            SendPrompt();
            
        }

        /// <summary>
        /// Writes the "PAD> " prompt again when the PAD is waiting for a command, so a terminal that
        /// has just wiped its screen shows the person where to type. Nothing is written while a call
        /// is being set up or while data is passing (the prompt then belongs to the host, which the
        /// PAD cannot redraw), so it is safe to call at any time.
        /// </summary>
        public void RedrawPrompt()
        {
            bool waitingForCommand = _state == PadState.Disconnected
                && (_x28Protocol.CurrentMode == X28.PadMode.Command || _x28Protocol.CurrentMode == X28.PadMode.Escape);
            if (waitingForCommand)
            {
                SendPrompt();
            }
        }

        void SendPrompt()
        {
            OnDataReceived(X28.PromptText);
        }



        #endregion
    }

    #region Enums and Event Args

    /// <summary>
    /// PAD internal state
    /// </summary>
    internal enum PadState
    {
        Disconnected,
        Connecting,
        DataTransfer
    }

    /// <summary>
    /// PAD connection state
    /// </summary>
    public enum PadConnectionState
    {
        /// <summary>
        /// No call is active.
        /// </summary>
        Disconnected,
        /// <summary>
        /// A call has been placed and is not yet accepted.
        /// </summary>
        Connecting,
        /// <summary>
        /// The call was accepted.
        /// </summary>
        Connected
    }

    /// <summary>
    /// PAD data direction
    /// </summary>
    public enum PadDataDirection
    {
        /// <summary>
        /// Text sent by the PAD to the remote side.
        /// </summary>
        Sent,
        /// <summary>
        /// Text received for the terminal.
        /// </summary>
        Received
    }

    /// <summary>
    /// PAD connection state change event arguments
    /// </summary>
    public class PadConnectionEventArgs : EventArgs
    {
        /// <summary>
        /// Gets the new connection state.
        /// </summary>
        public PadConnectionState State { get; }
        /// <summary>
        /// Gets the reason text for the state change.
        /// </summary>
        public string Reason { get; }

        /// <summary>
        /// Creates the event arguments.
        /// </summary>
        /// <param name="state">
        /// The new connection state.
        /// </param>
        /// <param name="reason">
        /// The reason text for the change.
        /// </param>
        public PadConnectionEventArgs(PadConnectionState state, string reason)
        {
            State = state;
            Reason = reason;
        }
    }

    /// <summary>
    /// PAD data event arguments
    /// </summary>
    public class PadDataEventArgs : EventArgs
    {
        /// <summary>
        /// Gets the text that was sent or received.
        /// </summary>
        public string Data { get; }
        /// <summary>
        /// Gets whether the text was sent or received.
        /// </summary>
        public PadDataDirection Direction { get; }

        /// <summary>
        /// Creates the event arguments.
        /// </summary>
        /// <param name="data">
        /// The text that was sent or received.
        /// </param>
        /// <param name="direction">
        /// Whether the text was sent or received.
        /// </param>
        public PadDataEventArgs(string data, PadDataDirection direction)
        {
            Data = data;
            Direction = direction;
        }
    }

    /// <summary>
    /// PAD character event arguments for echo and character-level processing
    /// </summary>
    public class PadCharacterEventArgs : EventArgs
    {
        /// <summary>
        /// Gets the character value.
        /// </summary>
        public byte Character { get; }

        /// <summary>
        /// Creates the event arguments.
        /// </summary>
        /// <param name="character">
        /// The character value.
        /// </param>
        public PadCharacterEventArgs(byte character)
        {
            Character = character;
        }
    }

    /// <summary>
    /// X.29 message event arguments
    /// </summary>
    public class X29MessageEventArgs : EventArgs
    {
        /// <summary>
        /// Gets the X.29 message.
        /// </summary>
        public RetroIO.Protocols.X25.Protocols.X29Message Message { get; }

        /// <summary>
        /// Creates the event arguments.
        /// </summary>
        /// <param name="message">
        /// The X.29 message.
        /// </param>
        public X29MessageEventArgs(RetroIO.Protocols.X25.Protocols.X29Message message)
        {
            Message = message;
        }
    }

    #endregion
}
