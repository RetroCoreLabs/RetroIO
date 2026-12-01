//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RetroIO.Identity;
using RetroIO.Security.Firewall;
using RetroIO.Security.Implementation.Auditing;
using RetroIO.Security.Implementation.RateLimiting;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Azure;
using RetroIO.Storage.Utilities;
using RetroIO.Storage.Utilities.Logging;
using RetroIO.Storage.Core;

namespace RetroIO.Server.Hosting;

/// <summary>
/// Service registration helpers for the RetroFS servers.
/// </summary>
public static class RetroServerHostingExtensions
{
    /// <summary>
    /// Creates the RetroFS data folder when needed and points the server JSON log at it.
    /// </summary>
    /// <returns>
    /// The path of the RetroFS data folder.
    /// </returns>
    public static string EnsureRetroFsDataPath()
    {
        string retroFsPath = PathHelper.GetRetroFSPath();
        PathHelper.EnsureDirectory(retroFsPath);
        RetroFsServerJsonLog.Configure(retroFsPath);
        return retroFsPath;
    }

    /// <summary>
    /// Registers a JSON file identity provider and the authentication provider.
    /// </summary>
    /// <remarks>
    /// The user and group files are users.json and groups.json in the idp folder inside the RetroFS data folder.
    /// </remarks>
    /// <param name="services">
    /// The service collection to add to.
    /// </param>
    /// <param name="retroFsPath">
    /// The RetroFS data folder.
    /// </param>
    /// <returns>
    /// The same service collection.
    /// </returns>
    public static IServiceCollection AddRetroIdentity(this IServiceCollection services, string retroFsPath)
    {
        string idpPath = Path.Combine(retroFsPath, "idp");
        PathHelper.EnsureDirectory(idpPath);

        JsonRetroIDP idp = new JsonRetroIDP(
            usersFilePath: Path.Combine(idpPath, "users.json"),
            groupsFilePath: Path.Combine(idpPath, "groups.json"));

        services.AddSingleton<IRetroIDP>(idp);
        services.AddSingleton<RetroIDPAuthenticationProvider>();
        return services;
    }

    /// <summary>
    /// Registers the firewall, the audit logging and the rate limiter.
    /// </summary>
    /// <remarks>
    /// The firewall configuration is loaded from firewall-config.json, or created when missing. The audit logs go to the audit-logs folder with a flush every 5 seconds or at 1000 entries. The rate limiter uses fixed limits: 200 requests per second and 100 MB per hour per user, 200 requests per second and 50 MB per hour per IP address, and 1000 requests per second and 10000 MB per hour for the whole server. Administrators skip the limits, and the limiter state is kept in ratelimit-state.json.
    /// </remarks>
    /// <param name="services">
    /// The service collection to add to.
    /// </param>
    /// <param name="retroFsPath">
    /// The RetroFS data folder.
    /// </param>
    /// <param name="logToConsole">
    /// True to print the rate limit settings to the console.
    /// </param>
    /// <returns>
    /// The same service collection.
    /// </returns>
    public static IServiceCollection AddRetroSecurity(this IServiceCollection services, string retroFsPath, bool logToConsole = true)
    {
        string firewallPath = Path.Combine(retroFsPath, "firewall-config.json");
        FirewallPersistence firewallPersistence = new FirewallPersistence(firewallPath);
        FirewallConfiguration firewallConfig = firewallPersistence.EnsureDefaultConfigAsync().GetAwaiter().GetResult();
        FirewallEngine firewallEngine = new FirewallEngine(firewallConfig);

        services.AddSingleton(firewallEngine);
        services.AddSingleton(firewallPersistence);
        services.AddSingleton(new FirewallRuleManager(firewallEngine, firewallPersistence));

        // The limits and audit numbers come from security-config.json (defaults when it is missing).
        Configuration.SecurityServerConfiguration security = ProtocolConfigurationLoader.ReadSettingsFile(
            retroFsPath, ProtocolConfigurationLoader.SecurityConfigurationFileName, Configuration.SecurityServerConfiguration.GetDefault);

        string auditPath = Path.Combine(retroFsPath, "audit-logs");
        PathHelper.EnsureDirectory(auditPath);
        FileAuditLogger auditLogger = new FileAuditLogger(auditPath);
        SecurityEventEmitter securityEvents = new SecurityEventEmitter(
            auditLogger, batchSize: security.AuditBatchSize, flushInterval: TimeSpan.FromSeconds(security.AuditFlushIntervalSeconds));

        services.AddSingleton(auditLogger);
        services.AddSingleton(securityEvents);

        RateLimitConfig rateLimitConfig = new RateLimitConfig
        {
            PerUserRequestsPerSecond = security.PerUserRequestsPerSecond,
            PerUserMegabytesPerHour = security.PerUserMegabytesPerHour,
            SkipLimitsForAdmins = security.SkipLimitsForAdmins,
            PerIpRequestsPerSecond = security.PerIpRequestsPerSecond,
            PerIpMegabytesPerHour = security.PerIpMegabytesPerHour,
            ServerRequestsPerSecond = security.ServerRequestsPerSecond,
            ServerMegabytesPerHour = security.ServerMegabytesPerHour,
            StatePersistencePath = Path.Combine(retroFsPath, "ratelimit-state.json"),
            PersistenceInterval = TimeSpan.FromSeconds(security.RateLimitSaveIntervalSeconds),
            RestoreStateOnStartup = security.RestoreRateLimitStateOnStartup
        };
        InMemoryRateLimiter rateLimiter = new InMemoryRateLimiter(rateLimitConfig);
        services.AddSingleton(rateLimiter);

        if (logToConsole)
            ServerHostingBanners.PrintRateLimitConfiguration(rateLimitConfig);

        return services;
    }

