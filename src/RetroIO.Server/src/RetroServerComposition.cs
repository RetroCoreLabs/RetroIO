//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.IO;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RetroIO.Management.Api;
using RetroIO.Management.Api.Services;
using RetroIO.Protocols.DriveWire.Server;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Protocols.Tnfs.Server;
using RetroIO.Protocols.Xmsg.Hub.Server;
using RetroIO.Protocols.Xmsg.Plugins.Server;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;

namespace RetroIO.Server;

/// <summary>
/// The single composition point for a RetroFS server.
/// </summary>
/// <remarks>
/// This is the whole server in one call. It exists so that every host is a thin shell: a console
/// app, a Windows service and a web app all register exactly the same services and therefore
/// behave identically. Before this, RetroServer.exe, the management API and RetroServeUI each
/// composed their own partial version, which is how the three of them ended up disagreeing about
/// what "the server" even was.
/// </remarks>
public static class RetroServerComposition
{
    /// <summary>
    /// Registers the protocol servers, identity, security, the filesystem backend and the
    /// management API.
    /// </summary>
    /// <param name="services">
    /// Service collection to add to.
    /// </param>
    /// <param name="configuration">
    /// Host configuration. Command-line and appsettings keys under <c>Tnfs:</c>, <c>Econet:</c> and
    /// <c>DriveWire:</c> override the saved protocol configuration files.
    /// </param>
    /// <param name="loggingBuilder">
    /// Host logging builder, so the management API can attach its in-memory log buffer and the
    /// Logs endpoints return this process's own log.
    /// </param>
    /// <param name="options">
    /// What to switch on. Null means the full server.
    /// </param>
    /// <returns>
    /// The same collection, for chaining.
    /// </returns>
    public static IServiceCollection AddRetroServer(
        this IServiceCollection services,
        IConfiguration configuration,
        ILoggingBuilder loggingBuilder,
        RetroServerOptions? options = null)
    {
        RetroServerOptions opts = options ?? new RetroServerOptions();

        string retroFsPath = RetroServerHostingExtensions.EnsureRetroFsDataPath();

        // Each module's settings notices (a file written, an old file moved on) go into that module's own log, never the
        // console: kept here until the module's log is there (ProtocolServerSwitchRegistration.Wrap).
        SettingsNotices tnfsNotices = new SettingsNotices();
        SettingsNotices econetNotices = new SettingsNotices();
        SettingsNotices driveWireNotices = new SettingsNotices();
        SettingsNotices hubNotices = new SettingsNotices();
        SettingsNotices dialUpNotices = new SettingsNotices();
        SettingsNotices x25Notices = new SettingsNotices();
        SettingsNotices nodeNotices = new SettingsNotices();

        TnfsServerConfiguration tnfsConfig =
            AtSetup(() => ProtocolConfigurationLoader.LoadTnfsConfiguration(retroFsPath, configuration, tnfsNotices), TnfsServerConfiguration.GetDefault, c => c.Enabled = true, out bool tnfsReadable);
        EconetServerConfiguration econetConfig =
            AtSetup(() => ProtocolConfigurationLoader.LoadEconetConfiguration(retroFsPath, configuration, econetNotices), EconetServerConfiguration.GetDefault, c => c.Enabled = true, out bool econetReadable);

        // The one list of mounted volumes while RetroServer runs (mounts.json): the management API saves through it and
        // every server made from a volume is told at once (Ronny, 2026-12-26: no restart).
        RetroIO.Server.Hosting.MountRegistry mountRegistry =
            RetroIO.Server.Hosting.MountRegistry.Registered(services, Path.Combine(retroFsPath, "mounts.json"));

        services.AddRetroIdentity(retroFsPath);
        services.AddRetroSecurity(retroFsPath);
        services.AddRetroFileSystemBackend(configuration, retroFsPath);

        // The storage's one root (FileSystem:Root), with the shared layout under it. Each server uses it
        // unless its own root is given on the command line or in appsettings.json (Tnfs:RootDirectory,
        // Econet:RootDirectory), or, for the COSMOS file server, its own single store is set. Empty:
        // every server keeps its own root, as before. The saved roots in tnfs-config.json and
        // econet-config.json are used only when FileSystem:Root is empty.
        RetroIO.Storage.Core.StorageFolderSettings? sharedFolders = FindInstance<RetroIO.Storage.Core.StorageFolderSettings>(services);
        string? layoutRoot = sharedFolders != null && sharedFolders.UsesLayout() ? sharedFolders.Root!.Trim() : null;
        bool tnfsOnLayout = layoutRoot != null && string.IsNullOrEmpty(configuration["Tnfs:RootDirectory"]);
        bool econetOnLayout = layoutRoot != null && string.IsNullOrEmpty(configuration["Econet:RootDirectory"])
            && (econetConfig.Discs == null || econetConfig.Discs.Count == 0);
        if (tnfsOnLayout)
        {
            tnfsConfig.RootDirectory = layoutRoot!;
        }

        if (econetOnLayout)
        {
            econetConfig.RootDirectory = layoutRoot!;
        }

        // The slot the shared storage is put in when the container makes it. Started first, so the
        // storage is made before any server takes a call.
        services.AddHostedService(sp => new SharedStorageStart(sp.GetRequiredService<RetroIO.Server.Core.FileSystem.IFileSystemBackend>()));

        // The on/off switch of each protocol server (Ronny, 2026-12-03): the host code switch below (RetroServerOptions)
        // decides whether a protocol is part of this process at all; Enabled in the protocol's config decides whether it
        // runs. A protocol that is part of the process is always registered, and its switch starts it only when Enabled
        // is on, so the admin tool can start and stop it later without restarting RetroServer.
        ProtocolServerSwitches switches = new ProtocolServerSwitches();
        services.AddSingleton(switches);
        int firstIndex;

        // The host switch (code) puts TNFS in the process; Enabled in tnfs-config.json (the admin page) makes it run.
        if (opts.EnableTnfs)
        {
            firstIndex = services.Count;
            // The module reads tnfs-config.json again at each start (with the command-line overrides of the loader),
            // so changed ports, listen addresses and mount rules are used at the next start or Restart.
            services.AddTnfsServer(
                o => CopyTnfsOptions(tnfsConfig, tnfsOnLayout, o),
                () =>
                {
                    TnfsServerOptions now = new TnfsServerOptions();
                    CopyTnfsOptions(ProtocolConfigurationLoader.LoadTnfsConfiguration(retroFsPath, configuration, tnfsNotices), tnfsOnLayout, now);
                    return now;
                });
            ProtocolServerSwitchRegistration.Wrap(
                services, switches, firstIndex, ProtocolServerSwitches.Tnfs, tnfsConfig.Enabled, retroFsPath,
                ProtocolConfigurationLoader.TnfsConfigurationFileName, TnfsServerConfiguration.GetDefault,
                c => c.Enabled, (c, on) => c.Enabled = on, tnfsNotices,
                    sp => sp.GetRequiredService<TnfsServerStatistics>().Telemetry);

            // Its metrics and log, for the management API (api/v1/telemetry).
            services.AddSingleton<RetroIO.Telemetry.ITelemetrySource>(sp => sp.GetRequiredService<TnfsServerStatistics>().Telemetry);

            // Every line its classes log is kept in that log too, next to the metrics.
            services.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider>(
                sp => new RetroIO.Telemetry.TelemetryLoggerProvider("RetroIO.Protocols.Tnfs.Server", sp.GetRequiredService<TnfsServerStatistics>().Telemetry));

            if (opts.PrintBanners && tnfsReadable && tnfsConfig.Enabled)
            {
                ServerHostingBanners.PrintTnfsConfiguration(tnfsConfig);
            }
        }

        // The host switch (code) puts Econet in the process; Enabled in econet-config.json (the admin page) makes it run.
        if (opts.EnableEconet)
        {
            // Every part of the Econet file server is made at each start from econet-config.json as read then (with the
            // command-line overrides of the loader), so a Restart uses the settings saved since, discs included. When
            // the settings list Discs[], each is served as its own VFS mount (composite backend), opened for that run
            // and closed at its stop; otherwise the run serves the shared single-root backend.
            RetroIO.Storage.Core.StorageFolderRegistry econetFolderRegistry = EconetVfsDiscs.RegisteredFolderRegistry(services);
            RetroIO.Server.Hosting.ServedStorages econetServed = EconetVfsDiscs.RegisteredServedStorages(services);
            string econetCache = Path.Combine(retroFsPath, "econet-vfs-cache");
            firstIndex = services.Count;
            services.AddEconetFileServer(sp =>
            {
                EconetServerConfiguration now = ProtocolConfigurationLoader.LoadEconetConfiguration(retroFsPath, configuration, econetNotices);
                bool onLayout = layoutRoot != null && string.IsNullOrEmpty(configuration["Econet:RootDirectory"])
                    && (now.Discs == null || now.Discs.Count == 0);
                if (onLayout)
                {
                    now.RootDirectory = layoutRoot!;
                }

                EconetFileServerOptions o = new EconetFileServerOptions();
                CopyEconetOptions(now, onLayout, o);
                EconetDiscStates states = sp.GetRequiredService<EconetDiscStates>();
                return new EconetRunSettings(o, () =>
                {
                    if (now.Discs != null && now.Discs.Count != 0)
                    {
                        return EconetVfsDiscs.OpenForRun(
                            now, econetCache, mountRegistry, econetFolderRegistry, econetServed,
                            RetroServerHostingExtensions.FriendsOf(sp), states,
                            sp.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>().CreateLogger("RetroIO.Protocols.Econet.Discs"));
                    }

                    // One root: no disc list, nothing to report on a disc row.
                    states.Set(Array.Empty<EconetDiscState>(), string.Empty);
                    RetroIO.Server.Core.FileSystem.IFileSystemBackend shared = sp.GetRequiredService<RetroIO.Server.Core.FileSystem.IFileSystemBackend>();
                    RetroIO.Server.Core.FileSystem.IFileSystemBackend backend = onLayout
                        ? new RetroIO.Server.Core.FileSystem.SharedAreaFileSystemBackend(shared, o.RootDirectory, EconetFileServerExtensions.SharedFolderName, RetroIO.Server.Core.FileSystem.StorageLayout.SharedArea)
                        : shared;
                    return new EconetFileServerBackend(backend, null, null);
                });
            });
            ProtocolServerSwitchRegistration.Wrap(
                services, switches, firstIndex, ProtocolServerSwitches.Econet, econetConfig.Enabled, retroFsPath,
                ProtocolConfigurationLoader.EconetConfigurationFileName, EconetServerConfiguration.GetDefault,
                c => c.Enabled, (c, on) => c.Enabled = on, econetNotices,
                    sp => sp.GetRequiredService<EconetServerStatistics>().Telemetry);

            // Its metrics and log, for the management API (api/v1/telemetry).
            services.AddSingleton<RetroIO.Telemetry.ITelemetrySource>(sp => sp.GetRequiredService<EconetServerStatistics>().Telemetry);

            // Every line its classes log is kept in that log too, next to the metrics.
            services.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider>(
                sp => new RetroIO.Telemetry.TelemetryLoggerProvider("RetroIO.Protocols.Econet", sp.GetRequiredService<EconetServerStatistics>().Telemetry));

            if (opts.PrintBanners && econetReadable && econetConfig.Enabled)
            {
                ServerHostingBanners.PrintEconetConfiguration(econetConfig);
            }
        }

        if (opts.EnableDriveWire)
        {
            DriveWireServerConfiguration driveWireConfig =
                AtSetup(() => ProtocolConfigurationLoader.LoadDriveWireConfiguration(retroFsPath, configuration, driveWireNotices), DriveWireServerConfiguration.GetDefault, c => c.Enabled = true, out bool driveWireReadable);

            // Always registered; Enabled in drivewire-config.json makes it run (see the switches above).
            {
                firstIndex = services.Count;
                // The module reads drivewire-config.json again at each start (with the command-line overrides and the
                // old-file move of the loader), so a saved change is used at the next start or Restart.
                services.AddDriveWireServer(
                    o => CopyDriveWireOptions(driveWireConfig, o),
                    () =>
                    {
                        DriveWireServerOptions now = new DriveWireServerOptions();
                        CopyDriveWireOptions(ProtocolConfigurationLoader.LoadDriveWireConfiguration(retroFsPath, configuration, driveWireNotices), now);
                        return now;
                    });
                ProtocolServerSwitchRegistration.Wrap(
                    services, switches, firstIndex, ProtocolServerSwitches.DriveWire, driveWireConfig.Enabled, retroFsPath,
                    ProtocolConfigurationLoader.DriveWireConfigurationFileName, DriveWireServerConfiguration.GetDefault,
                    c => c.Enabled, (c, on) => c.Enabled = on, driveWireNotices,
                    sp => sp.GetRequiredService<DriveWireServerService>().Telemetry);

                // Its metrics and log, for the management API (api/v1/telemetry).
                services.AddSingleton<RetroIO.Telemetry.ITelemetrySource>(sp => sp.GetRequiredService<DriveWireServerService>().Telemetry);
                // The per-session lines are kept in its log too. Only the session class: the service's own
                // lines already go into the log through its telemetry, and would be kept twice. The service
                // is looked up on the first kept line, not here: it takes a logger itself, and asking
                // for it here looped for ever (2026-11-23).
                services.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider>(sp => new RetroIO.Telemetry.TelemetryLoggerProvider(
                    typeof(RetroIO.Protocols.DriveWire.Server.DriveWireSession).FullName!,
                    () => sp.GetRequiredService<DriveWireServerService>().Telemetry));

                if (opts.PrintBanners && driveWireReadable && driveWireConfig.Enabled)
                {
                    ServerHostingBanners.PrintDriveWireConfiguration(driveWireConfig);
                }
            }
        }

        if (opts.EnableXmsgHub)
        {
            XmsgHubServerConfiguration hubConfig =
                AtSetup(() => ProtocolConfigurationLoader.LoadXmsgHubConfiguration(retroFsPath, configuration, hubNotices), XmsgHubServerConfiguration.GetDefault, c => c.Enabled = true, out bool hubReadable);

            // Always registered; Enabled in xmsghub-config.json makes it run (see the switches above).
            {
                firstIndex = services.Count;
                services.AddXmsgHub(o =>
                {
                    // Read again at every start of the hub (AddXmsgHub calls this each time), so a Restart uses the
                    // settings saved since. The command-line overrides are part of the loader.
                    XmsgHubServerConfiguration hubNow =
                        ProtocolConfigurationLoader.LoadXmsgHubConfiguration(retroFsPath, configuration, hubNotices);
                    o.Port = hubNow.Port;
                    o.BindAddress = hubNow.BindAddress;
                    o.Uplink = hubNow.Uplink;
                    o.UplinkLoginUser = hubNow.UplinkLoginUser;
                    o.UplinkLoginPassword = hubNow.UplinkLoginPassword;
                    o.TlsEnabled = hubNow.TlsEnabled;
                    o.TlsPort = hubNow.TlsPort;
                    o.TlsBindAddress = hubNow.TlsBindAddress;
                    o.TlsCertificatePath = hubNow.TlsCertificatePath;
                    o.TlsCertificatePassword = hubNow.TlsCertificatePassword;

                    // A member on the TLS port from another computer logs in with RetroServer's own users: password AND
                    // the right "may join the Ethernet hub" (C6, Ronny 2026-12-12: the hub carries any Ethernet
                    // traffic, XMSG and NDIX TCP/IP, so it is not the XMSG console right). A good password without the
                    // right is answered "not allowed". With no user store the TLS port may only listen on loopback (the
                    // hub says so at start).
                    RetroIO.Identity.IRetroIDP? hubUsers = FindInstance<RetroIO.Identity.IRetroIDP>(services);
                    if (hubUsers != null)
                    {
                        o.LoginAnswerCheck = (string user, string password) =>
                            HubAnswerFor(RetroIO.Identity.RetroRights.CheckLoginAsync(
                                hubUsers, user, password, RetroIO.Identity.RetroRight.EthernetHub)
                                .AsTask().GetAwaiter().GetResult());
                    }

                    o.CaptureFile = hubNow.CaptureFile;
                    o.FrameBufferSize = hubNow.FrameBufferSize;
                    o.LogBufferSize = hubNow.LogBufferSize;
                    o.StatusIntervalSeconds = hubNow.StatusIntervalSeconds;
                },
                // The buffers are sized once, from the settings read at registration.
                new RetroIO.Protocols.Xmsg.Hub.Server.XmsgHubOptions { FrameBufferSize = hubConfig.FrameBufferSize, LogBufferSize = hubConfig.LogBufferSize });
                ProtocolServerSwitchRegistration.Wrap(
                    services, switches, firstIndex, ProtocolServerSwitches.XmsgHub, hubConfig.Enabled, retroFsPath,
                    ProtocolConfigurationLoader.XmsgHubConfigurationFileName, XmsgHubServerConfiguration.GetDefault,
                    c => c.Enabled, (c, on) => c.Enabled = on, hubNotices,
                    sp => sp.GetRequiredService<RetroIO.Protocols.Xmsg.Hub.Server.XmsgHubService>().Telemetry);

                // Its metrics and log, for the management API (api/v1/telemetry).
                services.AddSingleton<RetroIO.Telemetry.ITelemetrySource>(
                    sp => sp.GetRequiredService<RetroIO.Protocols.Xmsg.Hub.Server.XmsgHubService>().Telemetry);

                if (opts.PrintBanners && hubReadable && hubConfig.Enabled)
                {
                    ServerHostingBanners.PrintXmsgHubConfiguration(hubConfig);
                }
            }
        }

        if (opts.EnableDialUp)
        {
            DialUpServerConfiguration dialUpConfig =
                AtSetup(() => ProtocolConfigurationLoader.LoadDialUpConfiguration(retroFsPath, configuration, dialUpNotices), DialUpServerConfiguration.GetDefault, c => c.Enabled = true, out bool dialUpReadable);

            // Always registered; Enabled in dialup-config.json makes it run (see the switches above).
            {
                firstIndex = services.Count;
                services.AddSingleton(dialUpConfig);

                // The module reads dialup-config.json again at each start (with the command-line overrides of the
                // loader), so a saved change is used at the next start or Restart.
                services.AddSingleton(sp => new RetroIO.Server.DialUp.DialUpHostedService(
                    () => ProtocolConfigurationLoader.LoadDialUpConfiguration(retroFsPath, configuration, dialUpNotices),
                    sp.GetRequiredService<RetroIO.Identity.IRetroIDP>(),
                    sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<RetroIO.Server.DialUp.DialUpHostedService>>()));
                services.AddHostedService(sp => sp.GetRequiredService<RetroIO.Server.DialUp.DialUpHostedService>());
                ProtocolServerSwitchRegistration.Wrap(
                    services, switches, firstIndex, ProtocolServerSwitches.DialUp, dialUpConfig.Enabled, retroFsPath,
                    ProtocolConfigurationLoader.DialUpConfigurationFileName, DialUpServerConfiguration.GetDefault,
                    c => c.Enabled, (c, on) => c.Enabled = on, dialUpNotices,
                    sp => sp.GetRequiredService<RetroIO.Server.DialUp.DialUpHostedService>().Server.Telemetry);
                // Its metrics and log, for the management API (api/v1/telemetry).
                services.AddSingleton<RetroIO.Telemetry.ITelemetrySource>(
                    sp => sp.GetRequiredService<RetroIO.Server.DialUp.DialUpHostedService>().Server.Telemetry);
            }
        }

        if (opts.EnableX25Switch)
        {
            X25SwitchServerConfiguration x25Config =
                AtSetup(() => ProtocolConfigurationLoader.LoadX25SwitchConfiguration(retroFsPath, configuration, x25Notices), X25SwitchServerConfiguration.GetDefault, c => c.Enabled = true, out bool x25Readable);

            // Always registered; Enabled in x25switch-config.json makes it run (see the switches above).
            {
                firstIndex = services.Count;
                string switchDataFolder = retroFsPath;
                services.AddSingleton(sp => new RetroIO.Server.X25.X25SwitchHostedService(
                    // Read again on every start: RetroAdmin saves the file and restarts the switch alone.
                    () => ProtocolConfigurationLoader.LoadX25SwitchConfiguration(switchDataFolder, configuration, x25Notices),
                    switchDataFolder,
                    sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<RetroIO.Server.X25.X25SwitchHostedService>>()));
                services.AddHostedService(sp => sp.GetRequiredService<RetroIO.Server.X25.X25SwitchHostedService>());
                ProtocolServerSwitchRegistration.Wrap(
                    services, switches, firstIndex, ProtocolServerSwitches.X25Switch, x25Config.Enabled, retroFsPath,
                    ProtocolConfigurationLoader.X25SwitchConfigurationFileName, X25SwitchServerConfiguration.GetDefault,
                    c => c.Enabled, (c, on) => c.Enabled = on, x25Notices,
                    sp => sp.GetRequiredService<RetroIO.Server.X25.X25SwitchHostedService>().Telemetry);
                // Its metrics and log, for the management API (api/v1/telemetry) and RetroAdmin.
                services.AddSingleton<RetroIO.Telemetry.ITelemetrySource>(
                    sp => sp.GetRequiredService<RetroIO.Server.X25.X25SwitchHostedService>().Telemetry);
            }
        }

        if (opts.EnableXmsgNode)
        {
            XmsgNodeServerConfiguration nodeConfig =
                AtSetup(() => ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(retroFsPath, configuration, nodeNotices), XmsgNodeServerConfiguration.GetDefault, c => c.Enabled = true, out bool nodeReadable);

            // Always registered; Enabled in xmsgnode-config.json makes it run (see the switches above).
            {
                // The file server's files: built here, where the storage settings are resolved (a folder,
                // TNFS, or a mounts.json volume - the same rules as the Econet discs). A setting that
                // cannot be used is reported and the node starts WITHOUT the file server, never with a
                // different folder than the one asked for.
                //
                // The packs are made by a slot when first asked for while FileServerEnabled is on, not here: the file
                // server can be switched on while RetroServer runs (2026-12-25, the "ND disk packs" page said it was
                // off until a restart). The management API and the node ask the slot each time. What the make needs
                // from the registrations is looked up here, once, while the registrations are still being added.
                RetroIO.Identity.IRetroIDP? idp = FindInstance<RetroIO.Identity.IRetroIDP>(services);
                RetroIO.Storage.Core.StorageFolderRegistry folderRegistry =
                    RetroIO.Server.Hosting.EconetVfsDiscs.RegisteredFolderRegistry(services);
                RetroIO.Server.Hosting.ServedStorages servedStorages = RetroIO.Server.Hosting.EconetVfsDiscs.RegisteredServedStorages(services);
                RetroIO.Server.Core.FileSystem.FileSystemBackendSlot? backendSlot =
                    layoutRoot == null ? null : FindInstance<RetroIO.Server.Core.FileSystem.FileSystemBackendSlot>(services);
                RetroIO.Server.Hosting.CosmosFileServerMountUser? cosmosMounts = null;
                RetroIO.Server.Hosting.CosmosPackHostSlot? packSlotMade = null;
                RetroIO.Server.Hosting.CosmosPackHostSlot packSlot = new RetroIO.Server.Hosting.CosmosPackHostSlot(
                    () => ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(retroFsPath, configuration, nodeNotices).FileServerEnabled,
                    (out IDisposable? extra) => BuildCosmosPacks(
                        ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(retroFsPath, configuration, nodeNotices),
                        retroFsPath, idp, folderRegistry, servedStorages, backendSlot, layoutRoot, mountRegistry, cosmosMounts!,
                        problem => packSlotMade!.SetProblem(problem), out extra));
                packSlotMade = packSlot;
                // The file server's own store made from a mounts.json volume moves with the volume while RetroServer runs.
                cosmosMounts = new RetroIO.Server.Hosting.CosmosFileServerMountUser(
                    packSlot,
                    () => ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(retroFsPath, configuration, nodeNotices),
                    Path.Combine(retroFsPath, "xmsg", "fa-cache"),
                    folderRegistry,
                    idp == null ? null : new RetroIO.Server.Hosting.RetroIdpFileFriendDirectory(idp),
                    servedStorages);
                mountRegistry.AddUser(cosmosMounts);
                // Made by a factory so the container closes the slot, and with it the packs, at shutdown.
                services.AddSingleton(_ => packSlot);

                firstIndex = services.Count;
                services.AddXmsgNode(o =>
                {
                    // Read again at every start of the node (AddXmsgNode calls this each time): settings saved in
                    // RetroAdmin while RetroServer runs apply at the next switch-on, without a restart.
                    XmsgNodeServerConfiguration saved = ProtocolConfigurationLoader.LoadXmsgNodeConfiguration(retroFsPath, configuration, nodeNotices);
                    o.FilePacksSource = () => packSlot.Packs;
                    o.FilePacksProblem = () => packSlot.Problem;
                    // A number outside 1..65535 is left at zero, which the node refuses with a log line.
                    o.SystemNumber = saved.SystemNumber > 0 && saved.SystemNumber <= ushort.MaxValue
                        ? (ushort)saved.SystemNumber : (ushort)0;
                    o.PeerSystemNumber = saved.PeerSystemNumber > 0 && saved.PeerSystemNumber <= ushort.MaxValue
                        ? (ushort)saved.PeerSystemNumber : (ushort)0;
                    o.Ethernet = saved.Ethernet;
                    // The three link switches, any number on: several paths to the one peer. The
                    // way over TCP is passed as written; the node refuses a value it does not know,
                    // with a log line, rather than picking one.
                    o.EthernetEnabled = saved.EthernetEnabled == true;
                    o.HdlcTcpEnabled = saved.HdlcTcpEnabled == true;
                    o.HdlcTcpMode = saved.HdlcTcpMode;
                    o.HdlcSerialEnabled = saved.HdlcSerialEnabled == true;
                    o.HdlcHost = saved.HdlcHost;
                    o.HdlcPort = saved.HdlcPort;
                    o.HdlcMaxLines = saved.HdlcMaxLines;
                    o.HdlcIdleSeconds = saved.HdlcIdleSeconds;
                    o.HdlcAnnounceRestart = saved.HdlcAnnounceRestart;
                    o.ReachedThrough = saved.ReachedThrough ?? string.Empty;
                    o.RemoteNames = saved.RemoteNames ?? string.Empty;
                    o.HdlcLinks = saved.HdlcLinks ?? string.Empty;
                    o.HdlcBindAddress = saved.HdlcBindAddress;
                    o.HdlcLoginUser = saved.HdlcLoginUser;
                    o.HdlcLoginPassword = saved.HdlcLoginPassword;
                    o.TlsCertificatePath = saved.TlsCertificatePath;
                    o.TlsCertificatePassword = saved.TlsCertificatePassword;
                    o.PluginTlsEnabled = saved.ProgramTlsEnabled;
                    o.SerialPort = saved.SerialPort;
                    o.SerialSpeed = saved.SerialSpeed;

                    // The frame log: off unless asked for; a relative or empty path is in the state folder.
                    o.FrameLogEnabled = saved.FrameLogEnabled;
                    o.FrameLogPath = saved.FrameLogPath;
                    o.FrameLogMaxBytes = saved.FrameLogMaxBytes;
                    o.FrameLogFiles = saved.FrameLogFiles;
                    o.PluginBindAddress = saved.ProgramBindAddress;
                    o.PluginPort = saved.ProgramPort;
                    o.ProgramToken = saved.ProgramToken;

                    // The login console checks RetroServer's own users; with no user store it is not started.
                    o.ConsolePort = saved.ConsolePort;
                    o.ConsoleBindAddress = saved.ConsoleBindAddress;
                    o.ConsoleMaxUsers = saved.ConsoleMaxUsers;
                    RetroIO.Identity.IRetroIDP? consoleUsers = FindInstance<RetroIO.Identity.IRetroIDP>(services);
                    if (consoleUsers != null)
                    {
                        // Password AND the console right (Ronny 2026-12-08: off until granted).
                        o.ConsoleLogin = (string user, string password) =>
                            RetroIO.Identity.RetroRights.CanLogInAsync(
                                consoleUsers, user, password, RetroIO.Identity.RetroRight.XmsgConsole)
                                .AsTask().GetAwaiter().GetResult();
                    }

                    // A level name that is not one of RetroServer's own is reported and the default kept,
                    // never guessed at.
                    Microsoft.Extensions.Logging.LogLevel programLevel;
                    if (Enum.TryParse(saved.ProgramLogMinimum, true, out programLevel)
                        && Enum.IsDefined(programLevel))
                    {
                        o.ProgramLogMinimum = programLevel;
                    }
                    else
                    {
                        o.SettingsWarnings.Add($"ProgramLogMinimum '{saved.ProgramLogMinimum}' is not a log level "
                            + "(Trace, Debug, Information, Warning, Error, Critical, None); Information is used.");
                    }
                    o.Motd = saved.Motd;
                    // The node's sequence and seed state lives under the data folder, never beside the exe.
                    o.StateDirectory = System.IO.Path.Combine(retroFsPath, "xmsg");
                });
                ProtocolServerSwitchRegistration.Wrap(
                    services, switches, firstIndex, ProtocolServerSwitches.XmsgNode, nodeConfig.Enabled, retroFsPath,
                    ProtocolConfigurationLoader.XmsgNodeConfigurationFileName, XmsgNodeServerConfiguration.GetDefault,
                    c => c.Enabled, (c, on) => c.Enabled = on, nodeNotices,
                    sp => sp.GetRequiredService<RetroIO.Protocols.Xmsg.Plugins.Server.XmsgNodeService>().Telemetry);

                // Its metrics and log, for the management API (api/v1/telemetry).
                services.AddSingleton<RetroIO.Telemetry.ITelemetrySource>(
                    sp => sp.GetRequiredService<RetroIO.Protocols.Xmsg.Plugins.Server.XmsgNodeService>().Telemetry);

                if (opts.PrintBanners && nodeConfig.Enabled)
                {
                    ServerHostingBanners.PrintXmsgNodeConfiguration(nodeConfig);
                }
            }
        }

        if (opts.EnableManagementApi)
        {
            // Added LAST so the protocol servers' own registrations win where they overlap --
            // notably IFileSystemBackend, which AddRetroManagementApi only supplies as a fallback.
            services.AddRetroManagementApi(loggingBuilder, opts.MaxLogEntries, opts.EnableSwagger);
        }

        return services;
    }

