//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.OpenApi.Models;
using RetroIO.Management.Api.Authentication;
using RetroIO.Management.Api.Hubs;
using RetroIO.Management.Api.Services;
using RetroIO.Management.Contracts;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Server.Hosting;

namespace RetroIO.Management.Api;

/// <summary>
/// Adds the management API to a host.
/// </summary>
/// <remarks>
/// These two calls replace what used to be this project's own <c>Program.cs</c>. Putting them in
/// the library is what lets the API be served from the SAME process that runs the protocol
/// servers, which is the only way the TNFS, Econet and Server endpoints can report real numbers:
/// they need the live <c>SessionManager</c> and statistics objects, and those cannot cross a
/// process boundary.
///
/// Deliberately NOT registered here: identity, security and the protocol servers. Those belong to
/// the host's own composition (see <c>RetroIO.Server.Hosting</c>), so that a host which already
/// registered them does not get a second, conflicting set.
/// </remarks>
public static class ManagementApiExtensions
{
    /// <summary>
    /// Registers the management API's controllers, SignalR hub, live push service and the
    /// in-memory log buffer the Logs endpoints read from.
    /// </summary>
    /// <param name="services">
    /// Service collection to add to.
    /// </param>
    /// <param name="loggingBuilder">
    /// The host's logging builder. The in-memory log provider is attached to it so the Logs
    /// endpoints return the log of the process that is actually serving.
    /// </param>
    /// <param name="maxLogEntries">
    /// How many log entries the in-memory buffer keeps when server-settings.json does not exist. When the
    /// file exists, its MaxLogEntries is used instead.
    /// </param>
    /// <param name="enableSwagger">
    /// Whether to register the Swagger/OpenAPI generator.
    /// </param>
    /// <param name="tokenLifetime">
    /// How long an issued bearer token stays valid. Null means eight hours, long enough for a
    /// working day at the console without leaving a stolen token useful indefinitely.
    /// </param>
    /// <param name="serverSettingsFolder">
    /// The folder server-settings.json is read from. Null means the per-user config folder
    /// (<see cref="ServerSettingsFile.GetDefaultFolder"/>), the same one the settings page writes to.
    /// Tests pass a temporary folder.
    /// </param>
    /// <returns>
    /// The same collection, for chaining.
    /// </returns>
    public static IServiceCollection AddRetroManagementApi(
        this IServiceCollection services,
        ILoggingBuilder loggingBuilder,
        int maxLogEntries = 1000,
        bool enableSwagger = true,
        TimeSpan? tokenLifetime = null,
        string? serverSettingsFolder = null)
    {
        // One buffer shared by the logging pipeline and the Logs controller. Registered as a
        // concrete singleton because LogsController takes the concrete type.
        InMemoryLogProvider logProvider = new InMemoryLogProvider(maxEntries: maxLogEntries);

        // server-settings.json, which the settings page writes. When it exists its LogLevel and
        // MaxLogEntries win over the host's count; when it does not, the buffer keeps the host's
        // count at the level the settings page reports as the default (Information), so what the
        // page shows is what the server does. A value in the file that cannot be used is reported
        // on the console and the buffer keeps what it had, never a guess.
        string settingsFolder = serverSettingsFolder ?? ServerSettingsFile.GetDefaultFolder();
        ServerSettingsDto serverSettings;
        if (ServerSettingsFile.Exists(settingsFolder))
        {
            serverSettings = ServerSettingsFile.Load(settingsFolder);
        }
        else
        {
            serverSettings = new ServerSettingsDto
            {
                LogLevel = ServerSettingsFile.DefaultLogLevel,
                MaxLogEntries = maxLogEntries
            };
        }

        string? settingsProblem = ServerSettingsFile.Apply(serverSettings, logProvider);
        if (settingsProblem != null)
        {
            Console.WriteLine(ServerSettingsFile.FileName + ": " + settingsProblem);
        }

        services.AddSingleton(logProvider);
        loggingBuilder.AddProvider(logProvider);

        // AddApplicationPart is the mechanism that matters here: controllers live in THIS
        // assembly, not in the host's, so without it the host discovers none of them.
        services.AddControllers()
            .AddApplicationPart(typeof(ManagementApiExtensions).Assembly);

        services.AddSignalR();

        // ---------------- authentication ----------------
        // Every endpoint below is refused without a bearer token from /api/v1/auth/login. Until
        // this existed the API had no authentication of any kind -- no [Authorize], no
        // AddAuthentication -- and all 38 endpoints (create users, change passwords, edit
        // firewall rules, start and stop the server) answered anyone who could reach the port.

        ManagementTokenService tokenService = new ManagementTokenService(
            RetroServerHostingExtensions.EnsureRetroFsDataPath(),
            tokenLifetime ?? TimeSpan.FromHours(8));

        services.AddSingleton(tokenService);

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                // Validated with the very parameters the issuer signs with, rather than a second
                // set assembled here that could drift out of agreement with them.
                options.TokenValidationParameters = tokenService.ValidationParameters;

                options.Events = new JwtBearerEvents
                {
                    OnMessageReceived = context =>
                    {
                        // A WebSocket handshake cannot carry an Authorization header, so SignalR
                        // passes the token in the query string. Accept it there for the hub path
                        // ONLY -- honouring it everywhere would put tokens into request logs,
                        // browser history and Referer headers.
                        string? token = context.Request.Query[ManagementAuth.AccessTokenQueryParameter];

                        if (!string.IsNullOrEmpty(token) &&
                            context.HttpContext.Request.Path.StartsWithSegments(ServerHubMethods.HubPath))
                        {
                            context.Token = token;
                        }

                        return Task.CompletedTask;
                    }
                };
            });

        services.AddAuthorization(options =>
        {
            // Management is an administrator function. A valid token for a non-admin account
            // authenticates the caller but does not authorise them here.
            options.AddPolicy(ManagementAuth.PolicyName, policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.RequireClaim(ManagementAuth.AdminClaim, "true");
            });

            // Anything that forgets an explicit attribute still lands on the strict policy, so a
            // new controller cannot be accidentally anonymous.
            options.FallbackPolicy = options.GetPolicy(ManagementAuth.PolicyName);
        });

        if (enableSwagger)
        {
            services.AddEndpointsApiExplorer();
            services.AddSwaggerGen(c =>
            {
                c.SwaggerDoc("v1", new()
                {
                    Title = "RetroFS Management API",
                    Version = "v1",
                    Description = "REST API for managing RetroFS servers"
                });

                // Without this the Swagger UI cannot send a token, so every "Try it out" on a
                // real endpoint would come back 401 and look like a broken API.
                c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
                {
                    Name = "Authorization",
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    BearerFormat = "JWT",
                    In = ParameterLocation.Header,
                    Description = "Token from POST /api/v1/auth/login"
                });

                c.AddSecurityRequirement(new OpenApiSecurityRequirement
                {
                    {
                        new OpenApiSecurityScheme
                        {
                            Reference = new OpenApiReference
                            {
                                Type = ReferenceType.SecurityScheme,
                                Id = "Bearer"
                            }
                        },
                        Array.Empty<string>()
                    }
                });
            });
        }

        services.AddSingleton<IServerManager, ServerManager>();

        // The protocol servers' on/off switches. RetroServer's composition registers the filled list first; a host that
        // runs the API on its own gets an empty one, so the protocols endpoint answers with nothing to switch.
        services.TryAddSingleton<ProtocolServerSwitches>();

        // Only added if the host has not already supplied one. A host that runs the protocol
        // servers registers its own backend, and that one must win.
        services.TryAddFileSystemBackend();

        services.AddHostedService<LiveDataService>();

        return services;
    }

    /// <summary>
    /// Adds the authentication and authorization middleware the management API needs.
    /// </summary>
    /// <param name="app">
    /// The host's application builder.
    /// </param>
    /// <returns>
    /// The same builder, for chaining.
    /// </returns>
    /// <remarks>
    /// A host that registers the API but forgets this call would authenticate nobody and let
    /// every request through, so it lives here beside the registration rather than being left as
    /// two lines each host has to remember. Order matters: authentication must run before
    /// authorization, and both before the endpoints are dispatched.
    /// </remarks>
    public static IApplicationBuilder UseRetroManagementApi(this IApplicationBuilder app)
    {
        return UseRetroManagementApi(app, enableSwagger: false);
    }

    /// <summary>
    /// Adds authentication and authorization, and the Swagger page when it was registered.
    /// </summary>
    /// <param name="app">
    /// Application builder from the host.
    /// </param>
    /// <param name="enableSwagger">
    /// True to serve the API description at <c>/swagger/v1/swagger.json</c> and its page at
    /// <c>/swagger</c>; pass the same value given to <see cref="AddRetroManagementApi"/>.
    /// </param>
    /// <returns>
    /// The same builder, for chaining.
    /// </returns>
    /// <remarks>
    /// The page and the description are served without a login (the page cannot send a token for
    /// its own description); they hold the API's shape, no data, and every call made from the
    /// page still needs a login. Until 2026-11-23 the description was built but never served, while
    /// the start-up banner printed the page's address.
    /// </remarks>
    public static IApplicationBuilder UseRetroManagementApi(this IApplicationBuilder app, bool enableSwagger)
    {
        if (enableSwagger)
        {
            app.UseSwagger();
            app.UseSwaggerUI();
        }

        app.UseAuthentication();
        app.UseAuthorization();
        return app;
    }

    /// <summary>
    /// Maps the management API's controller routes and its SignalR hub.
    /// </summary>
    /// <param name="endpoints">
    /// Endpoint route builder from the host.
    /// </param>
    /// <returns>
    /// The same builder, for chaining.
    /// </returns>
    public static IEndpointRouteBuilder MapRetroManagementApi(this IEndpointRouteBuilder endpoints)
    {
        // The fallback policy already covers the controllers; RequireAuthorization on the hub is
        // explicit because a hub is mapped, not attributed, and is easy to overlook.
        endpoints.MapControllers();
        endpoints.MapHub<ServerHub>(ServerHubMethods.HubPath)
                 .RequireAuthorization(ManagementAuth.PolicyName);
        return endpoints;
    }

    /// <summary>
    /// Registers <see cref="LocalFileSystemBackend"/> unless the host already registered an
    /// <see cref="IFileSystemBackend"/>.
    /// </summary>
    /// <param name="services">
    /// Service collection to add to.
    /// </param>
    private static void TryAddFileSystemBackend(this IServiceCollection services)
    {
        for (int i = 0; i < services.Count; i++)
        {
            if (services[i].ServiceType == typeof(IFileSystemBackend))
            {
                return;
            }
        }

        // The rights check sits in front of the storage, so it is the one place rights are checked.
        services.AddSingleton<IFileSystemBackend>(sp =>
            new RightsCheckingFileSystemBackend(
                ActivatorUtilities.CreateInstance<LocalFileSystemBackend>(sp),
                sp.GetService<RetroIO.Storage.Core.StorageFolderSettings>(),
                sp.GetService<RetroIO.Identity.IRetroIDP>() is RetroIO.Identity.IRetroIDP idp ? new RetroIdpFileFriendDirectory(idp) : null));
    }
}
