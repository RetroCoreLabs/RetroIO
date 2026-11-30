//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RetroIO.Protocols.Zosmf.Tests.Live
{
    /// <summary>
    /// Who the live tests log on as, and which server they use, read from a file in the user's
    /// profile so that no password is ever in this repository (the same rule as RetroTerm's TK5
    /// tests and their tk5-tests.json).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The file is <c>%USERPROFILE%\.retroterm\mvsmf-tests.json</c>:
    /// <code>
    /// { "user": "HERC01", "password": "...", "host": "127.0.0.1", "port": 8080, "tn3270Port": 3270 }
    /// </code>
    /// The user must be able to create data sets under its own name and submit jobs; HERC01 of the
    /// container can.
    /// </para>
    /// <para>
    /// "host", "port" and "tn3270Port" are optional. Without "host" the tests start their own TK5
    /// container (<see cref="MvsMfContainer"/>). With it they use the server already running there
    /// and start nothing. The environment variables MVSMF_HOST, MVSMF_PORT and MVSMF_TN3270_PORT win
    /// over the file.
    /// </para>
    /// </remarks>
    internal sealed class MvsMfSettings
    {
        /// <summary>
        /// The environment variable that names a running server's host.
        /// </summary>
        public const string HostVariable = "MVSMF_HOST";

        /// <summary>
        /// The environment variable that names a running server's HTTP port.
        /// </summary>
        public const string PortVariable = "MVSMF_PORT";

        /// <summary>
        /// The environment variable that names a running server's 3270 port.
        /// </summary>
        public const string Tn3270PortVariable = "MVSMF_TN3270_PORT";

        public string User { get; private set; } = string.Empty;

        public string Password { get; private set; } = string.Empty;

        /// <summary>
        /// Gets the host of a running server, or an empty string when the tests start their own.
        /// </summary>
        public string Host { get; private set; } = string.Empty;

        /// <summary>
        /// Gets the HTTP port of a running server; 0 when not set.
        /// </summary>
        public int Port { get; private set; }

        /// <summary>
        /// Gets the 3270 port of a running server; 0 when not set.
        /// </summary>
        public int Tn3270Port { get; private set; }

        /// <summary>
        /// Gets whether the file was found.
        /// </summary>
        public bool FileFound { get; private set; }

        public static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".retroterm", "mvsmf-tests.json");

        /// <summary>
        /// Reads the file (when there is one) and the environment variables. Never throws for a
        /// missing file: the caller decides what a missing value means.
        /// </summary>
        /// <returns>
        /// The settings found.
        /// </returns>
        public static MvsMfSettings Load()
        {
            var settings = new MvsMfSettings();
            string path = FilePath;
            if (File.Exists(path))
            {
                settings.FileFound = true;
                using JsonDocument json = JsonDocument.Parse(File.ReadAllText(path));
                JsonElement root = json.RootElement;
                settings.User = ReadString(root, "user");
                settings.Password = ReadString(root, "password");
                settings.Host = ReadString(root, "host");
                settings.Port = ReadInt(root, "port");
                settings.Tn3270Port = ReadInt(root, "tn3270Port");
            }

            string? host = Environment.GetEnvironmentVariable(HostVariable);
            if (!string.IsNullOrWhiteSpace(host))
            {
                settings.Host = host.Trim();
            }

            settings.Port = ReadIntVariable(PortVariable, settings.Port);
            settings.Tn3270Port = ReadIntVariable(Tn3270PortVariable, settings.Tn3270Port);
            return settings;
        }

        private static string ReadString(JsonElement root, string name)
        {
            if (root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String)
            {
                return value.GetString() ?? string.Empty;
            }

            return string.Empty;
        }

        private static int ReadInt(JsonElement root, string name)
        {
            if (root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number)
            {
                return value.GetInt32();
            }

            return 0;
        }

        private static int ReadIntVariable(string name, int fallback)
        {
            string? text = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrWhiteSpace(text))
            {
                return fallback;
            }

            // A value that is not a number is a mistake in the settings; it fails loudly.
            return int.Parse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// Finds the mvsMF server for the live tests: a running one named by the settings, or a TK5
    /// container started here and always stopped and removed afterwards.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Image <c>ghcr.io/mvslovers/tk5:latest</c> (MVSMF.md measured digest sha256:2e4210c4...). The
    /// container is found and removed by its name, <see cref="ContainerName"/>, never by image.
    /// </para>
    /// <para>
    /// When no server is there (no settings file, no Docker, no image, or nothing answering at the
    /// address the settings name) <see cref="SkipReason"/> says so and the tests skip with
    /// <see cref="SkipMessage"/> (decided by Ronny, 30 November 2026). Anything else that stops the
    /// start, such as a host port already taken, is <see cref="StartError"/> and the tests fail.
    /// </para>
    /// <para>
    /// The host ports below are fixed on purpose and checked before the start: when one is already in
    /// use the tests FAIL naming it; they never pick another port silently.
    /// </para>
    /// </remarks>
    public sealed class MvsMfContainer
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

        // A server the settings name is already running, so it gets a short look only.
        private static readonly TimeSpan RunningServerDeadline = TimeSpan.FromSeconds(10);

        private bool _startedContainer;

        /// <summary>
        /// Gets the settings read from the user's profile and the environment.
        /// </summary>
        internal MvsMfSettings Settings { get; private set; } = new MvsMfSettings();

        /// <summary>
        /// Gets the mvsMF address.
        /// </summary>
        public Uri BaseAddress { get; private set; } = new Uri("http://127.0.0.1:" + HttpPort + "/");

        /// <summary>
        /// Gets the host the 3270 port is on.
        /// </summary>
        public string Tn3270Host { get; private set; } = "127.0.0.1";

        /// <summary>
        /// Gets the 3270 port the tests use; 0 when a running server was named without one.
        /// </summary>
        public int Tn3270PortInUse { get; private set; } = Tn3270Port;

        /// <summary>
        /// Gets how long the server took until mvsMF answered, measured by this run.
        /// </summary>
        public TimeSpan StartTime { get; private set; }

        /// <summary>
        /// Gets why no server is there, or null. The tests skip with <see cref="SkipMessage"/>.
        /// </summary>
        public string? SkipReason { get; private set; }

        /// <summary>
        /// Gets the error that stopped a server that is there from being used, or null. Each test
        /// fails with it.
        /// </summary>
        public string? StartError { get; private set; }

        /// <summary>
        /// Gets the full text the tests skip with: what they need, where its address comes from, the
        /// address expected, and what the server must serve.
        /// </summary>
        public string SkipMessage
        {
            get
            {
                string expected;
                if (Settings.Host.Length > 0)
                {
                    expected = Settings.Host + ":" + (Settings.Port > 0 ? Settings.Port.ToString(CultureInfo.InvariantCulture) : "(port not set)");
                }
                else
                {
                    expected = "not set (so the tests start Docker image " + Image + " as container " + ContainerName + " at 127.0.0.1:" + HttpPort + ")";
                }

                return "Skipped: no MVS server for the mvsMF live tests. " + SkipReason +
                    " These tests need an MVS 3.8 TK5 system with the MVS/MF (mvsMF, z/OSMF-style REST) interface." +
                    " The address of a running one comes from the environment variables " + MvsMfSettings.HostVariable + " and " + MvsMfSettings.PortVariable +
                    " (and " + MvsMfSettings.Tn3270PortVariable + " for its 3270 port), or from \"host\", \"port\" and \"tn3270Port\" in " + MvsMfSettings.FilePath +
                    "; that file must also hold \"user\" and \"password\"." +
                    " Expected address: " + expected + "." +
                    " The server must answer /zosmf/info as MVS 3.8j with mvsMF 1.3.0 and realm TK5R, and the user (HERC01 on TK5) must be able to log on," +
                    " create, write, read, list and delete partitioned and sequential data sets under its own name, list SYS1.P* data sets," +
                    " and submit jobs (CLASS=A, MSGCLASS=X), read their JES2 spool output and purge them.";
            }
        }

        /// <summary>
        /// Makes a client logged on as the settings user.
        /// </summary>
        /// <returns>
        /// A new client.
        /// </returns>
        public ZosmfClient NewClient()
        {
            return new ZosmfClient(BaseAddress, Settings.User, Settings.Password);
        }

        /// <summary>
        /// Finds or starts the server. Sets <see cref="SkipReason"/> or <see cref="StartError"/>
        /// when it cannot.
        /// </summary>
        /// <returns>
        /// A task that ends when the server answers or the reason is known.
        /// </returns>
        public async Task StartAsync()
        {
            Settings = MvsMfSettings.Load();

            // A running server is looked for first, so a wrong address is named even when the
            // settings file with the user is missing too.
            if (Settings.Host.Length > 0)
            {
                await UseRunningServerAsync().ConfigureAwait(false);
                if (SkipReason != null)
                {
                    return;
                }
            }

            if (!Settings.FileFound)
            {
                SkipReason = "The settings file " + MvsMfSettings.FilePath + " is not there.";
                return;
            }

            if (Settings.User.Length == 0 || Settings.Password.Length == 0)
            {
                SkipReason = "The settings file " + MvsMfSettings.FilePath + " has no \"user\" or no \"password\".";
                return;
            }

            if (Settings.Host.Length == 0)
            {
                await StartContainerAsync().ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Stops and removes the container, but only when this run started it.
        /// </summary>
        /// <returns>
        /// A task that ends when docker has removed it.
        /// </returns>
        public async Task StopAsync()
        {
            if (_startedContainer)
            {
                await Docker("rm -f " + ContainerName, allowFailure: true).ConfigureAwait(false);
            }
        }

        private async Task UseRunningServerAsync()
        {
            if (Settings.Port <= 0)
            {
                SkipReason = "A host is set (" + Settings.Host + ") but no port.";
                return;
            }

            BaseAddress = new Uri("http://" + Settings.Host + ":" + Settings.Port.ToString(CultureInfo.InvariantCulture) + "/");
            Tn3270Host = Settings.Host;
            Tn3270PortInUse = Settings.Tn3270Port;

            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < RunningServerDeadline)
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

            SkipReason = "Nothing answered as mvsMF at " + BaseAddress + " within " + RunningServerDeadline.TotalSeconds.ToString(CultureInfo.InvariantCulture) + " seconds.";
        }

        private async Task StartContainerAsync()
        {
            // Docker must be installed and its engine running; "docker version" asks the engine.
            DockerResult version = await Docker("version --format {{.Server.Version}}", allowFailure: false).ConfigureAwait(false);
            if (!version.Ran)
            {
                SkipReason = version.Error;
                return;
            }

            if (version.Error.Length > 0)
            {
                SkipReason = "The Docker engine is not running (" + version.Error + ").";
                return;
            }

            DockerResult image = await Docker("image inspect " + Image, allowFailure: false).ConfigureAwait(false);
            if (image.Error.Length > 0)
            {
                SkipReason = "The Docker image " + Image + " is not on this computer (docker pull " + Image + " fetches it).";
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
            DockerResult started = await Docker(run, allowFailure: false).ConfigureAwait(false);
            _startedContainer = true;
            if (started.Error.Length > 0)
            {
                StartError = started.Error;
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

        /// <summary>
        /// What one docker command did.
        /// </summary>
        private readonly struct DockerResult
        {
            public DockerResult(bool ran, string error)
            {
                Ran = ran;
                Error = error;
            }

            /// <summary>
            /// Gets whether the docker program could be started at all.
            /// </summary>
            public bool Ran { get; }

            /// <summary>
            /// Gets an empty string on success, otherwise the error text.
            /// </summary>
            public string Error { get; }
        }

        /// <summary>
        /// Runs one docker command and waits for it.
        /// </summary>
        /// <returns>
        /// Whether docker ran, and an empty error text on success.
        /// </returns>
        private static async Task<DockerResult> Docker(string arguments, bool allowFailure)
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
                return new DockerResult(false, "Docker is not installed or not on the PATH (" + e.Message + ").");
            }

            if (process == null)
            {
                return new DockerResult(false, "Docker could not be started.");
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
                    return new DockerResult(true, "docker " + arguments + " failed with exit code " + process.ExitCode + ": " + err.Trim());
                }

                return new DockerResult(true, string.Empty);
            }
        }
    }
}
