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
using System.Threading;
using System.Threading.Tasks;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Protocols.Xmsg.Hosting.FileSources
{
    /// <summary>
    /// The COSMOS kind: the SINTRAN machines reachable over one XMSG link, browsed with the COSMOS
    /// file server (<c>*FA-SERVER</c>) on each.
    /// </summary>
    /// <remarks>
    /// <para><b>How to open one</b></para>
    /// <para>
    /// Set <see cref="LinkSettings"/> to the values of the central COSMOS link setting
    /// (<see cref="CosmosLinkSettings.Options"/>), then call <see cref="OpenAsync"/> with the
    /// connection options: the user to log in as (default <c>SYSTEM</c>) and its password (default
    /// none). Add the kind to a registry with <see cref="CosmosFileSourceKinds.AddTo"/>.
    /// </para>
    /// <para><b>Layout</b></para>
    /// <para>
    /// <c>/</c> lists the machines the nearest machine's name table names as systems (the rows
    /// <c>LIST-NAMES</c> shows with port word 1). <c>/D100</c> lists the files of the user logged
    /// in on D100, named <c>NAME:TYPE</c>; COSMOS gives no way to list a machine's users (see
    /// FILE-SOURCES.md, item 2c), so the user is chosen by logging in, not by a folder.
    /// </para>
    /// <para><b>Logging in as another user on one machine</b></para>
    /// <para>
    /// The connection's user and password apply to every machine. To use another user on ONE
    /// machine, call <see cref="CosmosFileSource.SetLogin"/> on the open source; the next operation
    /// on that machine logs in with it. That was chosen over opening a second connection because
    /// all COSMOS connections share the one link, and a second connection would only be a second
    /// name for it. A refused login fails with <see cref="FileSourceError.LoginRefused"/>, so a
    /// program asks for a user and password and calls <see cref="CosmosFileSource.SetLogin"/>.
    /// </para>
    /// <para><b>One link, shared</b></para>
    /// <para>
    /// Every source opened from this kind uses the same link. Opening a second source with the same
    /// link settings shares it; with different settings it is refused while the first is open.
    /// </para>
    /// </remarks>
    public sealed class CosmosFileSourceKind : ISharedSettingsKind, IStatefulKind
    {
        private static readonly TimeSpan LinkUpTimeout = TimeSpan.FromSeconds(30);

        private static readonly OptionDescription[] s_options =
        {
            ConnectionSettings.User("SYSTEM"),
            ConnectionSettings.Password(),
        };

        private readonly object _gate = new object();
        private CosmosLink? _link;
        private int _users;

        /// <inheritdoc/>
        public string Id => "cosmos";

        /// <inheritdoc/>
        public string Name => "COSMOS (SINTRAN machines over XMSG)";

        /// <inheritdoc/>
        public string Description => "The Norsk Data SINTRAN machines reachable over the COSMOS link set in the COSMOS link settings: list, read, write and delete files. Nothing is encrypted.";

        /// <inheritdoc/>
        public FileSourceGroup Group => FileSourceGroup.Server;

        /// <inheritdoc/>
        public bool OfferInFileManager => true;

        /// <inheritdoc/>
        public IReadOnlyList<OptionDescription> ConnectionOptions => s_options;

        /// <summary>
        /// Gets or sets the values of the central COSMOS link setting, by
        /// <see cref="CosmosLinkSettings.Options"/> id.
        /// </summary>
        public IReadOnlyDictionary<string, string> LinkSettings { get; set; } = new Dictionary<string, string>();

        /// <inheritdoc/>
        public string SharedSettingsName => "COSMOS link";

        /// <inheritdoc/>
        public string SharedSettingsDescription => "How this computer reaches the SINTRAN machines: its own system number and one link, HDLC or Ethernet. Every COSMOS connection uses it.";

        /// <inheritdoc/>
        public IReadOnlyList<OptionDescription> SharedSettingsOptions => CosmosLinkSettings.Options;

        /// <inheritdoc/>
        public string? CheckSharedSettings(IReadOnlyDictionary<string, string> values)
        {
            try
            {
                CosmosLinkSettings.Resolve(values);
                return null;
            }
            catch (FileSourceException e)
            {
                return e.Message;
            }
        }

        /// <inheritdoc/>
        public void ApplySharedSettings(IReadOnlyDictionary<string, string> values)
        {
            // Checked here, so a bad value is refused when it is given and not at the next open.
            CosmosLinkSettings.Resolve(values);
            LinkSettings = new Dictionary<string, string>(values, System.StringComparer.Ordinal);
        }

        /// <summary>
        /// Gets or sets the folder for the link's datagram count per machine, or null for a
        /// <c>RetroIO/cosmos/system-number</c> folder in the user's local application data.
        /// </summary>
        public string? StateFolder { get; set; }

        /// <summary>
        /// Gets or sets where the link's log lines go, or null.
        /// </summary>
        public XmsgLogHandler? Log { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether an HDLC link logs every LAPB frame to
        /// <see cref="Log"/>, both directions, with N(S) and N(R). For reading a stall afterwards.
        /// </summary>
        public bool LogLapbFrames { get; set; }

        /// <summary>
        /// Gets or sets how a serial port is opened for the serial HDLC link, or null for the real
        /// ports of this computer. Tests set it to an in-memory stream.
        /// </summary>
        public SerialPortOpener? SerialPortOpener { get; set; }

        /// <inheritdoc/>
        public async Task<IFileSource> OpenAsync(IReadOnlyDictionary<string, string> options, CancellationToken cancellationToken = default)
        {
            Dictionary<string, string> v = ConnectionSettings.Resolve(s_options, options);
            CosmosLinkConfig config = CosmosLinkSettings.Resolve(LinkSettings);
            CosmosLink link = await AcquireAsync(config, cancellationToken).ConfigureAwait(false);
            return new CosmosFileSource(link, v[ConnectionSettings.UserId], v[ConnectionSettings.PasswordId], () => Release(link));
        }

        private async Task<CosmosLink> AcquireAsync(CosmosLinkConfig config, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (_link != null)
                {
                    if (_link.Config != config)
                    {
                        throw new FileSourceException(FileSourceError.InvalidValue, "/", "A COSMOS link with other settings is open; close its connections first.");
                    }

                    _users++;
                    return _link;
                }
            }

            string folder = StateFolder ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RetroIO",
                "cosmos",
                config.System.ToString(CultureInfo.InvariantCulture));
            CosmosLink opened;
            try
            {
                opened = await CosmosLink.OpenAsync(config, folder, Log, LinkUpTimeout, cancellationToken, SerialPortOpener, LogLapbFrames).ConfigureAwait(false);
            }
            catch (Exception e) when (e is System.Net.Sockets.SocketException || e is TimeoutException || e is IOException || e is InvalidOperationException || e is UnauthorizedAccessException)
            {
                throw new FileSourceException(FileSourceError.Protocol, "/", "The COSMOS link did not come up: " + e.Message, null, e);
            }

            lock (_gate)
            {
                if (_link == null)
                {
                    _link = opened;
                    _users = 1;
                    return opened;
                }
            }

            // Another open won the race; use its link.
            opened.Dispose();
            return await AcquireAsync(config, cancellationToken).ConfigureAwait(false);
        }

        private void Release(CosmosLink link)
        {
            bool close = false;
            lock (_gate)
            {
                if (_link == link)
                {
                    _users--;
                    if (_users == 0)
                    {
                        _link = null;
                        close = true;
                    }
                }
            }

            if (close)
            {
                link.Dispose();
            }
        }
    }

    /// <summary>
    /// The source kinds this package brings.
    /// </summary>
    public static class CosmosFileSourceKinds
    {
        /// <summary>
        /// Adds the COSMOS kind to a registry.
        /// </summary>
        /// <param name="registry">
        /// The registry.
        /// </param>
        /// <returns>
        /// The kind that was added, so the program can set its <see cref="CosmosFileSourceKind.LinkSettings"/>.
        /// </returns>
        public static CosmosFileSourceKind AddTo(FileSourceKindRegistry registry)
        {
            ArgumentNullException.ThrowIfNull(registry);
            CosmosFileSourceKind kind = new CosmosFileSourceKind();
            registry.Add(kind);
            return kind;
        }
    }
}
