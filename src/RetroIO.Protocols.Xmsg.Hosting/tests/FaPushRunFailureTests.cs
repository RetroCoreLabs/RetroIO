//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using RetroIO.Protocols.Xmsg.Fa;
using RetroIO.Protocols.Xmsg.Node.Services;
using RetroIO.Protocols.Xmsg.Servers.Fa;
using Xunit;

namespace RetroIO.Protocols.Xmsg.Hosting.Tests
{
    /// <summary>
    /// A push that fails while its file is open on the machine stays failed after the file is closed.
    /// </summary>
    public sealed class FaPushRunFailureTests
    {
        [Fact]
        public void AFailureWithTheFileOpen_IsStillAFailure_AfterTheClose()
        {
            FaPushRun push = new FaPushRun("a.txt", new byte[10], new FaWriteTarget(102, "D19998", "\"A:TXT\""));
            List<string> log = new List<string>();
            push.Log = line => log.Add(line);
            FaWriteDriver driver = push.Driver;
            FakeTransport transport = new FakeTransport();
            driver.BuildNext(transport);
            driver.OnFrame(Frame(new FaServerConversation(0x0044).BuildConnectionConfirm(0x0002, 0x0042, FaExchangeCodec.ConfirmTrailingWord)));

            Walk(driver, transport, FaWriteLadder.BlockOperation);
            Assert.True(driver.FileOpenOnPeer);

            // The block request goes out and a reply to something else comes back.
            driver.BuildNext(transport);
            driver.BuildNext(transport);
            Answer(driver, FaOperation.ReleaseFileEntry, 0x0077);
            string why = driver.Failure;
            Assert.NotEqual(string.Empty, why);

            Assert.False(push.ReportIfFinished());
            Walk(driver, transport, null);
            Assert.True(driver.Done);

            Assert.True(push.ReportIfFinished());
            Assert.True(push.Failed);
            Assert.Equal(why, push.Failure);
            Assert.DoesNotContain(log, line => line.Contains("finished:", StringComparison.Ordinal));
            Assert.Contains(log, line => line.Contains(why, StringComparison.Ordinal));
        }

        private static void Walk(FaWriteDriver driver, FakeTransport transport, FaOperation? stopAt)
        {
            for (int guard = 0; guard < 100 && !driver.Done; guard++)
            {
                bool request = driver.NextAction() == FaClientAction.SendRequest;
                if (!request)
                {
                    // An acknowledgement or the goodbye; past the last step there is no operation to read.
                    driver.BuildNext(transport);
                    continue;
                }

                FaOperation operation = driver.CurrentOperation;
                if (stopAt.HasValue && operation == stopAt.Value)
                {
                    return;
                }

                ushort sequence = driver.CurrentSequence;
                driver.BuildNext(transport);
                Answer(driver, operation, sequence);
            }
        }

        private static void Answer(FaWriteDriver driver, FaOperation operation, ushort sequence)
        {
            byte[] ack = new byte[FaExchangeCodec.QformOffset];
            FaExchangeCodec.WriteEnvelope(ack, FaMessageType.ShortAck, 0x0002, 0x01, FaServerConversation.ResponderShortAckConstant);
            driver.OnFrame(Frame(ack));
            FaServerConversation server = new FaServerConversation(0x0044);
            server.BuildConnectionConfirm(0x0002, 0x0042, FaExchangeCodec.ConfirmTrailingWord);
            driver.OnFrame(Frame(server.BuildReply(operation, sequence, ReadOnlySpan<byte>.Empty)));
        }

        private static XmsgFrame Frame(byte[] body)
        {
            XmsgFrame frame = new XmsgFrame();
            frame.Header.Flags1 = 0x0501;
            frame.TrailingBytes = body;
            return frame;
        }

        private sealed class FakeTransport : IXmsgServerTransport
        {
            public ushort NodeNumber
            {
                get { return 19998; }
            }

            public ushort AllocateSessionPort()
            {
                return 0x02F7;
            }

            public int AllocateSessionNumber()
            {
                return 1;
            }

            public bool CanReach(ushort remoteNode)
            {
                return true;
            }

            public XmsgFrame BuildDatagram(
                ushort remoteNode, ushort clientSystem, ushort clientPort, ushort sourcePort,
                uint controlService, byte frameFlags, byte role, byte[] payload, int answeredFlags1)
            {
                return new XmsgFrame();
            }

            public XmsgFrame BuildBodyDatagram(
                ushort remoteNode, ushort clientSystem, ushort clientPort, ushort sourcePort,
                ushort xmcsm, byte frameFlags, byte role, byte[] body, int answeredFlags1)
            {
                return new XmsgFrame();
            }

            public IReadOnlyList<XmsgFrame> BuildFragmentedBodyDatagram(
                ushort remoteNode, ushort clientSystem, ushort clientPort, ushort sourcePort,
                byte frameFlags, byte role, byte[] body, int answeredFlags1)
            {
                return new XmsgFrame[] { new XmsgFrame() };
            }
        }
    }
}
