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
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using RetroIO.Protocols.Tnfs.Client;
using RetroIO.Protocols.Tnfs.Common;
using RetroIO.Protocols.Tnfs.Protocol;
using RetroIO.Protocols.Tnfs.Server;
using RetroIO.Protocols.Tnfs.Server.Transport;

namespace RetroIO.Tests.TNFS;

/// <summary>
/// TNFS over TCP carries the UDP message bytes with nothing in front (TNFS protocol text; tnfsd
/// datagram.c tnfs_send and tnfs_handle_tcpmsg; FujiNet tnfslib.cpp _tnfs_tcp_send). These tests
/// check that the end of every message is found from its own bytes, when a message comes split over
/// many reads and when several come joined in one read, on both the server and the client side.
/// </summary>
[TestFixture]
public class TnfsTcpFramingTests
{
    // One example per command, built from the layouts and examples in the TNFS protocol text.
    private static IEnumerable<TestCaseData> Requests()
    {
        yield return Case("MOUNT", Msg(0x00, 0x02, 0x01, "/home/tnfs", "example", "password"));
        yield return Case("MOUNT anonymous", Msg(0x00, 0x02, 0x01, "A:", "", ""));
        yield return Case("UMOUNT", Msg(0x01));
        yield return Case("OPENDIR", Msg(0x10, "/home/tnfs"));
        yield return Case("READDIR", Msg(0x11, 0x04));
        yield return Case("CLOSEDIR", Msg(0x12, 0x04));
        yield return Case("MKDIR", Msg(0x13, "/foo/bar/baz"));
        yield return Case("RMDIR", Msg(0x14, "/foo/bar/baz"));
        yield return Case("TELLDIR", Msg(0x15, 0x06));
        yield return Case("SEEKDIR", Msg(0x16, 0x06, 0x01, 0x00, 0x02, 0x00));
        yield return Case("OPENDIRX", Msg(0x17, 0x00, 0x01, 0x10, 0x00, "*.ATR", "/home/tnfs"));
        yield return Case("READDIRX", Msg(0x18, 0x04, 0x02));
        yield return Case("READ", Msg(0x21, 0x04, 0x00, 0x01));
        yield return Case("WRITE", Msg(0x22, 0x04, 0x03, 0x00, 0xAA, 0xBB, 0x00));
        yield return Case("WRITE empty", Msg(0x22, 0x04, 0x00, 0x00));
        yield return Case("CLOSE", Msg(0x23, 0x04));
        yield return Case("STAT", Msg(0x24, "/foo/bar/baz.txt"));
        yield return Case("LSEEK", Msg(0x25, 0x04, 0x00, 0xEF, 0xBE, 0xAD, 0xDE));
        yield return Case("UNLINK", Msg(0x26, "/foo/bar/baz.bas"));
        yield return Case("CHMOD", Msg(0x27, 0xED, 0x01, "/foo/bar/baz.bas"));
        yield return Case("RENAME", Msg(0x28, "foo.txt", "bar.txt"));
        yield return Case("OPEN", Msg(0x29, 0x01, 0x00, 0x00, 0x00, "/foo/bar/baz.bas"));
        yield return Case("SIZE", Msg(0x30));
        yield return Case("FREE", Msg(0x31));
    }

