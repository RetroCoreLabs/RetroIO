//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RetroIO.Identity;
using RetroIO.Protocols.Tnfs.Server;
using RetroIO.Protocols.Tnfs.Server.Handlers;
using RetroIO.Protocols.Tnfs.Server.Transport;
using RetroIO.Security.Firewall;
using RetroIO.Security.Implementation.Auditing;
using RetroIO.Security.Implementation.RateLimiting;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;

namespace RetroIO.Protocols.Tnfs.Server;

/// <summary>
/// Extension methods for registering TNFS server services.
/// </summary>
public static class TnfsServerExtensions
{
    /// <summary>
    /// Adds TNFS protocol server to the service collection.
    /// </summary>
    /// <param name="services">
    /// The registrations.
    /// </param>
    /// <param name="configureOptions">
    /// Sets the settings the singletons are made with.
    /// </param>
    /// <param name="readOptionsAtStart">
    /// Reads the settings again at each start of the server, so changed ports, addresses and mount rules are used at
    /// the next start; null keeps the settings of <paramref name="configureOptions"/> for every start.
    /// </param>
    /// <returns>
    /// The same registrations, for chaining.
    /// </returns>
    public static IServiceCollection AddTnfsServer(
        this IServiceCollection services,
        Action<TnfsServerOptions> configureOptions,
        Func<TnfsServerOptions>? readOptionsAtStart = null)
    {
        var options = new TnfsServerOptions();
        configureOptions(options);

        // Real request/byte/file-transfer counters, shared between TnfsServerService (writer)
        // and the Management API's TnfsController (reader) — see TnfsServerStatistics.
        services.AddSingleton<TnfsServerStatistics>();

        // Register session manager
        services.AddSingleton<SessionManager>(sp =>
            new SessionManager(
                sp.GetRequiredService<ILogger<SessionManager>>(),
                TimeSpan.FromSeconds(options.SessionTimeoutSeconds),
                options.MaxSessionsPerIP,
                options.MaxSessions));

        // Register command handlers
        services.AddSingleton<SessionCommandHandler>(sp =>
            new SessionCommandHandler(
                sp.GetRequiredService<SessionManager>(),
                sp.GetRequiredService<ILogger<SessionCommandHandler>>(),
                options.RootDirectory,
                sp.GetRequiredService<IFileSystemBackend>(),
                // The folders and the default user set for the storage; none registered keeps today's behaviour.
                sp.GetService<StorageFolderSettings>())
            {
                // Who may mount at all, and whether a mount with no user name is let in (read-only).
                AllowedAddresses = options.AllowedAddresses.ToArray(),
                AllowAnonymous = options.AllowAnonymous,
                UseStorageLayout = options.UseStorageLayout,
            });

        services.AddSingleton<DirectoryCommandHandler>(sp =>
            new DirectoryCommandHandler(
                sp.GetRequiredService<SessionManager>(),
                sp.GetRequiredService<ILogger<DirectoryCommandHandler>>(),
                sp.GetRequiredService<IFileSystemBackend>()));

        services.AddSingleton<FileCommandHandler>(sp =>
            new FileCommandHandler(
                sp.GetRequiredService<SessionManager>(),
                sp.GetRequiredService<ILogger<FileCommandHandler>>(),
                sp.GetRequiredService<IFileSystemBackend>(),
                sp.GetService<SecurityEventEmitter>()));

        // Register transports based on options: one transport per listen address. The addresses are
        // checked here, before anything listens, so a typing error stops the start with a plain reason.
        if (options.EnableUdp)
        {
            IPAddress[] udpAddresses = ParseBindAddresses(options.UdpBindAddresses, "UdpBindAddresses");
            for (int i = 0; i < udpAddresses.Length; i++)
            {
                IPAddress address = udpAddresses[i];
                services.AddSingleton<ITransport>(sp =>
                    new UdpTransport(
                        options.UdpPort,
                        sp.GetRequiredService<ILogger<UdpTransport>>(),
                        sp.GetService<FirewallEngine>(),
                        sp.GetService<SecurityEventEmitter>(),
                        address));
            }
        }

        if (options.EnableTcp)
        {
            IPAddress[] tcpAddresses = ParseBindAddresses(options.TcpBindAddresses, "TcpBindAddresses");
            for (int i = 0; i < tcpAddresses.Length; i++)
            {
                IPAddress address = tcpAddresses[i];
                services.AddSingleton<ITransport>(sp =>
                    new TcpTransport(
                        options.TcpPort,
                        sp.GetRequiredService<ILogger<TcpTransport>>(),
                        sp.GetService<FirewallEngine>(),
                        sp.GetService<SecurityEventEmitter>(),
                        options.MaxTcpConnections,
                        address));
            }
        }

        // Register the TNFS server background service with authentication event wiring. It is registered as itself too,
        // so the management API and tests can find it; the host still gets exactly one hosted service.
        services.AddSingleton(sp =>
        {
            SessionCommandHandler sessionHandler = sp.GetRequiredService<SessionCommandHandler>();
            RetroIDPAuthenticationProvider? authProvider = sp.GetService<RetroIDPAuthenticationProvider>();

            // Wire up authentication event if RetroIDP is available
            if (authProvider != null)
            {
                UseUserStore(sessionHandler, authProvider);
            }

            // With a reader, each start reads the settings now: new transports for the ports and addresses, and the
            // mount rules, the root folder and the session limits. The stop before it closed every session.
            Func<ITransport[]>? makeTransports = null;
            if (readOptionsAtStart != null)
            {
                makeTransports = () =>
                {
                    TnfsServerOptions now = readOptionsAtStart() ?? throw new InvalidOperationException("The TNFS settings could not be read.");
                    sessionHandler.AllowedAddresses = now.AllowedAddresses.ToArray();
                    sessionHandler.AllowAnonymous = now.AllowAnonymous;
                    sessionHandler.UseStorageLayout = now.UseStorageLayout;
                    sessionHandler.RootDirectory = now.RootDirectory;
                    sp.GetRequiredService<SessionManager>().SetLimits(
                        TimeSpan.FromSeconds(now.SessionTimeoutSeconds), now.MaxSessionsPerIP, now.MaxSessions);
                    return MakeTransports(now, sp);
                };
            }

            return new TnfsServerService(
                sp.GetServices<ITransport>(),
                sessionHandler,
                sp.GetRequiredService<DirectoryCommandHandler>(),
                sp.GetRequiredService<FileCommandHandler>(),
                sp.GetRequiredService<SessionManager>(),
                sp.GetRequiredService<ILogger<TnfsServerService>>(),
                sp.GetService<InMemoryRateLimiter>(),
                sp.GetService<SecurityEventEmitter>(),
                sp.GetRequiredService<TnfsServerStatistics>(),
                makeTransports);
        });
        services.AddHostedService(sp => sp.GetRequiredService<TnfsServerService>());

        return services;
    }

