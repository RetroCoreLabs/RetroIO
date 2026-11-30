//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RetroIO.Protocols.Econet.Client;
using RetroIO.Protocols.Econet.Protocol.Aun;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Protocols.Econet.Server.Transport;

namespace RetroIO.Tests.Econet;

/// <summary>
/// The client against what Acorn's Level 3 file server 1.25 was measured to do under BeebEm
/// (2026-11-30): the real Examine reply in Fixtures/level3-1.25-examine.bin, and a scripted server
/// that answers the way the real one did on the wire (BUGS.md, the Level 3 rows).
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class Level3MeasuredBehaviourTests
{
    /// <summary>
    /// Reads the real Examine reply of folder D, captured from Level 3 1.25.
    /// </summary>
    /// <returns>
    /// The 140 reply bytes.
    /// </returns>
    public static byte[] ReadExamineFixture()
    {
        string path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Econet", "Fixtures", "level3-1.25-examine.bin");
        return File.ReadAllBytes(path);
    }

    [Test]
    public void ParseExamineReply_OfTheRealLevel3Reply_GivesEachObjectsNameKindAndAccess()
    {
        byte[] reply = ReadExamineFixture();
        Assert.That(reply.Length, Is.EqualTo(140), "the captured reply");

        AunDirectoryEntry[] entries = AunFileServerClient.ParseExamineReply(reply);

        // Fixtures/level3-1.25-examine.txt: how each object was made, and its access byte.
        string[] names = { "EMPTY", "LOCKED", "OPEN", "SHUT", "TWO" };
        byte[] access = { 0x0C, 0x1C, 0x0F, 0x0C, 0x0C };
        long[] lengths = { 0, 1, 1, 1, 2 };
        Assert.That(entries.Length, Is.EqualTo(5));
        for (int i = 0; i < entries.Length; i++)
        {
            Assert.That(entries[i].Name, Is.EqualTo(names[i]), "entry " + i);
            Assert.That(entries[i].IsDirectory, Is.False, names[i] + " is a file");
            Assert.That(entries[i].Access, Is.EqualTo(access[i]), names[i] + " access");
            Assert.That(entries[i].Size, Is.EqualTo(lengths[i]), names[i] + " length");
            Assert.That(entries[i].LoadAddress, Is.EqualTo(0u), names[i] + " load");
            Assert.That(entries[i].ExecAddress, Is.EqualTo(0u), names[i] + " exec");
        }
    }

    [Test]
    public void ParseExamineReply_ATwoByteFile_IsAFile()
    {
        // The old rule called an entry a folder when the low length byte was 2. TWO is 2 bytes long.
        AunDirectoryEntry[] entries = AunFileServerClient.ParseExamineReply(ReadExamineFixture());
        Assert.That(entries[4].Name, Is.EqualTo("TWO"));
        Assert.That(entries[4].IsDirectory, Is.False);
        Assert.That(entries[4].Size, Is.EqualTo(2));
    }

    [Test]
    public void ParseExamineReply_OfTheRealRootListing_ReadsTheFoldersAsFoldersAndPasswordsAsAFile()
    {
        // Fixtures/level3-1.25-examine-root.bin: Level 3 1.25's Examine of $. Every folder has
        // access 30h (b5 directory, b4 locked); the one file, Passwords, has 00h.
        string path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Econet", "Fixtures", "level3-1.25-examine-root.bin");
        byte[] reply = File.ReadAllBytes(path);
        Assert.That(reply.Length, Is.EqualTo(194), "the captured reply");

        AunDirectoryEntry[] entries = AunFileServerClient.ParseExamineReply(reply);

        string[] names = { "ArthurLib", "D", "Library", "Library1", "MDFSLib", "Passwords", "Utils" };
        bool[] folders = { true, true, true, true, true, false, true };
        Assert.That(entries.Length, Is.EqualTo(7));
        for (int i = 0; i < entries.Length; i++)
        {
            Assert.That(entries[i].Name, Is.EqualTo(names[i]), "entry " + i);
            Assert.That(entries[i].IsDirectory, Is.EqualTo(folders[i]), names[i] + " folder or file");
            Assert.That(entries[i].Access, Is.EqualTo(folders[i] ? (byte)0x30 : (byte)0x00), names[i] + " access");
        }

        // Passwords is 100h bytes long.
        Assert.That(entries[5].Size, Is.EqualTo(0x100));
    }

    [Test]
    public void WriteFile_OfNoBytes_ReadsBothReplies_SoTheNextReplyBelongsToTheNextRequest()
    {
        using ScriptedLevel3Server server = new ScriptedLevel3Server();
        using AunFileServerClient client = new AunFileServerClient(server.Transport);
        client.Login("SYST");

        client.WriteFile("D/EMPTY", Array.Empty<byte>());
        byte[] next = client.SendRawCommand(0, Encoding.ASCII.GetBytes("ACCESS D.EMPTY WR/\r"));

        Assert.That(next, Is.EqualTo(ScriptedLevel3Server.CommandLineReply), "the command line's own reply");
    }

    [Test]
    public void WriteFile_AFirstDataBlockTheServerDoesNotAnswer_IsSentAgainAndTaken()
    {
        using ScriptedLevel3Server server = new ScriptedLevel3Server { IgnoreFirstDataBlock = true };
        using AunFileServerClient client = new AunFileServerClient(server.Transport);
        client.Login("SYST");

        client.WriteFile("D/TWO", new byte[] { 0x41, 0x42 });

        Assert.That(server.DataBlocks.Count, Is.EqualTo(2), "the block went twice");
        Assert.That(server.DataBlocks[1].Sequence, Is.EqualTo(server.DataBlocks[0].Sequence), "as the same block");
        Assert.That(server.DataBlocks[1].Payload, Is.EqualTo(new byte[] { 0x41, 0x42 }));
        Assert.That(server.Saved, Is.EqualTo(new byte[] { 0x41, 0x42 }));
    }

    [Test]
    public void CreateDirectory_AsksForASizeTheLevel3ServerTakes()
    {
        using ScriptedLevel3Server server = new ScriptedLevel3Server();
        using AunFileServerClient client = new AunFileServerClient(server.Transport);
        client.Login("SYST");

        client.CreateDirectory("D");

        Assert.That(server.CreateDirectorySize, Is.EqualTo(2), "the size *CDIR uses");
    }

    [Test]
    public void ListDirectory_AsksForNoMoreEntriesThanLevel3Takes_AndListsThemAll()
    {
        using ScriptedLevel3Server server = new ScriptedLevel3Server { ObjectCount = 45 };
        using AunFileServerClient client = new AunFileServerClient(server.Transport);
        client.Login("SYST");

        AunDirectoryEntry[] entries = client.ListDirectory("D");

        Assert.That(entries.Length, Is.EqualTo(45));
        Assert.That(entries[44].Name, Is.EqualTo("F44"));
        Assert.That(server.LargestExamineCount, Is.LessThanOrEqualTo(20));
    }

    [Test]
    public void ListDirectory_OfTheRoot_SendsTheHomeFolderSign_WhichLevel3Takes()
    {
        using ScriptedLevel3Server server = new ScriptedLevel3Server { ObjectCount = 3 };
        using AunFileServerClient client = new AunFileServerClient(server.Transport);
        client.Login("SYST");

        AunDirectoryEntry[] entries = client.ListDirectory("/");

        Assert.That(server.ExaminedPath, Is.EqualTo("&"), "the user's root folder");
        Assert.That(entries.Length, Is.EqualTo(3));
    }

    /// <summary>
    /// A file server on an in-memory transport that answers the way Level 3 1.25 was measured or
    /// written to answer: two replies to a Save of no bytes, error 41 to Create directory with size
    /// 0 (source: CDIRFN), error 4E to an Examine asking for more than 56 entries (source: CHKENS,
    /// LGBFSZ / 27), and, when asked to, no answer to the first data block of a Save.
    /// </summary>
    private sealed class ScriptedLevel3Server : IDisposable
    {
        public static readonly byte[] CommandLineReply = { 0, 0, 0x5A };

        private const byte DataPort = 0x92;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly Task _run;
        private int _expected;
        private readonly List<byte> _saved = new List<byte>();

        public ScriptedLevel3Server()
        {
            Transport = new InMemoryAunTransport();
            Transport.OnMessageReceived += HandleAsync;
            _run = Task.Run(() => Transport.RunAsync(_stop.Token));
        }

        public InMemoryAunTransport Transport { get; }

        public bool IgnoreFirstDataBlock { get; init; }

        public int ObjectCount { get; init; }

        public List<EconetMessage> DataBlocks { get; } = new List<EconetMessage>();

        public byte[] Saved => _saved.ToArray();

        public int CreateDirectorySize { get; private set; } = -1;

        public int LargestExamineCount { get; private set; }

        public string ExaminedPath { get; private set; } = string.Empty;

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

        private async ValueTask HandleAsync(EconetMessage message)
        {
            if (message.PacketType != AunPacketType.Unicast)
                return;

            if (message.EconetPort == DataPort)
            {
                DataBlocks.Add(message);
                if (IgnoreFirstDataBlock && DataBlocks.Count == 1)
                    return;

                _saved.AddRange(message.Payload);
                if (_saved.Count >= _expected)
                    await ReplyAsync(message, 0x80, new byte[] { 3, 0, 0x0C, 0x3C, 0x6D });
                else
                    await ReplyAsync(message, 0x91, new byte[] { 0, 0 });
                return;
            }

            byte replyPort = message.Payload[0];
            byte function = message.Payload[1];
            if (function == 0 && Encoding.ASCII.GetString(message.Payload, 5, message.Payload.Length - 5).StartsWith("I AM", StringComparison.Ordinal))
            {
                await ReplyAsync(message, replyPort, new byte[] { FileServerOpcodes.LoginSuccessReturnCode, 0, 1, 2, 3, 0 });
                return;
            }

            if (function == 0)
            {
                await ReplyAsync(message, replyPort, CommandLineReply);
                return;
            }

            if (function == FileServerOpcodes.Save)
            {
                _expected = message.Payload[13] | (message.Payload[14] << 8) | (message.Payload[15] << 16);
                await ReplyAsync(message, replyPort, new byte[] { 0, 0, DataPort, 0x00, 0x05 });
                if (_expected == 0)
                    await ReplyAsync(message, replyPort, new byte[] { 3, 0, 0x70, 0x3C, 0x6D });
                return;
            }

            if (function == FileServerOpcodes.CreateDir)
            {
                CreateDirectorySize = message.Payload[5];
                if (message.Payload[5] == 0)
                    await ReplyAsync(message, replyPort, Error(0x41, "F.S. Error 41"));
                else
                    await ReplyAsync(message, replyPort, new byte[] { 0, 0 });
                return;
            }

            if (function == FileServerOpcodes.Examine)
            {
                byte start = message.Payload[6];
                byte count = message.Payload[7];
                if (count > LargestExamineCount)
                    LargestExamineCount = count;
                if (count > 56)
                {
                    await ReplyAsync(message, replyPort, Error(0x4E, "F.S. Error 4E"));
                    return;
                }

                // Level 3 1.25 answered an Examine of "." with CCh, "Bad file name" (measured
                // under BeebEm, 2026-11-30).
                ExaminedPath = Encoding.ASCII.GetString(message.Payload, 8, message.Payload.Length - 8).TrimEnd('\r');
                if (ExaminedPath == ".")
                {
                    await ReplyAsync(message, replyPort, Error(0xCC, "Bad file name"));
                    return;
                }

                int examined = 0;
                byte[] entries = new byte[count * 27];
                for (int i = start; i < ObjectCount && examined < count; i++)
                {
                    FileServerReply.WriteCatalogEntry(entries.AsSpan(examined * 27, 27), "F" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), false, 1, 0x03);
                    examined++;
                }

                await ReplyAsync(message, replyPort, FileServerReply.ExamineEntries(examined, 0x20, entries.AsSpan(0, examined * 27), true));
            }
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
