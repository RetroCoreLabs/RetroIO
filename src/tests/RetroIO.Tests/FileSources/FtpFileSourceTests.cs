//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Tests.FileSources
{
    /// <summary>
    /// The FTP source against a small FTP server inside the test, which answers only the commands
    /// a listing needs (RFC 959).
    /// </summary>
    [TestFixture]
    public sealed class FtpFileSourceTests
    {
        // A listing shows only names; each entry must still carry its path inside the source, or
        // nothing in a listing can be opened (seen against vsftpd 3.0.5: every Path was empty).
        [Test]
        public async Task List_EveryEntryCarriesItsPathInsideTheSource()
        {
            using TinyFtpServer server = new TinyFtpServer();
            using FtpFileSource source = new FtpFileSource("127.0.0.1", server.Port, "u", "p", "/", false, false, true);

            IReadOnlyList<FileMetadata> top = await source.ListAsync("/");
            Assert.That(top.Count, Is.EqualTo(2));
            Assert.That(top[0].Name, Is.EqualTo("a.bin"));
            Assert.That(top[0].Path, Is.EqualTo("/a.bin"));
            Assert.That(top[1].Name, Is.EqualTo("sub"));
            Assert.That(top[1].IsDirectory, Is.True);
            Assert.That(top[1].Path, Is.EqualTo("/sub"));

            IReadOnlyList<FileMetadata> inner = await source.ListAsync("/sub");
            Assert.That(inner[0].Path, Is.EqualTo("/sub/a.bin"));
        }

        // Answers one client: the login, a few setting commands, PASV and LIST. Every LIST gets
        // the same two entries, a file and a folder, in the Unix "ls -l" form most servers send.
        private sealed class TinyFtpServer : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly CancellationTokenSource _stop = new CancellationTokenSource();
            private readonly Task _run;

            public TinyFtpServer()
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                _run = Task.Run(RunAsync);
            }

            public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

            public void Dispose()
            {
                _stop.Cancel();
                _listener.Stop();
                try
                {
                    _run.Wait(5000);
                }
                catch (AggregateException)
                {
                    // The server ends by its connection being closed under it.
                }

                _stop.Dispose();
            }

            private async Task RunAsync()
            {
                using TcpClient control = await _listener.AcceptTcpClientAsync(_stop.Token);
                using NetworkStream stream = control.GetStream();
                using StreamReader reader = new StreamReader(stream, Encoding.ASCII);
                using StreamWriter writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
                TcpListener? data = null;
                await writer.WriteLineAsync("220 Ready");
                try
                {
                    while (true)
                    {
                        string? line = await reader.ReadLineAsync(_stop.Token);
                        if (line == null)
                        {
                            return;
                        }

                        int space = line.IndexOf(' ');
                        string verb = (space < 0 ? line : line.Substring(0, space)).ToUpperInvariant();
                        if (verb == "USER")
                        {
                            await writer.WriteLineAsync("331 Password please");
                        }
                        else if (verb == "PASS")
                        {
                            await writer.WriteLineAsync("230 Logged in");
                        }
                        else if (verb == "PWD")
                        {
                            await writer.WriteLineAsync("257 \"/\"");
                        }
                        else if (verb == "SYST")
                        {
                            await writer.WriteLineAsync("215 UNIX Type: L8");
                        }
                        else if (verb == "TYPE" || verb == "OPTS")
                        {
                            await writer.WriteLineAsync("200 OK");
                        }
                        else if (verb == "PASV")
                        {
                            data?.Stop();
                            data = new TcpListener(IPAddress.Loopback, 0);
                            data.Start();
                            int port = ((IPEndPoint)data.LocalEndpoint).Port;
                            await writer.WriteLineAsync("227 Entering Passive Mode (127,0,0,1," + (port >> 8) + "," + (port & 255) + ")");
                        }
                        else if (verb == "LIST" && data != null)
                        {
                            using (TcpClient connection = await data.AcceptTcpClientAsync(_stop.Token))
                            {
                                await writer.WriteLineAsync("150 Here it comes");
                                byte[] listing = Encoding.ASCII.GetBytes(
                                    "-rw-r--r--    1 1000     1000            3 Jan 01  2020 a.bin\r\n"
                                    + "drwxr-xr-x    2 1000     1000         4096 Jan 01  2020 sub\r\n");
                                await connection.GetStream().WriteAsync(listing, _stop.Token);
                            }

                            data.Stop();
                            data = null;
                            await writer.WriteLineAsync("226 Done");
                        }
                        else if (verb == "QUIT")
                        {
                            await writer.WriteLineAsync("221 Bye");
                            return;
                        }
                        else
                        {
                            // FEAT, EPSV and the rest: not offered, so the client falls back.
                            await writer.WriteLineAsync("502 Not implemented");
                        }
                    }
                }
                finally
                {
                    data?.Stop();
                }
            }
        }
    }
}