    /// <summary>
    /// Makes the transports one run of the server listens on: one UDP socket and one TCP listener per listen address,
    /// as the settings switch them on.
    /// </summary>
    /// <param name="options">
    /// The settings, as read at this start.
    /// </param>
    /// <param name="sp">
    /// The container, for the loggers, the firewall and the security events.
    /// </param>
    /// <returns>
    /// The transports; none listens until it is run.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when a listen address is not an IP address.
    /// </exception>
    public static ITransport[] MakeTransports(TnfsServerOptions options, IServiceProvider sp)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(sp);
        List<ITransport> made = new List<ITransport>();
        if (options.EnableUdp)
        {
            IPAddress[] udpAddresses = ParseBindAddresses(options.UdpBindAddresses, "UdpBindAddresses");
            for (int i = 0; i < udpAddresses.Length; i++)
            {
                made.Add(new UdpTransport(
                    options.UdpPort,
                    sp.GetRequiredService<ILogger<UdpTransport>>(),
                    sp.GetService<FirewallEngine>(),
                    sp.GetService<SecurityEventEmitter>(),
                    udpAddresses[i]));
            }
        }

        if (options.EnableTcp)
        {
            IPAddress[] tcpAddresses = ParseBindAddresses(options.TcpBindAddresses, "TcpBindAddresses");
            for (int i = 0; i < tcpAddresses.Length; i++)
            {
                made.Add(new TcpTransport(
                    options.TcpPort,
                    sp.GetRequiredService<ILogger<TcpTransport>>(),
                    sp.GetService<FirewallEngine>(),
                    sp.GetService<SecurityEventEmitter>(),
                    options.MaxTcpConnections,
                    tcpAddresses[i]));
            }
        }