    private static IEnumerable<TestCaseData> Replies()
    {
        yield return Case("MOUNT ok", Msg(0x00, 0x00, 0x06, 0x02, 0x88, 0x13));
        yield return Case("MOUNT failed", Msg(0x00, 0x1F, 0x05, 0x03));
        yield return Case("UMOUNT", Msg(0x01, 0x00));
        yield return Case("OPENDIR", Msg(0x10, 0x00, 0x04));
        yield return Case("OPENDIR failed", Msg(0x10, 0x1F));
        yield return Case("READDIR", Msg(0x11, 0x00, "foo"));
        yield return Case("READDIR end", Msg(0x11, 0x21));
        yield return Case("CLOSEDIR", Msg(0x12, 0x00));
        yield return Case("MKDIR", Msg(0x13, 0x00));
        yield return Case("RMDIR", Msg(0x14, 0x02));
        yield return Case("TELLDIR", Msg(0x15, 0x00, 0x01, 0x00, 0x02, 0x00));
        yield return Case("SEEKDIR", Msg(0x16, 0x00));
        yield return Case("OPENDIRX", Msg(0x17, 0x00, 0x04, 0x16, 0x03));
        yield return Case("READDIRX two", Msg(0x18, 0x00, 0x02, 0x00, 0x17, 0x00,
            0x01, 0, 0, 0, 0, 0x10, 0x55, 0x0E, 0x5F, 0x90, 0xD4, 0xFF, 0x5E, "folder",
            0x00, 0x30, 0x1C, 0, 0, 0x10, 0x55, 0x0E, 0x5F, 0x90, 0xD4, 0xFF, 0x5E, "readme.txt"));
        yield return Case("READDIRX none", Msg(0x18, 0x00, 0x00, 0x01, 0x00, 0x00));
        yield return Case("READDIRX end", Msg(0x18, 0x21));
        yield return Case("READ", Msg(0x21, 0x00, 0x03, 0x00, 0x41, 0x00, 0x42));
        yield return Case("READ end", Msg(0x21, 0x21));
        yield return Case("WRITE", Msg(0x22, 0x00, 0x00, 0x01));
        yield return Case("WRITE failed", Msg(0x22, 0x06));
        yield return Case("CLOSE", Msg(0x23, 0x00));
        yield return Case("STAT", Msg(0x24, 0x00, new byte[TnfsConstants.TNFS_STAT_SIZE]));
        yield return Case("LSEEK", Msg(0x25, 0x00, 0xEF, 0xBE, 0xAD, 0xDE));
        yield return Case("UNLINK", Msg(0x26, 0x00));
        yield return Case("CHMOD", Msg(0x27, 0x00));
        yield return Case("RENAME", Msg(0x28, 0x00));
        yield return Case("OPEN", Msg(0x29, 0x00, 0x04));
        yield return Case("SIZE", Msg(0x30, 0x00, 0xD0, 0x02, 0x00, 0x00));
        yield return Case("FREE failed", Msg(0x31, 0x1F));
        yield return Case("bad session", Msg(0x10, 0xFF));
    }

    /// <summary>
    /// A whole request is measured to its exact length; every shorter start of it needs more bytes;
    /// and with a second request joined behind it, only the first is measured.
    /// </summary>
    [TestCaseSource(nameof(Requests))]
    public void Request_IsFoundWhole_NeedsMoreWhenCut_AndStopsAtItsOwnEnd(byte[] message)
    {
        CheckFraming(message, requests: true, TnfsTcpFraming.MaxRequestLength);
    }

    /// <summary>
    /// The same three checks for every reply.
    /// </summary>
    [TestCaseSource(nameof(Replies))]
    public void Reply_IsFoundWhole_NeedsMoreWhenCut_AndStopsAtItsOwnEnd(byte[] message)
    {
        CheckFraming(message, requests: false, TnfsTcpFraming.MaxTcpReplyLength);
    }

    /// <summary>
    /// Over TCP a READ may return up to 64K (TNFS protocol text, READ), so such a reply is accepted.
    /// </summary>
    [Test]
    public void Reply_ReadOf64K_IsAccepted()
    {
        byte[] reply = Msg(0x21, 0x00, 0xFF, 0xFF, new byte[ushort.MaxValue]);
        Assert.That(TnfsTcpFraming.MeasureReply(reply, TnfsTcpFraming.MaxTcpReplyLength, out int length), Is.EqualTo(TnfsFrameResult.Complete));
        Assert.That(length, Is.EqualTo(reply.Length));
    }

