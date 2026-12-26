//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using RetroIO.Identity;
using RetroIO.Protocols.Econet.FileServer;
using RetroIO.Protocols.Econet.FileServer.Bulk;
using RetroIO.Protocols.Econet.FileServer.Configuration;
using RetroIO.Protocols.Econet.FileServer.Discs;
using RetroIO.Protocols.Econet.FileServer.Handlers;
using RetroIO.Protocols.Econet.FileServer.Handles;
using RetroIO.Protocols.Econet.FileServer.Paths;
using RetroIO.Protocols.Econet.FileServer.Sessions;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Econet.Protocol.Aun;
using RetroIO.Protocols.Econet.Server.Transport;
using RetroIO.Security.Firewall;
using RetroIO.Security.Implementation.Auditing;
using RetroIO.Security.Implementation.RateLimiting;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;

namespace RetroIO.Protocols.Econet.Server;

/// <summary>
/// Registration of the Econet file server in a service collection.
/// </summary>
public static class EconetFileServerExtensions
{
    /// <summary>
    /// The name each user's own shared folder (users/USER/shared) has at the top of the disc on the storage
    /// layout: `$.SHARED`. A real folder of that name at the top of the root is hidden for every named user.
    /// </summary>
    public const string SharedFolderName = "SHARED";