    /// <summary>
    /// Adds the middleware the server's HTTP surface needs, when the management API is enabled.
    /// </summary>
    /// <param name="app">
    /// The host's application builder.
    /// </param>
    /// <param name="options">
    /// The same options passed to <see cref="AddRetroServer"/>.
    /// </param>
    /// <returns>
    /// The same builder, for chaining.
    /// </returns>
    public static IApplicationBuilder UseRetroServer(
        this IApplicationBuilder app,
        RetroServerOptions? options = null)
    {
        RetroServerOptions opts = options ?? new RetroServerOptions();

        if (opts.EnableManagementApi)
        {
            app.UseRetroManagementApi(opts.EnableSwagger);
        }

        return app;
    }

    /// <summary>
    /// Maps the management API routes, when it was registered.
    /// </summary>
    /// <param name="endpoints">
    /// Endpoint route builder from the host.
    /// </param>
    /// <param name="options">
    /// The same options passed to <see cref="AddRetroServer"/>.
    /// </param>
    /// <returns>
    /// The same builder, for chaining.
    /// </returns>
    /// <remarks>
    /// The protocol servers need no mapping: they are hosted services listening on their own
    /// sockets, not HTTP endpoints.
    /// </remarks>
    public static IEndpointRouteBuilder MapRetroServer(
        this IEndpointRouteBuilder endpoints,
        RetroServerOptions? options = null)
    {
        RetroServerOptions opts = options ?? new RetroServerOptions();

        if (opts.EnableManagementApi)
        {
            endpoints.MapRetroManagementApi();
        }

        return endpoints;
    }