    /// <summary>
    /// A request whose own fields make it longer than the limit is refused as soon as that is known:
    /// a WRITE whose size field passes the limit, and a path with no NUL inside the limit.
    /// </summary>
    [Test]
    public void Request_LongerThanTheLimit_IsTooLarge()
    {
        int dataLength = TnfsConstants.MAXMSGSZ - 7 + 1;
        byte[] writeStart = Msg(0x22, 0x04, (byte)dataLength, (byte)(dataLength >> 8));
        Assert.That(TnfsTcpFraming.MeasureRequest(writeStart, TnfsConstants.MAXMSGSZ, out _), Is.EqualTo(TnfsFrameResult.TooLarge));

        byte[] exactWrite = Msg(0x22, 0x04, (byte)(dataLength - 1), (byte)((dataLength - 1) >> 8), new byte[dataLength - 1]);
        Assert.That(TnfsTcpFraming.MeasureRequest(exactWrite, TnfsConstants.MAXMSGSZ, out int exact), Is.EqualTo(TnfsFrameResult.Complete));
        Assert.That(exact, Is.EqualTo(TnfsConstants.MAXMSGSZ));

        byte[] endlessPath = new byte[TnfsConstants.MAXMSGSZ + 10];
        endlessPath[3] = 0x24;
        endlessPath.AsSpan(4).Fill((byte)'a');
        Assert.That(TnfsTcpFraming.MeasureRequest(endlessPath, TnfsConstants.MAXMSGSZ, out _), Is.EqualTo(TnfsFrameResult.TooLarge));
    }

    /// <summary>
    /// A failed MOUNT reply carries the server's version after the status (TNFS protocol text,
    /// example "0x0000 0x00 0x00 0x1F 0x05 0x03"; tnfsd session.c sends 2 bytes), wherever in the
    /// server the failure is made; other failed replies carry nothing.
    /// </summary>
    [Test]
    public void FailedMountReply_CarriesTheVersion_OtherFailuresDoNot()
    {
        TnfsMessage mount = TnfsMessage.ParseRequest(Msg(0x00, 0x02, 0x01, "/", "", ""), IPAddress.Loopback, 1);
        TnfsMessage refused = TnfsMessage.CreateResponse(mount, TnfsReturnCode.EACCES);
        Assert.That(refused.Data.ToArray(), Is.EqualTo(new byte[] { TnfsConstants.PROTOVERSION_LSB, TnfsConstants.PROTOVERSION_MSB }));

        TnfsMessage opendir = TnfsMessage.ParseRequest(Msg(0x10, "/"), IPAddress.Loopback, 1);
        Assert.That(TnfsMessage.CreateResponse(opendir, TnfsReturnCode.ENOENT).Data.Length, Is.EqualTo(0));
    }

    /// <summary>
    /// A command whose layout is not in the protocol text cannot be measured.
    /// </summary>
    [TestCase((byte)0x20)]
    [TestCase((byte)0x02)]
    [TestCase((byte)0xFE)]
    public void UnknownCommand_CannotBeMeasured(byte command)
    {
        byte[] message = Msg(command, 0x00, 0x00);
        Assert.That(TnfsTcpFraming.MeasureRequest(message, TnfsConstants.MAXMSGSZ, out _), Is.EqualTo(TnfsFrameResult.UnknownCommand));
        Assert.That(TnfsTcpFraming.MeasureReply(Msg(command, 0x00), TnfsTcpFraming.MaxTcpReplyLength, out _), Is.EqualTo(TnfsFrameResult.UnknownCommand));
    }