    /// <summary>
    /// Registers the Econet file server services, the AUN address mapper, the UDP transport when enabled, and the hosted service that runs the server.
    /// </summary>
    /// <param name="services">
    /// The service collection to add to.
    /// </param>
    /// <param name="configureOptions">
    /// A method that sets the options.
    /// </param>
    /// <returns>
    /// The same service collection.
    /// </returns>
    public static IServiceCollection AddEconetFileServer(
        this IServiceCollection services,
        Action<EconetFileServerOptions> configureOptions)
    {
        EconetFileServerOptions options = new EconetFileServerOptions();
        configureOptions(options);
        services.AddSingleton(options);

        // The Econet file server reads/writes through EconetFileSystem, which may be a VFS-disc composite
        // when econet-config declares Discs[]. Default (back-compat) = the globally shared backend. The
        // composition root registers an override BEFORE this call, so TryAdd here does not clobber it.
        // On the storage layout (one root, one disc) each user also sees their own shared folder,
        // users/USER/shared, as $.SHARED (Ronny, 2026-12-01).
        services.TryAddSingleton(sp => new EconetFileSystem(options.RootIsOneDisc
            ? new SharedAreaFileSystemBackend(sp.GetRequiredService<IFileSystemBackend>(), options.RootDirectory, SharedFolderName, StorageLayout.SharedArea)
            : sp.GetRequiredService<IFileSystemBackend>()));

        services.AddSingleton(sp =>
            new DiscCatalog(
                sp.GetRequiredService<EconetFileSystem>().Backend,
                options.RootDirectory,
                options.DiscName,
                options.RootIsOneDisc,
                // The folders are made at the module's start (DiscCatalog.LayOut below), not when the services are
                // made: the management API asks for these services at RetroServer's start, and a mistake in the disc
                // settings then stopped RetroServer (2026-12-26).
                layOutNow: false));

        services.AddSingleton(sp =>
        {
            IRetroIDP idp = sp.GetRequiredService<IRetroIDP>();
            return new EconetUserDirectory(idp);
        });

        services.AddSingleton(sp =>
            new FileServerSessionManager(
                sp.GetRequiredService<EconetFileSystem>().Backend,
                sp.GetRequiredService<EconetUserDirectory>(),
                sp.GetRequiredService<DiscCatalog>(),
                options.RootDirectory,
                FoldersOfTheStorage(sp),
                // The discs of econet-config Discs[] each have their own folder settings; none registered
                // when the server serves the one shared storage.
                sp.GetService<EconetDiscFolders>()));

        services.AddSingleton<FileServerHandleManager>();
        services.AddSingleton<BulkTransferManager>();
        // RemoteManagement comes from the options (econet-config RemoteManagement); every other setting keeps its default.
        services.AddSingleton(new FileServerConfiguration { RemoteManagement = options.RemoteManagement });
        services.AddSingleton<FileServerClock>();

        services.AddSingleton(sp =>
            new PathResolver(
                sp.GetRequiredService<EconetFileSystem>().Backend,
                sp.GetRequiredService<DiscCatalog>(),
                options.RootDirectory));

        services.AddSingleton(sp =>
        {
            IFileSystemBackend fileSystem = sp.GetRequiredService<EconetFileSystem>().Backend;
            return new FileServerContext(
                fileSystem,
                sp.GetRequiredService<EconetUserDirectory>(),
                sp.GetRequiredService<DiscCatalog>(),
                sp.GetRequiredService<FileServerSessionManager>(),
                sp.GetRequiredService<FileServerHandleManager>(),
                sp.GetRequiredService<PathResolver>(),
                sp.GetRequiredService<BulkTransferManager>(),
                sp.GetRequiredService<FileServerConfiguration>(),
                sp.GetRequiredService<FileServerClock>(),
                options.RootDirectory,
                options.DiscName,
                options.VersionString ?? FileServerCommandHandler.DefaultVersionString,
                sp.GetService<IEconetActivityLog>(),
                sp.GetService<SecurityEventEmitter>(),
                options.BuildWireProfileResolver(),
                options.Net,
                options.Station);
        });

        services.AddSingleton<FileServerCommandHandler>();
        services.AddSingleton<BulkTransferHandler>();

        // One counter object, shared by EconetFileServerService (writer) and the Management API's
        // EconetController and LiveDataService (readers). Both service types resolve to the same instance.
        services.AddSingleton<EconetServerStatistics>();
        services.AddSingleton<IEconetStatisticsTracker>(sp => sp.GetRequiredService<EconetServerStatistics>());

        services.AddSingleton(sp =>
            new AunAddressMapper(options.Net, options.AunStationOctetIndex));

        if (options.EnableUdp)
        {
            services.AddSingleton<ITransport>(sp =>
                new UdpAunTransport(
                    options.UdpPort,
                    sp.GetRequiredService<AunAddressMapper>(),
                    sp.GetRequiredService<ILogger<UdpAunTransport>>(),
                    sp.GetService<FirewallEngine>(),
                    sp.GetService<SecurityEventEmitter>()));
        }

        // How the discs of econet-config Discs[] fared when they were opened; filled by the composition root's disc
        // opening, read here and by the management API. Empty when the server serves one root.
        services.TryAddSingleton<EconetDiscStates>();

        // The file server's parts are made at the module's start, not when RetroServer starts: a mistake in the disc
        // settings (a disc that cannot be opened, a default disc that is not one of the discs) then fails the Econet
        // start with its reason, and RetroServer and every other module start as usual (Ronny, 2026-12-26). Before,
        // the layout was made while the services were made and the error stopped RetroServer with a message about
        // the management API's ports. The service is registered as itself too, for the management API and tests;
        // the host still gets exactly one hosted service.
        services.AddSingleton(sp =>
            new EconetFileServerService(
                () =>
                {
                    // Opening the discs (when there are any) fills the disc states; the default disc is checked
                    // before anything is laid out on them.
                    sp.GetRequiredService<EconetFileSystem>();
                    string problem = sp.GetRequiredService<EconetDiscStates>().Problem;
                    if (problem.Length != 0)
                    {
                        throw new InvalidOperationException(problem);
                    }

                    // The root and the default disc's folders, with the sample files, then the list of discs.
                    sp.GetRequiredService<DiscCatalog>().LayOut();

                    return new EconetFileServerParts(
                        ResolveTransports(sp),
                        sp.GetRequiredService<FileServerCommandHandler>(),
                        sp.GetRequiredService<BulkTransferHandler>(),
                        sp.GetRequiredService<FileServerSessionManager>());
                },
                sp.GetRequiredService<ILogger<EconetFileServerService>>(),
                sp.GetService<InMemoryRateLimiter>(),
                sp.GetService<SecurityEventEmitter>(),
                sp.GetService<IEconetStatisticsTracker>(),
                sp.GetRequiredService<FileServerConfiguration>()));
        services.AddHostedService(sp => sp.GetRequiredService<EconetFileServerService>());

        return services;
    }

