//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RetroIO.Management.Api.Services;
using RetroIO.Server.Hosting;

namespace RetroIO.Server;

/// <summary>
/// Puts a protocol server behind its on/off switch (<see cref="ProtocolServerSwitch"/>).
/// </summary>
/// <remarks>
/// Each protocol's registration (AddTnfsServer, AddDriveWireServer and so on) adds one hosted service, which the host
/// would start at once. That entry is taken out and the switch is put in its place, at the same position, so the start
/// order of the host stays as it was. The switch then makes the server from the same registration, and starts it only
/// when the protocol's Enabled is on.
/// </remarks>
internal static class ProtocolServerSwitchRegistration
{
    /// <summary>
    /// Replaces the one hosted service registered since <paramref name="firstIndex"/> with a switch for it.
    /// </summary>
    /// <typeparam name="TConfig">
    /// The protocol's settings file type.
    /// </typeparam>
    /// <param name="services">
    /// The registrations.
    /// </param>
    /// <param name="switches">
    /// The list the new switch is added to.
    /// </param>
    /// <param name="firstIndex">
    /// The number of registrations there were before the protocol's own were added.
    /// </param>
    /// <param name="name">
    /// The protocol's short name.
    /// </param>
    /// <param name="enabledAtStart">
    /// Enabled as read at start, command-line overrides included.
    /// </param>
    /// <param name="retroFsPath">
    /// The data folder that holds the settings file.
    /// </param>
    /// <param name="fileName">
    /// The settings file name.
    /// </param>
    /// <param name="defaults">
    /// The settings a missing file means.
    /// </param>
    /// <param name="getEnabled">
    /// Reads Enabled from the settings.
    /// </param>
    /// <param name="setEnabled">
    /// Sets Enabled in the settings.
    /// </param>
    /// <param name="notices">
    /// The settings loader's notices for this module; sent to its log once it is made.
    /// </param>
    /// <param name="telemetry">
    /// Finds the module's log.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the protocol's registration did not add exactly one hosted service.
    /// </exception>
    public static void Wrap<TConfig>(
        IServiceCollection services,
        ProtocolServerSwitches switches,
        int firstIndex,
        string name,
        bool enabledAtStart,
        string retroFsPath,
        string fileName,
        Func<TConfig> defaults,
        Func<TConfig, bool> getEnabled,
        Action<TConfig, bool> setEnabled,
        SettingsNotices? notices = null,
        Func<IServiceProvider, RetroIO.Telemetry.RetroTelemetry>? telemetry = null)
        where TConfig : class
    {
        int found = -1;
        for (int i = firstIndex; i < services.Count; i++)
        {
            if (services[i].ServiceType == typeof(IHostedService))
            {
                if (found >= 0)
                {
                    throw new InvalidOperationException($"The {name} registration added more than one hosted service.");
                }

                found = i;
            }
        }

        if (found < 0)
        {
            throw new InvalidOperationException($"The {name} registration added no hosted service.");
        }

        ServiceDescriptor original = services[found];

        ProtocolServerSwitch protocolSwitch = new ProtocolServerSwitch(
            name,
            enabledAtStart,
            () => ReadEnabled(retroFsPath, fileName, defaults, getEnabled),
            enabled =>
            {
                TConfig config = ProtocolConfigurationLoader.ReadSettingsFile(retroFsPath, fileName, defaults);
                setEnabled(config, enabled);
                ProtocolConfigurationLoader.SaveSettingsFile(retroFsPath, fileName, config);
            },
            sp => MakeServer(original, sp));
        switches.Add(protocolSwitch);

        services.RemoveAt(found);
        services.Insert(found, ServiceDescriptor.Singleton<IHostedService>(sp =>
        {
            protocolSwitch.Attach(sp);
            if (notices != null && telemetry != null)
            {
                RetroIO.Telemetry.RetroTelemetry log = telemetry(sp);
                notices.Attach((level, message) => log.Log(level, message));
            }

            return protocolSwitch;
        }));
    }

    // A file that is there but cannot be read counts as on: the module's start then runs, reads it, and fails with the
    // reason, so the list shows Failed with the file named instead of failing as a whole. It never runs on defaults.
    private static bool ReadEnabled<TConfig>(string retroFsPath, string fileName, Func<TConfig> defaults, Func<TConfig, bool> getEnabled)
        where TConfig : class
    {
        try
        {
            return getEnabled(ProtocolConfigurationLoader.ReadSettingsFile(retroFsPath, fileName, defaults));
        }
        catch (SettingsFileException)
        {
            return true;
        }
    }

    /// <summary>
    /// Makes the hosted service the way the original registration would have.
    /// </summary>
    /// <param name="original">
    /// The registration that was taken out.
    /// </param>
    /// <param name="services">
    /// The container.
    /// </param>
    /// <returns>
    /// The protocol server.
    /// </returns>
    private static IHostedService MakeServer(ServiceDescriptor original, IServiceProvider services)
    {
        if (original.ImplementationFactory != null)
        {
            return (IHostedService)original.ImplementationFactory(services);
        }

        if (original.ImplementationInstance != null)
        {
            return (IHostedService)original.ImplementationInstance;
        }

        return (IHostedService)ActivatorUtilities.CreateInstance(services, original.ImplementationType!);
    }
}