    /// <summary>
    /// The reader hands out each message whole when the stream gives one byte per read, and hands
    /// out three messages one by one when they arrive in a single read.
    /// </summary>
    [Test]
    public void Reader_SplitAndJoined_GivesEachMessageWhole()
    {
        byte[] a = Msg(0x00, 0x02, 0x01, "/", "", "");
        byte[] b = Msg(0x21, 0x04, 0x00, 0x01);
        byte[] c = Msg(0x28, "foo.txt", "bar.txt");
        byte[] all = Join(a, b, c);

        TnfsTcpMessageReader split = new TnfsTcpMessageReader(requests: true, TnfsTcpFraming.MaxRequestLength);
        using (OneByteStream oneByte = new OneByteStream(all))
        {
            Assert.That(split.Read(oneByte).Message.ToArray(), Is.EqualTo(a));
            Assert.That(split.Read(oneByte).Message.ToArray(), Is.EqualTo(b));
            Assert.That(split.Read(oneByte).Message.ToArray(), Is.EqualTo(c));
            Assert.That(split.Read(oneByte).EndOfStream, Is.True);
        }

        TnfsTcpMessageReader joined = new TnfsTcpMessageReader(requests: true, TnfsTcpFraming.MaxRequestLength);
        using (MemoryStream whole = new MemoryStream(all))
        {
            Assert.That(joined.Read(whole).Message.ToArray(), Is.EqualTo(a));
            Assert.That(joined.Buffered, Is.EqualTo(b.Length + c.Length), "the rest was read in the same go and kept");
            Assert.That(joined.Read(whole).Message.ToArray(), Is.EqualTo(b));
            Assert.That(joined.Read(whole).Message.ToArray(), Is.EqualTo(c));
            Assert.That(joined.Read(whole).EndOfStream, Is.True);
        }
    }

    /// <summary>
    /// The server's TCP transport takes a MOUNT sent one byte per write with nothing in front, and
    /// answers with the bare reply bytes: the same 9 bytes a UDP reply would be, and nothing else.
    /// </summary>
    [Test]
    public async Task Server_TakesARequestSentOneByteAtATime_AndRepliesWithTheBareMessage()
    {
        // Port 0: the system picks the port when the transport binds it, and the transport says which. A port
        // taken as free beforehand could be taken by another test process before the bind.
        using TcpTransport transport = new TcpTransport(0, NullLogger<TcpTransport>.Instance);
        List<byte[]> seen = new List<byte[]>();
        transport.OnMessageReceived += async message =>
        {
            lock (seen)
                seen.Add(message.Data.ToArray());
            await message.Transport!.SendAsync(TnfsMessage.CreateResponse(message, TnfsReturnCode.SUCCESS, new byte[] { 0x02, 0x01, 0xE8, 0x03 }));
        };
        using CancellationTokenSource cts = new CancellationTokenSource();
        Task run = transport.RunAsync(cts.Token);
        int port = transport.BoundPort;

        using TcpClient client = await ConnectAsync(port);
        NetworkStream stream = client.GetStream();
        byte[] mount = Msg(0x00, 0x02, 0x01, "/", "", "");
        mount[0] = 0x00; // a MOUNT is sent with session 0
        mount[1] = 0x00;
        mount[2] = 0x07;
        for (int i = 0; i < mount.Length; i++)
        {
            await stream.WriteAsync(mount.AsMemory(i, 1));
            await stream.FlushAsync();
            await Task.Delay(5);
        }

        byte[] reply = await ReadExactlyAsync(stream, 9);
        Assert.That(reply, Is.EqualTo(new byte[] { 0x00, 0x00, 0x07, 0x00, 0x00, 0x02, 0x01, 0xE8, 0x03 }), "header, status, version, retry time; no length in front");
        Assert.That(await HasMoreBytesAsync(stream), Is.False, "nothing follows the reply");
        lock (seen)
        {
            Assert.That(seen, Has.Count.EqualTo(1));
            Assert.That(seen[0], Is.EqualTo(mount.AsSpan(4).ToArray()), "the server got the whole request once");
        }

        cts.Cancel();
        await StopAsync(run);
    }

