//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;

using RetroIO.Protocols.Xmsg.Node.Seam;
using RetroIO.Protocols.Xmsg.Plugins.Server;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Plugins.Tests
{
    /// <summary>
    /// The frame log (<see cref="XmsgFrameLog"/>) on the place every link passes through
    /// (<see cref="MultiPathLink"/>): every frame sent and received, with its link and direction;
    /// nothing when it is off; never more on the disc than the size limit allows.
    /// </summary>
    public sealed class XmsgFrameLogTests : IDisposable
    {
        private readonly string _folder;

        /// <summary>
        /// Makes an empty folder of the test's own.
        /// </summary>
        public XmsgFrameLogTests()
        {
            _folder = Path.Combine(Path.GetTempPath(), "retroio-framelog-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
        }

        /// <summary>
        /// Deletes the test's folder.
        /// </summary>
        public void Dispose()
        {
            Directory.Delete(_folder, true);
        }

        /// <summary>
        /// On: a frame sent on the HDLC TCP path and one received on the Ethernet path each give one
        /// line, with the right link, direction, length and bytes.
        /// </summary>
        [Fact]
        public void On_SentAndReceivedFrames_AreWritten_WithTheirLinkAndDirection()
        {
            string file = Path.Combine(_folder, "frames.log");
            using (XmsgFrameLog log = new XmsgFrameLog(file, 1024 * 1024, 2, null))
            {
                using MultiPathLink paths = new MultiPathLink("peer", 2) { FrameLog = log };
                FakeLink ethernet = new FakeLink("eth") { Status = LinkStatus.Starting };
                FakeLink line = new FakeLink("hdlc") { Status = LinkStatus.Active };
                paths.Attach(paths.AddPath("Ethernet", XmsgLinkKind.Ethernet, false, null), ethernet);
                int tcp = paths.AddPath("HDLC tcp", XmsgLinkKind.HdlcTcp, true, null);
                paths.Attach(tcp, line);

                Assert.True(paths.SendData(new byte[] { 0x01, 0x02, 0xAB }));
                Assert.Equal(1, paths.SendQueued(tcp));
                ethernet.Deliver(new byte[] { 0xFE, 0x10 });

                Assert.True(log.Flush(TimeSpan.FromSeconds(5)));
            }

            string[] lines = File.ReadAllLines(file);
            Assert.Equal(2, lines.Length);
            Assert.EndsWith(" hdlc-tcp sent 3 0102AB", lines[0], StringComparison.Ordinal);
            Assert.EndsWith(" ethernet received 2 FE10", lines[1], StringComparison.Ordinal);

            // The time comes first, in UTC.
            Assert.True(DateTime.TryParse(lines[0].Substring(0, lines[0].IndexOf(' ')), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out DateTime when));
            Assert.Equal(DateTimeKind.Utc, when.Kind);
        }

        /// <summary>
        /// Off: frames pass as before and no file is made.
        /// </summary>
        [Fact]
        public void Off_NothingIsWritten()
        {
            using MultiPathLink paths = new MultiPathLink("peer", 1);
            FakeLink line = new FakeLink("line") { Status = LinkStatus.Active };
            paths.Attach(paths.AddPath("line", XmsgLinkKind.HdlcSerial, false, null), line);
            Assert.True(paths.SendData(new byte[] { 1, 2 }));
            line.Deliver(new byte[] { 3 });

            Assert.Null(paths.FrameLog);
            Assert.Empty(Directory.GetFiles(_folder));
        }

        /// <summary>
        /// The size limit holds: no file goes over it, old files are kept up to the number asked,
        /// and the newest frames are in the current file.
        /// </summary>
        [Fact]
        public void SizeLimit_IsKept_AndOldFilesRollOver()
        {
            string file = Path.Combine(_folder, "frames.log");
            const long limit = 4096;
            byte[] frame = new byte[100];
            using (XmsgFrameLog log = new XmsgFrameLog(file, limit, 2, null))
            {
                for (int i = 0; i < 500; i++)
                {
                    frame[0] = (byte)i;
                    log.Record(XmsgLinkKind.Ethernet, (i & 1) == 0, frame);
                }

                Assert.True(log.Flush(TimeSpan.FromSeconds(10)));
            }

            string[] files = Directory.GetFiles(_folder);
            Assert.Equal(3, files.Length);
            for (int i = 0; i < files.Length; i++)
            {
                Assert.True(new FileInfo(files[i]).Length <= limit, files[i] + " is " + new FileInfo(files[i]).Length + " bytes");
            }

            Assert.True(File.Exists(file + ".1"));
            Assert.True(File.Exists(file + ".2"));
            Assert.False(File.Exists(file + ".3"));

            // The last frame (number 499, F3 in the first byte) is the last line of the current file.
            string[] lines = File.ReadAllLines(file);
            Assert.Contains(" received 100 F3", lines[lines.Length - 1], StringComparison.Ordinal);
        }

        /// <summary>
        /// A stand-in link whose status the test sets.
        /// </summary>
        private sealed class FakeLink : ILink
        {
            public FakeLink(string name)
            {
                Name = name;
            }

            public event LinkPayloadReceived? PayloadReceived;

            public event LinkStatusChanged? StatusChanged;

            public string Name { get; }

            public LinkStatus Status { get; set; } = LinkStatus.Starting;

            public bool Start()
            {
                return true;
            }

            public void Stop()
            {
                StatusChanged?.Invoke(this, Status, LinkStatus.Stopped, "stopped");
            }

            public bool SendData(ReadOnlySpan<byte> payload)
            {
                return Status == LinkStatus.Active;
            }

            public void Deliver(byte[] payload)
            {
                PayloadReceived?.Invoke(this, payload, payload.Length);
            }

            public void Dispose()
            {
            }
        }
    }
}
