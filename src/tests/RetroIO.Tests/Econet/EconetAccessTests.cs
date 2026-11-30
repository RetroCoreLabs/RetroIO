//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RetroIO.Protocols.Econet.Client;
using RetroIO.Protocols.Econet.Protocol.Aun;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Protocols.Econet.Server.Transport;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Tests.Econet;

/// <summary>
/// The Econet file source's access properties against a scripted server that answers *ACCESS,
/// Examine and Delete the way Acorn's Level 3 file server does: the letters read by SETACC and the
/// rules of DRSACC in the Level 3 1.33 source (owner write without owner read is CFh "Bad
/// attribute", L after the slash is CFh, a folder keeps only the lock), every new folder locked
/// (access 30h, measured on Level 3 1.25 under BeebEm, 2026-11-30) and a locked object refused
/// on delete with C3h, "Entry locked" (measured the same day).
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class EconetAccessTests
{
    [TestCase(0x00, "/")]
    [TestCase(0x0C, "WR/")]
    [TestCase(0x1C, "LWR/")]
    [TestCase(0x0F, "WR/WR")]
    [TestCase(0x05, "R/R")]
    [TestCase(0x10, "L/")]
    [TestCase(0x30, "L/")]
    public void FormatAccess_WritesTheLettersLevel3Reads(int access, string letters)
    {
        Assert.That(AunFileServerClient.FormatAccess((byte)access), Is.EqualTo(letters));
    }

    [Test]
    public void Describe_HasTheFiveAccessFlags_EachChangeableAndDescribed()
    {
        using ScriptedAccessServer server = new ScriptedAccessServer();
        using EconetFileSource source = server.LogIn();

        FileSystemCapabilities properties = source.Describe().Properties;
        string[] keys = { EconetFileSource.OwnerReadKey, EconetFileSource.OwnerWriteKey, EconetFileSource.LockedKey, EconetFileSource.PublicReadKey, EconetFileSource.PublicWriteKey };
        Assert.That(properties.SupportsExtendedAttributes, Is.True);
        for (int i = 0; i < keys.Length; i++)
        {
            OptionDescription? description = properties.Describe(keys[i]);
            Assert.That(description, Is.Not.Null, keys[i]);
            Assert.That(description!.Kind, Is.EqualTo(OptionKind.Flag), keys[i]);
            Assert.That(description.CanChange, Is.True, keys[i]);
            Assert.That(description.Description, Is.Not.Empty, keys[i]);
            Assert.That(properties.SupportsProperty(keys[i]), Is.True, keys[i]);
        }
    }

    [Test]
    public async Task GetProperties_ReadsTheExamineAccessByte()
    {
        using ScriptedAccessServer server = new ScriptedAccessServer();
        server.Add("SHARED", false, 0x1D);
        server.Add("BOX", true, 0x30);
        using EconetFileSource source = server.LogIn();

        IReadOnlyDictionary<string, string> file = await source.GetPropertiesAsync("/shared");
        Assert.That(file[EconetFileSource.OwnerReadKey], Is.EqualTo("true"));
        Assert.That(file[EconetFileSource.OwnerWriteKey], Is.EqualTo("true"));
        Assert.That(file[EconetFileSource.LockedKey], Is.EqualTo("true"));
        Assert.That(file[EconetFileSource.PublicReadKey], Is.EqualTo("true"));
        Assert.That(file[EconetFileSource.PublicWriteKey], Is.EqualTo("false"));

        IReadOnlyDictionary<string, string> folder = await source.GetPropertiesAsync("/BOX");
        Assert.That(folder[EconetFileSource.LockedKey], Is.EqualTo("true"), "a new Level 3 folder is locked");
        Assert.That(folder[EconetFileSource.OwnerReadKey], Is.EqualTo("false"));
    }

    [Test]
    public async Task ALockedFolder_IsRefusedOnDelete_AndDeletesOnceUnlockedThroughItsProperties()
    {
        using ScriptedAccessServer server = new ScriptedAccessServer();
        using EconetFileSource source = server.LogIn();
        await source.CreateFolderAsync("/BOX");

        FileSourceException? refused = Assert.ThrowsAsync<FileSourceException>(() => source.DeleteFolderAsync("/BOX"));
        Assert.That(refused!.Error, Is.EqualTo(FileSourceError.AccessDenied), "Entry locked");
        Assert.That(server.Commands.Count, Is.EqualTo(0), "a delete never unlocks on its own");
        Assert.That(server.Exists("BOX"), Is.True);

        await source.SetPropertiesAsync("/BOX", new Dictionary<string, string> { { EconetFileSource.LockedKey, "false" } });
        Assert.That(server.Commands, Is.EqualTo(new[] { "ACCESS BOX /" }), "the lock cleared with *ACCESS");
        Assert.That((await source.GetPropertiesAsync("/BOX"))[EconetFileSource.LockedKey], Is.EqualTo("false"));

        await source.DeleteFolderAsync("/BOX");
        Assert.That(server.Exists("BOX"), Is.False);
    }

    [Test]
    public async Task SetProperties_OnAFile_SendsTheWholeAccess_KeepingTheFlagsNotGiven()
    {
        using ScriptedAccessServer server = new ScriptedAccessServer();
        server.Add("D", true, 0x30);
        server.Add("D.NOTE", false, 0x0C);
        using EconetFileSource source = server.LogIn();

        await source.SetPropertiesAsync("/D/NOTE", new Dictionary<string, string> { { EconetFileSource.PublicReadKey, "true" }, { EconetFileSource.LockedKey, "true" } });

        Assert.That(server.Commands, Is.EqualTo(new[] { "ACCESS D.NOTE LWR/R" }));
        Assert.That(server.AccessOf("D.NOTE"), Is.EqualTo(0x1D));
        FileSourceException? refused = Assert.ThrowsAsync<FileSourceException>(() => source.DeleteAsync("/D/NOTE"));
        Assert.That(refused!.Error, Is.EqualTo(FileSourceError.AccessDenied));
    }

    [Test]
    public void SetProperties_OwnerWriteWithoutRead_IsTheServersBadAttribute_AndNothingChanges()
    {
        using ScriptedAccessServer server = new ScriptedAccessServer();
        server.Add("NOTE", false, 0x0C);
        using EconetFileSource source = server.LogIn();

        FileSourceException? refused = Assert.ThrowsAsync<FileSourceException>(() => source.SetPropertiesAsync("/NOTE", new Dictionary<string, string> { { EconetFileSource.OwnerReadKey, "false" } }));

        Assert.That(refused!.Error, Is.EqualTo(FileSourceError.InvalidValue), "CFh, Bad attribute");
        Assert.That(server.AccessOf("NOTE"), Is.EqualTo(0x0C));
    }

    [Test]
    public void SetProperties_AnUnknownKeyOrABadValue_IsRefusedBeforeAnythingIsSent()
    {
        using ScriptedAccessServer server = new ScriptedAccessServer();
        server.Add("NOTE", false, 0x0C);
        using EconetFileSource source = server.LogIn();

        FileSourceException? unknown = Assert.ThrowsAsync<FileSourceException>(() => source.SetPropertiesAsync("/NOTE", new Dictionary<string, string> { { "econet.directory", "true" } }));
        FileSourceException? bad = Assert.ThrowsAsync<FileSourceException>(() => source.SetPropertiesAsync("/NOTE", new Dictionary<string, string> { { EconetFileSource.LockedKey, "maybe" } }));

        Assert.That(unknown!.Error, Is.EqualTo(FileSourceError.InvalidValue));
        Assert.That(bad!.Error, Is.EqualTo(FileSourceError.InvalidValue));
        Assert.That(server.Commands.Count, Is.EqualTo(0));
    }

    [Test]
    public void SetProperties_OfAnObjectThatIsNotThere_IsNotFound()
    {
        using ScriptedAccessServer server = new ScriptedAccessServer();
        using EconetFileSource source = server.LogIn();

        FileSourceException? missing = Assert.ThrowsAsync<FileSourceException>(() => source.SetPropertiesAsync("/NOSUCH", new Dictionary<string, string> { { EconetFileSource.LockedKey, "false" } }));

        Assert.That(missing!.Error, Is.EqualTo(FileSourceError.NotFound));
    }

    /// <summary>
    /// A file server on an in-memory transport with one flat set of objects (names written the
    /// Acorn way, D.NOTE), answering login, Examine, Create directory, Delete and the *ACCESS
    /// command line the way Level 3 does (see the fixture's summary).
    /// </summary>
    private sealed class ScriptedAccessServer : IDisposable
    {
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly Task _run;
        private readonly List<string> _names = new List<string>();
        private readonly List<bool> _folders = new List<bool>();
        private readonly List<byte> _access = new List<byte>();

        public ScriptedAccessServer()
        {
            Transport = new InMemoryAunTransport();
            Transport.OnMessageReceived += HandleAsync;
            _run = Task.Run(() => Transport.RunAsync(_stop.Token));
        }

        public InMemoryAunTransport Transport { get; }

        // Every *ACCESS command line received, without the CR.
        public List<string> Commands { get; } = new List<string>();

        public EconetFileSource LogIn()
        {
            return EconetFileSource.LogIn(new AunFileServerClient(Transport), "SYST", string.Empty, "scripted");
        }

        public void Add(string name, bool folder, byte access)
        {
            _names.Add(name);
            _folders.Add(folder);
            _access.Add(access);
        }

        public bool Exists(string name) => Find(name) >= 0;

        public byte AccessOf(string name) => _access[Find(name)];

        public void Dispose()
        {
            _stop.Cancel();
            try
            {
                _run.Wait(TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
                // The run ends with the cancellation it was asked for.
            }

            Transport.Dispose();
            _stop.Dispose();
        }

        private int Find(string name)
        {
            for (int i = 0; i < _names.Count; i++)
            {
                if (string.Equals(_names[i], name, StringComparison.OrdinalIgnoreCase))
                    return i;
            }

            return -1;
        }

        private async ValueTask HandleAsync(EconetMessage message)
        {
            if (message.PacketType != AunPacketType.Unicast)
                return;

            byte replyPort = message.Payload[0];
            byte function = message.Payload[1];
            if (function == 0)
            {
                string line = Encoding.ASCII.GetString(message.Payload, 5, message.Payload.Length - 5).TrimEnd('\r');
                if (line.StartsWith("I AM", StringComparison.Ordinal))
                {
                    await ReplyAsync(message, replyPort, new byte[] { FileServerOpcodes.LoginSuccessReturnCode, 0, 1, 2, 3, 0 });
                    return;
                }

                if (line.StartsWith("BYE", StringComparison.Ordinal))
                {
                    await ReplyAsync(message, replyPort, new byte[] { 0, 0 });
                    return;
                }

                if (line.StartsWith("ACCESS ", StringComparison.Ordinal))
                {
                    Commands.Add(line);
                    await ReplyAsync(message, replyPort, Access(line.Substring(7)));
                    return;
                }

                await ReplyAsync(message, replyPort, Error(0xFE, "Bad command"));
                return;
            }

            if (function == FileServerOpcodes.CreateDir)
            {
                // Level 3 makes every folder locked: access 30h (measured, Examine of $).
                Add(Encoding.ASCII.GetString(message.Payload, 6, message.Payload.Length - 6).TrimEnd('\r'), true, 0x30);
                await ReplyAsync(message, replyPort, new byte[] { 0, 0 });
                return;
            }

            if (function == FileServerOpcodes.Delete)
            {
                int at = Find(Encoding.ASCII.GetString(message.Payload, 5, message.Payload.Length - 5).TrimEnd('\r'));
                if (at < 0)
                {
                    await ReplyAsync(message, replyPort, Error(FileServerErrors.NotFound, "Not found"));
                    return;
                }

                if ((_access[at] & 0x10) != 0)
                {
                    await ReplyAsync(message, replyPort, Error(0xC3, "Entry locked"));
                    return;
                }

                _names.RemoveAt(at);
                _folders.RemoveAt(at);
                _access.RemoveAt(at);
                await ReplyAsync(message, replyPort, new byte[] { 0, 0 });
                return;
            }

            if (function == FileServerOpcodes.Examine)
            {
                await ReplyAsync(message, replyPort, Examine(Encoding.ASCII.GetString(message.Payload, 8, message.Payload.Length - 8).TrimEnd('\r'), message.Payload[6]));
            }
        }

        // SETACC (Level 3 1.33, Uade17A): the name, spaces, then L, W, R for the owner, an
        // optional slash, then W, R for everyone else; any other letter is CFh. DRSACC (Uade0C):
        // owner write without owner read is CFh; a folder keeps only the lock, with its directory bit.
        private byte[] Access(string argument)
        {
            int space = argument.IndexOf(' ');
            string name = space < 0 ? argument : argument.Substring(0, space);
            string letters = space < 0 ? string.Empty : argument.Substring(space + 1).Trim();
            int value = 0;
            int i = 0;
            for (; i < letters.Length && letters[i] != '/'; i++)
            {
                char c = char.ToUpperInvariant(letters[i]);
                if (c == 'R')
                    value |= 0x04;
                else if (c == 'W')
                    value |= 0x08;
                else if (c == 'L')
                    value |= 0x10;
                else
                    return Error(0xCF, "Bad attribute");
            }

            for (i++; i < letters.Length; i++)
            {
                char c = char.ToUpperInvariant(letters[i]);
                if (c == 'R')
                    value |= 0x01;
                else if (c == 'W')
                    value |= 0x02;
                else
                    return Error(0xCF, "Bad attribute");
            }

            if ((value & 0x0C) != 0 && (value & 0x04) == 0)
                return Error(0xCF, "Bad attribute");

            int at = Find(name);
            if (at < 0)
                return Error(FileServerErrors.NotFound, "Not found");

            _access[at] = _folders[at] ? (byte)((value & 0x10) | 0x20) : (byte)value;
            return new byte[] { 0, 0 };
        }

        // Examine argument 0: command code, return code, entry count, one spare byte, 27 bytes per
        // entry (name, load, exec, access at 18, date, length at 24), then 80h. "&" is the root.
        private byte[] Examine(string folder, byte start)
        {
            string prefix = folder == "&" ? string.Empty : folder + ".";
            List<int> found = new List<int>();
            for (int i = 0; i < _names.Count; i++)
            {
                string name = _names[i];
                if (name.Length > prefix.Length && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && name.IndexOf('.', prefix.Length) < 0)
                    found.Add(i);
            }

            int count = found.Count > start ? found.Count - start : 0;
            byte[] reply = new byte[4 + count * 27 + 1];
            reply[2] = (byte)count;
            for (int n = 0; n < count; n++)
            {
                int at = found[start + n];
                Span<byte> entry = reply.AsSpan(4 + n * 27, 27);
                entry.Slice(0, 10).Fill((byte)' ');
                string shortName = _names[at].Substring(prefix.Length);
                Encoding.ASCII.GetBytes(shortName).CopyTo(entry);
                entry[18] = _access[at];
                entry[24] = _folders[at] ? (byte)0 : (byte)1;
                entry[25] = _folders[at] ? (byte)2 : (byte)0;
            }

            reply[^1] = 0x80;
            return reply;
        }

        private static byte[] Error(byte code, string text)
        {
            byte[] reply = new byte[2 + text.Length + 1];
            reply[1] = code;
            Encoding.ASCII.GetBytes(text).CopyTo(reply, 2);
            reply[^1] = 0x0D;
            return reply;
        }

        private ValueTask ReplyAsync(EconetMessage request, byte port, byte[] payload)
        {
            return Transport.SendAsync(new EconetMessage
            {
                PacketType = AunPacketType.Unicast,
                EconetPort = port,
                Control = 0x80,
                Sequence = request.Sequence,
                Payload = payload,
                ClientAddress = request.ClientAddress,
                ClientPort = request.ClientPort,
            });
        }
    }
}
