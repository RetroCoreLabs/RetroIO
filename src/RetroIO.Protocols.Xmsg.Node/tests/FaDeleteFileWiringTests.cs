//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using RetroIO.Protocols.Xmsg.Fa;
using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Protocols.Xmsg.Node.Services;
using RetroIO.Protocols.Xmsg.Servers.Fa;
using Xunit;
using Xunit.Abstractions;

namespace RetroIO.Protocols.Xmsg.Node.Tests
{
    /// <summary>
    /// Covers a client DELETING a file on us: <c>@DELETE-FILE MINOR(TOM(XYZ)).(PACK-ONE:TOM)USELESS:TEXT</c>
    /// on a SINTRAN machine, COSMOS User Guide ND-60.163.4 page 117 (item RF11 in nd-lang
    /// <c>docs/cosmos-coverage.md</c>).
    /// </summary>
    /// <remarks>
    /// <para><b>What is checked, and what is not</b></para>
    /// The request is the captured one, built by <see cref="FaDeleteFileCodec"/>. The REPLY shape of
    /// an accepted or refused delete was never captured (see the remarks on
    /// <c>FaServer.DeleteFile</c>), so these tests check only what the manual states: the file is
    /// gone after the delete, and a delete of a file that is not there removes nothing else.
    /// </remarks>
    public sealed class FaDeleteFileWiringTests : IDisposable
    {
        private readonly ITestOutputHelper _output;

        /// <summary>
        /// The SYSTEM user's folder the server serves during a test.
        /// </summary>
        private readonly string _folder;

        /// <summary>
        /// Creates the temporary folder with two files in it.
        /// </summary>
        /// <param name="output">
        /// xUnit output sink.
        /// </param>
        public FaDeleteFileWiringTests(ITestOutputHelper output)
        {
            _output = output;
            _folder = Path.Combine(Path.GetTempPath(), "fa-delete-wiring-" + Guid.NewGuid().ToString("N"), "SYSTEM");
            Directory.CreateDirectory(_folder);
            File.WriteAllBytes(Path.Combine(_folder, "USELESS.TEXT"), new byte[] { 0x41, 0x42 });
            File.WriteAllBytes(Path.Combine(_folder, "KEEP.TEXT"), new byte[] { 0x43 });
        }

        /// <summary>
        /// Removes the temporary folder.
        /// </summary>
        public void Dispose()
        {
            try
            {
                Directory.Delete(Path.GetDirectoryName(_folder)!, true);
            }
            catch (IOException)
            {
                // A leftover temp folder is not worth failing a test over.
            }
        }

        /// <summary>
        /// A delete of an existing file removes that file and only that file.
        /// </summary>
        [Fact]
        public void ADeleteRemovesTheNamedFileAndNothingElse()
        {
            XmsgServerHost host = BuildHost();
            host.Route(FaTestClient.BuildConnectLetter());
            host.Route(FaTestClient.BuildReserve("SYSTEM"));

            host.Route(FaTestClient.BuildSessionFrame(BuildDelete(1, "USELESS:TEXT"), 0x0002));

            Assert.False(File.Exists(Path.Combine(_folder, "USELESS.TEXT")));
            Assert.True(File.Exists(Path.Combine(_folder, "KEEP.TEXT")));
        }

        /// <summary>
        /// A delete of a file that is not there leaves the other files alone.
        /// </summary>
        [Fact]
        public void ADeleteOfAMissingFileRemovesNothing()
        {
            XmsgServerHost host = BuildHost();
            host.Route(FaTestClient.BuildConnectLetter());
            host.Route(FaTestClient.BuildReserve("SYSTEM"));

            host.Route(FaTestClient.BuildSessionFrame(BuildDelete(1, "NOSUCH:TEXT"), 0x0002));

            Assert.True(File.Exists(Path.Combine(_folder, "USELESS.TEXT")));
            Assert.True(File.Exists(Path.Combine(_folder, "KEEP.TEXT")));
        }

        /// <summary>
        /// Builds the host with a file server on the test folder's parent (one folder per user).
        /// </summary>
        /// <returns>
        /// The host.
        /// </returns>
        private XmsgServerHost BuildHost()
        {
            FaServer server = new FaServer(new FaUserFolders(Path.GetDirectoryName(_folder)!));
            server.Log += line => _output.WriteLine(line);

            XmsgServerHost host = new XmsgServerHost(FaTestClient.ServerNode);
            host.Register(server);
            return host;
        }

        /// <summary>
        /// Builds a delete request body: the codec's QFORM fields after its operation and serial,
        /// inside the test client's request envelope.
        /// </summary>
        /// <param name="sequence">
        /// The exchange sequence.
        /// </param>
        /// <param name="name">
        /// The SINTRAN file name, NAME:TYPE.
        /// </param>
        /// <returns>
        /// The message body.
        /// </returns>
        private static byte[] BuildDelete(ushort sequence, string name)
        {
            // The codec writes 92 000B (operation) and 92 serial (sequence), three bytes each,
            // then the fields; the envelope writes the first two itself.
            byte[] qform = FaDeleteFileCodec.BuildRequest(sequence, name);
            byte[] fields = new byte[qform.Length - 6];
            for (int i = 0; i < fields.Length; i++)
            {
                fields[i] = qform[i + 6];
            }

            return FaTestClient.BuildRequestEnvelope(FaOperation.DeleteFile, sequence, fields);
        }
    }
}
