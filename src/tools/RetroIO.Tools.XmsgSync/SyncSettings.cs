//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

using RetroIO.Protocols.Xmsg.Api;

namespace RetroIO.Tools.XmsgSync
{
    /// <summary>
    /// The program's settings: from the settings file, then the command line on top.
    /// </summary>
    /// <remarks>
    /// <para><b>Secrets never on the command line</b></para>
    /// The RetroServer password, the token and the SINTRAN passwords come only from the settings file or, for the
    /// password, the environment variable <see cref="PasswordVariable"/>: a command line shows in the process list. None
    /// of them is ever written to the console or a log.
    /// </remarks>
    public sealed class SyncSettings
    {
        /// <summary>
        /// The environment variable that may hold the RetroServer password instead of the settings file.
        /// </summary>
        public const string PasswordVariable = "XMSG_SYNC_PASSWORD";

        /// <summary>
        /// The settings file's name next to the program, used when <c>--config</c> is not given.
        /// </summary>
        public const string DefaultFileName = "xmsg-sync.json";

        /// <summary>
        /// Gets or sets the node's program port: <c>http://127.0.0.1:5011</c> on the same computer, or
        /// <c>https://server:5011</c> for RetroServer elsewhere (its setting PluginTlsEnabled).
        /// </summary>
        public string Server { get; set; } = "http://127.0.0.1:5011";

        /// <summary>
        /// Gets or sets the SHA-256 thumbprint (64 hex digits) the node's certificate must have, so a self-signed one
        /// works; empty to accept only a certificate this computer trusts. RetroServer logs its thumbprint at start.
        /// </summary>
        public string? Pin { get; set; }

        /// <summary>
        /// Gets or sets the program token RetroServer is configured with, or empty.
        /// </summary>
        public string? Token { get; set; }

        /// <summary>
        /// Gets or sets the RetroServer user to log in as; needed from another computer.
        /// </summary>
        public string? User { get; set; }

        /// <summary>
        /// Gets or sets the RetroServer user's password. Also read from <see cref="PasswordVariable"/>.
        /// </summary>
        public string? Password { get; set; }

        /// <summary>
        /// Gets or sets the SINTRAN machine's name as the node knows it, such as <c>D100</c>.
        /// </summary>
        public string Machine { get; set; } = "D100";

        /// <summary>
        /// Gets or sets the SINTRAN user whose directory files go to and come from. <c>SYSTEM</c> by default, as the
        /// old sync daemon.
        /// </summary>
        public string SintranUser { get; set; } = "SYSTEM";

        /// <summary>
        /// Gets or sets the SINTRAN password per user: plain text, an already folded <c>0xNNNN</c>, or empty for a user
        /// with none (the old <c>sync-credentials.txt</c>). A user missing here goes with no password.
        /// </summary>
        public Dictionary<string, string>? SintranPasswords { get; set; }

        /// <summary>
        /// Gets or sets the folder <c>sync</c> watches.
        /// </summary>
        public string? Folder { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether <see cref="Folder"/> is a root of user folders.
        /// </summary>
        public bool Root { get; set; }

        /// <summary>
        /// Gets or sets where <c>sync</c> takes fetch requests (<c>NAME.req</c>), or empty for none.
        /// </summary>
        public string? PullFolder { get; set; }

        /// <summary>
        /// Gets or sets where the ledger of carried files is kept; empty for the settings file's folder.
        /// </summary>
        public string? StateFolder { get; set; }

        /// <summary>
        /// Gets or sets how long a file must stop changing before <c>sync</c> sends it. 3 s, as the old daemon.
        /// </summary>
        public int QuietSeconds { get; set; } = 3;

        /// <summary>
        /// Gets or sets how often <c>sync</c> reads the folder. 5 s, as the old daemon.
        /// </summary>
        public int ScanSeconds { get; set; } = 5;

        /// <summary>
        /// Gets or sets how long one transfer may take. 240 s, as xmsgrunner's <c>--transfer-timeout</c>.
        /// </summary>
        public int TimeoutSeconds { get; set; } = 240;

        /// <summary>
        /// Gets or sets the folder the settings file was read from, for the default state folder.
        /// </summary>
        internal string SettingsFolder { get; set; } = AppContext.BaseDirectory;

        /// <summary>
        /// Reads a settings file; a missing file gives the defaults.
        /// </summary>
        /// <param name="path">
        /// The file.
        /// </param>
        /// <returns>
        /// The settings.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="path"/> is null.
        /// </exception>
        /// <exception cref="JsonException">
        /// Thrown when the file is not valid.
        /// </exception>
        public static SyncSettings Load(string path)
        {
            if (path == null)
            {
                throw new ArgumentNullException(nameof(path));
            }

            SyncSettings settings = new SyncSettings();
            if (File.Exists(path))
            {
                SyncSettings? read = JsonSerializer.Deserialize<SyncSettings>(File.ReadAllText(path));
                if (read != null)
                {
                    settings = read;
                }
            }

            settings.SettingsFolder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? AppContext.BaseDirectory;
            if (string.IsNullOrEmpty(settings.Password))
            {
                settings.Password = Environment.GetEnvironmentVariable(PasswordVariable);
            }

            return settings;
        }

        /// <summary>
        /// Gets the state folder in force.
        /// </summary>
        /// <returns>
        /// <see cref="StateFolder"/>, or the settings file's folder.
        /// </returns>
        public string GetStateFolder()
        {
            return string.IsNullOrEmpty(StateFolder) ? SettingsFolder : StateFolder;
        }

        /// <summary>
        /// Folds the SINTRAN passwords into the words the wire carries, upper-case user names as keys.
        /// </summary>
        /// <returns>
        /// The words.
        /// </returns>
        /// <remarks>
        /// SINTRAN folds a password to one word, <c>acc = ROL16(acc,3) + toupper(c)</c>, and sends only that
        /// (<c>SintranPassword.Encode</c>); a <c>0xNNNN</c> value is taken as already folded, as the old
        /// <c>SyncCredentials</c> did.
        /// </remarks>
        public Dictionary<string, ushort> FoldSintranPasswords()
        {
            Dictionary<string, ushort> words = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
            if (SintranPasswords == null)
            {
                return words;
            }

            Dictionary<string, string>.Enumerator each = SintranPasswords.GetEnumerator();
            while (each.MoveNext())
            {
                KeyValuePair<string, string> pair = each.Current;
                words[pair.Key.ToUpperInvariant()] = Fold(pair.Value ?? string.Empty);
            }

            return words;
        }

        /// <summary>
        /// Says where the program connects, without any secret, for the first line it prints.
        /// </summary>
        /// <returns>
        /// The line.
        /// </returns>
        public string Describe()
        {
            return "node " + Server
                + (string.IsNullOrEmpty(Pin) ? string.Empty : " (certificate pinned)")
                + (string.IsNullOrEmpty(User) ? string.Empty : " as " + User)
                + ", machine " + Machine + ", SINTRAN user " + SintranUser;
        }

        private static ushort Fold(string secret)
        {
            if (secret.Length == 0)
            {
                return 0;
            }

            if (secret.Length > 2 && secret[0] == '0' && (secret[1] == 'x' || secret[1] == 'X'))
            {
                ushort already;
                if (ushort.TryParse(secret.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out already))
                {
                    return already;
                }
            }

            return SintranPassword.Encode(secret);
        }
    }
}