    /// <summary>
    /// Turns a login verdict into the hub's answer code.
    /// </summary>
    /// <param name="verdict">
    /// What the user check found.
    /// </param>
    /// <returns>
    /// The answer code (HubLogin.Accepted, WrongNameOrPassword or NotAllowed).
    /// </returns>
    internal static byte HubAnswerFor(RetroIO.Identity.RetroLoginVerdict verdict)
    {
        return verdict switch
        {
            RetroIO.Identity.RetroLoginVerdict.Accepted => RetroIO.Protocols.Xmsg.Hub.HubLogin.Accepted,
            RetroIO.Identity.RetroLoginVerdict.NotAllowed => RetroIO.Protocols.Xmsg.Hub.HubLogin.NotAllowed,
            _ => RetroIO.Protocols.Xmsg.Hub.HubLogin.WrongNameOrPassword,
        };
    }

    /// <summary>
    /// Copies the Econet settings from its settings file into the server's settings.
    /// </summary>
    /// <param name="config">
    /// The settings as loaded from econet-config.json, command-line overrides included.
    /// </param>
    /// <param name="onLayout">
    /// True when the root is the storage's shared layout, served as one disc.
    /// </param>
    /// <param name="o">
    /// The server's settings to fill.
    /// </param>
    private static void CopyEconetOptions(EconetServerConfiguration config, bool onLayout, EconetFileServerOptions o)
    {
        o.RootDirectory = config.RootDirectory;
        o.DiscName = config.DiscName;
        o.RootIsOneDisc = onLayout;
        o.VersionString = config.VersionString;
        o.UdpPort = config.UdpPort;
        o.Net = config.Net;
        o.Station = config.Station;
        o.AunStationOctetIndex = config.AunStationOctetIndex;
        o.EnableUdp = config.EnableUdp;
        o.DefaultWireProfile = config.WireProfile;
        o.RemoteManagement = config.RemoteManagement;
        o.WireProfileOverrides = config.ToWireProfileOverrides();
    }

