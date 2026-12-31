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
using RetroIO.Storage.Formats.Drivers;
using RetroIO.Storage.Providers;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Tests.FileSources
{
    /// <summary>
    /// RetroIO's TNFS server serving a CP/M disk image through <see cref="FileSourceFileSystemBackend"/>,
    /// read and written by the TNFS source over TCP: the server knows nothing of CP/M.
    /// </summary>
    [TestFixture]
    [Category("RealNetwork")]
    public class FileSourceFileSystemBackendTests
    {
        // Distinct from the other TNFS test ports (16666, 16667, 16690, 16691).
        private const int Port = 16692;

        private IHost _host = null!;
        private string _root = null!;
        private string _temp = null!;
        private IFileSource _disk = null!;

        [OneTimeSetUp]
        public async Task StartServer()
        {
            _root = Path.Combine(Path.GetTempPath(), "retroio-backend-root-" + Environment.ProcessId);
            _temp = Path.Combine(Path.GetTempPath(), "retroio-backend-temp-" + Environment.ProcessId);
            CpmDriverProvider provider = new CpmDriverProvider();
            MemoryStream image = new MemoryStream();
            image.Write(provider.CreateBlank("kaypro2", new Dictionary<string, string>()));
            _disk = new DriverFileSource(provider.Mount(image, false, "kaypro2"), "blank", string.Empty, false);
            await _disk.WriteAsync("/HELLO.TXT", new MemoryStream(Encoding.ASCII.GetBytes("Hello CP/M")));
            _host = Server(new FileSourceFileSystemBackend(_disk, _root, _temp), _root, Port);
            await _host.StartAsync();
        }

        /// <summary>
        /// Makes a TNFS server for one storage; the caller starts and stops it.
        /// </summary>
        internal static IHost Server(IFileSystemBackend backend, string root, int port)
        {
            return Host.CreateDefaultBuilder()
                .ConfigureServices((context, services) =>
                {
                    services.AddSingleton(backend);
                    services.AddSingleton<SessionManager>(sp => new SessionManager(sp.GetRequiredService<ILogger<SessionManager>>(), TimeSpan.FromMinutes(10), maxSessionsPerIP: 50));
                    services.AddSingleton<SessionCommandHandler>(sp =>
                    {
                        SessionCommandHandler mount = new SessionCommandHandler(sp.GetRequiredService<SessionManager>(), sp.GetRequiredService<ILogger<SessionCommandHandler>>(), root, sp.GetRequiredService<IFileSystemBackend>());
                        // Since 2026-12-01 a mount with no user name is read-only; this test writes, so it
                        // logs in by name and this stand-in user store lets it in.
                        mount.OnAuthenticationRequest += request => TnfsAuthenticationResponse.Success(Guid.NewGuid(), request.Username);
                        return mount;
                    });
                    services.AddSingleton<DirectoryCommandHandler>(sp => new DirectoryCommandHandler(sp.GetRequiredService<SessionManager>(), sp.GetRequiredService<ILogger<DirectoryCommandHandler>>(), sp.GetRequiredService<IFileSystemBackend>()));
                    services.AddSingleton<FileCommandHandler>(sp => new FileCommandHandler(sp.GetRequiredService<SessionManager>(), sp.GetRequiredService<ILogger<FileCommandHandler>>(), sp.GetRequiredService<IFileSystemBackend>()));
                    services.AddSingleton<ITransport>(sp => new TcpTransport(port, sp.GetRequiredService<ILogger<TcpTransport>>()));
                    services.AddHostedService<TnfsServerService>();
                    services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Warning));
                })
                .Build();
        }

        [OneTimeTearDown]
        public async Task StopServer()
        {
            await _host.StopAsync();
            _host.Dispose();
            _disk.Dispose();
            Assert.That(Directory.GetFiles(_temp).Length, Is.EqualTo(0), "every temporary copy is deleted when its stream closes");
            Directory.Delete(_temp);
        }

        [Test]
        public async Task ACpmDisk_ServedOverTnfs_ListsReadsWritesAndDeletes()
        {
            using IFileSource client = await OpenAsync(Port);
            IReadOnlyList<FileMetadata> list = await client.ListAsync("/");
            Assert.That(Names(list), Does.Contain("HELLO.TXT"));
            Assert.That(await ReadText(client, "/HELLO.TXT"), Does.StartWith("Hello CP/M"));

            byte[] data = new byte[3000];
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = (byte)(i * 7);
            }

            await client.WriteAsync("/NEW.BIN", new MemoryStream(data));
            using (Stream onDisk = await _disk.OpenReadAsync("/NEW.BIN"))
            using (MemoryStream copy = new MemoryStream())
            {
                onDisk.CopyTo(copy);
                Assert.That(copy.ToArray().AsSpan(0, data.Length).SequenceEqual(data), Is.True, "the bytes reached the disk image");
            }

            await client.DeleteAsync("/NEW.BIN");
            Assert.That(await _disk.GetEntryAsync("/NEW.BIN"), Is.Null);
            FileSourceException? error = Assert.ThrowsAsync<FileSourceException>(() => client.OpenReadAsync("/NONE.TXT"));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.NotFound));
        }

        private static string Names(IReadOnlyList<FileMetadata> list)
        {
            string names = string.Empty;
            for (int i = 0; i < list.Count; i++)
            {
                names += list[i].Name + " ";
            }

            return names;
        }

        private static async Task<string> ReadText(IFileSource source, string path)
        {
            using Stream s = await source.OpenReadAsync(path);
            using StreamReader reader = new StreamReader(s, Encoding.ASCII);
            return await reader.ReadToEndAsync();
        }

        // Opens through the kind, retrying while the server is still starting to listen.
        internal static async Task<IFileSource> OpenAsync(int port)
        {
            TnfsFileSourceKind kind = new TnfsFileSourceKind();
            Dictionary<string, string> options = new Dictionary<string, string>
            {
                { ConnectionSettings.HostId, "127.0.0.1" },
                { ConnectionSettings.PortId, port.ToString(System.Globalization.CultureInfo.InvariantCulture) },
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
    }
}
