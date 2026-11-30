//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Extensions.Logging;

namespace RetroIO.Protocols.X25.Protocols
{
    /// <summary>
    /// X.3 PAD Parameters protocol implementation according to ITU-T X.3 standard
    /// Manages all 22 standard PAD parameters for Triple-X (X.3, X.28, X.29) services
    /// Provides validation, profiles, and parameter manipulation functionality
    /// </summary>
    public class X3
    {
        private readonly ILogger? _logger;
        private readonly Dictionary<byte, byte> _parameters = new Dictionary<byte, byte>();

        /// <summary>
        /// Guards <see cref="_parameters"/>. One PAD's table is read and written from more than one thread: the
        /// terminal's thread (a typed SET, CLR or EXIT puts the table back after the call) and the X.25 side's thread
        /// (an X.29 set from the host, a clear from the far end). Without it a clear typed while the host's X.29 set
        /// arrived corrupted the Dictionary ("Operations that change non-concurrent collections must have exclusive
        /// access", GitHub run 46422218791, XotPeerTests.OldStyle_ClientAndServerEntries_StillWork). The
        /// ParametersChanged event is always raised outside it.
        /// </summary>
        private readonly object _parametersLock = new object();
        
        /// <summary>
        /// Event fired when X.3 parameters are changed
        /// </summary>
        public event EventHandler<EventArgs>? ParametersChanged;
        
        /// <summary>
        /// X.3 Parameter Numbers according to ITU-T X.3 standard
        /// </summary>
        public static class ParameterNumber
        {
            /// <summary>
            /// X.3 parameter number 1 (PAD escape from data transfer mode).
            /// </summary>
            public const byte ESCAPE = 1;                    // PAD escape from data transfer mode
            /// <summary>
            /// X.3 parameter number 2 (Echo).
            /// </summary>
            public const byte ECHO = 2;                     // Echo
            /// <summary>
            /// X.3 parameter number 3 (Data forwarding signal).
            /// </summary>
            public const byte DATA_FORWARDING = 3;          // Data forwarding signal
            /// <summary>
            /// X.3 parameter number 4 (Idle timer delay).
            /// </summary>
            public const byte IDLE_TIMER = 4;               // Idle timer delay
            /// <summary>
            /// X.3 parameter number 5 (Ancillary device control).
            /// </summary>
            public const byte ANCILLARY_DEVICE_CONTROL = 5; // Ancillary device control
            /// <summary>
            /// X.3 parameter number 6 (Control of PAD service signals).
            /// </summary>
            public const byte CONTROL_PAD_SERVICE_SIGNALS = 6; // Control of PAD service signals
            /// <summary>
            /// X.3 parameter number 7 (Operation of the procedure for break).
            /// </summary>
            public const byte OPERATION_BREAKOUT_PROCEDURE = 7; // Operation of the procedure for break
            /// <summary>
            /// X.3 parameter number 8 (Discard output).
            /// </summary>
            public const byte DISCARD_OUTPUT = 8;           // Discard output
            /// <summary>
            /// X.3 parameter number 9 (Padding after carriage return).
            /// </summary>
            public const byte PADDING_AFTER_CR = 9;         // Padding after carriage return
            /// <summary>
            /// X.3 parameter number 10 (Line folding).
            /// </summary>
            public const byte LINE_FOLDING = 10;            // Line folding
            /// <summary>
            /// X.3 parameter number 11 (Binary speed (not used)).
            /// </summary>
            public const byte BINARY_SPEED = 11;            // Binary speed (not used)
            /// <summary>
            /// X.3 parameter number 12 (Flow control of the PAD by the start-stop mode DTE).
            /// Reference 12 in X.3 section 3.12: 0 means no use of X-ON and X-OFF, 1 means use of X-ON and X-OFF.
            /// </summary>
            public const byte FLOW_CONTROL_X_ON_X_OFF = 12; // Flow control of the PAD by the start-stop mode DTE
            /// <summary>
            /// X.3 parameter number 13 (Linefeed insertion after carriage return).
            /// </summary>
            public const byte LINE_FEED_INSERTION = 13;     // Linefeed insertion after carriage return
            /// <summary>
            /// X.3 parameter number 14 (Padding after line feed).
            /// </summary>
            public const byte PADDING_AFTER_LINE_FEED = 14; // Padding after line feed
            /// <summary>
            /// X.3 parameter number 15 (Editing).
            /// </summary>
            public const byte EDITING = 15;                 // Editing
            /// <summary>
            /// X.3 parameter number 16 (Character delete).
            /// </summary>
            public const byte CHARACTER_DELETE = 16;        // Character delete
            /// <summary>
            /// X.3 parameter number 17 (Line delete).
            /// </summary>
            public const byte LINE_DELETE = 17;             // Line delete
            /// <summary>
            /// X.3 parameter number 18 (Line display).
            /// </summary>
            public const byte LINE_DISPLAY = 18;            // Line display
            /// <summary>
            /// X.3 parameter number 19 (Editing PAD service signals).
            /// </summary>
            public const byte EDITING_PAD_SERVICE_SIGNALS = 19; // Editing PAD service signals
            /// <summary>
            /// X.3 parameter number 20 (Echo mask).
            /// </summary>
            public const byte ECHO_MASK = 20;               // Echo mask
            /// <summary>
            /// X.3 parameter number 21 (Parity treatment).
            /// </summary>
            public const byte PARITY_TREATMENT = 21;        // Parity treatment
            /// <summary>
            /// X.3 parameter number 22 (Page wait).
            /// </summary>
            public const byte PAGE_WAIT = 22;               // Page wait
        }

