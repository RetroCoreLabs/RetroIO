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

namespace RetroIO.Tools.XmsgSync
{
    /// <summary>
    /// <c>xmsg-sync</c>: copies files to and from a SINTRAN machine through RetroServer's XMSG node.
    /// </summary>
    internal static class Program
    {
        private static async Task<int> Main(string[] args)
        {
            CommandLine command;
            string error;
            if (!CommandLine.TryParse(args, out command, out error))
            {
                Console.Error.WriteLine(error);
                Console.Error.WriteLine(CommandLine.Usage);
                return 2;
            }

            SyncSettings settings;
            string config = command.Config ?? Path.Combine(AppContext.BaseDirectory, SyncSettings.DefaultFileName);
            try
            {
                settings = SyncSettings.Load(config);
            }
            catch (JsonException ex)
            {
                Console.Error.WriteLine("The settings file " + config + " is not valid: " + ex.Message);
                return 2;
            }

            command.ApplyTo(settings);

            // Ctrl-C ends a sync, or gives a transfer up; a transfer still says goodbye to the file server.
            using CancellationTokenSource stop = new CancellationTokenSource();
            Console.CancelKeyPress += OnCancel;
            try
            {
                return await Commands.RunAsync(command, settings, Console.Out, stop.Token);
            }
            finally
            {
                Console.CancelKeyPress -= OnCancel;
            }

            void OnCancel(object? sender, ConsoleCancelEventArgs e)
            {
                e.Cancel = true;
                stop.Cancel();
            }
        }
    }
}