    /// <summary>
    /// Registers the Econet file server as a module whose every part is made at each start from the settings read at
    /// that start: a Restart uses the settings saved since, discs included (the common module structure, 2026-12-26).
    /// The parts of the running file server are found through <see cref="EconetFileServerRun"/>, and
    /// <see cref="FileServerSessionManager"/> and <see cref="FileServerContext"/> give the running server's parts, or
    /// null while it is stopped.
    /// </summary>
    /// <param name="services">
    /// The service collection to add to.
    /// </param>
    /// <param name="readAtStart">
    /// Reads the settings now and says how to open what the run serves; called at each start.
    /// </param>
    /// <returns>
    /// The same service collection.
    /// </returns>
    public static IServiceCollection AddEconetFileServer(
        this IServiceCollection services,
        Func<IServiceProvider, EconetRunSettings> readAtStart)
    {
        ArgumentNullException.ThrowIfNull(readAtStart);
        services.TryAddSingleton<EconetDiscStates>();
        services.AddSingleton<EconetFileServerRun>();

        // One counter object for the whole life of RetroServer, kept across runs.
        services.AddSingleton<EconetServerStatistics>();
        services.AddSingleton<IEconetStatisticsTracker>(sp => sp.GetRequiredService<EconetServerStatistics>());

        // The running server's parts for whoever asks (the management API); null while it is stopped. Transient, so
        // each ask gets the parts of the run going on now.
        services.AddTransient(sp => sp.GetRequiredService<EconetFileServerRun>().Sessions!);
        services.AddTransient(sp => sp.GetRequiredService<EconetFileServerRun>().Context!);

        services.AddSingleton(sp =>
        {
            EconetFileServerService service = new EconetFileServerService(
                () => BuildRun(sp, readAtStart(sp)),
                sp.GetRequiredService<ILogger<EconetFileServerService>>(),
                sp.GetService<InMemoryRateLimiter>(),
                sp.GetService<SecurityEventEmitter>(),
                sp.GetService<IEconetStatisticsTracker>(),
                null);
            service.Run = sp.GetRequiredService<EconetFileServerRun>();
            return service;
        });
        services.AddHostedService(sp => sp.GetRequiredService<EconetFileServerService>());
        return services;
    }