        /// <summary>
        /// Default X.3 parameter values according to ITU-T X.3 standard
        /// </summary>
        public static class DefaultValue
        {
            /// <summary>
            /// Default value of the escape parameter: 1 (Enabled (DLE)).
            /// </summary>
            public const byte ESCAPE = 1;                    // Enabled (DLE)
            /// <summary>
            /// Default value of the echo parameter: 1 (Enabled).
            /// </summary>
            public const byte ECHO = 1;                     // Enabled
            /// <summary>
            /// Default value of the data forwarding parameter: 126 (all characters in columns 0 and 1 of
            /// International Alphabet No. 5 and DEL, the flags 2 + 4 + 8 + 16 + 32 + 64).
            /// X.3 does not name defaults. Every default here is the simple standard profile of
            /// Table 1/X.28 (ITU-T X.28, 12/97, page 9), which sets parameter 3 to 126.
            /// </summary>
            public const byte DATA_FORWARDING = 126;        // Simple standard profile, Table 1/X.28
            /// <summary>
            /// Default value of the idle timer parameter: 0 (Disabled).
            /// </summary>
            public const byte IDLE_TIMER = 0;               // Disabled
            /// <summary>
            /// Default value of the ancillary device control parameter: 1 (use of X-ON and X-OFF).
            /// Simple standard profile, Table 1/X.28.
            /// </summary>
            public const byte ANCILLARY_DEVICE_CONTROL = 1; // Use of X-ON and X-OFF
            /// <summary>
            /// Default value of the control pad service signals parameter: 1 (Enabled).
            /// </summary>
            public const byte CONTROL_PAD_SERVICE_SIGNALS = 1; // Enabled
            /// <summary>
            /// Default value of the operation breakout procedure parameter: 2 (reset).
            /// Simple standard profile, Table 1/X.28.
            /// </summary>
            public const byte OPERATION_BREAKOUT_PROCEDURE = 2; // Reset
            /// <summary>
            /// Default value of the discard output parameter: 0 (normal data delivery).
            /// Simple standard profile, Table 1/X.28.
            /// </summary>
            public const byte DISCARD_OUTPUT = 0;           // Normal data delivery
            /// <summary>
            /// Default value of the padding after cr parameter: 0 (No padding).
            /// </summary>
            public const byte PADDING_AFTER_CR = 0;         // No padding
            /// <summary>
            /// Default value of the line folding parameter: 0 (Disabled).
            /// </summary>
            public const byte LINE_FOLDING = 0;             // Disabled
            /// <summary>
            /// Default value of the binary speed parameter: 14, 9600 bit/s (X.3 3.11).
            /// Parameter 11 is read only (the speed of the terminal, known to the PAD) and Table 1/X.28
            /// says only "indicate speed of DTE", with no number. Our PAD runs over TCP or telnet, not a
            /// slow line, so it reports 9600 (decided by Ronny 2026-11-21). The speed decides the padding of
            /// the PAD service signals (X.28 3.5.2): none at 9600. Until 2026-11-21 the default was 0, which
            /// X.3 3.11 reads as 110 bit/s.
            /// </summary>
            public const byte BINARY_SPEED = 14;            // 9600 bit/s
            /// <summary>
            /// Default value of the flow control parameter: 1 (use of X-ON and X-OFF).
            /// Simple standard profile, Table 1/X.28.
            /// </summary>
            public const byte FLOW_CONTROL_X_ON_X_OFF = 1;  // Use of X-ON and X-OFF
            /// <summary>
            /// Default value of the line feed insertion parameter: 0 (Disabled).
            /// </summary>
            public const byte LINE_FEED_INSERTION = 0;      // Disabled
            /// <summary>
            /// Default value of the padding after line feed parameter: 0 (No padding).
            /// </summary>
            public const byte PADDING_AFTER_LINE_FEED = 0;  // No padding
            /// <summary>
            /// Default value of the editing parameter: 0 (no editing in the data transfer state).
            /// Simple standard profile, Table 1/X.28.
            /// </summary>
            public const byte EDITING = 0;                  // No editing in data transfer state
            /// <summary>
            /// Default value of the character delete parameter: 127 (DEL character).
            /// </summary>
            public const byte CHARACTER_DELETE = 127;       // DEL character
            /// <summary>
            /// Default value of the line delete parameter: 24 (CAN character).
            /// </summary>
            public const byte LINE_DELETE = 24;             // CAN character
            /// <summary>
            /// Default value of the line display parameter: 18 (DC2 character).
            /// </summary>
            public const byte LINE_DISPLAY = 18;            // DC2 character
            /// <summary>
            /// Default value of the editing pad service signals parameter: 1 (printing terminals).
            /// Simple standard profile, Table 1/X.28.
            /// </summary>
            public const byte EDITING_PAD_SERVICE_SIGNALS = 1; // Printing terminals
            /// <summary>
            /// Default value of the echo mask parameter: 0 (All characters echoed).
            /// </summary>
            public const byte ECHO_MASK = 0;                // All characters echoed
            /// <summary>
            /// Default value of the parity treatment parameter: 0 (No parity checking).
            /// </summary>
            public const byte PARITY_TREATMENT = 0;         // No parity checking
            /// <summary>
            /// Default value of the page wait parameter: 0 (Disabled).
            /// </summary>
            public const byte PAGE_WAIT = 0;                // Disabled
        }

