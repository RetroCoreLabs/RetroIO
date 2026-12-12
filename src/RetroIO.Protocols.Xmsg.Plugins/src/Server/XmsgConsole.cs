//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using RetroIO.Protocols.Telnet;

namespace RetroIO.Protocols.Xmsg.Plugins.Server
{
    /// <summary>
    /// The XMSG node's login console: a user logs in with a RetroServer user name and password and
    /// gets a small menu.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Commands (any unique start of a name is enough, as on SINTRAN):
    /// </para>
    ///  - <c>systems</c>: the machines this node can reach, and whether each route is up.
    ///  - <c>connect N</c>: a terminal session on SINTRAN machine N (its system number); Ctrl+] returns to the menu.
    ///    <c>connect NAME</c> does the same for a name in <see cref="RemoteNames"/>.
    ///  - <c>who</c>: who is logged in on this console.
    ///  - <c>status</c>: this node's system number, console users and routes.
    ///  - <c>help</c>: the command list.
    ///  - <c>quit</c>: log out.
    /// <para>
    /// The console runs over a <see cref="TelnetServerConnection"/> today; an SSH console later gives
    /// it a connection of its own kind. Three wrong logins end the connection.
    /// </para>
    /// </remarks>
    public sealed class XmsgConsole
    {
        private const int MaxLoginTries = 3;
        private const string Prompt = "> ";

        private static readonly string[] CommandNames = { "systems", "connect", "who", "status", "help", "quit" };

        private readonly ushort _systemNumber;
        private readonly LoginCheck _checkLogin;
        private readonly RouteQuery _routes;
        private readonly Func<DateTime> _clock;
        private readonly List<ConsoleUser> _users = new List<ConsoleUser>();
        private readonly object _gate = new object();

        /// <summary>
        /// Initializes a new instance of the <see cref="XmsgConsole"/> class.
        /// </summary>
        /// <param name="systemNumber">
        /// This node's XMSG system number, shown in the banner and by <c>status</c>.
        /// </param>
        /// <param name="checkLogin">
        /// Checks a user name and password against RetroServer's users.
        /// </param>
        /// <param name="routes">
        /// Gives the node's route table, for <c>systems</c> and <c>status</c>.
        /// </param>
        /// <param name="clock">
        /// Gives the time a user logged in.
        /// </param>
        public XmsgConsole(ushort systemNumber, LoginCheck checkLogin, RouteQuery routes, Func<DateTime> clock)
        {
            ArgumentNullException.ThrowIfNull(checkLogin);
            ArgumentNullException.ThrowIfNull(routes);
            ArgumentNullException.ThrowIfNull(clock);
            _systemNumber = systemNumber;
            _checkLogin = checkLogin;
            _routes = routes;
            _clock = clock;
        }

        /// <summary>
        /// Checks a user name and password.
        /// </summary>
        /// <param name="userName">
        /// The name typed.
        /// </param>
        /// <param name="password">
        /// The password typed.
        /// </param>
        /// <returns>
        /// True when the user may log in.
        /// </returns>
        public delegate bool LoginCheck(string userName, string password);

        /// <summary>
        /// Gives the node's route table.
        /// </summary>
        /// <returns>
        /// One entry per machine the node can reach.
        /// </returns>
        public delegate XmsgNodeRoute[] RouteQuery();

        /// <summary>
        /// Opens a terminal session on a SINTRAN machine for a console user.
        /// </summary>
        /// <param name="machine">
        /// The machine's system number.
        /// </param>
        /// <param name="remoteName">
        /// The machine's name, carried in the connect letter (see <see cref="XmsgRemoteNames"/>).
        /// </param>
        /// <param name="userName">
        /// The console user.
        /// </param>
        /// <returns>
        /// The session.
        /// </returns>
        public delegate GatewaySession SessionOpener(ushort machine, string remoteName, string userName);

