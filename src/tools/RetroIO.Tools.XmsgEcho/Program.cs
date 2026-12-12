//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Grpc.Net.Client;

using RetroIO.Protocols.Xmsg;
using RetroIO.Protocols.Xmsg.Api;
using RetroIO.Protocols.Xmsg.Plugins.Client;

namespace RetroIO.Tools.XmsgEcho
{
    /// <summary>
    /// <c>xmsg-echo</c>: runs XECHO or XPING as a program plugged into RetroServer's XMSG node.
    /// </summary>
    public static class Program
    {
        /// <summary>
        /// The environment variable that may hold the RetroServer password instead of the settings file.
        /// </summary>
        public const string PasswordVariable = "XMSG_ECHO_PASSWORD";

        private const string Usage =
            "usage: xmsg-echo echo [--name XECHO] [options]\r\n" +
            "       xmsg-echo ping [--name XECHO] [--count 3] [options]\r\n" +
            "options:\r\n" +
            "  --config FILE      the settings file (default xmsg-echo.json next to the program)\r\n" +
            "  --node ADDRESS     the node's program port, http://127.0.0.1:5011 or https://server:5011\r\n" +
            "  --pin THUMBPRINT   the SHA-256 thumbprint the node's certificate must have\r\n" +
            "  --login USER       the RetroServer user (the password comes from the settings file or " + PasswordVariable + ")\r\n" +
            "The settings file (all optional):\r\n" +
            "  { \"Node\": \"http://127.0.0.1:5011\", \"Pin\": \"\", \"Token\": \"\", \"User\": \"\", \"Password\": \"\" }\r\n" +
            "Passwords and the token are never taken from the command line: it shows in the process list.";

        private static Task<int> Main(string[] args)
        {
            return RunAsync(args, Console.Out, Console.Error, Environment.GetEnvironmentVariable(PasswordVariable));
        }

        /// <summary>
        /// Runs the program: reads the command line and the settings, connects to the node, and runs XECHO or XPING.
        /// </summary>
        /// <param name="args">
        /// The command line.
        /// </param>
        /// <param name="output">
        /// Where XECHO's and XPING's lines go.
        /// </param>
        /// <param name="error">
        /// Where a wrong command line or a failed connect is reported. No password or token is ever written here.
        /// </param>
        /// <param name="passwordFromEnvironment">
        /// The value of <see cref="PasswordVariable"/>, used when the settings file has no password.
        /// </param>
        /// <returns>
        /// 0 when everything was answered, 1 on a failed connect, an XMSG error or a wrong answer, 2 for a wrong command
        /// line.
        /// </returns>
        public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, string? passwordFromEnvironment)
        {
            if (args == null)
            {
                throw new ArgumentNullException(nameof(args));
            }

            if (output == null)
            {
                throw new ArgumentNullException(nameof(output));
            }

            if (error == null)
            {
                throw new ArgumentNullException(nameof(error));
            }

            if (args.Length == 0 || (args[0] != "echo" && args[0] != "ping"))
            {
                error.WriteLine(Usage);
                return 2;
            }

            string name = "XECHO";
            int count = 3;
            string config = Path.Combine(AppContext.BaseDirectory, "xmsg-echo.json");
            string? node = null;
            string? pin = null;
            string? login = null;
            for (int i = 1; i < args.Length; i++)
            {
                string option = args[i].ToLowerInvariant();
                if (option == "--password" || option == "--token")
                {
                    error.WriteLine(option + " is not taken on the command line, which shows in the process list; put it in the "
                        + "settings file, or the password in " + PasswordVariable + ".");
                    return 2;
                }

                if (i + 1 >= args.Length)
                {
                    error.WriteLine(Usage);
                    return 2;
                }

                switch (option)
                {
                    case "--name":
                        name = args[++i];
                        break;
                    case "--count":
                        if (!int.TryParse(args[++i], out count) || count < 1)
                        {
                            error.WriteLine("--count needs a number of 1 or more.");
                            return 2;
                        }

                        break;
                    case "--config":
                        config = args[++i];
                        break;
                    case "--node":
                        node = args[++i];
                        break;
                    case "--pin":
                        pin = args[++i];
                        break;
                    case "--login":
                        login = args[++i];
                        break;
                    default:
                        error.WriteLine(Usage);
                        return 2;
                }
            }

            Settings settings = Settings.Load(config);
            if (node != null)
            {
                settings.Node = node;
            }

            if (pin != null)
            {
                settings.Pin = pin;
            }

            if (login != null)
            {
                settings.User = login;
            }

            if (string.IsNullOrEmpty(settings.Password))
            {
                settings.Password = passwordFromEnvironment;
            }

            using GrpcChannel channel = PluginConnection.CreateChannel(settings.Node, string.IsNullOrEmpty(settings.Pin) ? null : settings.Pin);
            PluginConnection connection;
            try
            {
                connection = await PluginConnection.ConnectAsync(
                    channel,
                    "xmsg-echo",
                    "1",
                    string.IsNullOrEmpty(settings.Token) ? null : settings.Token,
                    string.IsNullOrEmpty(settings.User) ? null : settings.User,
                    string.IsNullOrEmpty(settings.Password) ? null : settings.Password).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is Grpc.Core.RpcException || ex is TimeoutException)
            {
                // C7 (Ronny, 2026-12-12): refused, not reachable or no answer, each in its own words; never a stack trace.
                error.WriteLine("xmsg-echo: " + PluginConnection.DescribeConnectFailure(ex, settings.Node));
                return 1;
            }

            await using (connection)
            {
                if (args[0] == "ping")
                {
                    XpingClient ping = new XpingClient(connection.Kernel, connection.Names, output);
                    return ping.Run(name, count, TimeSpan.FromSeconds(10), null) ? 0 : 1;
                }

                XechoServer echo = new XechoServer(connection.Kernel, connection.Names, output);
                if (echo.Open(name) != XroutError.XRSOK)
                {
                    return 1;
                }

                // Ctrl-C ends the server as well as a STOP message does.
                using CancellationTokenSource stop = new CancellationTokenSource();
                ConsoleCancelEventHandler onCancel = (sender, e) =>
                {
                    e.Cancel = true;
                    stop.Cancel();
                };
                Console.CancelKeyPress += onCancel;
                try
                {
                    while (!echo.Stopped && !connection.IsClosed && !stop.IsCancellationRequested)
                    {
                        if (echo.Poll() == 0)
                        {
                            Thread.Sleep(5);
                        }
                    }
                }
                finally
                {
                    Console.CancelKeyPress -= onCancel;
                }

                return 0;
            }
        }

        /// <summary>
        /// The program's settings file: where the node is, the certificate pin, the token and the login. A token or
        /// password never goes on the command line, where the process list would show it.
        /// </summary>
        private sealed class Settings
        {
            public string Node { get; set; } = "http://127.0.0.1:5011";

            public string? Pin { get; set; }

            public string? Token { get; set; }

            public string? User { get; set; }

            public string? Password { get; set; }

            public static Settings Load(string path)
            {
                if (!File.Exists(path))
                {
                    return new Settings();
                }

                Settings? read = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path));
                return read ?? new Settings();
            }
        }
    }
}
