//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using RetroIO.Protocols.Tnfs.Server;
using RetroIO.Protocols.Tnfs.Server.Handlers;
using RetroIO.Protocols.Tnfs.Server.Transport;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Tests.FileSources
{
    /// <summary>
    /// The TNFS source and kind against RetroIO's own TNFS server over TCP, serving a temporary
    /// folder: open through the kind's settings, list, read, write, rename, delete, folders, and
    /// the reasons the server gives.
    /// </summary>
    [TestFixture]
    [Category("RealNetwork")]
    public class TnfsFileSourceTests
    {
        // Distinct from the other TNFS test ports (16666, 16667, 16690).
        private const int Port = 16691;

        // A whole second, as a Unix time carries no less.
        private static readonly DateTime KnownTime = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);

        private const int ManyCount = 80;

        private readonly List<byte> _received = new List<byte>();
        private IHost _host = null!;
        private string _root = null!;

        [OneTimeSetUp]
        public async Task StartServer()
        {
            _root = Path.Combine(Path.GetTempPath(), "retroio-tnfs-filesource-" + Environment.ProcessId);
            Directory.CreateDirectory(Path.Combine(_root, "sub"));
            File.WriteAllText(Path.Combine(_root, "hello.txt"), "Hello TNFS");
            File.WriteAllText(Path.Combine(_root, "sub", "inner.txt"), "inner");

            // A folder holding a hidden entry: on a POSIX server a name that starts with "." is hidden; on
            // Windows the hidden attribute marks it (tnfsd src/fileinfo.c get_fileinfo, and our server's
            // DirectoryCommandHandler follows it). Both are set so the test means the same on both.
            Directory.CreateDirectory(Path.Combine(_root, "withhidden"));
            string hidden = Path.Combine(_root, "withhidden", ".secret.txt");
            File.WriteAllText(hidden, "twelve bytes");
            File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);
            File.WriteAllText(Path.Combine(_root, "withhidden", "plain.txt"), "plain");
            File.SetLastWriteTimeUtc(Path.Combine(_root, "withhidden", "plain.txt"), KnownTime);

            // More entries than one READDIRX reply holds: a reply is at most TNFS_MAX_PAYLOAD (527) bytes, the
            // 4-byte reply header and then 14 bytes plus the name per entry, so about 12 of these names fit.
            Directory.CreateDirectory(Path.Combine(_root, "many"));
            for (int i = 0; i < ManyCount; i++)
            {
                File.WriteAllText(Path.Combine(_root, "many", $"a-rather-long-file-name-{i:D3}.txt"), new string('x', i));
            }
            _host = Host.CreateDefaultBuilder()
                .ConfigureServices((context, services) =>
                {
                    services.AddSingleton<IFileSystemBackend, LocalFileSystemBackend>();
                    services.AddSingleton<SessionManager>(sp => new SessionManager(sp.GetRequiredService<ILogger<SessionManager>>(), TimeSpan.FromMinutes(10), maxSessionsPerIP: 50));
                    services.AddSingleton<SessionCommandHandler>(sp =>
                    {
                        SessionCommandHandler mount = new SessionCommandHandler(sp.GetRequiredService<SessionManager>(), sp.GetRequiredService<ILogger<SessionCommandHandler>>(), _root, sp.GetRequiredService<IFileSystemBackend>());
                        // Since 2026-12-01 a mount with no user name is read-only; these tests write, so
                        // they log in by name and this stand-in user store lets them in.
                        mount.OnAuthenticationRequest += request => TnfsAuthenticationResponse.Success(Guid.NewGuid(), request.Username);
                        return mount;
                    });
                    services.AddSingleton<DirectoryCommandHandler>(sp => new DirectoryCommandHandler(sp.GetRequiredService<SessionManager>(), sp.GetRequiredService<ILogger<DirectoryCommandHandler>>(), sp.GetRequiredService<IFileSystemBackend>()));
                    services.AddSingleton<FileCommandHandler>(sp => new FileCommandHandler(sp.GetRequiredService<SessionManager>(), sp.GetRequiredService<ILogger<FileCommandHandler>>(), sp.GetRequiredService<IFileSystemBackend>()));
                    services.AddSingleton<ITransport>(sp => new TcpTransport(Port, sp.GetRequiredService<ILogger<TcpTransport>>()));
                    services.AddHostedService<TnfsServerService>();
                    services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Warning));
                })
                .Build();
            await _host.StartAsync();

            // Count what reaches the server, by command, next to the server's own handler.
            _host.Services.GetRequiredService<ITransport>().OnMessageReceived += message =>
            {
                lock (_received)
                {
                    _received.Add(message.Header.Command);
                }

                return ValueTask.CompletedTask;
            };
        }

        [OneTimeTearDown]
        public async Task StopServer()
        {
            await _host.StopAsync();
            _host.Dispose();
            Directory.Delete(_root, recursive: true);
        }

        [Test]
        public void AnAddress_ReadsIntoTheKindsSettings()
        {
            Dictionary<string, string> s = TnfsFileSourceKind.SettingsFromAddress("tnfs://ann:p@ss@host.example:16384/games");
            Assert.That(s[ConnectionSettings.HostId], Is.EqualTo("host.example"));
            Assert.That(s[ConnectionSettings.PortId], Is.EqualTo("16384"));
            Assert.That(s[ConnectionSettings.UserId], Is.EqualTo("ann"));
            Assert.That(s[ConnectionSettings.PasswordId], Is.EqualTo("p@ss"), "a password may hold an at sign");

            Dictionary<string, string> bare = TnfsFileSourceKind.SettingsFromAddress("host", "bob", null);
            Assert.That(bare.ContainsKey(ConnectionSettings.PortId), Is.False, "no port named, so the kind's default applies");
            Assert.That(bare[ConnectionSettings.UserId], Is.EqualTo("bob"));

            Assert.Throws<ArgumentException>(() => TnfsFileSourceKind.SettingsFromAddress("host:abc"), "a port that is not a number is refused, not replaced by the default");
            Assert.Throws<ArgumentException>(() => TnfsFileSourceKind.SettingsFromAddress("tnfs://:16384"));
        }

        [Test]
        public async Task TheKind_DescribesItsSettings_AndRefusesABadOne()
        {
            TnfsFileSourceKind kind = new TnfsFileSourceKind();
            Assert.That(kind.Group, Is.EqualTo(FileSourceGroup.Server));
            Assert.That(kind.OfferInFileManager, Is.True);
            string ids = string.Empty;
            for (int i = 0; i < kind.ConnectionOptions.Count; i++)
            {
                ids += kind.ConnectionOptions[i].Id + " ";
            }

            Assert.That(ids, Is.EqualTo("host port transport user password read_only "));
            FileSourceException? error = Assert.ThrowsAsync<FileSourceException>(() => kind.OpenAsync(new Dictionary<string, string> { { "host", "127.0.0.1" }, { "port", "70000" } }));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.InvalidValue), "a port out of range is refused before anything is sent");
            error = Assert.ThrowsAsync<FileSourceException>(() => kind.OpenAsync(new Dictionary<string, string> { { "host", "127.0.0.1" }, { "colour", "red" } }));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.InvalidValue), "an unknown setting is refused");
            await Task.CompletedTask;
        }

        [Test]
        public async Task ListReadWriteRenameDelete_AndFolders_GoToTheServer()
        {
            using IFileSource source = await OpenAsync(readOnly: false);
            Assert.That(source.Describe().Kind, Is.EqualTo("tnfs"));

            IReadOnlyList<FileMetadata> top = await source.ListAsync("/");
            Assert.That(Names(top), Is.EqualTo("hello.txt many sub withhidden "), "the folder's own entries are left out");
            Assert.That(Find(top, "sub")!.IsDirectory, Is.True);
            Assert.That(Find(top, "hello.txt")!.Size, Is.EqualTo(10));

            Assert.That(await ReadAll(source, "/sub/inner.txt"), Is.EqualTo("inner"));

            // A file larger than one TNFS read or write (512 bytes).
            byte[] big = new byte[1500];
            for (int i = 0; i < big.Length; i++)
            {
                big[i] = (byte)(i * 7);
            }

            await source.WriteAsync("/sub/big.bin", new MemoryStream(big));
            Assert.That(File.ReadAllBytes(Path.Combine(_root, "sub", "big.bin")), Is.EqualTo(big), "written to the server's folder");
            using (Stream s = await source.OpenReadAsync("/sub/big.bin"))
            using (MemoryStream back = new MemoryStream())
            {
                await s.CopyToAsync(back);
                Assert.That(back.ToArray(), Is.EqualTo(big), "read back");
            }

            await source.RenameAsync("/sub/big.bin", "/sub/moved.bin");
            Assert.That(File.Exists(Path.Combine(_root, "sub", "moved.bin")), Is.True, "renamed");
            await source.DeleteAsync("/sub/moved.bin");
            Assert.That(File.Exists(Path.Combine(_root, "sub", "moved.bin")), Is.False, "deleted");

            await source.CreateFolderAsync("/newdir");
            Assert.That(Directory.Exists(Path.Combine(_root, "newdir")), Is.True, "folder made");
            await source.DeleteFolderAsync("/newdir");
            Assert.That(Directory.Exists(Path.Combine(_root, "newdir")), Is.False, "folder deleted");

            FileMetadata? entry = await source.GetEntryAsync("/hello.txt");
            Assert.That(entry!.Size, Is.EqualTo(10));
            Assert.That(await source.GetEntryAsync("/nothing.txt"), Is.Null);
        }

        [Test]
        public async Task AListing_IsOpenDirXAndReadDirX_WithHiddenEntries_SizesAndTimes_AndNoStatPerEntry()
        {
            using IFileSource source = await OpenAsync(readOnly: true);
            lock (_received)
            {
                _received.Clear();
            }

            IReadOnlyList<FileMetadata> list = await source.ListAsync("/withhidden");

            List<byte> sent;
            lock (_received)
            {
                sent = new List<byte>(_received);
            }

            // OPENDIRX 0x17, READDIRX 0x18, CLOSEDIR 0x12; no OPENDIR 0x10, READDIR 0x11 or STAT 0x24.
            Assert.That(sent, Does.Contain((byte)0x17), "the folder is opened with OPENDIRX");
            Assert.That(sent, Does.Contain((byte)0x18), "the entries are read with READDIRX");
            Assert.That(sent, Does.Not.Contain((byte)0x11), "no READDIR, one entry per round trip");
            Assert.That(sent, Does.Not.Contain((byte)0x24), "no STAT per entry: READDIRX carries size and times");

            Assert.That(Names(list), Is.EqualTo(".secret.txt plain.txt "), "the hidden entry is asked for and shown");
            Assert.That(Find(list, ".secret.txt")!.Attributes, Is.EqualTo("H"));
            Assert.That(Find(list, ".secret.txt")!.Size, Is.EqualTo(12));
            Assert.That(Find(list, "plain.txt")!.Size, Is.EqualTo(5));
            Assert.That(Find(list, "plain.txt")!.ModifiedTime, Is.EqualTo(KnownTime), "the time comes from the READDIRX entry");
            Assert.That(Find(list, "plain.txt")!.ModifiedTime!.Value.Kind, Is.EqualTo(DateTimeKind.Utc), "a Unix time is UTC, and says so, so a program can show it in local time");
        }

        [Test]
        public async Task AFolderLargerThanOneReply_IsReadWithSeveralReadDirX_AndNothingIsLost()
        {
            using IFileSource source = await OpenAsync(readOnly: true);
            lock (_received)
            {
                _received.Clear();
            }

            IReadOnlyList<FileMetadata> list = await source.ListAsync("/many");

            int readDirX = 0;
            lock (_received)
            {
                for (int i = 0; i < _received.Count; i++)
                {
                    if (_received[i] == 0x18)
                    {
                        readDirX++;
                    }
                }
            }

            Assert.That(readDirX, Is.GreaterThan(1), "more than one READDIRX reply was needed");
            Assert.That(list.Count, Is.EqualTo(ManyCount));
            for (int i = 0; i < ManyCount; i++)
            {
                FileMetadata? entry = Find(list, $"a-rather-long-file-name-{i:D3}.txt");
                Assert.That(entry, Is.Not.Null, $"entry {i}");
                Assert.That(entry!.Size, Is.EqualTo(i), $"size of entry {i}");
            }
        }

        [Test]
        public async Task AServerWithoutOpenDirX_AnswersEnosys_AndIsListedWithReadDir()
        {
            List<byte> commands = new List<byte>();
            System.Net.Sockets.TcpListener listener = StartServerWithoutOpenDirX(0x21, commands, out int port, out Task server);

            try
            {
                TnfsFileSourceKind kind = new TnfsFileSourceKind();
                Dictionary<string, string> options = new Dictionary<string, string>
                {
                    { ConnectionSettings.HostId, "127.0.0.1" },
                    { ConnectionSettings.PortId, port.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                    { ConnectionSettings.ReadOnlyId, "true" },
                };
                using (IFileSource source = await kind.OpenAsync(options))
                {
                    IReadOnlyList<FileMetadata> list = await source.ListAsync("/");
                    Assert.That(Names(list), Is.EqualTo("game.prg "));
                    Assert.That(Find(list, "game.prg")!.Size, Is.EqualTo(42), "the size comes from the STAT the older way needs");
                }
            }
            finally
            {
                listener.Stop();
                await server.WaitAsync(TimeSpan.FromSeconds(10));
            }

            lock (commands)
            {
                Assert.That(commands, Does.Contain((byte)0x17), "OPENDIRX was asked first");
                Assert.That(commands, Does.Contain((byte)0x11), "then the folder was read with READDIR");
            }
        }

        [Test]
        public async Task AServerWithoutOpenDirX_FailingHalfWayThroughAFolder_IsReported_NotAShorterFolder()
        {
            // Only end of folder (EOF, 0x21) ends a READDIR listing; an I/O error (EIO, 0x05) half way is a failure.
            List<byte> commands = new List<byte>();
            System.Net.Sockets.TcpListener listener = StartServerWithoutOpenDirX(0x05, commands, out int port, out Task server);

            try
            {
                TnfsFileSourceKind kind = new TnfsFileSourceKind();
                Dictionary<string, string> options = new Dictionary<string, string>
                {
                    { ConnectionSettings.HostId, "127.0.0.1" },
                    { ConnectionSettings.PortId, port.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                    { ConnectionSettings.ReadOnlyId, "true" },
                };
                using (IFileSource source = await kind.OpenAsync(options))
                {
                    Assert.ThrowsAsync<FileSourceException>(() => source.ListAsync("/"));
                }
            }
            finally
            {
                listener.Stop();
                await server.WaitAsync(TimeSpan.FromSeconds(10));
            }
        }

        /// <summary>
        /// Starts a stand-in TNFS server over TCP that knows OPENDIR and READDIR but answers ENOSYS to OPENDIRX,
        /// as tnfsd answers any command it does not have (src/datagram.c tnfs_badcommand). The first READDIR gives
        /// "game.prg"; the second gives the answer byte <paramref name="secondReadDir"/> (0x21 = end of folder).
        /// </summary>
        private static System.Net.Sockets.TcpListener StartServerWithoutOpenDirX(byte secondReadDir, List<byte> commands, out int port, out Task server)
        {
            System.Net.Sockets.TcpListener listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            server = Task.Run(async () =>
            {
                using System.Net.Sockets.TcpClient peer = await listener.AcceptTcpClientAsync();
                System.Net.Sockets.NetworkStream stream = peer.GetStream();
                RetroIO.Protocols.Tnfs.Common.TnfsTcpMessageReader reader = new RetroIO.Protocols.Tnfs.Common.TnfsTcpMessageReader(
                    requests: true, RetroIO.Protocols.Tnfs.Common.TnfsTcpFraming.MaxRequestLength);
                int readDirs = 0;
                while (true)
                {
                    RetroIO.Protocols.Tnfs.Common.TnfsTcpRead read = await reader.ReadAsync(stream, System.Threading.CancellationToken.None);
                    if (read.Result != RetroIO.Protocols.Tnfs.Common.TnfsFrameResult.Complete)
                    {
                        return;
                    }

                    byte[] request = read.Message.ToArray();
                    lock (commands)
                    {
                        commands.Add(request[3]);
                    }

                    List<byte> reply = new List<byte> { 0x34, 0x12, request[2], request[3] };
                    switch (request[3])
                    {
                        case 0x00: // MOUNT: success, version 1.2, retry 1000 ms
                            reply.AddRange(new byte[] { 0x00, 0x02, 0x01, 0xE8, 0x03 });
                            break;
                        case 0x10: // OPENDIR: handle 4
                            reply.AddRange(new byte[] { 0x00, 0x04 });
                            break;
                        case 0x11: // READDIR: one name, then end of folder
                            readDirs++;
                            if (readDirs == 1)
                            {
                                reply.Add(0x00);
                                reply.AddRange(Encoding.ASCII.GetBytes("game.prg\0"));
                            }
                            else
                            {
                                reply.Add(secondReadDir);
                            }

                            break;
                        case 0x12: // CLOSEDIR
                            reply.Add(0x00);
                            break;
                        case 0x24: // STAT: mode, uid, gid, size, atime, mtime, ctime (22 bytes)
                            bool root = request.Length == 6 && request[4] == (byte)'/';
                            reply.Add(0x00);
                            reply.AddRange(new byte[] { 0xA4, root ? (byte)0x41 : (byte)0x81, 0, 0, 0, 0 });
                            reply.AddRange(new byte[] { 0x2A, 0, 0, 0, 0, 0, 0, 0, 0x01, 0, 0, 0, 0, 0, 0, 0 });
                            break;
                        default: // OPENDIRX and anything else: ENOSYS
                            reply.Add(0x16);
                            break;
                    }

                    await stream.WriteAsync(reply.ToArray());
                }
            });

            return listener;
        }

        [Test]
        public async Task Failures_AreFileSourceExceptions_WithTheServersReason()
        {
            using IFileSource source = await OpenAsync(readOnly: false);
            FileSourceException? error = Assert.ThrowsAsync<FileSourceException>(() => source.OpenReadAsync("/nothing.txt"));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.NotFound));
            Assert.That(error.SourceCode, Is.Not.Null, "the TNFS return code is kept");

            using IFileSource readOnly = await OpenAsync(readOnly: true);
            Assert.That(readOnly.Describe().Abilities & DriverCapabilities.Write, Is.EqualTo(DriverCapabilities.None));
            error = Assert.ThrowsAsync<FileSourceException>(() => readOnly.DeleteAsync("/hello.txt"));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.ReadOnly));
            Assert.That(File.Exists(Path.Combine(_root, "hello.txt")), Is.True, "nothing was sent");
        }

        // Opens through the kind, retrying while the server is still starting to listen.
        private static async Task<IFileSource> OpenAsync(bool readOnly)
        {
            TnfsFileSourceKind kind = new TnfsFileSourceKind();
            Dictionary<string, string> options = new Dictionary<string, string>
            {
                { ConnectionSettings.HostId, "127.0.0.1" },
                { ConnectionSettings.PortId, Port.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                { ConnectionSettings.ReadOnlyId, readOnly ? "true" : "false" },
                { ConnectionSettings.UserId, "tester" },
                { ConnectionSettings.PasswordId, "word" },
            };
            Stopwatch clock = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    return await kind.OpenAsync(options);
                }
                catch (FileSourceException e) when (e.Error == FileSourceError.Protocol && clock.ElapsedMilliseconds < 10000)
                {
                    await Task.Yield();
                }
            }
        }

        private static async Task<string> ReadAll(IFileSource source, string path)
        {
            using Stream s = await source.OpenReadAsync(path);
            using StreamReader reader = new StreamReader(s, Encoding.ASCII);
            return await reader.ReadToEndAsync();
        }

        private static string Names(IReadOnlyList<FileMetadata> list)
        {
            string[] names = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                names[i] = list[i].Name;
            }

            Array.Sort(names, StringComparer.Ordinal);
            return names.Length == 0 ? string.Empty : string.Join(' ', names) + " ";
        }

        private static FileMetadata? Find(IReadOnlyList<FileMetadata> list, string name)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Name == name)
                {
                    return list[i];
                }
            }

            return null;
        }
    }
}