    // The settings read while the modules are registered: what decides whether a module's first start runs, the
    // banner, and the registration-time parts. A file that is there but cannot be read must not stop RetroServer (the
    // other modules and the admin tool still run), and must not let the module run on defaults: the parts are made
    // from the defaults and the switch is put ON, so the first start runs, reads the file again, fails with the reason
    // in the file's own words, and the admin tool shows that module as Failed. Nothing runs on these defaults, and no
    // banner is printed for them.
    private static T AtSetup<T>(Func<T> load, Func<T> defaults, Action<T> switchOn, out bool readable)
        where T : class
    {
        readable = true;
        try
        {
            return load();
        }
        catch (SettingsFileException)
        {
            readable = false;
            T config = defaults();
            switchOn(config);
            return config;
        }
    }
    /// <summary>
    /// Copies the TNFS settings from its settings file into the server's settings.
    /// </summary>
    /// <param name="config">
    /// The settings as loaded from tnfs-config.json, command-line overrides included.
    /// </param>
    /// <param name="onLayout">
    /// True when TNFS serves the storage layout's folders (set once at RetroServer's start).
    /// </param>
    /// <param name="o">
    /// The server's settings to fill.
    /// </param>
    private static void CopyTnfsOptions(TnfsServerConfiguration config, bool onLayout, TnfsServerOptions o)
    {
        o.RootDirectory = config.RootDirectory;
        o.UdpPort = config.UdpPort;
        o.TcpPort = config.TcpPort;
        o.EnableUdp = config.EnableUdp;
        o.EnableTcp = config.EnableTcp;
        o.UdpBindAddresses = config.UdpBindAddresses.ToArray();
        o.TcpBindAddresses = config.TcpBindAddresses.ToArray();
        o.MaxTcpConnections = config.MaxTcpConnections;
        o.MaxSessions = config.MaxSessions;
        o.MaxSessionsPerIP = config.MaxSessionsPerIP;
        o.SessionTimeoutSeconds = config.SessionTimeoutSeconds;
        o.AllowedAddresses = config.AllowedAddresses;
        o.AllowAnonymous = config.AllowAnonymous;
        o.UseStorageLayout = onLayout;
    }

