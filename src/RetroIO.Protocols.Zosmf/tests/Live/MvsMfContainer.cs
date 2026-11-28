//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Xunit;

namespace RetroIO.Protocols.Zosmf.Tests.Live
{
    /// <summary>
    /// Who the live tests log on as, read from a file in the user's profile so that no password is
    /// ever in this repository (the same rule as RetroTerm's TK5 tests and their tk5-tests.json).
    /// </summary>
    /// <remarks>
    /// The file is <c>%USERPROFILE%\.retroterm\mvsmf-tests.json</c>:
    /// <code>
    /// { "user": "HERC01", "password": "..." }
    /// </code>
    /// The user must be able to create data sets under its own name and submit jobs; HERC01 of the
    /// container can. A missing file FAILS the tests with this text; they never skip, because a test
    /// that quietly does nothing reads as a pass.
    /// </remarks>
    internal sealed class MvsMfSettings
    {
        public string User { get; private set; } = string.Empty;

        public string Password { get; private set; } = string.Empty;

        public static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".retroterm", "mvsmf-tests.json");

        public static MvsMfSettings Load()
        {
            string path = FilePath;
            if (!File.Exists(path))
            {
                throw new Xunit.Sdk.XunitException("The mvsMF live tests need " + path +
                    " with {\"user\": \"HERC01\", \"password\": \"...\"} (a user of the TK5 container that may create data sets and submit jobs). See MvsMfContainer.cs.");
            }

            using JsonDocument json = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement root = json.RootElement;
            return new MvsMfSettings
            {
                User = root.GetProperty("user").GetString() ?? string.Empty,
                Password = root.GetProperty("password").GetString() ?? string.Empty,
            };
        }
    }

    /// <summary>
    /// Starts the mvsMF container for the live tests and always stops and removes it afterwards.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Image <c>ghcr.io/mvslovers/tk5:latest</c> (MVSMF.md measured digest sha256:2e4210c4...). The
    /// container is found and removed by its name, <see cref="ContainerName"/>, never by image.
    /// </para>
    /// <para>
    /// The host ports below are fixed on purpose and checked before the start: when one is already in
    /// use the tests FAIL naming it; they never pick another port silently.
    /// </para>
    /// </remarks>
    public sealed class MvsMfContainer : IAsyncLifetime
    {
        /// <summary>
        /// The container's name; the only handle used to stop and remove it.
        /// </summary>
        public const string ContainerName = "retroio-mvsmf-test";

        /// <summary>
        /// The image.
        /// </summary>
        public const string Image = "ghcr.io/mvslovers/tk5:latest";

        /// <summary>
        /// Host port for the container's HTTPD/mvsMF (8080). Chosen by Ronny, 28 November 2026, to stay
        /// clear of everything else on the development PC; bound to 127.0.0.1 only.
        /// </summary>
        public const int HttpPort = 28080;

        /// <summary>
        /// Host port for the container's FTP server (2121). Same reason as <see cref="HttpPort"/>.
        /// </summary>
        public const int FtpPort = 22121;

        /// <summary>
        /// Host port for the container's 3270 terminals (3270). NEVER host port 3270: that one is
        /// Ronny's own TK5 on the development PC. Chosen by Ronny, 28 November 2026.
        /// </summary>
        public const int Tn3270Port = 23270;

        // Measured: /zosmf/info answered 14.9 s and 11.8 s after docker run. The deadline is generous so
        // a slow machine passes; the poll stops as soon as the server answers.
        private static readonly TimeSpan StartDeadline = TimeSpan.FromSeconds(120);

        /// <summary>
        /// Gets the settings read from the user's profile.
        /// </summary>
        internal MvsMfSettings Settings { get; private set; } = new MvsMfSettings();

        /// <summary>
        /// Gets the mvsMF address.
        /// </summary>
        public Uri BaseAddress { get; } = new Uri("http://127.0.0.1:" + HttpPort + "/");

        /// <summary>
        /// Gets how long the container took until mvsMF answered, measured by this run.
        /// </summary>
        public TimeSpan StartTime { get; private set; }

        /// <summary>
        /// Gets the error that stopped the container from starting, or null. Each test fails with it.
        /// </summary>
        public string? StartError { get; private set; }

        /// <summary>
        /// Makes a client logged on as the settings user.
        /// </summary>
        /// <returns>
        /// A new client.
        /// </returns>
        public ZosmfClient NewClient()
        {
            Require();
            return new ZosmfClient(BaseAddress, Settings.User, Settings.Password);
        }

        /// <summary>
        /// Fails the calling test when the container did not start.
        /// </summary>
        public void Require()
        {
            if (StartError != null)
            {
                throw new Xunit.Sdk.XunitException(StartError);
            }
        }

        /// <inheritdoc/>
        public async Task InitializeAsync()
        {
            try
            {
                Settings = MvsMfSettings.Load();
            }
            catch (Xunit.Sdk.XunitException e)
            {
                StartError = e.Message;
                return;
            }

            // A container of ours left by a run that was killed before it could clean up.
            await Docker("rm -f " + ContainerName, allowFailure: true).ConfigureAwait(false);

            // The same listener table Get-NetTCPConnection -State Listen reads.
            IPEndPoint[] listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
            int[] ports = { HttpPort, FtpPort, Tn3270Port };
            for (int p = 0; p < ports.Length; p++)
            {
                for (int i = 0; i < listeners.Length; i++)
                {
                    if (listeners[i].Port == ports[p])
                    {
                        StartError = "Host port " + ports[p] + " is already in use by another program; the mvsMF test container needs it (see MvsMfContainer.cs). Nothing was started.";
                        return;
                    }
                }
            }

            var clock = Stopwatch.StartNew();
            string run = "run -d --name " + ContainerName +
                " -p 127.0.0.1:" + HttpPort + ":8080 -p 127.0.0.1:" + FtpPort + ":2121 -p 127.0.0.1:" + Tn3270Port + ":3270 " + Image;
            string error = await Docker(run, allowFailure: false).ConfigureAwait(false);
            if (error.Length > 0)
            {
                StartError = error;
                return;
            }

            while (clock.Elapsed < StartDeadline)
            {
                ZosmfDiscovery found = await ZosmfClient.DiscoverAsync(BaseAddress, TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                if (found.Presence == ZosmfPresence.LoginRequired || found.Presence == ZosmfPresence.Found)
                {
                    StartTime = clock.Elapsed;
                    return;
                }

                // Waiting on a condition with a deadline, not sleeping in place of one.
                await Task.Delay(500).ConfigureAwait(false);
            }

            StartError = "mvsMF did not answer on " + BaseAddress + " within " + StartDeadline.TotalSeconds + " seconds of docker run.";
        }

        /// <inheritdoc/>
        public async Task DisposeAsync()
        {
            await Docker("rm -f " + ContainerName, allowFailure: true).ConfigureAwait(false);
        }

        /// <summary>
        /// Runs one docker command and waits for it.
        /// </summary>
        /// <returns>
        /// An empty string on success, otherwise the error text.
        /// </returns>
        private static async Task<string> Docker(string arguments, bool allowFailure)
        {
            var start = new ProcessStartInfo("docker", arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            Process? process;
            try
            {
                process = Process.Start(start);
            }
            catch (System.ComponentModel.Win32Exception e)
            {
                return "docker could not be started (" + e.Message + "). The mvsMF live tests need Docker.";
            }

            if (process == null)
            {
                return "docker could not be started. The mvsMF live tests need Docker.";
            }

            using (process)
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                Task<string> output = process.StandardOutput.ReadToEndAsync(limit.Token);
                Task<string> errors = process.StandardError.ReadToEndAsync(limit.Token);
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
                await output.ConfigureAwait(false);
                string err = await errors.ConfigureAwait(false);
                if (process.ExitCode != 0 && !allowFailure)
                {
                    return "docker " + arguments + " failed with exit code " + process.ExitCode + ": " + err.Trim();
                }

                return string.Empty;
            }
        }
    }

    /// <summary>
    /// The one container shared by every live test class.
    /// </summary>
    [CollectionDefinition("MvsMf")]
    public sealed class MvsMfCollection : ICollectionFixture<MvsMfContainer>
    {
    }
}
