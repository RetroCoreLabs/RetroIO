//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

using Grpc.Net.Client;

using RetroIO.Protocols.Xmsg.Plugins.Client;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Plugins.Tests
{
    /// <summary>
    /// A program that connects before the node's port is open is told so by a gRPC error, every time.
    /// </summary>
    public sealed class PluginConnectionRefusedTests
    {
        /// <summary>
        /// Thirty connects to a closed port each fail with <see cref="Grpc.Core.RpcException"/>, the
        /// error a caller waits on while a node starts. Until 2026-11-30 only the first did: a channel
        /// whose connect has just failed fails the next call at once, the reader then ended before the
        /// Hello was sent, and the call said only "The connection to the node has ended"
        /// (<see cref="InvalidOperationException"/>), 29 of 30 times. A caller that tried again on a
        /// gRPC error therefore gave up after one try when the node's port opened a moment late
        /// (GitHub run 46411127925, <c>XmsgNodeServiceTests.ClientThatIsKilled_*</c>).
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task ConnectToAClosedPort_FailsWithAGrpcError_EveryTime()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            using GrpcChannel channel = GrpcChannel.ForAddress("http://127.0.0.1:" + port);
            for (int i = 0; i < 30; i++)
            {
                Exception? thrown = await Record.ExceptionAsync(() => PluginConnection.ConnectAsync(channel, "probe", "1"));
                Assert.True(thrown is Grpc.Core.RpcException,
                    "try " + i + " threw " + (thrown == null ? "nothing" : thrown.GetType().Name + ": " + thrown.Message));
            }
        }
    }
}
