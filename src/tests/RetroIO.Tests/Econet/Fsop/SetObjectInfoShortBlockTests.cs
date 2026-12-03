//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Text;
using NUnit.Framework;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.FileServer.Metadata;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Storage.Core;

namespace RetroIO.Tests.Econet.Fsop;

/// <summary>
/// <c>SetObjectInfo</c> (0x13): each argument sets only its own value, laid out as the RISC OS PRM
/// file server protocol gives it (argument, values, then the name ended by CR).
/// </summary>
[TestFixture]
[Category("Unit")]
internal sealed class SetObjectInfoShortBlockTests : FsopProtocolTestBase
{
    private const string Name = "F";

    [Test]
    public void ABlockShorterThanItsValues_IsBadFileName_AndDoesNotThrow()
    {
        LoginAdmin();
        Harness.FileSystem.AddFile(EconetSampleCatalogFixture.UserDirectory + "/" + Name, [1, 2, 3]);

        EconetMessage reply = null!;
        Assert.DoesNotThrow(() => reply = Harness.Send(FileServerOpcodes.SetObjectInfo, [2, 1, 2, 0x0D]));

        Assert.That(StatusOf(reply), Is.EqualTo(FileServerErrors.BadPath));
    }

    [Test]
    public void Argument1_SetsLoadExecAndAttributes()
    {
        Prepare();
        Assert.That(Set([1, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x0B]), Is.EqualTo(0));
        AssertAttributes(0x44332211u, 0x88776655u, 0x0B);
    }

    [Test]
    public void Argument2_SetsOnlyTheLoadAddress()
    {
        Prepare();
        Assert.That(Set([2, 0x11, 0x22, 0x33, 0x44]), Is.EqualTo(0));
        AssertAttributes(0x44332211u, 0xBBBBBBBBu, 0x03);
    }

    [Test]
    public void Argument3_SetsOnlyTheExecuteAddress()
    {
        Prepare();
        Assert.That(Set([3, 0x11, 0x22, 0x33, 0x44]), Is.EqualTo(0));
        AssertAttributes(0xAAAAAAAAu, 0x44332211u, 0x03);
    }

    [Test]
    public void Argument4_SetsOnlyTheAttributes()
    {
        Prepare();
        Assert.That(Set([4, 0x0F]), Is.EqualTo(0));
        AssertAttributes(0xAAAAAAAAu, 0xBBBBBBBBu, 0x0F);
    }

    [Test]
    public void Argument5_TheCreationDate_IsRefused_BecauseNoDateIsKept()
    {
        Prepare();
        Assert.That(Set([5, 0x01, 0x02]), Is.EqualTo(FileServerErrors.Unsupported));
        AssertAttributes(0xAAAAAAAAu, 0xBBBBBBBBu, 0x03);
    }

    private void Prepare()
    {
        LoginAdmin();
        string path = EconetSampleCatalogFixture.UserDirectory + "/" + Name;
        Harness.FileSystem.AddFile(path, [1, 2, 3]);
        AcornAttributeStore.WriteAttributes(Harness.FileSystem, SystemSecurityContext.Instance, path, 0xAAAAAAAAu, 0xBBBBBBBBu, 0x03);
    }

    private byte Set(byte[] argumentAndValues)
    {
        byte[] parameters = new byte[argumentAndValues.Length + Name.Length + 1];
        argumentAndValues.CopyTo(parameters, 0);
        Encoding.ASCII.GetBytes(Name).CopyTo(parameters, argumentAndValues.Length);
        parameters[parameters.Length - 1] = 0x0D;
        return StatusOf(Harness.Send(FileServerOpcodes.SetObjectInfo, parameters));
    }

    private void AssertAttributes(uint load, uint exec, byte access)
    {
        string path = EconetSampleCatalogFixture.UserDirectory + "/" + Name;
        Assert.That(AcornAttributeStore.TryReadAttributes(Harness.FileSystem, SystemSecurityContext.Instance, path, out uint gotLoad, out uint gotExec, out _, out byte gotAccess), Is.True);
        Assert.That(gotLoad, Is.EqualTo(load), "load");
        Assert.That(gotExec, Is.EqualTo(exec), "exec");
        Assert.That(gotAccess, Is.EqualTo(access), "access");
    }
}