        /// <summary>
        /// Gets or sets the table of far machine names <c>connect</c> looks a name up in, and takes a machine's
        /// name from when given a number. Default empty: only numbers, each named "D" and the number.
        /// </summary>
        public XmsgRemoteNames RemoteNames { get; set; } = XmsgRemoteNames.Empty;

        /// <summary>
        /// Gets or sets how <c>connect</c> opens a session; null means this console cannot connect, and
        /// <c>connect</c> says so.
        /// </summary>
        public SessionOpener? Opener { get; set; }

        /// <summary>
        /// Gets or sets how long <c>connect</c> waits for the first word from the machine before it tells the user and
        /// gives up. 30 seconds by default.
        /// </summary>
        /// <remarks>
        /// C7 (Ronny, 2026-12-12). A SINTRAN machine on a working link answers a connect letter within a second or two
        /// (the console tests on the D100 copy); 30 seconds leaves room for a slow line.
        /// </remarks>
        public TimeSpan ConnectAnswerTimeout { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Gets how many users are logged in on the console now.
        /// </summary>
        public int UserCount
        {
            get
            {
                lock (_gate)
                {
                    return _users.Count;
                }
            }
        }

        /// <summary>
        /// Runs one console connection: login, then commands until <c>quit</c> or the client goes.
        /// </summary>
        /// <param name="connection">
        /// The connection, already negotiated.
        /// </param>
        /// <param name="cancellationToken">
        /// Set when the server stops.
        /// </param>
        /// <returns>
        /// A task that completes when the user is gone.
        /// </returns>
        public async Task RunAsync(TelnetServerConnection connection, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(connection);
            await connection.WriteAsync(
                "\nRetroServer XMSG console, system " + _systemNumber.ToString(CultureInfo.InvariantCulture) + "\n\n",
                cancellationToken).ConfigureAwait(false);

            string? userName = await LogInAsync(connection, cancellationToken).ConfigureAwait(false);
            if (userName == null)
            {
                return;
            }

            ConsoleUser me = new ConsoleUser(userName, _clock());
            lock (_gate)
            {
                _users.Add(me);
            }

            try
            {
                await connection.WriteAsync("Type help for the commands.\n", cancellationToken).ConfigureAwait(false);
                while (true)
                {
                    await connection.WriteAsync(Prompt, cancellationToken).ConfigureAwait(false);
                    string? line = await connection.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                    if (line == null)
                    {
                        return;
                    }

                    if (!await RunCommandAsync(connection, me.Name, line.Trim(), cancellationToken).ConfigureAwait(false))
                    {
                        return;
                    }
                }
            }
            finally
            {
                lock (_gate)
                {
                    _users.Remove(me);
                }
            }
        }

        private async Task<string?> LogInAsync(TelnetServerConnection connection, CancellationToken cancellationToken)
        {
            for (int attempt = 0; attempt < MaxLoginTries; attempt++)
            {
                await connection.WriteAsync("Name: ", cancellationToken).ConfigureAwait(false);
                string? name = await connection.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (name == null)
                {
                    return null;
                }

                await connection.WriteAsync("Password: ", cancellationToken).ConfigureAwait(false);
                connection.HideInput = true;
                string? password;
                try
                {
                    password = await connection.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    connection.HideInput = false;
                }

                if (password == null)
                {
                    return null;
                }

                name = name.Trim();
                if (name.Length != 0 && _checkLogin(name, password))
                {
                    return name;
                }

                await connection.WriteAsync("Wrong name or password.\n", cancellationToken).ConfigureAwait(false);
            }

            await connection.WriteAsync("Too many tries.\n", cancellationToken).ConfigureAwait(false);
            return null;
        }

        // Returns false when the user is done.
        private async Task<bool> RunCommandAsync(TelnetServerConnection connection, string userName, string line, CancellationToken cancellationToken)
        {
            if (line.Length == 0)
            {
                return true;
            }

            int space = line.IndexOf(' ');
            string word = space < 0 ? line : line.Substring(0, space);
            string command = Match(word);
            string answer;
            switch (command)
            {
                case "systems":
                    answer = Systems();
                    break;
                case "connect":
                    return await ConnectAsync(connection, userName, space < 0 ? string.Empty : line.Substring(space + 1).Trim(), cancellationToken)
                        .ConfigureAwait(false);
                case "who":
                    answer = Who();
                    break;
                case "status":
                    answer = Status();
                    break;
                case "help":
                    answer = "Commands: systems, connect, who, status, help, quit\n";
                    break;
                case "quit":
                    await connection.WriteAsync("Goodbye.\n", cancellationToken).ConfigureAwait(false);
                    return false;
                case "":
                    answer = "Ambiguous command: " + word + "\n";
                    break;
                default:
                    answer = "No such command: " + word + ". Type help.\n";
                    break;
            }

            await connection.WriteAsync(answer, cancellationToken).ConfigureAwait(false);
            return true;
        }

        // Runs a terminal session until Ctrl+] or the session ends. Returns false when the user's
        // connection has gone.
        private async Task<bool> ConnectAsync(TelnetServerConnection connection, string userName, string argument, CancellationToken cancellationToken)
        {
            ushort machine;
            string remoteName;
            if (argument.Length == 0)
            {
                await connection.WriteAsync("Use: connect N or connect NAME, where N is the machine's system number and NAME a name from the node's name table.\n", cancellationToken).ConfigureAwait(false);
                return true;
            }

            if (ushort.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out machine))
            {
                if (machine == 0)
                {
                    await connection.WriteAsync("Use: connect N or connect NAME, where N is the machine's system number and NAME a name from the node's name table.\n", cancellationToken).ConfigureAwait(false);
                    return true;
                }

                // A number: the letter carries the machine's first name in the table, or "D" and the number.
                remoteName = RemoteNames.NameFor(machine);
            }
            else if (!RemoteNames.TryFind(argument, out machine, out remoteName))
            {
                // Refused here, before anything is sent. What real SINTRAN does with a name its XROUT table does
                // not hold is NOT measured; this refusal is our own rule.
                await connection.WriteAsync("No machine is named " + argument + ". Use its system number, or add the name to the node's name table (RemoteNames).\n", cancellationToken).ConfigureAwait(false);
                return true;
            }

            if (Opener == null)
            {
                await connection.WriteAsync("This console cannot connect to machines.\n", cancellationToken).ConfigureAwait(false);
                return true;
            }

            await connection.WriteAsync("Connecting to " + argument + ". Ctrl+] returns to the menu.\n", cancellationToken).ConfigureAwait(false);
            GatewaySession session = Opener(machine, remoteName, userName);

            // The machine's text goes to the user while the user's lines are read. When the session ends
            // on its own, the waiting read is stopped; a half-typed line stays in the connection.
            using CancellationTokenSource ended = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task copy = CopyOutputAsync(connection, session, ended, cancellationToken);
            Task watch = WatchForAnswerAsync(connection, session, argument, ConnectAnswerTimeout, ended.Token, cancellationToken);
            try
            {
                while (true)
                {
                    string? line;
                    try
                    {
                        line = await connection.ReadLineAsync(ended.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        await connection.WriteAsync("\nThe session has ended.\n", cancellationToken).ConfigureAwait(false);
                        return true;
                    }

                    if (line == null)
                    {
                        session.Close();
                        return false;
                    }

                    if (line.Length == 1 && line[0] == TelnetServerConnection.EscapeCharacter)
                    {
                        session.Close();
                        ended.Cancel();
                        await connection.WriteAsync("\nBack in the menu.\n", cancellationToken).ConfigureAwait(false);
                        return true;
                    }

                    session.SendLine(line);
                }
            }
            finally
            {
                ended.Cancel();
                await watch.ConfigureAwait(false);
                await copy.ConfigureAwait(false);
            }
        }

        // C7 (Ronny, 2026-12-12): a machine that never answers the connect letter left the user waiting for ever. When
        // nothing at all has come from the machine within the time limit, the user is told and the session is closed;
        // the waiting read then ends through the session's end. What SINTRAN sends when it has no free terminal is not
        // measured; if it sends nothing, this is what the user sees, and if it hands the letter back, the gateway says
        // so with XROUT's status.
        private static async Task WatchForAnswerAsync(
            TelnetServerConnection connection,
            GatewaySession session,
            string machine,
            TimeSpan limit,
            CancellationToken ended,
            CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(limit, ended).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (session.AnyOutput || session.Completion.IsCompleted)
            {
                return;
            }

            await connection.WriteAsync(
                "Machine " + machine + " did not answer within "
                + limit.TotalSeconds.ToString(CultureInfo.InvariantCulture)
                + " s. Its link may be down, its XMSG may not be running, or it has no free terminal.\n",
                cancellationToken).ConfigureAwait(false);
            session.Close();
        }

        // Copies the machine's text to the user until the session's channel closes, then stops the
        // waiting read.
        private static async Task CopyOutputAsync(TelnetServerConnection connection, GatewaySession session, CancellationTokenSource ended, CancellationToken cancellationToken)
        {
            try
            {
                while (await session.Output.Reader.WaitToReadAsync(ended.Token).ConfigureAwait(false))
                {
                    string? text;
                    while (session.Output.Reader.TryRead(out text))
                    {
                        await connection.WriteAsync(text, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // The console is stopping.
            }
            catch (System.IO.IOException)
            {
                // The user's connection went away.
            }
            finally
            {
                ended.Cancel();
            }
        }

        // The one command name that starts with the word: the name, "" when several match, or the
        // word itself (not a command name) when none does.
        private static string Match(string word)
        {
            string lower = word.ToLowerInvariant();
            string found = lower + "?";
            int hits = 0;
            for (int i = 0; i < CommandNames.Length; i++)
            {
                if (CommandNames[i].StartsWith(lower, StringComparison.Ordinal))
                {
                    found = CommandNames[i];
                    hits++;
                }
            }

            return hits > 1 ? string.Empty : found;
        }

        private string Systems()
        {
            XmsgNodeRoute[] routes = _routes();
            if (routes.Length == 0)
            {
                return "No machines can be reached.\n";
            }

            StringBuilder text = new StringBuilder();
            text.Append("System  Through  Up   Path\n");
            for (int i = 0; i < routes.Length; i++)
            {
                XmsgNodeRoute r = routes[i];
                text.Append(r.System.ToString(CultureInfo.InvariantCulture).PadRight(8));
                text.Append((r.Through == 0 ? "-" : r.Through.ToString(CultureInfo.InvariantCulture)).PadRight(9));
                text.Append((r.Up ? "yes" : "no").PadRight(5));
                text.Append(r.Path).Append('\n');
            }

            return text.ToString();
        }

        private string Who()
        {
            StringBuilder text = new StringBuilder();
            lock (_gate)
            {
                for (int i = 0; i < _users.Count; i++)
                {
                    text.Append(_users[i].Name.PadRight(16));
                    text.Append("since ").Append(_users[i].Since.ToString("HH:mm", CultureInfo.InvariantCulture)).Append('\n');
                }
            }

            return text.ToString();
        }

        private string Status()
        {
            XmsgNodeRoute[] routes = _routes();
            int up = 0;
            for (int i = 0; i < routes.Length; i++)
            {
                if (routes[i].Up)
                {
                    up++;
                }
            }

            return "System " + _systemNumber.ToString(CultureInfo.InvariantCulture)
                + ", " + UserCount.ToString(CultureInfo.InvariantCulture) + " console user(s), "
                + up.ToString(CultureInfo.InvariantCulture) + " of "
                + routes.Length.ToString(CultureInfo.InvariantCulture) + " route(s) up\n";
        }

        // One logged-in console user.
        private sealed class ConsoleUser
        {
            public ConsoleUser(string name, DateTime since)
            {
                Name = name;
                Since = since;
            }

            public string Name { get; }

            public DateTime Since { get; }
        }
    }
}