    /// <summary>
    /// Makes every part of one run of the file server from the settings read at its start: opens what it serves,
    /// checks the default disc, lays out the default disc's folders, and makes the sessions, the file server and its
    /// transports. On an error everything made so far is closed again and the error is passed on.
    /// </summary>
    /// <param name="sp">
    /// The host's services, for what every run shares (the user store, the loggers, the firewall).
    /// </param>
    /// <param name="settings">
    /// The settings of this run.
    /// </param>
    /// <returns>
    /// The parts; their <see cref="EconetFileServerParts.Release"/> closes the transports and what was opened.
    /// </returns>
    private static EconetFileServerParts BuildRun(IServiceProvider sp, EconetRunSettings settings)
    {
        EconetFileServerOptions options = settings.Options;
        EconetFileServerBackend backend = settings.OpenBackend();
        List<ITransport> transports = new List<ITransport>();
        try
        {
            string problem = sp.GetRequiredService<EconetDiscStates>().Problem;
            if (problem.Length != 0)
            {
                throw new InvalidOperationException(problem);
            }

            IFileSystemBackend fileSystem = backend.Backend;
            DiscCatalog catalog = new DiscCatalog(fileSystem, options.RootDirectory, options.DiscName, options.RootIsOneDisc, layOutNow: false);

            // The root and the default disc's folders, with the sample files, then the list of discs.
            catalog.LayOut();
            EconetUserDirectory users = new EconetUserDirectory(sp.GetRequiredService<IRetroIDP>());

            // The shared storage's folder settings only when the file server serves the shared storage itself, as
            // FoldersOfTheStorage does for the services made once.
            StorageFolderSettings? folders = ReferenceEquals(sp.GetService<IFileSystemBackend>(), fileSystem)
                ? sp.GetService<StorageFolderSettings>()
                : null;
            FileServerSessionManager sessions = new FileServerSessionManager(
                fileSystem, users, catalog, options.RootDirectory, folders, backend.DiscFolders);
            FileServerHandleManager handles = new FileServerHandleManager();
            BulkTransferManager bulk = new BulkTransferManager();
            FileServerConfiguration configuration = new FileServerConfiguration { RemoteManagement = options.RemoteManagement };
            PathResolver paths = new PathResolver(fileSystem, catalog, options.RootDirectory);
            FileServerContext context = new FileServerContext(
                fileSystem,
                users,
                catalog,
                sessions,
                handles,
                paths,
                bulk,
                configuration,
                new FileServerClock(),
                options.RootDirectory,
                options.DiscName,
                options.VersionString ?? FileServerCommandHandler.DefaultVersionString,
                sp.GetService<IEconetActivityLog>(),
                sp.GetService<SecurityEventEmitter>(),
                options.BuildWireProfileResolver(),
                options.Net,
                options.Station);
            FileServerCommandHandler commands = new FileServerCommandHandler(context, sp.GetRequiredService<ILogger<FileServerCommandHandler>>());
            BulkTransferHandler bulkHandler = new BulkTransferHandler(context);
            if (options.EnableUdp)
            {
                transports.Add(new UdpAunTransport(
                    options.UdpPort,
                    new AunAddressMapper(options.Net, options.AunStationOctetIndex),
                    sp.GetRequiredService<ILogger<UdpAunTransport>>(),
                    sp.GetService<FirewallEngine>(),
                    sp.GetService<SecurityEventEmitter>()));
            }

            ITransport[] made = transports.ToArray();
            return new EconetFileServerParts(made, commands, bulkHandler, sessions, context, new RunRelease(made, backend));
        }
        catch
        {
            for (int i = 0; i < transports.Count; i++)
            {
                transports[i].Dispose();
            }

            backend.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Closes one run: its transports, then what it opened.
    /// </summary>
    private sealed class RunRelease : IDisposable
    {
        private readonly ITransport[] _transports;
        private readonly EconetFileServerBackend _backend;

        public RunRelease(ITransport[] transports, EconetFileServerBackend backend)
        {
            _transports = transports;
            _backend = backend;
        }

        public void Dispose()
        {
            for (int i = 0; i < _transports.Length; i++)
            {
                _transports[i].Dispose();
            }

            _backend.Dispose();
        }
    }

    private static ITransport[] ResolveTransports(IServiceProvider serviceProvider)
    {
        IEnumerable<ITransport> transports = serviceProvider.GetServices<ITransport>();
        List<ITransport> list = new List<ITransport>();
        IEnumerator<ITransport> enumerator = transports.GetEnumerator();
        while (enumerator.MoveNext())
            list.Add(enumerator.Current);

        return list.ToArray();
    }

    /// <summary>
    /// Gives the folder settings of the storage the file server uses, when it uses the shared storage.
    /// The discs of econet-config Discs[] are other storages, with settings of their own (<see cref="EconetDiscFolders"/>).
    /// </summary>
    /// <param name="sp">
    /// The services.
    /// </param>
    /// <returns>
    /// The settings, or null.
    /// </returns>
    private static StorageFolderSettings? FoldersOfTheStorage(IServiceProvider sp)
    {
        IFileSystemBackend? shared = sp.GetService<IFileSystemBackend>();
        if (shared == null || !ReferenceEquals(shared, sp.GetRequiredService<EconetFileSystem>().Backend))
        {
            return null;
        }

        return sp.GetService<StorageFolderSettings>();
    }
}

/// <summary>
/// Settings of the Econet file server.
/// </summary>
public sealed class EconetFileServerOptions
{
    /// <summary>
    /// Gets or sets the root directory that holds the disc directories. The default is /tmp/econet-root.
    /// </summary>
    public string RootDirectory { get; set; } = "/tmp/econet-root";
    /// <summary>
    /// Gets or sets the name of the default disc. The default is RetroSrv (Level 3 allows 16 characters, DNAMLN).
    /// </summary>
    public string DiscName { get; set; } = "RetroSrv";
    /// <summary>
    /// Gets or sets a value telling whether <see cref="RootDirectory"/> is the storage's one root with the shared
    /// layout under it (users/&lt;USER&gt;/econet, public). It is then served as one disc named <see cref="DiscName"/>,
    /// whose <c>$</c> is the root, and no disc directories are looked for. The default is false: the root holds
    /// one directory per disc, as before.
    /// </summary>
    public bool RootIsOneDisc { get; set; }
    /// <summary>
    /// Gets or sets the version text the server reports, or null to use the default version text.
    /// </summary>
    public string? VersionString { get; set; }
    /// <summary>
    /// Gets or sets the UDP port of the AUN transport. The default is 32768.
    /// </summary>
    public int UdpPort { get; set; } = 32768;
    /// <summary>
    /// Gets or sets the network number. The default is 1.
    /// </summary>
    public byte Net { get; set; } = 1;
    /// <summary>
    /// Gets or sets the station number of the server. The default is 254.
    /// The server reports its own address, Net and this station, in the text of the shut down reply of function 0x60 sub-code 19.
    /// An AUN datagram has no station field (it holds the packet type, the port,
    /// the control byte, a pad byte and the sequence number), so the station is not written into any UDP datagram;
    /// the address a client sends to is the IP address of the host, not this number.
    /// </summary>
    public byte Station { get; set; } = 254;
    /// <summary>
    /// Gets or sets the index, 0 to 3, of the IPv4 address byte that holds the station number of a client. The default is 3.
    /// </summary>
    public byte AunStationOctetIndex { get; set; } = 3;
    /// <summary>
    /// Gets or sets a value indicating whether the UDP transport is registered. The default is true.
    /// </summary>
    public bool EnableUdp { get; set; } = true;

    /// <summary>
    /// Server-level default wire-format profile (task 0.4). Defaults to <see cref="WireProfile.LaterFS"/>
    /// so existing golden bytes are unchanged. A composition root sets this from econet-config.
    /// </summary>
    public WireProfile DefaultWireProfile { get; set; } = WireProfile.LaterFS;

    /// <summary>
    /// Gets or sets whether function 0x60, remote management, is answered. The default is false.
    /// A composition root sets this from econet-config.
    /// </summary>
    public bool RemoteManagement { get; set; }

    /// <summary>
    /// Optional per-machine wire-profile overrides (net, station → profile). An exact match wins over
    /// <see cref="DefaultWireProfile"/>; empty means "default for everyone".
    /// </summary>
    public WireProfileResolver.MachineOverride[]? WireProfileOverrides { get; set; }

    /// <summary>
    /// Builds the resolver these two settings describe (used by the context factory).
    /// </summary>
    public WireProfileResolver BuildWireProfileResolver()
    {
        // Fast path: an unconfigured server (default profile, no overrides) shares the singleton so it
        // is byte-identical to before this feature existed.
        if (DefaultWireProfile == WireProfile.LaterFS &&
            (WireProfileOverrides == null || WireProfileOverrides.Length == 0))
        {
            return WireProfileResolver.AllLaterFs;
        }

        return new WireProfileResolver(DefaultWireProfile, WireProfileOverrides);
    }
}
