//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using Grpc.Net.Client;

using RetroIO.Protocols.Xmsg.Api;
using RetroIO.Protocols.Xmsg.Plugins.Client;
using RetroIO.Protocols.Xmsg.Sync;

namespace RetroIO.Tools.XmsgSync
{
    /// <summary>
    /// Runs one command against a node: connects to its program port, does the work, and says how it went.
    /// </summary>
    public static class Commands
    {
        /// <summary>
        /// The name the program gives the node, for its logs and admin page.
        /// </summary>
        public const string ProgramName = "xmsg-sync";

        /// <summary>
        /// Connects to the node and runs the command.
        /// </summary>
        /// <param name="command">
        /// The command line.
        /// </param>
        /// <param name="settings">
        /// The settings, with the command line already applied.
        /// </param>
        /// <param name="output">
        /// Where the lines go. No password or token is ever written here.
        /// </param>
        /// <param name="cancel">
        /// Ends a sync, or gives a transfer up (it still says goodbye to the file server).
        /// </param>
        /// <returns>
        /// 0 when it worked, 1 when it did not.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when an argument is null.
        /// </exception>
        public static async Task<int> RunAsync(CommandLine command, SyncSettings settings, TextWriter output, CancellationToken cancel)
        {
            if (command == null)
            {
                throw new ArgumentNullException(nameof(command));
            }

            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            if (output == null)
            {
                throw new ArgumentNullException(nameof(output));
            }

            output.WriteLine("[xmsg-sync] " + command.Command + ": " + settings.Describe());
            using GrpcChannel channel = PluginConnection.CreateChannel(settings.Server, string.IsNullOrEmpty(settings.Pin) ? null : settings.Pin);
            PluginConnection node;
            try
            {
                node = await PluginConnection.ConnectAsync(
                    channel,
                    ProgramName,
                    typeof(Commands).Assembly.GetName().Version?.ToString() ?? "1",
                    string.IsNullOrEmpty(settings.Token) ? null : settings.Token,
                    string.IsNullOrEmpty(settings.User) ? null : settings.User,
                    string.IsNullOrEmpty(settings.Password) ? null : settings.Password,
                    cancel);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is Grpc.Core.RpcException || ex is TimeoutException)
            {
                // C7: refused, not reachable (with the operating system's reason, not only gRPC's "Error connecting to
                // subchannel.") or no answer - each in its own words (PluginConnection.DescribeConnectFailure).
                output.WriteLine("[xmsg-sync] " + PluginConnection.DescribeConnectFailure(ex, settings.Server));
                return 1;
            }

            await using (node)
            {
                if (Array.IndexOf(ToArray(node.NodeFeatures), "remote-letters") < 0)
                {
                    // An older node ignores the machine name and looks *FA-SERVER up on itself (RemoteXroutNames.SendLetter).
                    output.WriteLine("[xmsg-sync] this node cannot send a letter to another machine (no 'remote-letters'); it is too old.");
                    return 1;
                }

                output.WriteLine("[xmsg-sync] connected to node " + node.SystemNumber);
                FaProgramTransfer.LetterSender letters = node.Names.SendLetter;
                FaProgramTransfer.LogLine log = output.WriteLine;
                TimeSpan timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds);
                switch (command.Command)
                {
                    case "push":
                        return Push(node.Kernel, letters, command, settings, timeout, log, cancel);
                    case "pull":
                        return Pull(node.Kernel, letters, command, settings, timeout, log, cancel);
                    case "batch":
                        return Batch(node, command, settings, timeout, log, cancel);
                    default:
                        return Sync(node, letters, settings, timeout, log, cancel);
                }
            }
        }

        /// <summary>
        /// Works out the name a local file gets on the machine: given, or the file's own name with the dot before its
        /// type turned into a colon.
        /// </summary>
        /// <param name="localFile">
        /// The local file.
        /// </param>
        /// <param name="given">
        /// The name given with <c>--as</c>, or null.
        /// </param>
        /// <param name="name">
        /// The name, when this returns true.
        /// </param>
        /// <param name="problem">
        /// Why there is none, when this returns false.
        /// </param>
        /// <returns>
        /// True when there is a name.
        /// </returns>
        public static bool TryMachineName(string localFile, string? given, out string name, out string problem)
        {
            problem = string.Empty;
            if (given != null)
            {
                name = given.ToUpperInvariant();
                return true;
            }

            string leaf = Path.GetFileName(localFile);
            string bare;
            string type;
            if (!SintranFileName.TryConvert(leaf, out bare, out type, out problem))
            {
                name = string.Empty;
                problem = "'" + leaf + "' cannot be a SINTRAN name: " + problem + ". Give one with --as NAME:TYPE.";
                return false;
            }

            name = SintranFileName.ToFileSpec(bare, type);
            return true;
        }