        return made.ToArray();
    }

    /// <summary>
    /// Makes a mount handler check logins by name against the user store: the user's own TNFS password
    /// (never the main one, since TNFS sends it as plain text), TNFS being allowed for the user, and the
    /// user's allowed address ranges.
    /// </summary>
    /// <param name="sessionHandler">
    /// The mount handler.
    /// </param>
    /// <param name="authProvider">
    /// The user store's login checks.
    /// </param>
    public static void UseUserStore(SessionCommandHandler sessionHandler, RetroIDPAuthenticationProvider authProvider)
    {
        sessionHandler.OnAuthenticationRequest += (request) =>
        {
            // Call RetroIDP synchronously (AuthenticateTnfsAsync is async but we need sync delegate)
            // Using GetAwaiter().GetResult() is safe here as RetroIDP uses ValueTask.
            // Since 2026-12-01 this checks the user's own TNFS password and allowed addresses,
            // never the main password: TNFS sends the password as plain text.
            AuthenticationResult result = authProvider.AuthenticateTnfsAsync(request.Username, request.Password, request.ClientAddress).GetAwaiter().GetResult();

            if (result.IsSuccess && result.User != null)
            {
                // The groups go with the user, so the storage is told who is asking in full.
                List<Guid> groupIds = result.User.Groups;
                string[] groups = new string[groupIds.Count];
                for (int g = 0; g < groups.Length; g++)
                {
                    groups[g] = groupIds[g].ToString("D");
                }

                return TnfsAuthenticationResponse.Success(result.User.UserId, result.User.Username, result.User.IsAdmin, groups);
            }

            return TnfsAuthenticationResponse.Failed(result.ErrorMessage ?? "Authentication failed");
        };
    }

    /// <summary>
    /// Turns the listen addresses from the options into addresses, refusing a bad or empty list.
    /// </summary>
    /// <param name="addresses">
    /// The addresses as text, IPv4 or IPv6; "0.0.0.0" means every IPv4 address.
    /// </param>
    /// <param name="setting">
    /// The setting's name, for the error message.
    /// </param>
    /// <returns>
    /// The addresses, one per listener; a repeated address is listed once.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The list is empty or an entry is not an IP address.
    /// </exception>
    public static IPAddress[] ParseBindAddresses(IReadOnlyList<string>? addresses, string setting)
    {
        if (addresses == null || addresses.Count == 0)
            throw new ArgumentException($"TNFS setting {setting} is empty: give at least one address to listen on, for example 0.0.0.0 for every address.");

        List<IPAddress> result = new List<IPAddress>(addresses.Count);
        for (int i = 0; i < addresses.Count; i++)
        {
            string text = (addresses[i] ?? string.Empty).Trim();
            if (!IPAddress.TryParse(text, out IPAddress? address))
                throw new ArgumentException($"TNFS setting {setting}: \"{text}\" is not an IP address. Use an address such as 127.0.0.1, 0.0.0.0 or ::1.");
            if (!result.Contains(address))
                result.Add(address);
        }

        return result.ToArray();
    }
}

/// <summary>
/// Configuration options for TNFS server.
/// </summary>
public class TnfsServerOptions
{
    /// <summary>
    /// Root directory for TNFS file system.
    /// </summary>
    public string RootDirectory { get; set; } = "/tmp/tnfs";

    /// <summary>
    /// UDP port for TNFS server (default: 16384).
    /// </summary>
    public int UdpPort { get; set; } = 16384;

    /// <summary>
    /// TCP port for TNFS server (default: 16384).
    /// </summary>
    public int TcpPort { get; set; } = 16384;

    /// <summary>
    /// Enable UDP transport (default: true).
    /// </summary>
    public bool EnableUdp { get; set; } = true;

    /// <summary>
    /// Enable TCP transport (default: true).
    /// </summary>
    public bool EnableTcp { get; set; } = true;

    /// <summary>
    /// Gets or sets the local addresses the UDP transport listens on, one socket each (default: 0.0.0.0,
    /// every IPv4 address). IPv6 addresses such as ::1 are accepted.
    /// </summary>
    public string[] UdpBindAddresses { get; set; } = ["0.0.0.0"];

    /// <summary>
    /// Gets or sets the local addresses the TCP transport listens on, one listener each (default: 0.0.0.0,
    /// every IPv4 address). IPv6 addresses such as ::1 are accepted.
    /// </summary>
    public string[] TcpBindAddresses { get; set; } = ["0.0.0.0"];

    /// <summary>
    /// Gets or sets the most TCP connections open at one time (default: 4096, the reference daemon's MAX_TCP_CONN).
    /// </summary>
    public int MaxTcpConnections { get; set; } = Protocol.TnfsConstants.MAX_TCP_CONN;

    /// <summary>
    /// Gets or sets the most sessions open at one time (default: 4096, the reference daemon's MAX_SESSIONS).
    /// </summary>
    public int MaxSessions { get; set; } = Protocol.TnfsConstants.MAX_SESSIONS;

    /// <summary>
    /// Gets or sets the most sessions one IP address may hold (default: 16, the reference daemon's MAX_SESSIONS_PER_IP).
    /// </summary>
    public int MaxSessionsPerIP { get; set; } = Protocol.TnfsConstants.MAX_SESSIONS_PER_IP;

    /// <summary>
    /// Gets or sets how long a session may be idle before it is dropped, in seconds (default: 600, SESSION_TIMEOUT).
    /// </summary>
    public int SessionTimeoutSeconds { get; set; } = Protocol.TnfsConstants.SESSION_TIMEOUT;

    /// <summary>
    /// Gets or sets the address ranges (CIDR, IPv4 or IPv6, such as <c>192.168.1.0/24</c>) clients may
    /// mount from. Empty (the default) allows every address. On the local network a UDP sender
    /// address can be faked, so this is a filter, not a proof of who the client is.
    /// </summary>
    public List<string> AllowedAddresses { get; set; } = new List<string>();

    /// <summary>
    /// Gets or sets whether a client may mount with no user name. Such a session may only list and
    /// read. The default is true.
    /// </summary>
    public bool AllowAnonymous { get; set; } = true;

    /// <summary>
    /// Gets or sets whether <see cref="RootDirectory"/> is the storage's one root with the shared layout
    /// under it. Then <c>/</c> shows <c>home</c> (the user's <c>users/&lt;USER&gt;/tnfs</c>), <c>shared</c>,
    /// <c>public</c> and the mapped folders. The default is false: as before.
    /// </summary>
    public bool UseStorageLayout { get; set; }
}
