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

        private IHost _host = null!;
        private string _root = null!;

        [OneTimeSetUp]
        public async Task StartServer()
        {
            _root = Path.Combine(Path.GetTempPath(), "retroio-tnfs-filesource-" + Environment.ProcessId);
            Directory.CreateDirectory(Path.Combine(_root, "sub"));
            File.WriteAllText(Path.Combine(_root, "hello.txt"), "Hello TNFS");
            File.WriteAllText(Path.Combine(_root, "sub", "inner.txt"), "inner");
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
            Assert.That(Names(top), Is.EqualTo("hello.txt sub "), "the folder's own entries are left out");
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
