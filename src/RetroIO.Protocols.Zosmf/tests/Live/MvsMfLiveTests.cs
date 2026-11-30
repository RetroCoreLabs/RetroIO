//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

using NUnit.Framework;

namespace RetroIO.Protocols.Zosmf.Tests.Live
{
    /// <summary>
    /// The client against a real mvsMF: a running server the settings name, or the TK5 container
    /// (<see cref="MvsMfContainer"/>). Category <c>MvsMf</c>. Run with
    /// <c>dotnet test --filter Category=MvsMf</c>.
    /// </summary>
    /// <remarks>
    /// When no server is there (no <c>%USERPROFILE%\.retroterm\mvsmf-tests.json</c>, no Docker, no
    /// image, or nothing answering at the address the settings name) every test SKIPS, the way the
    /// other live tests in RetroIO do (NUnit <c>Assert.Ignore</c> in <c>OneTimeSetUp</c>). The skip
    /// message says what they need and which address they expected. Decided by Ronny, 30 November
    /// 2026. Where the server is there they run in full, and a server that is there but cannot be
    /// used (a host port taken, a failed docker run) still FAILS them.
    /// </remarks>
    [TestFixture]
    [Category("MvsMf")]
    [NonParallelizable]
    public class MvsMfLiveTests
    {
        private readonly MvsMfContainer _mvs = new MvsMfContainer();

        [OneTimeSetUp]
        public async Task StartServer()
        {
            await _mvs.StartAsync();
            if (_mvs.SkipReason != null)
            {
                string message = _mvs.SkipMessage;

                // The log line: shown in the test output even where the runner hides skip reasons.
                TestContext.Progress.WriteLine(message);
                Assert.Ignore(message);
            }

            if (_mvs.StartError != null)
            {
                Assert.Fail(_mvs.StartError);
            }

            TestContext.Progress.WriteLine("mvsMF answered at " + _mvs.BaseAddress + " after " + _mvs.StartTime.TotalSeconds.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " s");
        }

        [OneTimeTearDown]
        public async Task StopServer()
        {
            await _mvs.StopAsync();
        }

        // A data set qualifier unique to this run: a letter and seven digits.
        private static string Unique(string letter)
        {
            return letter + (Environment.TickCount64 % 10_000_000).ToString("D7", System.Globalization.CultureInfo.InvariantCulture);
        }

        [Test]
        public async Task DiscoveryWithoutALoginSaysLoginRequiredWithTheSystemNameAsRealm()
        {
            TestContext.Out.WriteLine("mvsMF answered " + _mvs.StartTime.TotalSeconds.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " s");

            ZosmfDiscovery found = await ZosmfClient.DiscoverAsync(_mvs.BaseAddress, TimeSpan.FromSeconds(5));

            Assert.That(found.Presence, Is.EqualTo(ZosmfPresence.LoginRequired));
            Assert.That(found.Realm, Is.EqualTo("TK5R"));
        }

        [Test]
        public async Task TheContainers3270PortStartsTelnetNegotiationWithDoTerminalType()
        {
            using var socket = new TcpClient();
            if (_mvs.Tn3270PortInUse <= 0)
            {
                Assert.Ignore("No 3270 port for the running server at " + _mvs.BaseAddress + ": set " + MvsMfSettings.Tn3270PortVariable + " or \"tn3270Port\" in " + MvsMfSettings.FilePath + ".");
            }

            await socket.ConnectAsync(_mvs.Tn3270Host, _mvs.Tn3270PortInUse);
            NetworkStream stream = socket.GetStream();
            stream.ReadTimeout = 10_000;
            byte[] first = new byte[3];
            int got = 0;
            while (got < 3)
            {
                int n = await stream.ReadAsync(first.AsMemory(got));
                Assert.That(n, Is.GreaterThan(0), "The 3270 port closed after " + got + " bytes.");
                got += n;
            }

            // IAC DO TERMINAL-TYPE (RFC 854, RFC 1091): measured as Hercules' first bytes.
            Assert.That(first, Is.EqualTo(new byte[] { 0xFF, 0xFD, 0x18 }));
        }