    /// <summary>
    /// Three requests written in one go reach the server as three requests, in order.
    /// </summary>
    [Test]
    public async Task Server_SplitsRequestsThatArriveJoined()
    {
        // Port 0: the system picks the port when the transport binds it, and the transport says which. A port
        // taken as free beforehand could be taken by another test process before the bind.
        using TcpTransport transport = new TcpTransport(0, NullLogger<TcpTransport>.Instance);
        List<byte> commands = new List<byte>();
        using SemaphoreSlim got = new SemaphoreSlim(0);
        transport.OnMessageReceived += message =>
        {
            lock (commands)
                commands.Add(message.Header.Command);
            got.Release();
            return ValueTask.CompletedTask;
        };
        using CancellationTokenSource cts = new CancellationTokenSource();
        Task run = transport.RunAsync(cts.Token);
        int port = transport.BoundPort;

        using TcpClient client = await ConnectAsync(port);
        byte[] all = Join(Msg(0x00, 0x02, 0x01, "/", "", ""), Msg(0x10, "/"), Msg(0x22, 0x01, 0x02, 0x00, 0x00, 0x00));
        await client.GetStream().WriteAsync(all);

        for (int i = 0; i < 3; i++)
            Assert.That(await got.WaitAsync(TimeSpan.FromSeconds(5)), Is.True, "request " + (i + 1) + " arrived");
        lock (commands)
            Assert.That(commands, Is.EqualTo(new byte[] { 0x00, 0x10, 0x22 }));

        cts.Cancel();
        await StopAsync(run);
    }

    private static IEnumerable<TestCaseData> ShortRequests()
    {
        yield return Case("MOUNT with the path only", Msg(0x00, 0x02, 0x01, "/games"));
        yield return Case("MOUNT with path and user", Msg(0x00, 0x02, 0x01, "/games", "me"));
        yield return Case("OPENDIRX with the path only", Msg(0x17, 0x00, 0x00, 0x00, 0x00, "/games"));
    }

    /// <summary>
    /// tnfsd acts at once on a MOUNT or OPENDIRX that leaves out its last strings (session.c tnfs_mount,
    /// directory.c tnfs_opendirx). Our server takes such a request once nothing more has come for a short
    /// time, and the next request on the same connection is still found whole.
    /// </summary>
    [TestCaseSource(nameof(ShortRequests))]
    public async Task Server_TakesARequestThatLeavesOutItsLastStrings_AndTheNextOneAfterIt(byte[] request)
    {
        // Port 0: the system picks the port when the transport binds it, and the transport says which. A port
        // taken as free beforehand could be taken by another test process before the bind.
        using TcpTransport transport = new TcpTransport(0, NullLogger<TcpTransport>.Instance);
        List<byte[]> seen = new List<byte[]>();
        using SemaphoreSlim got = new SemaphoreSlim(0);
        transport.OnMessageReceived += message =>
        {
            lock (seen)
                seen.Add(message.Data.ToArray());
            got.Release();
            return ValueTask.CompletedTask;
        };
        using CancellationTokenSource cts = new CancellationTokenSource();
        Task run = transport.RunAsync(cts.Token);
        int port = transport.BoundPort;

        using TcpClient client = await ConnectAsync(port);
        NetworkStream stream = client.GetStream();
        await stream.WriteAsync(request);
        Assert.That(await got.WaitAsync(TimeSpan.FromSeconds(3)), Is.True, "the short request was taken");

        byte[] next = Msg(0x10, "/next");
        await stream.WriteAsync(next);
        Assert.That(await got.WaitAsync(TimeSpan.FromSeconds(3)), Is.True, "the request after it was taken");
        lock (seen)
        {
            Assert.That(seen, Has.Count.EqualTo(2));
            Assert.That(seen[0], Is.EqualTo(request.AsSpan(4).ToArray()));
            Assert.That(seen[1], Is.EqualTo(next.AsSpan(4).ToArray()));
        }

        cts.Cancel();
        await StopAsync(run);
    }

