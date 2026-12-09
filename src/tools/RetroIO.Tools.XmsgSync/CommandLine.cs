//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Globalization;

namespace RetroIO.Tools.XmsgSync
{
    /// <summary>
    /// What the command line asks for: the command, its argument, and the settings it changes.
    /// </summary>
    public sealed class CommandLine
    {
        /// <summary>
        /// The text printed for a wrong command line.
        /// </summary>
        public const string Usage =
            "usage: xmsg-sync sync  [--folder DIR | --root DIR] [--pull-folder DIR]\r\n" +
            "       xmsg-sync push  FILE [--as NAME:TYPE] [--replace]\r\n" +
            "       xmsg-sync pull  NAME:TYPE [--to FILE]\r\n" +
            "       xmsg-sync batch INPUT:TYPE [--out OUTPUT:TYPE]\r\n" +
            "options for every command:\r\n" +
            "  --config FILE      the settings file (default xmsg-sync.json next to the program)\r\n" +
            "  --server ADDRESS   the node's program port, http://127.0.0.1:5011 or https://server:5011\r\n" +
            "  --pin THUMBPRINT   the SHA-256 thumbprint the node's certificate must have\r\n" +
            "  --login USER       the RetroServer user (the password comes from the settings file or XMSG_SYNC_PASSWORD)\r\n" +
            "  --machine NAME     the SINTRAN machine, such as D100\r\n" +
            "  --user NAME        the SINTRAN user\r\n" +
            "  --state DIR        where sync keeps its ledger\r\n" +
            "  --timeout SECONDS  how long one transfer may take (240)\r\n" +
            "Passwords are never taken from the command line: it shows in the process list.";

        /// <summary>
        /// Gets the command: <c>sync</c>, <c>push</c>, <c>pull</c> or <c>batch</c>.
        /// </summary>
        public string Command { get; private set; } = string.Empty;

        /// <summary>
        /// Gets the command's argument: the local file for push, the machine's file for pull and batch; empty for sync.
        /// </summary>
        public string Argument { get; private set; } = string.Empty;

        /// <summary>
        /// Gets the settings file given with <c>--config</c>, or null.
        /// </summary>
        public string? Config { get; private set; }

        /// <summary>
        /// Gets the name on the machine given with <c>--as</c> (push), or null.
        /// </summary>
        public string? As { get; private set; }

        /// <summary>
        /// Gets a value indicating whether <c>--replace</c> was given (push).
        /// </summary>
        public bool Replace { get; private set; }

        /// <summary>
        /// Gets the local file given with <c>--to</c> (pull), or null.
        /// </summary>
        public string? To { get; private set; }

        /// <summary>
        /// Gets the batch output file given with <c>--out</c> (batch), or null.
        /// </summary>
        public string? Out { get; private set; }

        private string? Server { get; set; }

        private string? Pin { get; set; }

        private string? Login { get; set; }

        private string? Machine { get; set; }

        private string? User { get; set; }

        private string? Folder { get; set; }

        private bool Root { get; set; }

        private string? PullFolder { get; set; }

        private string? State { get; set; }

        private int Timeout { get; set; }

        /// <summary>
        /// Reads a command line.
        /// </summary>
        /// <param name="args">
        /// The arguments.
        /// </param>
        /// <param name="parsed">
        /// The command line, when this returns true.
        /// </param>
        /// <param name="error">
        /// What is wrong, when this returns false.
        /// </param>
        /// <returns>
        /// True when the command line is good.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="args"/> is null.
        /// </exception>
        public static bool TryParse(string[] args, out CommandLine parsed, out string error)
        {
            if (args == null)
            {
                throw new ArgumentNullException(nameof(args));
            }

            parsed = new CommandLine();
            error = string.Empty;
            if (args.Length == 0)
            {
                error = "no command given.";
                return false;
            }

            string command = args[0].ToLowerInvariant();
            if (command != "sync" && command != "push" && command != "pull" && command != "batch")
            {
                error = "'" + args[0] + "' is not a command.";
                return false;
            }

            parsed.Command = command;
            int i = 1;
            if (command != "sync")
            {
                if (args.Length < 2 || args[1].StartsWith("--", StringComparison.Ordinal))
                {
                    error = command + " needs " + (command == "push" ? "the local file" : "the file's name on the machine") + ".";
                    return false;
                }

                parsed.Argument = args[1];
                i = 2;
            }

            for (; i < args.Length; i++)
            {
                string option = args[i].ToLowerInvariant();
                if (option == "--replace")
                {
                    parsed.Replace = true;
                    continue;
                }

                if (option == "--password" || option == "--token")
                {
                    error = option + " is not taken on the command line, which shows in the process list; put it in the settings "
                        + "file, or the password in " + SyncSettings.PasswordVariable + ".";
                    return false;
                }

                if (i + 1 >= args.Length)
                {
                    error = option + " needs a value.";
                    return false;
                }

                string value = args[++i];
                switch (option)
                {
                    case "--config":
                        parsed.Config = value;
                        break;
                    case "--server":
                        parsed.Server = value;
                        break;
                    case "--pin":
                        parsed.Pin = value;
                        break;
                    case "--login":
                        parsed.Login = value;
                        break;
                    case "--machine":
                        parsed.Machine = value;
                        break;
                    case "--user":
                        parsed.User = value;
                        break;
                    case "--folder":
                        parsed.Folder = value;
                        break;
                    case "--root":
                        parsed.Folder = value;
                        parsed.Root = true;
                        break;
                    case "--pull-folder":
                        parsed.PullFolder = value;
                        break;
                    case "--state":
                        parsed.State = value;
                        break;
                    case "--as":
                        parsed.As = value;
                        break;
                    case "--to":
                        parsed.To = value;
                        break;
                    case "--out":
                        parsed.Out = value;
                        break;
                    case "--timeout":
                        {
                            int seconds;
                            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds) || seconds < 1)
                            {
                                error = "--timeout needs a number of seconds, 1 or more.";
                                return false;
                            }

                            parsed.Timeout = seconds;
                            break;
                        }

                    default:
                        error = "'" + args[i - 1] + "' is not an option.";
                        return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Puts what the command line gave over the settings.
        /// </summary>
        /// <param name="settings">
        /// The settings from the file.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="settings"/> is null.
        /// </exception>
        public void ApplyTo(SyncSettings settings)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            if (Server != null)
            {
                settings.Server = Server;
            }

            if (Pin != null)
            {
                settings.Pin = Pin;
            }

            if (Login != null)
            {
                settings.User = Login;
            }

            if (Machine != null)
            {
                settings.Machine = Machine;
            }

            if (User != null)
            {
                settings.SintranUser = User;
            }

            if (Folder != null)
            {
                settings.Folder = Folder;
                settings.Root = Root;
            }

            if (PullFolder != null)
            {
                settings.PullFolder = PullFolder;
            }

            if (State != null)
            {
                settings.StateFolder = State;
            }

            if (Timeout > 0)
            {
                settings.TimeoutSeconds = Timeout;
            }
        }
    }
}