        private static int Push(
            IXmsgKernel kernel,
            FaProgramTransfer.LetterSender letters,
            CommandLine command,
            SyncSettings settings,
            TimeSpan timeout,
            FaProgramTransfer.LogLine log,
            CancellationToken cancel)
        {
            if (!File.Exists(command.Argument))
            {
                log("[push] there is no file at '" + command.Argument + "'");
                return 1;
            }

            string name;
            string problem;
            if (!TryMachineName(command.Argument, command.As, out name, out problem))
            {
                log("[push] " + problem);
                return 1;
            }

            FaTarget target = NewTarget(settings, name);
            byte[] content = File.ReadAllBytes(command.Argument);

            // Create unless --replace: a one-shot is a person at a keyboard, and silently replacing a file they asked
            // to create is the wrong way round (xmsgrunner TryCreatePush).
            FaPushTransfer push = new FaPushTransfer(kernel, letters, target, content, !command.Replace);
            push.Log = log;
            push.Timeout = timeout;
            bool worked = push.Run(cancel);
            if (!worked && push.SintranError == 62)
            {
                log("[push] the file is already there; give --replace to replace it.");
            }

            return worked ? 0 : 1;
        }

        private static int Pull(
            IXmsgKernel kernel,
            FaProgramTransfer.LetterSender letters,
            CommandLine command,
            SyncSettings settings,
            TimeSpan timeout,
            FaProgramTransfer.LogLine log,
            CancellationToken cancel)
        {
            string name = command.Argument.ToUpperInvariant();

            // The name with the type's colon turned back into a dot, the reverse of a push (xmsgrunner TryCreatePull).
            string localPath = command.To ?? name.Replace(':', '.');

            // REFUSED RATHER THAN OVERWRITTEN: pulling is usually done to compare with what is here
            // (xmsgrunner TryCreatePull).
            if (File.Exists(localPath))
            {
                log("[pull] '" + localPath + "' already exists; move it or give --to");
                return 1;
            }

            FaPullTransfer pull = new FaPullTransfer(kernel, letters, NewTarget(settings, name), localPath);
            pull.Log = log;
            pull.Timeout = timeout;
            return pull.Run(cancel) ? 0 : 1;
        }

        private static int Sync(
            PluginConnection node,
            FaProgramTransfer.LetterSender letters,
            SyncSettings settings,
            TimeSpan timeout,
            FaProgramTransfer.LogLine log,
            CancellationToken cancel)
        {
            if (string.IsNullOrEmpty(settings.Folder))
            {
                log("[sync] no folder: give --folder DIR or --root DIR, or Folder in the settings file.");
                return 1;
            }

            ProgramSyncAgent agent = new ProgramSyncAgent(node.Kernel, letters, settings.FoldSintranPasswords());
            agent.Log = log;
            agent.Timeout = timeout;
            FolderSync sync = new FolderSync(
                settings.Folder,
                settings.Machine.ToUpperInvariant(),
                settings.Root ? FolderSync.RootMarker : settings.SintranUser,
                agent,
                TimeSpan.FromSeconds(settings.QuietSeconds),
                TimeSpan.FromSeconds(settings.ScanSeconds),
                string.IsNullOrEmpty(settings.PullFolder) ? null : settings.PullFolder,
                settings.GetStateFolder(),
                log);

            while (!cancel.IsCancellationRequested && !node.IsClosed)
            {
                if (!sync.Step(DateTime.UtcNow))
                {
                    Thread.Sleep(50);
                }
                else if (!agent.Busy)
                {
                    Thread.Sleep(5);
                }
            }

            if (node.IsClosed)
            {
                // When RetroServer stops, the node releases this program's ports (XMSG-PLUGIN-SERVERS.md, "Life of a
                // connection"); a transfer in flight starts again on the next run, the ledger says what was carried.
                log("[sync] the connection to the node ended.");
                return 1;
            }

            return 0;
        }

        private static int Batch(
            PluginConnection node,
            CommandLine command,
            SyncSettings settings,
            TimeSpan timeout,
            FaProgramTransfer.LogLine log,
            CancellationToken cancel)
        {
            if (Array.IndexOf(ToArray(node.NodeFeatures), "letter-parameters") < 0)
            {
                // An older node would drop the parameters without saying so and send a letter *XFTRA cannot read.
                log("[batch] this node cannot put parameters in a letter's header (no 'letter-parameters'); it is too old.");
                return 1;
            }

            BatchLetter batch = new BatchLetter(
                node.Kernel,
                node.Names.SendLetter,
                settings.Machine.ToUpperInvariant(),
                settings.SintranUser.ToUpperInvariant(),
                command.Argument.ToUpperInvariant(),
                (command.Out ?? BatchLetter.DefaultOutputFile).ToUpperInvariant());
            batch.Log = log;
            return batch.Run(timeout, cancel) ? 0 : 1;
        }

        private static FaTarget NewTarget(SyncSettings settings, string name)
        {
            FaTarget target = new FaTarget(settings.Machine, settings.SintranUser, name);
            ushort word;
            if (settings.FoldSintranPasswords().TryGetValue(target.User, out word))
            {
                target.PasswordWord = word;
            }

            return target;
        }

        private static string[] ToArray(System.Collections.Generic.IReadOnlyList<string> list)
        {
            string[] array = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                array[i] = list[i];
            }

            return array;
        }
    }
}
