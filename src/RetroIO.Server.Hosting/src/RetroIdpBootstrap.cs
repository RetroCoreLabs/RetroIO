//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RetroIO.Identity;

namespace RetroIO.Server.Hosting;

/// <summary>
/// Prepares the identity provider at server start.
/// </summary>
public static class RetroIdpBootstrap
{
    // The public first-run password of the admin and SYST accounts. It is written in the Econet README,
    // so any account that still accepts it is open to anyone who can reach the server.
    private const string DefaultPassword = "retroadmin";

    /// <summary>
    /// Loads the identity provider, makes sure the admin and SYST users exist with protocol access, and saves.
    /// </summary>
    /// <remarks>
    /// A missing admin user or SYST user is created with the password retroadmin. An existing admin is set to allow TNFS and Econet. An existing SYST user is set to allow Econet, to refuse TNFS and to be an administrator. A changed user is updated, and the provider is saved at the end.
    /// </remarks>
    /// <param name="services">
    /// The service provider that supplies the logger factory and the identity provider.
    /// </param>
    /// <param name="ct">
    /// A token that cancels the calls to the identity provider.
    /// </param>
    /// <returns>
    /// A task that completes when the setup is saved.
    /// </returns>
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();
        ILogger logger = loggerFactory.CreateLogger("RetroIO.Server.Hosting.RetroIdpBootstrap");
        IRetroIDP idp = services.GetRequiredService<IRetroIDP>();

        await idp.LoadAsync(ct);

        RetroUser? adminUser = await idp.GetUserByUsernameAsync(WellKnownPrincipals.AdminUsername, ct);
        if (adminUser == null)
        {
            logger.LogInformation("Creating default admin user...");

            RetroUser newAdmin = WellKnownPrincipals.CreateAdminPrincipal();

            // The same rights an existing admin is given below, from its very first start.
            EnsureAdminProtocolAccess(newAdmin);
            await idp.CreateUserAsync(newAdmin, ct);
            await idp.SetPasswordAsync(WellKnownPrincipals.AdminUserId, DefaultPassword, ct);

            logger.LogWarning(
                "Default admin user created with username '{Username}' and password 'retroadmin'",
                WellKnownPrincipals.AdminUsername);
            logger.LogWarning("SECURITY: Please change the default admin password immediately!");
        }
        else
        {
            logger.LogInformation("Admin user exists: {Username} ({UserId})", adminUser.Username, adminUser.UserId);
            if (EnsureAdminProtocolAccess(adminUser))
                await idp.UpdateUserAsync(adminUser, ct);
        }

        RetroUser? systUser = await idp.GetUserByUsernameAsync(WellKnownPrincipals.SystUsername, ct);
        if (systUser == null)
        {
            logger.LogInformation("Creating default SYST user for Econet file-server logins...");

            RetroUser newSyst = WellKnownPrincipals.CreateSystPrincipal();
            await idp.CreateUserAsync(newSyst, ct);
            await idp.SetPasswordAsync(WellKnownPrincipals.SystUserId, DefaultPassword, ct);

            logger.LogWarning(
                "Default SYST user created with password 'retroadmin' (BBC: *I AM SYST retroadmin)");
        }
        else if (EnsureSystProtocolAccess(systUser))
        {
            await idp.UpdateUserAsync(systUser, ct);
        }

        // Warn at EVERY start, not only when the accounts are created, for as long as either of them
        // still accepts the public default password.
        await WarnIfStillDefaultPasswordAsync(idp, logger, WellKnownPrincipals.AdminUserId, WellKnownPrincipals.AdminUsername, ct);
        await WarnIfStillDefaultPasswordAsync(idp, logger, WellKnownPrincipals.SystUserId, WellKnownPrincipals.SystUsername, ct);

        await idp.SaveAsync(ct);
    }

    /// <summary>
    /// Lists the built-in accounts (admin and SYST) that still accept the public default password.
    /// </summary>
    /// <remarks>
    /// Ronny, 2026-12-08: the default password is not forced to change; it is WARNED about, in the
    /// start-up log, the banner and RetroAdmin, for as long as an account still accepts it.
    /// </remarks>
    /// <param name="idp">
    /// The identity provider, already loaded.
    /// </param>
    /// <param name="ct">
    /// Cancels the password checks.
    /// </param>
    /// <returns>
    /// The user names, empty when none still uses it.
    /// </returns>
    public static async Task<string[]> AccountsWithDefaultPasswordAsync(IRetroIDP idp, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(idp);
        bool admin = await idp.VerifyPasswordAsync(WellKnownPrincipals.AdminUserId, DefaultPassword, ct);
        bool syst = await idp.VerifyPasswordAsync(WellKnownPrincipals.SystUserId, DefaultPassword, ct);
        string[] names = new string[(admin ? 1 : 0) + (syst ? 1 : 0)];
        int n = 0;
        if (admin)
        {
            names[n++] = WellKnownPrincipals.AdminUsername;
        }

        if (syst)
        {
            names[n] = WellKnownPrincipals.SystUsername;
        }

        return names;
    }

    private static async Task WarnIfStillDefaultPasswordAsync(
        IRetroIDP idp, ILogger logger, Guid userId, string username, CancellationToken ct)
    {
        if (await idp.VerifyPasswordAsync(userId, DefaultPassword, ct))
        {
            logger.LogWarning(
                "SECURITY: user '{Username}' still uses the default password '{Password}'. " +
                "Anyone who can reach this server can log in as an administrator. Change it now, " +
                "for example with *PASS from a BBC logged in as '{Username}'.",
                username, DefaultPassword, username);
        }
    }

    private static bool EnsureAdminProtocolAccess(RetroUser admin)
    {
        bool changed = false;
        if (admin.AllowTnfs != true)
        {
            admin.AllowTnfs = true;
            changed = true;
        }

        if (admin.AllowEconet != true)
        {
            admin.AllowEconet = true;
            changed = true;
        }

        // Ronny, 2026-12-08: the admin gets the four rights that are otherwise off until granted, at every
        // start, the same as TNFS and Econet above, so a fresh install has someone who can use the console
        // and the file server.
        if (admin.AllowXmsgFileServer != true || admin.AllowXmsgConsole != true
            || admin.AllowXmsgSync != true || admin.AllowX25Call != true
            || admin.AllowEthernetHub != true)
        {
            admin.AllowXmsgFileServer = true;
            admin.AllowXmsgConsole = true;
            admin.AllowXmsgSync = true;
            admin.AllowX25Call = true;
            admin.AllowEthernetHub = true;
            changed = true;
        }

        return changed;
    }

    private static bool EnsureSystProtocolAccess(RetroUser syst)
    {
        bool changed = false;
        if (syst.AllowEconet != true)
        {
            syst.AllowEconet = true;
            changed = true;
        }

        if (syst.AllowTnfs != false)
        {
            syst.AllowTnfs = false;
            changed = true;
        }

        // SYST is the Acorn file-server MANAGER account: it must always carry System privilege so a BBC
        // logged in as SYST can run the RequiresSystem OSCLI commands (*SETHOME/*SETLIB/*PRIV/…). Fresh
        // installs already get this via CreateSystPrincipal (IsAdmin=true); this promotes a PRE-EXISTING
        // SYST that predates that rule (or was demoted) so it isn't stuck non-admin — the exact bug that
        // blocked *SETHOME in live BeebEm testing (task 0.2).
        if (!syst.IsAdmin)
        {
            syst.IsAdmin = true;
            changed = true;
        }

        return changed;
    }
}
