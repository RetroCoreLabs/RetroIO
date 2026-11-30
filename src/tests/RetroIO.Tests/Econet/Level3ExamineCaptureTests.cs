//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.IO;
using System.Text;
using NUnit.Framework;
using RetroIO.Protocols.Econet.Client;

namespace RetroIO.Tests.Econet;

/// <summary>
/// Captures a real Acorn Level 3 file server's Examine reply for a folder of known objects.
/// </summary>
/// <remarks>
/// Needs Acorn's Level 3 file server 1.25 running in BeebEm 4.19 as station 254, answering AUN on
/// 127.0.0.1:32768, with this test's station 0.101 mapped to 127.0.0.1:10101 in BeebEm's
/// Econet.cfg. How that was set up, and what each object is, is in
/// Fixtures/level3-1.25-examine.txt. The capture this test writes is what
/// Fixtures/level3-1.25-examine.bin holds.
/// </remarks>
[TestFixture]
public sealed class Level3ExamineCaptureTests
{
    private const string ServerHost = "127.0.0.1";
    private const int ServerPort = 32768;
    private const int ClientPort = 10101;

    // File server function numbers (RISC OS PRM volume 2, chapter 48).
    private const byte CommandLine = 0;
    private const byte Examine = 3;

    [Test]
    [Category("NeedsRealAcornServer")]
    [Explicit("Talks to a real Acorn Level 3 file server and deletes files on it; run only when named")]
    public void CaptureExamineOfAFolderOfKnownObjects()
    {
        using AunFileServerClient client = new AunFileServerClient(ServerHost, ServerPort, 0, 101, ClientPort);
        client.Login("SYST");

        // Leftovers from an earlier run: unlock and delete them. The reply is not checked here,
        // because on a first run there is nothing to delete and the server says so.
        string[] names = { "EMPTY", "TWO", "BIG", "LOCKED", "OPEN", "SHUT" };
        for (int i = 0; i < names.Length; i++)
        {
            client.SendRawCommand(CommandLine, Line("ACCESS D." + names[i] + " WR/"));
            client.SendRawCommand(CommandLine, Line("DELETE D." + names[i]));
        }

        client.SendRawCommand(CommandLine, Line("DELETE D"));

        // Made with the *CDIR command line, as a BBC Micro does it. Function 27 with size 0 was
        // answered "F.S. Error 41" (cdir too big in the Level 3 source, CDIRFN); the client now
        // sends size 2.
        AssertOk(client.SendRawCommand(CommandLine, Line("CDIR D")), "make folder D");
        client.WriteFile("D/EMPTY", System.Array.Empty<byte>());
        client.WriteFile("D/TWO", new byte[] { 0x41, 0x42 });
        byte[] big = new byte[300];
        for (int i = 0; i < big.Length; i++)
            big[i] = (byte)i;
        client.WriteFile("D/BIG", big);
        client.WriteFile("D/LOCKED", new byte[] { 1 });
        client.WriteFile("D/OPEN", new byte[] { 2 });
        client.WriteFile("D/SHUT", new byte[] { 3 });

        AssertOk(client.SendRawCommand(CommandLine, Line("ACCESS D.LOCKED LWR/")), "lock");
        AssertOk(client.SendRawCommand(CommandLine, Line("ACCESS D.OPEN WR/WR")), "others read and write on");
        AssertOk(client.SendRawCommand(CommandLine, Line("ACCESS D.SHUT WR/")), "others read and write off");

        // Examine argument 0 (all information, machine readable), from entry 0, up to 20 entries.
        // Up to 255 entries is answered with "F.S. Error 4E" by Level 3 1.25.
        byte[] request = new byte[3 + 2];
        request[0] = 0;
        request[1] = 0;
        request[2] = 20;
        request[3] = (byte)'D';
        request[4] = 0x0D;
        byte[] reply = client.SendRawCommand(Examine, request);

        string path = Path.Combine(TestContext.CurrentContext.WorkDirectory, "level3-1.25-examine.bin");
        File.WriteAllBytes(path, reply);
        TestContext.Out.WriteLine("Examine reply written to " + path);

        Assert.That(reply.Length, Is.GreaterThan(3), "a reply with entries");
        Assert.That(reply[1], Is.EqualTo(0), "return code 0");
        Assert.That(reply[2], Is.EqualTo(6), "six objects");
        Assert.That(reply[^1], Is.EqualTo(0x80), "end marker");
    }

    private static byte[] Line(string text) => Encoding.ASCII.GetBytes(text + "\r");

    private static void AssertOk(byte[] reply, string what)
    {
        Assert.That(reply.Length, Is.GreaterThan(1), what);
        Assert.That(reply[1], Is.EqualTo(0), what + ": " + Encoding.ASCII.GetString(reply, 2, reply.Length - 2));
    }
}
