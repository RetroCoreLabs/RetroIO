//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Text;
using NUnit.Framework;
using RetroIO.Protocols.Econet.FileServer.Configuration;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;

namespace RetroIO.Tests.Econet;

/// <summary>
/// The file server configuration flags and the defaults of a new configuration.
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class FileServerConfigurationTests
{
    private EconetFsTestHarness _harness = null!;

    [SetUp]
    public void SetUp() => _harness = new EconetFsTestHarness();

    [Test]
    public void DefaultFlags_AreTheNewConfiguration_SjFunctionsAndAcornDirectoryDisplay()
    {
        // A new configuration sets MDFS (0x02) and ACORNDIR (0x80); the rest are 0.
        FileServerConfiguration configuration = new FileServerConfiguration();

        Assert.That(configuration.ConfigBits, Is.EqualTo(0x82));
        Assert.That(configuration.ManyHandles, Is.False);
    }

    [Test]
    public void DefaultPermissions_AreDirectoryOwnWriteReadOtherRead_FileOwnWriteRead()
    {
        // Directory = owner write | owner read | other read (0x02 | 0x01 | 0x10),
        // file = owner write | owner read (0x02 | 0x01).
        FileServerConfiguration configuration = new FileServerConfiguration();

        Assert.That(configuration.DefaultDirPerm, Is.EqualTo(0x13));
        Assert.That(configuration.DefaultFilePerm, Is.EqualTo(0x03));
    }

    [Test]
    public void SaveSetup_WithBigChunksClear_AdvertisesTheSmallWindow0x500()
    {
        // The maximum transfer size is 0x500 with BigChunks clear.
        _harness.LoginAsSyst();
        _harness.Configuration.ConfigBits = 0x82;

        byte[] reply = SaveRequest("NEWFILE", 32);

        Assert.That(reply, Has.Length.EqualTo(5));
        Assert.That(reply[3], Is.EqualTo(0x00));
        Assert.That(reply[4], Is.EqualTo(0x05));
    }

    [Test]
    public void SaveSetup_WithBigChunksSet_AdvertisesTheFourKilobyteWindow0x1000()
    {
        // 0x1000 is sent, low byte first, with BigChunks set.
        _harness.LoginAsSyst();
        _harness.Configuration.ConfigBits = 0x82 | FileServerConfiguration.FlagBigChunks;

        byte[] reply = SaveRequest("NEWFILE", 32);

        Assert.That(reply, Has.Length.EqualTo(5));
        Assert.That(reply[3], Is.EqualTo(0x00));
        Assert.That(reply[4], Is.EqualTo(0x10));
    }

    // Builds a SAVE request (fsop 0x01): [replyPort, opcode, ackPort, 0, 0, load(4), exec(4), length(3), name\r].
    private byte[] SaveRequest(string filename, int length)
    {
        byte[] name = Encoding.ASCII.GetBytes(filename + "\r");
        byte[] payload = new byte[FileServerBulkPacketLayout.SaveFilenameOffset + name.Length];
        payload[0] = 0x80;
        payload[1] = FileServerOpcodes.Save;
        payload[2] = 0x40;
        payload[13] = (byte)length;
        payload[14] = (byte)(length >> 8);
        payload[15] = (byte)(length >> 16);
        name.CopyTo(payload, FileServerBulkPacketLayout.SaveFilenameOffset);

        return _harness.Handler.Handle(EconetFsTestHarness.CreateMessage(payload))!.Payload;
    }
}