    /// <summary>
    /// A MOUNT whose first part ends exactly after the path, with the rest a little later, is one request.
    /// </summary>
    [Test]
    public async Task Server_AMountCutAfterItsPath_IsStillOneRequest_WhenTheRestFollows()
    {
        // Port 0: the system picks the port when the transport binds it, and the transport says which. A port
        // taken as free beforehand could be taken by another test process before the bind.
        using TcpTransport transport = new TcpTransport(0, NullLogger<TcpTransport>.Instance);
        List<byte[]> seen = new List<byte[]>();
        using SemaphoreSlim got = new SemaphoreSlim(0);
        transport.OnMessageReceived += message =>
        {
            lock (seen)
                seen.Add(message.Data.ToArray());
            got.Release();
            return ValueTask.CompletedTask;
        };
        using CancellationTokenSource cts = new CancellationTokenSource();
        Task run = transport.RunAsync(cts.Token);
        int port = transport.BoundPort;

        using TcpClient client = await ConnectAsync(port);
        NetworkStream stream = client.GetStream();
        byte[] mount = Msg(0x00, 0x02, 0x01, "/games", "me", "secret");
        int cut = 4 + 2 + "/games".Length + 1;
        await stream.WriteAsync(mount.AsMemory(0, cut));
        await Task.Delay(50);
        await stream.WriteAsync(mount.AsMemory(cut));

        Assert.That(await got.WaitAsync(TimeSpan.FromSeconds(3)), Is.True);
        Assert.That(await got.WaitAsync(TimeSpan.FromSeconds(1)), Is.False, "one request, not two");
        lock (seen)
            Assert.That(seen[0], Is.EqualTo(mount.AsSpan(4).ToArray()));

        cts.Cancel();
        await StopAsync(run);
    }

    /// <summary>
    /// Only MOUNT and OPENDIRX have strings that may be left out. A RENAME with one name, or a MOUNT whose
    /// path has no end yet, is never taken however long the pause.
    /// </summary>
    [TestCase((byte)0x28, new byte[] { 0x61, 0x00 }, TestName = "RENAME with one name")]
    [TestCase((byte)0x00, new byte[] { 0x02, 0x01, 0x2F, 0x67 }, TestName = "MOUNT with an unfinished path")]
    public async Task Server_DoesNotTakeARequestThatIsReallyCut(byte command, byte[] data)
    {
        // Port 0: the system picks the port when the transport binds it, and the transport says which. A port
        // taken as free beforehand could be taken by another test process before the bind.
        using TcpTransport transport = new TcpTransport(0, NullLogger<TcpTransport>.Instance);
        int count = 0;
        transport.OnMessageReceived += _ =>
        {
            Interlocked.Increment(ref count);
            return ValueTask.CompletedTask;
        };
        using CancellationTokenSource cts = new CancellationTokenSource();
        Task run = transport.RunAsync(cts.Token);
        int port = transport.BoundPort;

        using TcpClient client = await ConnectAsync(port);
        await client.GetStream().WriteAsync(Join(new byte[] { 0x34, 0x12, 0x01, command }, data));
        await Task.Delay(1200);
        Assert.That(Volatile.Read(ref count), Is.EqualTo(0));

        cts.Cancel();
        await StopAsync(run);
    }

    /// <summary>
    /// A request with a command the server cannot measure closes the connection, because the next
    /// message cannot be found; nothing is passed on.
    /// </summary>
    [Test]
    public async Task Server_ClosesTheConnection_OnACommandItCannotMeasure()
    {
        // Port 0: the system picks the port when the transport binds it, and the transport says which. A port
        // taken as free beforehand could be taken by another test process before the bind.
        using TcpTransport transport = new TcpTransport(0, NullLogger<TcpTransport>.Instance);
        int count = 0;
        transport.OnMessageReceived += _ =>
        {
            Interlocked.Increment(ref count);
            return ValueTask.CompletedTask;
        };
        using CancellationTokenSource cts = new CancellationTokenSource();
        Task run = transport.RunAsync(cts.Token);
        int port = transport.BoundPort;

        using TcpClient client = await ConnectAsync(port);
        await client.GetStream().WriteAsync(Msg(0x20, 0x01, 0x00, "/x"));
        Assert.That(await IsClosedByServerAsync(client), Is.True);
        Assert.That(Volatile.Read(ref count), Is.EqualTo(0));

        cts.Cancel();
        await StopAsync(run);
    }