    /// <summary>
    /// Registers the file system backend chosen by the FileSystem:Backend setting.
    /// </summary>
    /// <remarks>
    /// When the setting is Azure, an Azure blob backend is registered, with the options read from the Azure:Storage keys. Any other value, or no value, registers the local file system backend.
    /// </remarks>
    /// <param name="services">
    /// The service collection to add to.
    /// </param>
    /// <param name="configuration">
    /// The application configuration.
    /// </param>
    /// <param name="retroFsPath">
    /// The RetroFS data folder. For Azure, the cache folder azure-cache inside it is used.
    /// </param>
    /// <param name="logToConsole">
    /// True to print the chosen backend to the console.
    /// </param>
    /// <returns>
    /// The same service collection.
    /// </returns>
    /// <exception cref="System.InvalidOperationException">
    /// Thrown when the backend is Azure and Azure:Storage:ConnectionString is not set.
    /// </exception>
    public static IServiceCollection AddRetroFileSystemBackend(
        this IServiceCollection services,
        IConfiguration configuration,
        string retroFsPath,
        bool logToConsole = true)
    {
        string backendType = configuration["FileSystem:Backend"] ?? "Local";

        // The shared storage, handed out before the container makes it: the COSMOS file server's packs are
        // set up before the container is built, and a pack on the shared storage holds this slot. The
        // container fills it when it makes the storage below.
        FileSystemBackendSlot slot = new FileSystemBackendSlot();
        services.AddSingleton(slot);

        if (backendType.Equals("Azure", StringComparison.OrdinalIgnoreCase))
        {
            if (logToConsole)
                ServerHostingBanners.PrintAzureBackendHeader();

            AzureBlobOptions azureOptions = new AzureBlobOptions
            {
                ConnectionString = configuration["Azure:Storage:ConnectionString"]
                    ?? throw new InvalidOperationException("Azure:Storage:ConnectionString is required when using Azure backend"),
                ContainerName = configuration["Azure:Storage:ContainerName"] ?? "retrofs",
                UseManagedIdentity = bool.Parse(configuration["Azure:Storage:UseManagedIdentity"] ?? "false"),
                StorageAccountUri = configuration["Azure:Storage:StorageAccountUri"],
                TempCacheDirectory = Path.Combine(retroFsPath, "azure-cache"),
                CreateContainerIfNotExists = bool.Parse(configuration["Azure:Storage:CreateContainerIfNotExists"] ?? "true")
            };

            PathHelper.EnsureDirectory(azureOptions.TempCacheDirectory);

            if (logToConsole)
                ServerHostingBanners.PrintAzureBackendDetails(azureOptions);

            // The rights check sits in front of the storage, so it is the one place rights are checked.
            services.AddSingleton<IFileSystemBackend>(sp => slot.FillWith(
                new RightsCheckingFileSystemBackend(
                    WithNameRule(
                        new AzureBlobFileSystemBackend(
                            azureOptions,
                            sp.GetRequiredService<ILogger<AzureBlobFileSystemBackend>>()),
                        sp.GetRequiredService<StorageFolderSettings>()),
                    sp.GetRequiredService<StorageFolderSettings>(),
                    FriendsOf(sp))));
        }
        else
        {
            if (logToConsole)
                ServerHostingBanners.PrintLocalBackendHeader();

            // The rights check sits in front of the storage, so it is the one place rights are checked.
            services.AddSingleton<IFileSystemBackend>(sp => slot.FillWith(
                new RightsCheckingFileSystemBackend(
                    WithNameRule(ActivatorUtilities.CreateInstance<LocalFileSystemBackend>(sp), sp.GetRequiredService<StorageFolderSettings>()),
                    sp.GetRequiredService<StorageFolderSettings>(),
                    FriendsOf(sp))));
        }

        // The folders this storage offers its users, and the user a client without a user gets.
        // Set per storage, so every server on this storage sees the same folders.
        services.AddSingleton(ReadFolderSettings(configuration));

        return services;
    }