        [Test]
        public async Task LoginGivesATokenThatWorksAloneAndLogoutEndsIt()
        {
            using ZosmfClient client = _mvs.NewClient();

            string token = await client.LoginAsync();
            ZosmfInfo info = await client.GetInfoAsync();
            Assert.That(info.ZosVersion, Is.EqualTo("MVS 3.8j"));
            TestContext.Out.WriteLine("mvsMF " + info.FullVersion);

            Assert.That(await StatusWithCookieOnly(token), Is.EqualTo(HttpStatusCode.OK));
            await client.LogoutAsync();
            Assert.That(client.Token, Is.Null);
            Assert.That(await StatusWithCookieOnly(token), Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        [Test]
        public async Task AWrongPasswordIsLoginRefused()
        {
            using var client = new ZosmfClient(_mvs.BaseAddress, _mvs.Settings.User, "NOTRIGHT");

            ZosmfException e = Assert.ThrowsAsync<ZosmfException>(async () => await client.GetInfoAsync())!;

            Assert.That(e.Kind, Is.EqualTo(ZosmfErrorKind.LoginRefused));
        }

        [Test]
        public async Task APartitionedDataSetCanBeCreatedWrittenReadListedAndDeleted()
        {
            using ZosmfClient client = _mvs.NewClient();
            string name = _mvs.Settings.User.ToUpperInvariant() + "." + Unique("P") + ".PDS";
            var allocation = new DataSetAllocation { Dsorg = "PO", Recfm = "FB", Lrecl = 80, BlockSize = 3120, Primary = 5, Secondary = 1, DirectoryBlocks = 5 };

            await client.CreateDataSetAsync(name, allocation);
            try
            {
                ZosmfException again = Assert.ThrowsAsync<ZosmfException>(async () => await client.CreateDataSetAsync(name, allocation))!;
                TestContext.Out.WriteLine("second create: " + again.Message);

                await client.WriteTextAsync(name, "MEMA", "LINE ONE\nLINE TWO   \n");
                await client.WriteTextAsync(name, "MEMB", "B\n");

                string text = await client.ReadTextAsync(name, "MEMA");
                Assert.That(text, Is.EqualTo("LINE ONE\nLINE TWO\n"));

                byte[] raw = await client.ReadBinaryAsync(name, "MEMA");
                byte[][] records = ZosmfClient.SplitRecords(raw, 80);
                Assert.That(records.Length, Is.EqualTo(2));
                Assert.That(records[0].AsSpan(0, 9).ToArray(), Is.EqualTo(new byte[] { 0xD3, 0xC9, 0xD5, 0xC5, 0x40, 0xD6, 0xD5, 0xC5, 0x40 }));
                Assert.That(records[1][79], Is.EqualTo(0x40));

                List<string> members = await client.ListMembersAsync(name, 2);
                Assert.That(members.ToArray(), Is.EqualTo(new[] { "MEMA", "MEMB" }));

                List<DataSetInfo> found = await client.ListDataSetsAsync(name);
                Assert.That(found, Has.Count.EqualTo(1));
                Assert.That(found[0].Dsorg, Is.EqualTo("PO"));
                Assert.That(found[0].LreclValue, Is.EqualTo(80));

                await client.DeleteAsync(name, "MEMA");
                ZosmfException gone = Assert.ThrowsAsync<ZosmfException>(async () => await client.DeleteAsync(name, "MEMA"))!;
                Assert.That(gone.Kind, Is.EqualTo(ZosmfErrorKind.NotFound));
                Assert.That(gone.Reason, Is.EqualTo(5));
            }
            finally
            {
                await client.DeleteAsync(name);
            }

            ZosmfException deleted = Assert.ThrowsAsync<ZosmfException>(async () => await client.ReadTextAsync(name, "MEMB"))!;
            Assert.That(deleted.Kind, Is.EqualTo(ZosmfErrorKind.NotFound));
            Assert.That(deleted.Reason, Is.EqualTo(4));
        }

        [Test]
        public async Task ASequentialDataSetTakesBinaryRecordsAndPadsTheLastWithZeros()
        {
            using ZosmfClient client = _mvs.NewClient();
            string name = _mvs.Settings.User.ToUpperInvariant() + "." + Unique("S") + ".SEQ";
            await client.CreateDataSetAsync(name, new DataSetAllocation { Dsorg = "PS", Recfm = "FB", Lrecl = 20, BlockSize = 200, Primary = 1 });
            try
            {
                byte[] data = new byte[45];
                for (int i = 0; i < data.Length; i++)
                {
                    data[i] = (byte)(0xC1 + (i % 9));
                }

                await client.WriteBinaryAsync(name, null, data);
                byte[] back = await client.ReadBinaryAsync(name);

                Assert.That(back.Length, Is.EqualTo(60));
                Assert.That(back.AsSpan(0, 45).ToArray(), Is.EqualTo(data));
                for (int i = 45; i < 60; i++)
                {
                    Assert.That(back[i], Is.EqualTo(0x00));
                }

                ZosmfException asPds = Assert.ThrowsAsync<ZosmfException>(async () => await client.ListMembersAsync(name))!;
                TestContext.Out.WriteLine("member list of a sequential data set: " + asPds.Message);
            }
            finally
            {
                await client.DeleteAsync(name);
            }
        }

        [Test]
        public async Task PagedDataSetListMatchesTheListInOneAnswer()
        {
            using ZosmfClient client = _mvs.NewClient();

            ZosmfPage<DataSetInfo> whole = await client.ListDataSetsPageAsync("SYS1.P*", 0);
            List<DataSetInfo> paged = await client.ListDataSetsAsync("SYS1.P*", 2);

            Assert.That(whole.MoreRows, Is.False);
            Assert.That(whole.Items.Count, Is.GreaterThan(2));
            Assert.That(paged.Count, Is.EqualTo(whole.Items.Count));
            for (int i = 0; i < paged.Count; i++)
            {
                Assert.That(paged[i].Name, Is.EqualTo(whole.Items[i].Name));
            }
        }

        [Test]
        public async Task AJobRunsToOutputAndItsSpoolCanBeReadThenPurged()
        {
            using ZosmfClient client = _mvs.NewClient();

            // MSGCLASS=X keeps the output on the spool; with MSGCLASS=A it was printed and gone (measured).
            JobInfo job = await client.SubmitJobAsync("//RIOBR14 JOB (1),CLASS=A,MSGCLASS=X\n//S1 EXEC PGM=IEFBR14\n");
            JobInfo done = await client.WaitForOutputAsync(job.JobName, job.JobId, TimeSpan.FromSeconds(60));
            Assert.That(done.RetCode, Is.EqualTo("CC 0000"));

            List<SpoolFileInfo> files = await client.ListSpoolFilesAsync(job.JobName, job.JobId);
            int log = -1;
            for (int i = 0; i < files.Count; i++)
            {
                if (files[i].DdName == "JESMSGLG")
                {
                    log = files[i].Id;
                }
            }

            Assert.That(log, Is.GreaterThan(0), "no JESMSGLG");
            string text = await client.ReadSpoolFileAsync(job.JobName, job.JobId, log);
            Assert.That(text, Does.Contain("J O B   L O G"));

            List<JobInfo> listed = await client.ListJobsAsync(_mvs.Settings.User, "RIOBR*", 0);
            Assert.That(listed.Count, Is.GreaterThanOrEqualTo(1));

            JobFeedback purged = await client.PurgeJobAsync(job.JobName, job.JobId);
            Assert.That(purged.Status, Is.EqualTo(0));
            TestContext.Out.WriteLine("purge: " + purged.Message);
            ZosmfException gone = Assert.ThrowsAsync<ZosmfException>(async () => await client.GetJobAsync(job.JobName, job.JobId))!;
            Assert.That(gone.Kind, Is.EqualTo(ZosmfErrorKind.NotFound));
        }

        [Test]
        public async Task CancelIsNotThereOnMvsMf130AndAHeldJobCanStillBePurged()
        {
            using ZosmfClient client = _mvs.NewClient();
            JobInfo job = await client.SubmitJobAsync("//RIOHOLD JOB (1),CLASS=A,MSGCLASS=X,TYPRUN=HOLD\n//S1 EXEC PGM=IEFBR14\n");
            Assert.That(job.RetCode, Is.Null);

            ZosmfInfo info = await client.GetInfoAsync();
            ZosmfException noCancel = Assert.ThrowsAsync<ZosmfException>(async () => await client.CancelJobAsync(job.JobName, job.JobId))!;

            // mvsMF added cancel in 1.4.0 (its CHANGELOG, #417); the container has 1.3.0.
            Assert.That(info.FullVersion, Is.EqualTo("1.3.0"));
            Assert.That(noCancel.Kind, Is.EqualTo(ZosmfErrorKind.NotFound));
            Assert.That(noCancel.Reason, Is.EqualTo(7));

            JobFeedback purged = await client.PurgeJobAsync(job.JobName, job.JobId);
            Assert.That(purged.Message, Is.EqualTo("Request was successful."));
        }

        [Test]
        public async Task JclWithoutAJobCardIsABadRequest()
        {
            using ZosmfClient client = _mvs.NewClient();

            ZosmfException e = Assert.ThrowsAsync<ZosmfException>(async () => await client.SubmitJobAsync("JUST TEXT\n"))!;

            Assert.That(e.Kind, Is.EqualTo(ZosmfErrorKind.BadRequest));
            Assert.That(e.ServerMessage, Is.EqualTo("No valid JOB card found in submitted JCL"));
        }

        private async Task<HttpStatusCode> StatusWithCookieOnly(string token)
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseCookies = false });
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_mvs.BaseAddress, "zosmf/info"));
            request.Headers.Add("Cookie", ZosmfClient.TokenCookieName + "=" + token);
            using HttpResponseMessage response = await http.SendAsync(request);
            return response.StatusCode;
        }
    }
}