    /// <summary>
    /// Copies the DriveWire settings from its settings file into the server's settings.
    /// </summary>
    /// <param name="config">
    /// The settings as loaded from drivewire-config.json, command-line overrides included.
    /// </param>
    /// <param name="o">
    /// The server's settings to fill.
    /// </param>
    private static void CopyDriveWireOptions(DriveWireServerConfiguration config, DriveWireServerOptions o)
    {
        o.Port = config.Port;
        o.BindAddress = config.BindAddress;
        o.TransactionTimeoutMilliseconds = config.TransactionTimeoutMilliseconds;
        o.NamedObjectDirectory = config.NamedObjectDirectory;
        o.PrintDirectory = config.PrintDirectory;
        for (int i = 0; i < config.Drives.Count; i++)
        {
            DriveWireDriveConfiguration drive = config.Drives[i];
            o.Drives.Add(new DriveWireDriveOptions { Drive = drive.Drive, Path = drive.Path, ReadOnly = drive.ReadOnly });
        }
    }

    /// <summary>
    /// Finds a service that was registered as a ready-made object, before the container is built.
    /// </summary>
    /// <typeparam name="T">
    /// The service type.
    /// </typeparam>
    /// <param name="services">
    /// The registrations so far.
    /// </param>
    /// <returns>
    /// The last object registered for the type, or null when there is none.
    /// </returns>
    private static T? FindInstance<T>(IServiceCollection services)
        where T : class
    {
        T? found = null;
        for (int i = 0; i < services.Count; i++)
        {
            ServiceDescriptor d = services[i];
            if (d.ServiceType == typeof(T) && !d.IsKeyedService && d.ImplementationInstance is T instance)
            {
                found = instance;
            }
        }

        return found;
    }

