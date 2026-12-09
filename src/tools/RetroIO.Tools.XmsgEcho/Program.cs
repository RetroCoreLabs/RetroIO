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
    internal static class Program
    {
        private const string Usage =
            "usage: xmsg-echo echo [--name XECHO] [--config FILE]\r\n" +
            "       xmsg-echo ping [--name XECHO] [--count 3] [--config FILE]\r\n" +
            "The node address and token come from the settings file (default xmsg-echo.json next to the program):\r\n" +
            "  { \"Node\": \"http://127.0.0.1:5011\", \"Token\": \"\" }";

        private static async Task<int> Main(string[] args)
        {
            if (args.Length == 0 || (args[0] != "echo" && args[0] != "ping"))
            {
                Console.Error.WriteLine(Usage);
                return 2;
            }

            string name = "XECHO";
            int count = 3;
            string config = Path.Combine(AppContext.BaseDirectory, "xmsg-echo.json");
            for (int i = 1; i < args.Length; i++)
            {
                if (i + 1 >= args.Length)
                {
                    Console.Error.WriteLine(Usage);
                    return 2;
                }

                switch (args[i])
                {
                    case "--name":
                        name = args[++i];
                        break;
                    case "--count":
                        if (!int.TryParse(args[++i], out count) || count < 1)
                        {
                            Console.Error.WriteLine("--count needs a number of 1 or more.");
                            return 2;
                        }

                        break;
                    case "--config":
                        config = args[++i];
                        break;
                    default:
                        Console.Error.WriteLine(Usage);
                        return 2;
                }
            }

            Settings settings = Settings.Load(config);

            using GrpcChannel channel = GrpcChannel.ForAddress(settings.Node);
            await using PluginConnection node = await PluginConnection.ConnectAsync(
                channel, "xmsg-echo", "1", string.IsNullOrEmpty(settings.Token) ? null : settings.Token);

            if (args[0] == "ping")
            {
                XpingClient ping = new XpingClient(node.Kernel, node.Names, Console.Out);
                return ping.Run(name, count, TimeSpan.FromSeconds(10), null) ? 0 : 1;
            }

            XechoServer echo = new XechoServer(node.Kernel, node.Names, Console.Out);
            if (echo.Open(name) != XroutError.XRSOK)
            {
                return 1;
            }

            // Ctrl-C ends the server as well as a STOP message does.
            using CancellationTokenSource stop = new CancellationTokenSource();
            Console.CancelKeyPress += (sender, e) =>
            {
                e.Cancel = true;
                stop.Cancel();
            };

            while (!echo.Stopped && !node.IsClosed && !stop.IsCancellationRequested)
            {
                if (echo.Poll() == 0)
                {
                    Thread.Sleep(5);
                }
            }

            return 0;
        }

        /// <summary>
        /// The program's settings file: where the node is and the token. A token never goes on the command
        /// line, where the process list would show it.
        /// </summary>
        private sealed class Settings
        {
            public string Node { get; set; } = "http://127.0.0.1:5011";

            public string? Token { get; set; }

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
