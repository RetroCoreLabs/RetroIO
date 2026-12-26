//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace RetroIO.Protocols.Xmsg.Hub.Server
{
    /// <summary>
    /// Registers the hosted COSMOS Ethernet hub.
    /// </summary>
    public static class XmsgHubServiceExtensions
    {
        /// <summary>
        /// Adds the hub as a hosted service, and as a singleton so the management API can read it, with its buffers
        /// sized from settings given here, so the settings are read at the starts only.
        /// </summary>
        /// <param name="services">
        /// The service collection.
        /// </param>
        /// <param name="configureOptions">
        /// Sets the hub's options; called at each start of the hub, and never before.
        /// </param>
        /// <param name="bufferSizes">
        /// The settings the frame and log buffers are sized from.
        /// </param>
        /// <returns>
        /// The same collection.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="configureOptions"/> or <paramref name="bufferSizes"/> is null.
        /// </exception>
        public static IServiceCollection AddXmsgHub(this IServiceCollection services, Action<XmsgHubOptions> configureOptions, XmsgHubOptions bufferSizes)
        {
            ArgumentNullException.ThrowIfNull(configureOptions);
            ArgumentNullException.ThrowIfNull(bufferSizes);
            services.AddSingleton(sp => new XmsgHubService(
                () =>
                {
                    XmsgHubOptions options = new XmsgHubOptions();
                    configureOptions(options);
                    return options;
                },
                bufferSizes,
                sp.GetService<ILoggerFactory>()));
            services.AddHostedService(sp => sp.GetRequiredService<XmsgHubService>());
            return services;
        }
        /// <summary>
        /// Adds the hub as a hosted service, and as a singleton so the management API can read it.
        /// </summary>
        /// <param name="services">
        /// The service collection.
        /// </param>
        /// <param name="configureOptions">
        /// Sets the hub's options; called at each start of the hub.
        /// </param>
        /// <returns>
        /// The same collection.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="configureOptions"/> is null.
        /// </exception>
        public static IServiceCollection AddXmsgHub(this IServiceCollection services, Action<XmsgHubOptions> configureOptions)
        {
            ArgumentNullException.ThrowIfNull(configureOptions);

            // The settings are made at each start by calling the configure step again, so a step that reads the
            // settings file uses what is saved now (a Restart uses the settings saved since, 2026-12-26).
            services.AddSingleton(sp => new XmsgHubService(
                () =>
                {
                    XmsgHubOptions options = new XmsgHubOptions();
                    configureOptions(options);
                    return options;
                },
                sp.GetService<ILoggerFactory>()));
            services.AddHostedService(sp => sp.GetRequiredService<XmsgHubService>());
            return services;
        }
    }
}