        /// <summary>
        /// The flags that make up the value of parameter 3 (selection of data forwarding character),
        /// X.3 section 3.3 reference 3. The value is the sum of the flags wanted.
        /// </summary>
        public static class DataForwardingFlag
        {
            /// <summary>
            /// Flag 1: alphanumeric characters (A to Z, a to z, 0 to 9).
            /// </summary>
            public const byte ALPHANUMERIC = 1;
            /// <summary>
            /// Flag 2: the character CR.
            /// </summary>
            public const byte CARRIAGE_RETURN = 2;
            /// <summary>
            /// Flag 4: the characters ESC, BEL, ENQ and ACK.
            /// </summary>
            public const byte ESC_BEL_ENQ_ACK = 4;
            /// <summary>
            /// Flag 8: the characters DEL, CAN and DC2.
            /// </summary>
            public const byte DEL_CAN_DC2 = 8;
            /// <summary>
            /// Flag 16: the characters ETX and EOT.
            /// </summary>
            public const byte ETX_EOT = 16;
            /// <summary>
            /// Flag 32: the characters HT, LF, VT and FF.
            /// </summary>
            public const byte HT_LF_VT_FF = 32;
            /// <summary>
            /// Flag 64: all other characters in columns 0 and 1 of International Alphabet No. 5.
            /// </summary>
            public const byte OTHER_COLUMNS_0_1 = 64;
            /// <summary>
            /// Every flag except alphanumerics: all of columns 0 and 1 and DEL (value 126).
            /// This is the value the simple standard profile of Table 1/X.28 sets.
            /// </summary>
            public const byte ALL_CONTROL = 126;
            /// <summary>
            /// Every flag: alphanumerics (1) and all of 2 to 64, the sum 127.
            /// Space and the symbols of columns 2 to 7 of International Alphabet No. 5 are still in no flag.
            /// </summary>
            public const byte ALL_FLAGS = 127;
        }

        /// <summary>
        /// Standard PAD profiles
        /// </summary>
        public static class Profiles
        {
            /// <summary>
            /// Name of the standard profile.
            /// </summary>
            public const string STANDARD = "STD";
            /// <summary>
            /// Name of the transparent profile.
            /// </summary>
            public const string TRANSPARENT = "TRANS";  
            /// <summary>
            /// Name of the simple profile.
            /// </summary>
            public const string SIMPLE = "SIMPLE";
        }

        /// <summary>
        /// Creates the X.3 parameter set.
        /// </summary>
        /// <param name="logger">
        /// Optional diagnostics logger; may be null.
        /// </param>
        public X3(ILogger? logger = null)
        {
            _logger = logger;
            SetDefaultProfile();
        }

        /// <summary>
        /// Set all parameters to default values
        /// </summary>
        public void SetDefaultProfile()
        {
            lock (_parametersLock)
            {
                FillDefaultValues(_parameters);
            }

            _logger?.LogDebug("X.3: Set default parameter profile");
        }