    /// <summary>
    /// The friend lists the rights check asks, taken from the user store when there is one.
    /// </summary>
    /// <param name="sp">
    /// The services.
    /// </param>
    /// <returns>
    /// The friend lists, or null when no user store is registered.
    /// </returns>
    internal static IFileFriendDirectory? FriendsOf(IServiceProvider sp)
    {
        IRetroIDP? idp = sp.GetService<IRetroIDP>();
        return idp == null ? null : new RetroIdpFileFriendDirectory(idp);
    }

    /// <summary>
    /// Puts the name rule (docfx storage/name-rules.md) in front of a storage that uses the shared layout,
    /// behind the rights check: a name made in public or users/USER/shared must keep the rule.
    /// </summary>
    /// <param name="storage">
    /// The storage.
    /// </param>
    /// <param name="settings">
    /// The storage's folder settings; the rule is used only when they set a root.
    /// </param>
    /// <returns>
    /// The storage with the name rule in front, or the storage itself when no root is set.
    /// </returns>
    public static IFileSystemBackend WithNameRule(IFileSystemBackend storage, StorageFolderSettings settings)
    {
        return settings.UsesLayout() ? new NameRuleFileSystemBackend(storage, settings.Root!) : storage;
    }
    /// <summary>
    /// Reads the folder settings of the shared storage from the <c>FileSystem:Folders</c> keys.
    /// </summary>
    /// <remarks>
    /// The keys, each relative to the folder a server serves from this storage:
    ///  - FileSystem:Root (beside Folders, not in it): the one root every file server uses, with the shared layout under it (users/USER/econet, cosmos, tnfs, shared, and public). Empty: each server keeps its own root, as before.
    ///  - FileSystem:Folders:HomeFolderPattern: where each user's home is, with {user} for the user name, for example home/{user}. Empty: no home folders.
    ///  - FileSystem:Folders:PublicFolder: the folder every user sees. Empty: none.
    ///  - FileSystem:Folders:MappedFolders:N:Name and :Path: other folders, the name users see and where it is. Empty: none.
    ///  - FileSystem:Folders:DefaultUser: the user a client that gives no user is treated as. Empty: such a client has no user, as before.
    ///  - FileSystem:Folders:DefaultUserGroups:N: the groups of the default user. Empty: none.
    ///  - FileSystem:Folders:CheckRights: false to switch off the file rights check on this storage. Empty or true: rights are checked (the default since 2026-12-01). A false counts only with FileSystem:Folders:CheckRightsChosen true, which the management API writes with every save; a false without it was written by an earlier version and is ignored.
    /// With none of them set, every server shows its folders as before, and rights are checked.
    /// </remarks>
    /// <param name="configuration">
    /// The host configuration.
    /// </param>
    /// <returns>
    /// The settings; empty when nothing is set.
    /// </returns>
    public static StorageFolderSettings ReadFolderSettings(IConfiguration configuration)
    {
        IConfigurationSection section = configuration.GetSection("FileSystem:Folders");
        StorageFolderSettings settings = new StorageFolderSettings
        {
            Root = configuration["FileSystem:Root"],
            HomeFolderPattern = section["HomeFolderPattern"],
            PublicFolder = section["PublicFolder"],
            DefaultUser = section["DefaultUser"],
            CheckRightsChosen = string.Equals(section["CheckRightsChosen"], "true", StringComparison.OrdinalIgnoreCase),
        };

        // A false written before the 2026-12-01 update (no CheckRightsChosen) is ignored: rights are checked.
        settings.CheckRights = !settings.CheckRightsChosen
            || !string.Equals(section["CheckRights"], "false", StringComparison.OrdinalIgnoreCase);

        List<StorageMappedFolder> mapped = new List<StorageMappedFolder>();
        using (IEnumerator<IConfigurationSection> entries = section.GetSection("MappedFolders").GetChildren().GetEnumerator())
        {
            while (entries.MoveNext())
            {
                mapped.Add(new StorageMappedFolder
                {
                    Name = entries.Current["Name"] ?? string.Empty,
                    Path = entries.Current["Path"] ?? string.Empty,
                });
            }
        }

        if (mapped.Count > 0)
        {
            settings.MappedFolders = mapped;
        }

        List<string> groups = new List<string>();
        using (IEnumerator<IConfigurationSection> entries = section.GetSection("DefaultUserGroups").GetChildren().GetEnumerator())
        {
            while (entries.MoveNext())
            {
                if (!string.IsNullOrWhiteSpace(entries.Current.Value))
                {
                    groups.Add(entries.Current.Value!);
                }
            }
        }

        if (groups.Count > 0)
        {
            settings.DefaultUserGroups = groups;
        }

        return settings;
    }
}