    /// <summary>
    /// The client talks to a server that behaves like tnfsd: it expects the bare request bytes and
    /// sends bare replies. Here every reply is written one byte at a time, and the client still
    /// mounts, opens a folder and reads an entry.
    /// </summary>
    [Test]
    public async Task Client_WorksWithABareServer_ThatSendsItsRepliesInPieces()
    {
        TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        List<byte[]> requests = new List<byte[]>();

        Task server = Task.Run(async () =>
        {
            using TcpClient peer = await listener.AcceptTcpClientAsync();
            NetworkStream s = peer.GetStream();
            TnfsTcpMessageReader reader = new TnfsTcpMessageReader(requests: true, TnfsTcpFraming.MaxRequestLength);
            for (int i = 0; i < 3; i++)
            {
                TnfsTcpRead read = await reader.ReadAsync(s, CancellationToken.None);
                if (read.Result != TnfsFrameResult.Complete)
                    return;
                byte[] request = read.Message.ToArray();
                lock (requests)
                    requests.Add(request);
                byte[] reply = request[3] switch
                {
                    0x00 => Msg(0x00, 0x00, 0x02, 0x01, 0xE8, 0x03),
                    0x10 => Msg(0x10, 0x00, 0x04),
                    0x11 => Msg(0x11, 0x00, "game.prg"),

                    // READDIRX: one entry (flags, size, mtime, ctime, name), end-of-folder flag set.
                    0x18 => Msg(0x18, 0x00, 0x01, 0x01, 0x00, 0x00,
                        0x00, 0x10, 0x00, 0x00, 0x00, 0, 0, 0, 0, 0, 0, 0, 0, "game.prg"),
                    _ => Msg(request[3], 0x16),
                };
                reply[0] = 0x34;
                reply[1] = 0x12;
                reply[2] = request[2];
                for (int b = 0; b < reply.Length; b++)
                {
                    await s.WriteAsync(reply.AsMemory(b, 1));
                    await s.FlushAsync();
                    await Task.Delay(2);
                }
            }
        });

        try
        {
            using TnfsClient client = new TnfsClient("127.0.0.1", port, useTcp: true);
            Assert.That(client.Mount("/").Success, Is.True, "mount");
            Assert.That(client.SessionId, Is.EqualTo((ushort)0x1234));
            TnfsResult<byte> dir = client.OpenDir("/");
            Assert.That(dir.Success, Is.True, "opendir");
            Assert.That(dir.Data, Is.EqualTo((byte)0x04));
            TnfsResult<TnfsDirectoryEntry?> entry = client.ReadDir(dir.Data);
            Assert.That(entry.Success, Is.True, "readdir");
            Assert.That(entry.Data!.Name, Is.EqualTo("game.prg"));
        }
        finally
        {
            await server.WaitAsync(TimeSpan.FromSeconds(10));
            listener.Stop();
        }

        lock (requests)
        {
            Assert.That(requests[0][3], Is.EqualTo((byte)0x00), "the first bytes on the wire are the MOUNT header, not a length");
            Assert.That(requests[0].AsSpan(4).ToArray(), Is.EqualTo(new byte[] { 0x02, 0x01, (byte)'/', 0, 0, 0 }), "version 1.2, path, empty user and password");
            Assert.That(requests[2].AsSpan(3).ToArray(), Is.EqualTo(new byte[] { 0x11, 0x04 }), "a folder opened with OPENDIR is read with READDIR and its handle");
        }
    }