        /// <summary>
        /// Replaces the whole table with a copy taken earlier by <see cref="GetAllParameters"/> (a PAD going back to its
        /// parameters of before a call). The values are copied as they are, without the checks of
        /// <see cref="SetParameter"/>: they were this table's own. Raises <see cref="ParametersChanged"/> once.
        /// </summary>
        /// <param name="values">The copy to put back.</param>
        public void LoadAll(Dictionary<byte, byte> values)
        {
            if (values == null)
            {
                throw new ArgumentNullException(nameof(values));
            }

            // The clear and the refill are one step under the lock: no other thread sees the table half filled.
            lock (_parametersLock)
            {
                FillDefaultValues(_parameters);
                Dictionary<byte, byte>.Enumerator e = values.GetEnumerator();
                while (e.MoveNext())
                {
                    _parameters[e.Current.Key] = e.Current.Value;
                }
            }

            ParametersChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Set predefined parameter profile
        /// </summary>
        /// <param name="profileName">
        /// Profile name (STD, TRANS, SIMPLE)
        /// </param>
        public bool SetProfile(string profileName)
        {
            switch (profileName?.ToUpper())
            {
                case Profiles.STANDARD:
                    SetStandardProfile();
                    break;
                    
                // X.28 (12/97) Table 3: the ITU-T standard profile identifiers are 90 (simple) and 91 (transparent).
                // Until 2026-11-19 only this PAD's own names were taken, so "PROF 90" failed.
                case Profiles.TRANSPARENT:
                case "91":
                    SetTransparentProfile();
                    break;

                case Profiles.SIMPLE:
                case "90":
                    SetSimpleProfile();
                    break;
                    
                default:
                    _logger?.LogWarning("X.3: Unknown profile: {ProfileName}", profileName);
                    return false;
            }
            
            _logger?.LogInformation("X.3: Applied profile {ProfileName}", profileName);
            return true;
        }

        /// <summary>
        /// Set standard terminal profile (default ITU-T X.3 values)
        /// </summary>
        public void SetStandardProfile()
        {
            SetDefaultProfile(); // Standard profile is the default
        }

        /// <summary>
        /// Set the transparent standard profile of Table 1/X.28 (ITU-T X.28, 12/97, page 9).
        /// </summary>
        public void SetTransparentProfile()
        {
            lock (_parametersLock)
            {
                FillTransparentProfile(_parameters);
            }

            _logger?.LogDebug("X.3: Set transparent standard profile (Table 1/X.28)");
        }

        /// <summary>
        /// Set the simple standard profile of Table 1/X.28 (ITU-T X.28, 12/97, page 9).
        /// </summary>
        public void SetSimpleProfile()
        {
            lock (_parametersLock)
            {
                FillSimpleProfile(_parameters);
            }

            _logger?.LogDebug("X.3: Set simple standard profile (Table 1/X.28)");
        }

        /// <summary>
        /// Clear the table and fill it with the default values of parameters 1 to 22.
        /// Both X3 and X3Parameters use this one table, so they cannot disagree.
        /// </summary>
        /// <param name="parameters">
        /// The table to clear and fill.
        /// </param>
        public static void FillDefaultValues(Dictionary<byte, byte> parameters)
        {
            parameters.Clear();
            parameters[ParameterNumber.ESCAPE] = DefaultValue.ESCAPE;
            parameters[ParameterNumber.ECHO] = DefaultValue.ECHO;
            parameters[ParameterNumber.DATA_FORWARDING] = DefaultValue.DATA_FORWARDING;
            parameters[ParameterNumber.IDLE_TIMER] = DefaultValue.IDLE_TIMER;
            parameters[ParameterNumber.ANCILLARY_DEVICE_CONTROL] = DefaultValue.ANCILLARY_DEVICE_CONTROL;
            parameters[ParameterNumber.CONTROL_PAD_SERVICE_SIGNALS] = DefaultValue.CONTROL_PAD_SERVICE_SIGNALS;
            parameters[ParameterNumber.OPERATION_BREAKOUT_PROCEDURE] = DefaultValue.OPERATION_BREAKOUT_PROCEDURE;
            parameters[ParameterNumber.DISCARD_OUTPUT] = DefaultValue.DISCARD_OUTPUT;
            parameters[ParameterNumber.PADDING_AFTER_CR] = DefaultValue.PADDING_AFTER_CR;
            parameters[ParameterNumber.LINE_FOLDING] = DefaultValue.LINE_FOLDING;
            parameters[ParameterNumber.BINARY_SPEED] = DefaultValue.BINARY_SPEED;
            parameters[ParameterNumber.FLOW_CONTROL_X_ON_X_OFF] = DefaultValue.FLOW_CONTROL_X_ON_X_OFF;
            parameters[ParameterNumber.LINE_FEED_INSERTION] = DefaultValue.LINE_FEED_INSERTION;
            parameters[ParameterNumber.PADDING_AFTER_LINE_FEED] = DefaultValue.PADDING_AFTER_LINE_FEED;
            parameters[ParameterNumber.EDITING] = DefaultValue.EDITING;
            parameters[ParameterNumber.CHARACTER_DELETE] = DefaultValue.CHARACTER_DELETE;
            parameters[ParameterNumber.LINE_DELETE] = DefaultValue.LINE_DELETE;
            parameters[ParameterNumber.LINE_DISPLAY] = DefaultValue.LINE_DISPLAY;
            parameters[ParameterNumber.EDITING_PAD_SERVICE_SIGNALS] = DefaultValue.EDITING_PAD_SERVICE_SIGNALS;
            parameters[ParameterNumber.ECHO_MASK] = DefaultValue.ECHO_MASK;
            parameters[ParameterNumber.PARITY_TREATMENT] = DefaultValue.PARITY_TREATMENT;
            parameters[ParameterNumber.PAGE_WAIT] = DefaultValue.PAGE_WAIT;
        }

        /// <summary>
        /// Clear the table and fill it with the transparent standard profile of Table 1/X.28
        /// (ITU-T X.28, 12/97, page 9), parameters 1 to 22.
        /// Parameter 11 is read only (the speed of the terminal, known to the PAD); the table gives no
        /// number for it, so the default 0 is kept.
        /// Parameters 23 to 29 are 0 in both profiles; this class does not carry them.
        /// </summary>
        /// <param name="parameters">
        /// The table to clear and fill.
        /// </param>
        public static void FillTransparentProfile(Dictionary<byte, byte> parameters)
        {
            FillDefaultValues(parameters);
            parameters[ParameterNumber.ESCAPE] = 0;                       // 1: PAD recall not possible
            parameters[ParameterNumber.ECHO] = 0;                         // 2: no echo
            parameters[ParameterNumber.DATA_FORWARDING] = 0;              // 3: no data forwarding signal
            parameters[ParameterNumber.IDLE_TIMER] = 20;                  // 4: one second (20 twentieths)
            parameters[ParameterNumber.ANCILLARY_DEVICE_CONTROL] = 0;     // 5: no use of X-ON and X-OFF
            parameters[ParameterNumber.CONTROL_PAD_SERVICE_SIGNALS] = 0;  // 6: no service signals sent
            parameters[ParameterNumber.OPERATION_BREAKOUT_PROCEDURE] = 2; // 7: reset
            parameters[ParameterNumber.DISCARD_OUTPUT] = 0;               // 8: normal data delivery
            parameters[ParameterNumber.PADDING_AFTER_CR] = 0;             // 9: no padding after CR
            parameters[ParameterNumber.LINE_FOLDING] = 0;                 // 10: no line folding
            parameters[ParameterNumber.FLOW_CONTROL_X_ON_X_OFF] = 0;      // 12: no use of X-ON and X-OFF
            parameters[ParameterNumber.LINE_FEED_INSERTION] = 0;          // 13: no linefeed insertion
            parameters[ParameterNumber.PADDING_AFTER_LINE_FEED] = 0;      // 14: no linefeed padding
            parameters[ParameterNumber.EDITING] = 0;                      // 15: no editing
            parameters[ParameterNumber.CHARACTER_DELETE] = 127;           // 16: DEL
            parameters[ParameterNumber.LINE_DELETE] = 24;                 // 17: CAN
            parameters[ParameterNumber.LINE_DISPLAY] = 18;                // 18: DC2
            parameters[ParameterNumber.EDITING_PAD_SERVICE_SIGNALS] = 1;  // 19: printing terminals
            parameters[ParameterNumber.ECHO_MASK] = 0;                    // 20: echo all characters
            parameters[ParameterNumber.PARITY_TREATMENT] = 0;             // 21: no parity detection or generation
            parameters[ParameterNumber.PAGE_WAIT] = 0;                    // 22: page wait disabled
        }

        /// <summary>
        /// Clear the table and fill it with the simple standard profile of Table 1/X.28
        /// (ITU-T X.28, 12/97, page 9), parameters 1 to 22.
        /// Parameter 11 is read only (the speed of the terminal, known to the PAD); the table gives no
        /// number for it, so the default 0 is kept.
        /// Parameters 23 to 29 are 0 in both profiles; this class does not carry them.
        /// </summary>
        /// <param name="parameters">
        /// The table to clear and fill.
        /// </param>
        public static void FillSimpleProfile(Dictionary<byte, byte> parameters)
        {
            FillTransparentProfile(parameters); // the two profiles agree on every parameter not set below
            parameters[ParameterNumber.ESCAPE] = 1;                       // 1: PAD recall possible (DLE)
            parameters[ParameterNumber.ECHO] = 1;                         // 2: echo
            parameters[ParameterNumber.DATA_FORWARDING] = DataForwardingFlag.ALL_CONTROL; // 3: columns 0 and 1 and DEL (126)
            parameters[ParameterNumber.IDLE_TIMER] = 0;                   // 4: no time-out
            parameters[ParameterNumber.ANCILLARY_DEVICE_CONTROL] = 1;     // 5: use X-ON and X-OFF
            parameters[ParameterNumber.CONTROL_PAD_SERVICE_SIGNALS] = 1;  // 6: service signals are sent
            parameters[ParameterNumber.FLOW_CONTROL_X_ON_X_OFF] = 1;      // 12: use X-ON and X-OFF
        }

        /// <summary>
        /// Get parameter value
        /// </summary>
        /// <param name="parameterNumber">
        /// X.3 parameter number (1-22)
        /// </param>
        /// <returns>
        /// Parameter value or 0 if not found
        /// </returns>
        public byte GetParameter(byte parameterNumber)
        {
            bool found;
            byte value;
            lock (_parametersLock)
            {
                found = _parameters.TryGetValue(parameterNumber, out value);
            }

            if (found)
            {
                _logger?.LogTrace("X.3: Get parameter {ParamNum} = {Value}", parameterNumber, value);
                return value;
            }
            
            _logger?.LogWarning("X.3: Unknown parameter number: {ParamNum}", parameterNumber);
            return 0;
        }

        /// <summary>
        /// Set parameter value with validation
        /// </summary>
        /// <param name="parameterNumber">
        /// X.3 parameter number (1-22)
        /// </param>
        /// <param name="value">
        /// Parameter value
        /// </param>
        /// <returns>
        /// True if successfully set
        /// </returns>
        public bool SetParameter(byte parameterNumber, byte value)
        {
            if (!IsValidParameter(parameterNumber, value))
            {
                _logger?.LogWarning("X.3: Invalid parameter {ParamNum} = {Value}", parameterNumber, value);
                return false;
            }

            byte oldValue;
            lock (_parametersLock)
            {
                _parameters.TryGetValue(parameterNumber, out oldValue);
                _parameters[parameterNumber] = value;
            }
            
            _logger?.LogDebug("X.3: Set parameter {ParamNum}: {OldValue} → {NewValue}", 
                parameterNumber, oldValue, value);
                
            // Fire event to notify listeners that parameters have changed
            ParametersChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }

        /// <summary>
        /// Set multiple parameters at once
        /// </summary>
        /// <param name="parameters">
        /// Dictionary of parameter number/value pairs
        /// </param>
        /// <returns>
        /// Number of parameters successfully set
        /// </returns>
        public int SetParameters(Dictionary<byte, byte> parameters)
        {
            int successCount = 0;
            
            foreach (var kvp in parameters)
            {
                if (SetParameter(kvp.Key, kvp.Value))
                {
                    successCount++;
                }
            }
            
            _logger?.LogDebug("X.3: Set {SuccessCount}/{TotalCount} parameters", 
                successCount, parameters.Count);
            return successCount;
        }

        /// <summary>
        /// Validate parameter number and value according to X.3 standard
        /// </summary>
        /// <param name="parameterNumber">
        /// Parameter number to validate
        /// </param>
        /// <param name="value">
        /// Parameter value to validate
        /// </param>
        /// <returns>
        /// True if valid parameter/value combination
        /// </returns>
        public static bool IsValidParameter(byte parameterNumber, byte value)
        {
            return parameterNumber switch
            {
                // 3.1: 0 not possible, 1 DLE, 32 to 126 a graphic character
                ParameterNumber.ESCAPE => value <= 1 || (value >= 32 && value <= 126),
                // 3.2: 0 no echo, 1 echo, 2 echo all except the forwarding sequence, 32 to 126 scrambled echo character
                ParameterNumber.ECHO => value <= 2 || (value >= 32 && value <= 126),
                ParameterNumber.DATA_FORWARDING => value <= 127, // 3.3: sum of the seven flags
                ParameterNumber.IDLE_TIMER => true, // 3.4: any number 0 to 255
                ParameterNumber.ANCILLARY_DEVICE_CONTROL => value <= 2, // 3.5: 0, 1 or 2
                // 3.6: flags 1, 2, 4, network values 8 to 15, and 16 to 240 in steps of 16 combined with them: 0 to 255
                ParameterNumber.CONTROL_PAD_SERVICE_SIGNALS => true,
                ParameterNumber.OPERATION_BREAKOUT_PROCEDURE => value <= 31, // 3.7: sum of the flags 1, 2, 4, 8, 16
                ParameterNumber.DISCARD_OUTPUT => value <= 1, // 3.8: 0 or 1
                ParameterNumber.PADDING_AFTER_CR => true, // 3.9: any number 0 to 255
                ParameterNumber.LINE_FOLDING => true, // 3.10: 0 to 255
                ParameterNumber.BINARY_SPEED => value <= 19, // 3.11: speed values 0 to 19 (read only for the DTEs)
                ParameterNumber.FLOW_CONTROL_X_ON_X_OFF => value <= 1, // 3.12: 0 or 1
                ParameterNumber.LINE_FEED_INSERTION => value <= 7, // 3.13: sum of the flags 1, 2, 4
                ParameterNumber.PADDING_AFTER_LINE_FEED => true, // 3.14: any number 0 to 255
                ParameterNumber.EDITING => value <= 1, // 3.15: 0 or 1
                ParameterNumber.CHARACTER_DELETE => value <= 130, // 3.16: a character 0 to 127, or 128 to 130 for sequences
                ParameterNumber.LINE_DELETE => value <= 127, // 3.17
                ParameterNumber.LINE_DISPLAY => value <= 127, // 3.18
                // 3.19: 0, 1, 2, 8, or a character 32 to 126
                ParameterNumber.EDITING_PAD_SERVICE_SIGNALS => value <= 2 || value == 8 || (value >= 32 && value <= 126),
                ParameterNumber.ECHO_MASK => true, // 3.20: sum of eight flags, 0 to 255
                ParameterNumber.PARITY_TREATMENT => value <= 7, // 3.21: sum of the flags 1, 2, 4
                ParameterNumber.PAGE_WAIT => true, // 3.22: 0 to 255
                _ => false
            };
        }

        /// <summary>
        /// Get parameter description for display/debugging
        /// </summary>
        /// <param name="parameterNumber">
        /// Parameter number
        /// </param>
        /// <returns>
        /// Human-readable parameter description
        /// </returns>
        public static string GetParameterDescription(byte parameterNumber)
        {
            return parameterNumber switch
            {
                ParameterNumber.ESCAPE => "PAD escape from data transfer mode",
                ParameterNumber.ECHO => "Echo characters back to terminal",
                ParameterNumber.DATA_FORWARDING => "Data forwarding signal characters",
                ParameterNumber.IDLE_TIMER => "Idle timer delay (20ms units)",
                ParameterNumber.ANCILLARY_DEVICE_CONTROL => "Ancillary device control",
                ParameterNumber.CONTROL_PAD_SERVICE_SIGNALS => "Control of PAD service signals",
                ParameterNumber.OPERATION_BREAKOUT_PROCEDURE => "Break handling procedure",
                ParameterNumber.DISCARD_OUTPUT => "Discard output control",
                ParameterNumber.PADDING_AFTER_CR => "Padding characters after CR",
                ParameterNumber.LINE_FOLDING => "Line folding column limit",
                ParameterNumber.BINARY_SPEED => "Binary speed (not used)",
                ParameterNumber.FLOW_CONTROL_X_ON_X_OFF => "Flow control of the PAD (X-ON/X-OFF)",
                ParameterNumber.LINE_FEED_INSERTION => "Auto LF insertion after CR",
                ParameterNumber.PADDING_AFTER_LINE_FEED => "Padding after LF",
                ParameterNumber.EDITING => "Command line editing enable",
                ParameterNumber.CHARACTER_DELETE => "Character delete key",
                ParameterNumber.LINE_DELETE => "Line delete key", 
                ParameterNumber.LINE_DISPLAY => "Line display key",
                ParameterNumber.EDITING_PAD_SERVICE_SIGNALS => "Editing service signals",
                ParameterNumber.ECHO_MASK => "Character echo mask",
                ParameterNumber.PARITY_TREATMENT => "Parity checking mode",
                ParameterNumber.PAGE_WAIT => "Page wait line count",
                _ => "Unknown parameter"
            };
        }

        /// <summary>
        /// Get all parameters as read-only dictionary
        /// </summary>
        /// <returns>
        /// Copy of current parameters
        /// </returns>
        public Dictionary<byte, byte> GetAllParameters()
        {
            lock (_parametersLock)
            {
                return new Dictionary<byte, byte>(_parameters);
            }
        }

        /// <summary>
        /// Get parameters for specific numbers
        /// </summary>
        /// <param name="parameterNumbers">
        /// List of parameter numbers to retrieve
        /// </param>
        /// <returns>
        /// Dictionary of requested parameters
        /// </returns>
        public Dictionary<byte, byte> GetParameters(IEnumerable<byte> parameterNumbers)
        {
            var result = new Dictionary<byte, byte>();
            
            foreach (byte paramNum in parameterNumbers)
            {
                bool found;
                byte value;
                lock (_parametersLock)
                {
                    found = _parameters.TryGetValue(paramNum, out value);
                }

                if (found)
                {
                    result[paramNum] = value;
                }
            }
            
            return result;
        }

        /// <summary>
        /// Check if parameter affects character processing
        /// </summary>
        /// <param name="parameterNumber">
        /// Parameter number to check
        /// </param>
        /// <returns>
        /// True if parameter affects character handling
        /// </returns>
        public static bool IsCharacterProcessingParameter(byte parameterNumber)
        {
            return parameterNumber switch
            {
                ParameterNumber.ECHO or
                ParameterNumber.DATA_FORWARDING or
                ParameterNumber.EDITING or
                ParameterNumber.CHARACTER_DELETE or
                ParameterNumber.LINE_DELETE or
                ParameterNumber.LINE_DISPLAY or
                ParameterNumber.ECHO_MASK => true,
                _ => false
            };
        }

        /// <summary>
        /// Check if parameter affects data forwarding
        /// </summary>
        /// <param name="parameterNumber">
        /// Parameter number to check
        /// </param>
        /// <returns>
        /// True if parameter affects when data is forwarded
        /// </returns>
        public static bool IsForwardingParameter(byte parameterNumber)
        {
            return parameterNumber switch
            {
                ParameterNumber.DATA_FORWARDING or
                ParameterNumber.IDLE_TIMER => true,
                _ => false
            };
        }

        /// <summary>
        /// Create a copy of this parameter set
        /// </summary>
        /// <returns>
        /// New X3 instance with same parameters
        /// </returns>
        public X3 Clone()
        {
            var clone = new X3(_logger);
            Dictionary<byte, byte> copy = GetAllParameters();
            clone._parameters.Clear();
            Dictionary<byte, byte>.Enumerator e = copy.GetEnumerator();
            while (e.MoveNext())
            {
                clone._parameters[e.Current.Key] = e.Current.Value;
            }
            return clone;
        }

        /// <summary>
        /// Reset specific parameters to default values
        /// </summary>
        /// <param name="parameterNumbers">
        /// Parameters to reset
        /// </param>
        public void ResetParameters(IEnumerable<byte> parameterNumbers)
        {
            var defaults = new X3();
            int resetCount = 0;
            
            foreach (byte paramNum in parameterNumbers)
            {
                lock (_parametersLock)
                {
                    if (_parameters.ContainsKey(paramNum))
                    {
                        _parameters[paramNum] = defaults.GetParameter(paramNum);
                        resetCount++;
                    }
                }
            }
            
            _logger?.LogDebug("X.3: Reset {Count} parameters to defaults", resetCount);
        }

        /// <summary>
        /// Get parameters summary for display
        /// </summary>
        /// <returns>
        /// Formatted parameter summary
        /// </returns>
        public override string ToString()
        {
            var defaults = new X3();
            var nonDefaultParams = new List<KeyValuePair<byte, byte>>();
            foreach (var kvp in GetAllParameters())
            {
                if (kvp.Value != defaults.GetParameter(kvp.Key))
                {
                    nonDefaultParams.Add(kvp);
                }
            }

            if (nonDefaultParams.Count == 0)
                return "X.3 Parameters: All defaults";

            var paramStrings = new List<string>();
            for (int i = 0; i < nonDefaultParams.Count; i++)
            {
                paramStrings.Add($"{nonDefaultParams[i].Key}:{nonDefaultParams[i].Value}");
            }
            return $"X.3 Parameters: {string.Join(", ", paramStrings)}";
        }

        /// <summary>
        /// True when parameter 20 (echo mask, X.3 3.20) or its notes say a typed character is not echoed.
        /// </summary>
        /// <param name="c">
        /// The character the terminal sent.
        /// </param>
        /// <param name="isEditingCharacter">
        /// True when the character is doing an editing function of parameter 16, 17 or 18 with editing on (Note 6: value
        /// 64 "does not apply if editing is not enabled").
        /// </param>
        /// <param name="parameter">
        /// Reads a parameter by its number.
        /// </param>
        /// <returns>
        /// True when the character is not to be echoed.
        /// </returns>
        /// <remarks>
        /// Moved here 2026-11-21 from <c>X28.IsEchoMasked</c> so the PAD and <c>TadServer</c> share one reading of the
        /// clause (TadServer had its own stand-in that echoed only printable characters when any bit was set). "A
        /// character need only be specified by a single value of parameter 20 in order for it not to be echoed" (Note 4).
        /// </remarks>
        public static bool IsEchoMasked(char c, bool isEditingCharacter, Func<byte, byte> parameter)
        {
            ArgumentNullException.ThrowIfNull(parameter);

            // Note 2: "If parameter 5, 12 or 22 is set to a non-zero value, then X-ON and X-OFF are not echoed."
            if ((c == (char)0x11 || c == (char)0x13)
                && (parameter(ParameterNumber.ANCILLARY_DEVICE_CONTROL) != 0
                    || parameter(ParameterNumber.FLOW_CONTROL_X_ON_X_OFF) != 0
                    || parameter(ParameterNumber.PAGE_WAIT) != 0))
            {
                return true;
            }

            byte mask = parameter(ParameterNumber.ECHO_MASK);
            if (mask == 0)
            {
                return false;
            }

            // 64: "no echo of editing characters as designated by parameters 16, 17 and 18".
            if ((mask & 64) != 0 && isEditingCharacter)
            {
                return true;
            }

            switch (c)
            {
                case '\r':
                    return (mask & 1) != 0;   // "no echo of character CR"
                case '\n':
                    return (mask & 2) != 0;   // "no echo of character LF"
                case (char)0x0B:
                case '\t':
                case (char)0x0C:
                    return (mask & 4) != 0;   // "no echo of characters VT, HT, FF"
                case (char)0x07:
                case (char)0x08:
                    return (mask & 8) != 0;   // "no echo of characters BEL, BS"
                case (char)0x1B:
                case (char)0x05:
                    return (mask & 16) != 0;  // "no echo of characters ESC, ENQ"
                case (char)0x06:
                case (char)0x15:
                case (char)0x02:
                case (char)0x01:
                case (char)0x04:
                case (char)0x17:
                case (char)0x03:
                    return (mask & 32) != 0;  // "no echo of characters ACK, NAK, STX, SOH, EOT, ETB, ETX"
            }

            // 128: "no echo of all other characters in columns 0 and 1 of IA5 not mentioned above, and the character DEL".
            if (c < (char)0x20 || c == (char)0x7F)
            {
                return (mask & 128) != 0;
            }

            return false;
        }

        /// <summary>
        /// The number of padding characters after the CR LF that ends a PAD service signal (the format effector).
        /// </summary>
        /// <remarks>
        /// X.28 3.5.2: the CR LF is "followed by, when parameter 9 is set to 0, two padding characters if the start-stop
        /// mode DTE operates at a data rate of 110 bit/s and four padding characters if the start-stop mode DTE operates
        /// at 200 bit/s, 300 bit/s, 1200 bit/s, 75/1200 bit/s or 2400 bit/s. If parameter 9 is not set to 0, then the
        /// number of padding characters transmitted after the character 0/10 (LF) will be equal to the current value of
        /// that parameter." The speed is parameter 11 (X.3 3.11: 0 = 110, 8 = 200, 2 = 300, 3 = 1200, 11 = 75/1200,
        /// 12 = 2400). 3.5.2 names no padding for any other speed, so there is none. Added 2026-11-21 (RetroIO BUGS.md);
        /// before that no service signal was padded.
        /// </remarks>
        /// <returns>
        /// The count; the padding character is NUL (X.28 3.5.20).
        /// </returns>
        public int ServiceSignalPadding()
        {
            byte padAfterCr = GetParameter(ParameterNumber.PADDING_AFTER_CR);
            if (padAfterCr != 0)
            {
                return padAfterCr;
            }

            byte speed = GetParameter(ParameterNumber.BINARY_SPEED);
            if (speed == 0)
            {
                return 2;
            }

            if (speed == 8 || speed == 2 || speed == 3 || speed == 11 || speed == 12)
            {
                return 4;
            }

            return 0;
        }

        /// <summary>
        /// Process outgoing text according to X.3 parameters
        /// </summary>
        /// <param name="text">
        /// Text to process
        /// </param>
        /// <returns>
        /// Processed text
        /// </returns>
        /// <remarks>
        /// This is text going from the terminal side to the host. Of parameter 13 (X.3 (03/00) 3.13) only value 2 is
        /// about this direction: "insert linefeed after each carriage return in the data stream from the start-stop mode
        /// DTE". Padding (parameters 9 and 14) is for the stream TO the terminal (X.3 3.9, 3.14) and is not added here.
        /// Until 2026-11-18 any non-zero parameter 13 added an LF here and parameters 9 and 14 added padding for the host.
        /// </remarks>
        public string ProcessOutgoingText(string text)
        {
            bool insertLf = (GetParameter(ParameterNumber.LINE_FEED_INSERTION) & 2) != 0;
            var processed = new StringBuilder(text.Length * 2);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                processed.Append(c);
                if (c == '\r' && insertLf)
                {
                    processed.Append('\n');
                }
            }

            return processed.ToString();
        }

