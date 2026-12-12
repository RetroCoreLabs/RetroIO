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

        /// <summary>
        /// C7 (Ronny, 2026-12-12): gRPC's own text for a closed port is only "Error connecting to subchannel.", which does
        /// not say why. The description a program prints names the address and carries the operating system's reason,
        /// the same words a plain socket connect to that port gets.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task AClosedPort_IsDescribedWithTheAddressAndTheOperatingSystemsReason()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            string address = "http://127.0.0.1:" + port;

            string socketSays;
            using (Socket plain = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                SocketException refused = Assert.Throws<SocketException>(() => plain.Connect(IPAddress.Loopback, port));
                // The plain error text, without the address a synchronous connect adds after it.
                socketSays = new SocketException((int)refused.SocketErrorCode).Message;
            }

            using GrpcChannel channel = GrpcChannel.ForAddress(address);
            Exception? thrown = await Record.ExceptionAsync(() => PluginConnection.ConnectAsync(channel, "probe", "1"));
            Assert.NotNull(thrown);

            string text = PluginConnection.DescribeConnectFailure(thrown!, address);
            Assert.Contains(address, text, StringComparison.Ordinal);
            Assert.Contains(socketSays, text, StringComparison.Ordinal);
            Assert.DoesNotContain("   at ", text, StringComparison.Ordinal);
        }

        /// <summary>
        /// C7 (Ronny, 2026-12-12): a port that takes the connection and then says nothing (not a node's program port, or
        /// a node that hangs) used to keep the Hello waiting for ever. Now the Hello gives up after its time limit with a
        /// <see cref="TimeoutException"/> that says what happened.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task ConnectToAPortThatNeverAnswers_GivesUpAfterTheHelloTimeLimit_AndSaysSo()
        {
            TcpListener silent = new TcpListener(IPAddress.Loopback, 0);
            silent.Start();
            int port = ((IPEndPoint)silent.LocalEndpoint).Port;
            try
            {
                using GrpcChannel channel = GrpcChannel.ForAddress("http://127.0.0.1:" + port);
                Task<PluginConnection> connect = PluginConnection.ConnectAsync(
                    channel, "probe", "1", null, null, null, TimeSpan.FromSeconds(1));

                // The outer limit only stops the test hanging if the Hello's own limit does not work.
                Task first = await Task.WhenAny(connect, Task.Delay(TimeSpan.FromSeconds(30)));
                Assert.True(ReferenceEquals(first, connect), "the Hello must give up by itself");

                Exception? thrown = await Record.ExceptionAsync(() => connect);
                Assert.True(thrown is TimeoutException,
                    "threw " + (thrown == null ? "nothing" : thrown.GetType().Name + ": " + thrown.Message));
                Assert.Contains("did not answer", thrown!.Message, StringComparison.Ordinal);
            }
            finally
            {
                silent.Stop();
            }
        }
    }
}