    /// <summary>
    /// Makes the COSMOS file server's packs and the host the management tool changes them through, from the XMSG node
    /// settings as they are now. Called by <see cref="RetroIO.Server.Hosting.CosmosPackHostSlot"/> the first time the
    /// packs are asked for while the file server is switched on.
    /// </summary>
    /// <param name="nodeConfig">
    /// The XMSG node settings, read just now.
    /// </param>
    /// <param name="retroFsPath">
    /// The data folder.
    /// </param>
    /// <param name="idp">
    /// The shared user store, or null when there is none.
    /// </param>
    /// <param name="folderRegistry">
    /// The settings objects of the storage folders, which the rights check reads.
    /// </param>
    /// <param name="servedStorages">
    /// The storages being served, which a store made from a mounts.json volume is put in.
    /// </param>
    /// <param name="backendSlot">
    /// The shared storage of the folder layout, or null when the layout is not used.
    /// </param>
    /// <param name="layoutRoot">
    /// The root of the folder layout, or null when it is not used.
    /// </param>
    /// <param name="mountRegistry">
    /// The list of mounted volumes, read for a store made from a volume.
    /// </param>
    /// <param name="mountUser">
    /// Told which volume the store was made from, so a change of that volume moves the store.
    /// </param>
    /// <param name="reportProblem">
    /// Told why no packs were made, in plain words; the XMSG node logs it.
    /// </param>
    /// <param name="extra">
    /// The file server's own file source, to close at shutdown, or null.
    /// </param>
    /// <returns>
    /// The pack host, or null when the settings cannot be used; the reason is written to the console.
    /// </returns>
    /// <remarks>
    /// A setting that cannot be used is reported and the file server stays off, never served from a different folder
    /// than the one asked for.
    /// </remarks>
    private static RetroIO.Server.Hosting.CosmosPackHost? BuildCosmosPacks(
        XmsgNodeServerConfiguration nodeConfig,
        string retroFsPath,
        RetroIO.Identity.IRetroIDP? idp,
        RetroIO.Storage.Core.StorageFolderRegistry folderRegistry,
        RetroIO.Server.Hosting.ServedStorages servedStorages,
        RetroIO.Server.Core.FileSystem.FileSystemBackendSlot? backendSlot,
        string? layoutRoot,
        RetroIO.Server.Hosting.MountRegistry mountRegistry,
        RetroIO.Server.Hosting.CosmosFileServerMountUser mountUser,
        Action<string> reportProblem,
        out IDisposable? extra)
    {
        extra = null;
        System.Net.Http.HttpClient? archiveHttp = null;
        if (!nodeConfig.FileServerEnabled)
        {
            return null;
        }

        try
        {
            // A fresh install sets no storage for the file server at all: no mount, no folder, no packs, and no shared
            // folder layout. It then serves the "cosmos" folder in the data folder, made here when missing, so the file
            // server switched on really serves something (Ronny, 2026-12-25: switched on in RetroAdmin, "ND disk packs"
            // stayed empty). The setting itself stays empty, so the folder follows the data folder.
            if (XmsgFileServerStore.HasNoStorage(nodeConfig) && string.IsNullOrWhiteSpace(layoutRoot))
            {
                string folder = Path.Combine(retroFsPath, XmsgNodeServerConfiguration.DefaultFileServerFolder);
                Directory.CreateDirectory(folder);
                nodeConfig.FileServerProvider = "native";
                nodeConfig.FileServerUri = folder;
            }

            IReadOnlyList<RetroIO.Storage.Core.UnifiedMountEntry>? registry =
                string.IsNullOrEmpty(nodeConfig.FileServerMountRef)
                    ? null
                    : mountRegistry.Load().Mounts;
            string? mountId = string.IsNullOrEmpty(nodeConfig.FileServerMountRef)
                ? null
                : RetroIO.Storage.Core.StorageFolderRegistry.MountId(nodeConfig.FileServerMountRef);
            RetroIO.Server.Core.FileSystem.RightsCheckingFileSystemBackend[] openingsBefore = mountId == null
                ? Array.Empty<RetroIO.Server.Core.FileSystem.RightsCheckingFileSystemBackend>()
                : servedStorages.Openings(mountId);
            // A pack with security on asks the shared user store whether a user exists.
            Func<string, bool>? userExists = idp == null
                ? null
                : name => idp.GetUserByUsernameAsync(name).AsTask().GetAwaiter().GetResult() != null;
            // Packs taken from the Norsk Data archive by MD5 are downloaded into the image cache.
            // The client is always made, so the management tool can search the archive; it
            // reads nothing until it is asked.
            string faCache = Path.Combine(retroFsPath, "xmsg", "fa-cache");
            RetroIO.Server.Hosting.ImageCache imageCache = new RetroIO.Server.Hosting.ImageCache(
                XmsgFileServerStore.ImageCacheFolder(nodeConfig, faCache));
            // Made here and closed again when no packs come of it: the make is tried again each second while the file
            // server is on, and each try that failed used to leave one HttpClient (and its connections) behind.
            archiveHttp = new System.Net.Http.HttpClient();
            RetroIO.Server.Hosting.NdArchiveClient archive = new RetroIO.Server.Hosting.NdArchiveClient(archiveHttp, imageCache);

            List<RetroIO.Server.Hosting.CosmosPackOrigin> origins = new List<RetroIO.Server.Hosting.CosmosPackOrigin>();
            // A store made from a mounts.json volume has the rights check in front of it, reading
            // the volume's settings object that the management API saves into.
            RetroIO.Storage.Core.IFileFriendDirectory? friends = idp == null
                ? null
                : new RetroIO.Server.Hosting.RetroIdpFileFriendDirectory(idp);
            // The single store made from a mounts.json volume is put in the served storages, so the
            // management API changes its rights through this opening and the running server sees them.
            RetroIO.Protocols.Xmsg.Ndfs.FaPackSet? filePacks = XmsgFileServerStore.BuildPacks(
                nodeConfig, faCache, registry, userExists, archive, origins, folderRegistry, friends,
                servedStorages, backendSlot, layoutRoot, out IDisposable? fileSource);
            // The file source is closed at shutdown, by the slot.
            extra = fileSource;
            if (filePacks == null)
            {
                // Null means the file server is off (XmsgFileServerStore.BuildPacks): nothing failed, nothing to report.
                archiveHttp.Dispose();
                return null;
            }

            // Which volume the single store came from, and what it put in the served storages, so a change of that
            // volume moves the store (CosmosFileServerMountUser).
            List<RetroIO.Server.Core.FileSystem.RightsCheckingFileSystemBackend> openingsAdded =
                new List<RetroIO.Server.Core.FileSystem.RightsCheckingFileSystemBackend>();
            if (mountId != null)
            {
                RetroIO.Server.Core.FileSystem.RightsCheckingFileSystemBackend[] openingsAfter = servedStorages.Openings(mountId);
                for (int i = 0; i < openingsAfter.Length; i++)
                {
                    if (Array.IndexOf(openingsBefore, openingsAfter[i]) < 0)
                    {
                        openingsAdded.Add(openingsAfter[i]);
                    }
                }
            }

            mountUser.Built(nodeConfig.FileServerMountRef, openingsAdded.ToArray());

            if (idp != null)
            {
                // A pack with security on checks the SINTRAN password word stored beside the hash.
                filePacks.PasswordWordOf = name => idp.GetUserByUsernameAsync(name).AsTask().GetAwaiter().GetResult()?.SintranPasswordWord;
                // ...and the file server right (Ronny 2026-12-08: secured packs only, off until granted).
                filePacks.MayUseFileServer = name =>
                {
                    RetroIO.Identity.RetroUser? user = idp.GetUserByUsernameAsync(name).AsTask().GetAwaiter().GetResult();
                    return user != null && RetroIO.Identity.RetroRights.Has(
                        user,
                        idp.GetUserGroupsAsync(user.UserId).AsTask().GetAwaiter().GetResult(),
                        RetroIO.Identity.RetroRight.XmsgFileServer);
                };
                // The rights check judges the logged-in user with its groups and administrator standing
                // from the shared user store, as the Econet server makes its caller.
                filePacks.CallerOf = name =>
                {
                    RetroIO.Identity.RetroUser? user = idp.GetUserByUsernameAsync(name).AsTask().GetAwaiter().GetResult();
                    if (user == null)
                    {
                        return null;
                    }

                    string[] groups = new string[user.Groups.Count];
                    for (int g = 0; g < groups.Length; g++)
                    {
                        groups[g] = user.Groups[g].ToString("D");
                    }

                    return new RetroIO.Storage.Core.UserSecurityContext(user.UserId.ToString("D"), user.Username.Trim(), groups, user.IsAdmin);
                };
            }

            // The management tool changes the packs while the server runs, through this host.
            return new RetroIO.Server.Hosting.CosmosPackHost(filePacks, origins, faCache, imageCache, archive, friends);
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is NotSupportedException
            || ex is IOException || ex is UnauthorizedAccessException || ex is System.Net.Sockets.SocketException
            || ex is System.Net.Http.HttpRequestException || ex is InvalidDataException)
        {
            // The XMSG node logs this into its telemetry (CosmosPackHostSlot.Problem); the console is not RetroServer's log.
            archiveHttp?.Dispose();
            reportProblem(ex.Message);
            return null;
        }
    }
}
