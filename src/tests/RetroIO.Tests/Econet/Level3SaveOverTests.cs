//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Text;
using NUnit.Framework;
using RetroIO.Protocols.Econet.FileServer.Metadata;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Security;
using RetroIO.Storage.Core;

namespace RetroIO.Tests.Econet;

/// <summary>
/// A save or create over a file that is already there keeps the old file's access, and the final
/// reply carries that access, as Acorn's Level 3 file server does.
/// </summary>
/// <remarks>
/// Level 3 1.33 source: SAVE (Uade16) label 70 calls PRESERVE and puts ARGG in the final reply
/// ("reply with access + date"). DRPRES (Uade0C) returns OBJACC in ARGG. RETAIN (Uade0EA) sets
/// OBJACC to the access byte of the directory entry: for a name already there it is the old
/// entry's access, and that access is written back ("BUT KEEP OLD ACCESS FIELD"); for a new name
/// it is the access just stored (ACCDEF, 0Ch).
/// </remarks>
[TestFixture]
[Category("Unit")]
public sealed class Level3SaveOverTests
{
    private const string UserDirectory = "/econet-root/0RetroFS/USER";
    private EconetFsTestHarness _harness = null!;

    [SetUp]
    public void SetUp()
    {
        _harness = new EconetFsTestHarness();
        _harness.LoginAsSyst();
    }

    private string InUser(string name) => _harness.FileSystem.CombinePath(UserDirectory, name);

    // A save or create of no bytes, so the final reply comes at once.
    private EconetMessage SaveEmpty(string name, byte function)
    {
        byte[] text = Encoding.ASCII.GetBytes(name + "\r");
        byte[] payload = new byte[FileServerBulkPacketLayout.SaveFilenameOffset + text.Length];
        payload[0] = 0x80;
        payload[1] = function;
        payload[2] = 0x40;
        text.CopyTo(payload, FileServerBulkPacketLayout.SaveFilenameOffset);
        return _harness.Handler.Handle(EconetFsTestHarness.CreateMessage(payload))!;
    }

    private byte StoredAccess(string name)
    {
        AcornAttributeStore.TryReadAttributes(_harness.FileSystem, SystemSecurityContext.Instance, InUser(name), out _, out _, out _, out byte access);
        return access;
    }

    [TestCase(FileServerOpcodes.CreateFile)]
    [TestCase(FileServerOpcodes.Save)]
    public void SavingOverAFile_KeepsItsAccess_AndTheFinalReplyCarriesIt(byte function)
    {
        _harness.FileSystem.AddFile(InUser("OLD"), new byte[] { 1, 2, 3 });
        Assert.That(_harness.HandleOsCli("ACCESS OLD WR/R\r").Payload[1], Is.EqualTo(0), "set the access");
        byte before = StoredAccess("OLD");
        Assert.That(before, Is.Not.EqualTo(_harness.Configuration.DefaultFilePerm), "the old access differs from a new file's");

        EconetMessage reply = SaveEmpty("OLD", function);

        // The last reply of the exchange: return code, then the access byte and the date.
        Assert.That(reply.Payload[1], Is.EqualTo(0), "return code");
        Assert.That(StoredAccess("OLD"), Is.EqualTo(before), "the old access is kept");
        byte[] last = function == FileServerOpcodes.CreateFile ? reply.Payload : FinalOf(reply);
        Assert.That(last[2], Is.EqualTo(before), "the final reply carries the kept access");
    }

    [Test]
    public void SavingANewFile_GetsTheDefaultAccess()
    {
        EconetMessage reply = SaveEmpty("NEW", FileServerOpcodes.CreateFile);

        Assert.That(reply.Payload[1], Is.EqualTo(0), "return code");
        // The default file access of the configuration stands for Level 3's ACCDEF.
        byte expected = _harness.Configuration.DefaultFilePerm;
        Assert.That(reply.Payload[2], Is.EqualTo(expected));
        Assert.That(StoredAccess("NEW"), Is.EqualTo(expected));
    }

    // A save of no bytes answers with the first reply and then the final one, which follows it.
    private static byte[] FinalOf(EconetMessage reply)
    {
        EconetMessage? final = reply.FollowUp;
        Assert.That(final, Is.Not.Null, "a save of no bytes sends a final reply after the first");
        return final!.Payload;
    }
}