    private static void CheckFraming(byte[] message, bool requests, int max)
    {
        TnfsFrameResult Measure(ReadOnlySpan<byte> bytes, out int len) => requests
            ? TnfsTcpFraming.MeasureRequest(bytes, max, out len)
            : TnfsTcpFraming.MeasureReply(bytes, max, out len);

        Assert.That(Measure(message, out int length), Is.EqualTo(TnfsFrameResult.Complete), "whole");
        Assert.That(length, Is.EqualTo(message.Length), "whole length");

        for (int cut = 0; cut < message.Length; cut++)
            Assert.That(Measure(message.AsSpan(0, cut), out _), Is.EqualTo(TnfsFrameResult.NeedMore), "first " + cut + " bytes");

        byte[] joined = Join(message, message);
        Assert.That(Measure(joined, out int first), Is.EqualTo(TnfsFrameResult.Complete), "joined");
        Assert.That(first, Is.EqualTo(message.Length), "joined: only the first message");
    }

    private static TestCaseData Case(string name, byte[] message)
    {
        return new TestCaseData(message).SetArgDisplayNames(name);
    }

    // Header (session 0xBEEF, sequence 0, command), then the parts: a byte, a string (sent with its
    // NUL) or a byte array.
    private static byte[] Msg(byte command, params object[] parts)
    {
        List<byte> bytes = new List<byte> { 0xEF, 0xBE, 0x00, command };
        for (int i = 0; i < parts.Length; i++)
        {
            switch (parts[i])
            {
                case byte b:
                    bytes.Add(b);
                    break;
                case int n:
                    bytes.Add((byte)n);
                    break;
                case string s:
                    bytes.AddRange(Encoding.ASCII.GetBytes(s));
                    bytes.Add(0);
                    break;
                case byte[] a:
                    bytes.AddRange(a);
                    break;
                default:
                    throw new ArgumentException("part " + i);
            }
        }

        return bytes.ToArray();
    }

    private static byte[] Join(params byte[][] messages)
    {
        List<byte> all = new List<byte>();
        for (int i = 0; i < messages.Length; i++)
            all.AddRange(messages[i]);
        return all.ToArray();
    }

    private static async Task<byte[]> ReadExactlyAsync(NetworkStream stream, int count)
    {
        byte[] buffer = new byte[count];
        using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await stream.ReadExactlyAsync(buffer, timeout.Token);
        return buffer;
    }

    private static async Task<bool> HasMoreBytesAsync(NetworkStream stream)
    {
        byte[] one = new byte[1];
        using CancellationTokenSource wait = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        try
        {
            return await stream.ReadAsync(one, wait.Token) > 0;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private static async Task<bool> IsClosedByServerAsync(TcpClient client)
    {
        byte[] one = new byte[1];
        using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            return await client.GetStream().ReadAsync(one, timeout.Token) == 0;
        }
        catch (IOException)
        {
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private static int GetFreePort()
    {
        TcpListener l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static async Task<TcpClient> ConnectAsync(int port)
    {
        TcpClient c = new TcpClient();
        for (int attempt = 0; attempt < 50; attempt++)
        {
            try
            {
                await c.ConnectAsync(IPAddress.Loopback, port);
                return c;
            }
            catch (SocketException)
            {
                await Task.Delay(50);
            }
        }

        throw new InvalidOperationException("could not connect to port " + port);
    }

    private static async Task StopAsync(Task run)
    {
        try
        {
            await run.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (OperationCanceledException)
        {
        }
    }

    // A stream that gives at most one byte per read, as a slow TCP link can.
    private sealed class OneByteStream : MemoryStream
    {
        public OneByteStream(byte[] data)
            : base(data)
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return base.Read(buffer, offset, Math.Min(count, 1));
        }
    }
}