        /// <summary>
        /// Process incoming text according to X.3 parameters
        /// </summary>
        /// <param name="text">
        /// Text to process
        /// </param>
        /// <returns>
        /// Processed text
        /// </returns>
        /// <remarks>
        /// This is the host's data on its way to the terminal. Parameters 2 and 20 (echo, echo mask) are about the echo of
        /// what the terminal TYPES (X.3 3.2, 3.20; X.28 4.10) and do not touch it; until 2026-11-18 a non-zero echo mask
        /// here threw away every control character the host sent, CR and LF included. Parameter 13 value 1: "insert
        /// linefeed after each carriage return in the data stream to the start-stop DTE" (X.3 3.13).
        /// <para><b>Padding</b></para>
        /// Parameter 9: "the number of padding characters to be generated by the PAD after a carriage return character is
        /// transmitted to the start-stop mode DTE" (X.3 3.9). Parameter 14: the same after a linefeed, in the data
        /// transfer state (X.3 3.14). The padding character is NUL (X.28 3.5.20). A linefeed inserted by parameter 13 is
        /// a linefeed transmitted to the terminal too, so parameter 14 pads it; the CR's padding goes straight after the
        /// CR, before the inserted linefeed. That order is our reading of 3.9 ("after a carriage return"); the text does
        /// not give the order for this case. Until 2026-11-21 no padding was sent (RetroIO BUGS.md item 44).
        /// </remarks>
        public string ProcessIncomingText(string text)
        {
            bool insertLf = (GetParameter(ParameterNumber.LINE_FEED_INSERTION) & 1) != 0;
            int padCr = GetParameter(ParameterNumber.PADDING_AFTER_CR);
            int padLf = GetParameter(ParameterNumber.PADDING_AFTER_LINE_FEED);
            if (!insertLf && padCr == 0 && padLf == 0)
            {
                return text;
            }

            var processed = new StringBuilder(text.Length * 2);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                processed.Append(c);
                if (c == '\r')
                {
                    processed.Append('\0', padCr);
                    if (insertLf)
                    {
                        processed.Append('\n');
                        processed.Append('\0', padLf);
                    }
                }
                else if (c == '\n')
                {
                    processed.Append('\0', padLf);
                }
            }

            return processed.ToString();
        }
    }
}