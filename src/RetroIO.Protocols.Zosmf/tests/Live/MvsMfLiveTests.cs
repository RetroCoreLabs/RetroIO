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

using Xunit;
using Xunit.Abstractions;

namespace RetroIO.Protocols.Zosmf.Tests.Live
{
    /// <summary>
    /// The client against a real mvsMF in the TK5 container (<see cref="MvsMfContainer"/>). Category
    /// <c>MvsMf</c>: needs Docker, the image and <c>%USERPROFILE%\.retroterm\mvsmf-tests.json</c>, and
    /// FAILS without them. Run with <c>dotnet test --filter Category=MvsMf</c>.
    /// </summary>
    [Collection("MvsMf")]
    [Trait("Category", "MvsMf")]
    public class MvsMfLiveTests
    {
        private readonly MvsMfContainer _mvs;
        private readonly ITestOutputHelper _out;

        public MvsMfLiveTests(MvsMfContainer mvs, ITestOutputHelper output)
        {
            _mvs = mvs;
            _out = output;
        }

        // A data set qualifier unique to this run: a letter and seven digits.
        private static string Unique(string letter)
        {
            return letter + (Environment.TickCount64 % 10_000_000).ToString("D7", System.Globalization.CultureInfo.InvariantCulture);
        }

        [Fact]
        public async Task DiscoveryWithoutALoginSaysLoginRequiredWithTheSystemNameAsRealm()
        {
            _mvs.Require();
            _out.WriteLine("mvsMF answered " + _mvs.StartTime.TotalSeconds.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " s after docker run");

            ZosmfDiscovery found = await ZosmfClient.DiscoverAsync(_mvs.BaseAddress, TimeSpan.FromSeconds(5));

            Assert.Equal(ZosmfPresence.LoginRequired, found.Presence);
            Assert.Equal("TK5R", found.Realm);
        }

        [Fact]
        public async Task TheContainers3270PortStartsTelnetNegotiationWithDoTerminalType()
        {
            _mvs.Require();
            using var socket = new TcpClient();
            await socket.ConnectAsync(IPAddress.Loopback, MvsMfContainer.Tn3270Port);
            NetworkStream stream = socket.GetStream();
            stream.ReadTimeout = 10_000;
            byte[] first = new byte[3];
            int got = 0;
            while (got < 3)
            {
                int n = await stream.ReadAsync(first.AsMemory(got));
                Assert.True(n > 0, "The 3270 port closed after " + got + " bytes.");
                got += n;
            }

            // IAC DO TERMINAL-TYPE (RFC 854, RFC 1091): measured as Hercules' first bytes.
            Assert.Equal(new byte[] { 0xFF, 0xFD, 0x18 }, first);
        }

        [Fact]
        public async Task LoginGivesATokenThatWorksAloneAndLogoutEndsIt()
        {
            using ZosmfClient client = _mvs.NewClient();

            string token = await client.LoginAsync();
            ZosmfInfo info = await client.GetInfoAsync();
            Assert.Equal("MVS 3.8j", info.ZosVersion);
            _out.WriteLine("mvsMF " + info.FullVersion);

            Assert.Equal(HttpStatusCode.OK, await StatusWithCookieOnly(token));
            await client.LogoutAsync();
            Assert.Null(client.Token);
            Assert.Equal(HttpStatusCode.Unauthorized, await StatusWithCookieOnly(token));
        }

        [Fact]
        public async Task AWrongPasswordIsLoginRefused()
        {
            _mvs.Require();
            using var client = new ZosmfClient(_mvs.BaseAddress, _mvs.Settings.User, "NOTRIGHT");

            ZosmfException e = await Assert.ThrowsAsync<ZosmfException>(() => client.GetInfoAsync());

            Assert.Equal(ZosmfErrorKind.LoginRefused, e.Kind);
        }

        [Fact]
        public async Task APartitionedDataSetCanBeCreatedWrittenReadListedAndDeleted()
        {
            using ZosmfClient client = _mvs.NewClient();
            string name = _mvs.Settings.User.ToUpperInvariant() + "." + Unique("P") + ".PDS";
            var allocation = new DataSetAllocation { Dsorg = "PO", Recfm = "FB", Lrecl = 80, BlockSize = 3120, Primary = 5, Secondary = 1, DirectoryBlocks = 5 };

            await client.CreateDataSetAsync(name, allocation);
            try
            {
                ZosmfException again = await Assert.ThrowsAsync<ZosmfException>(() => client.CreateDataSetAsync(name, allocation));
                _out.WriteLine("second create: " + again.Message);

                await client.WriteTextAsync(name, "MEMA", "LINE ONE\nLINE TWO   \n");
                await client.WriteTextAsync(name, "MEMB", "B\n");

                string text = await client.ReadTextAsync(name, "MEMA");
                Assert.Equal("LINE ONE\nLINE TWO\n", text);

                byte[] raw = await client.ReadBinaryAsync(name, "MEMA");
                byte[][] records = ZosmfClient.SplitRecords(raw, 80);
                Assert.Equal(2, records.Length);
                Assert.Equal(new byte[] { 0xD3, 0xC9, 0xD5, 0xC5, 0x40, 0xD6, 0xD5, 0xC5, 0x40 }, records[0].AsSpan(0, 9).ToArray());
                Assert.Equal(0x40, records[1][79]);

                List<string> members = await client.ListMembersAsync(name, 2);
                Assert.Equal(new[] { "MEMA", "MEMB" }, members.ToArray());

                List<DataSetInfo> found = await client.ListDataSetsAsync(name);
                Assert.Single(found);
                Assert.Equal("PO", found[0].Dsorg);
                Assert.Equal(80, found[0].LreclValue);

                await client.DeleteAsync(name, "MEMA");
                ZosmfException gone = await Assert.ThrowsAsync<ZosmfException>(() => client.DeleteAsync(name, "MEMA"));
                Assert.Equal(ZosmfErrorKind.NotFound, gone.Kind);
                Assert.Equal(5, gone.Reason);
            }
            finally
            {
                await client.DeleteAsync(name);
            }

            ZosmfException deleted = await Assert.ThrowsAsync<ZosmfException>(() => client.ReadTextAsync(name, "MEMB"));
            Assert.Equal(ZosmfErrorKind.NotFound, deleted.Kind);
            Assert.Equal(4, deleted.Reason);
        }

        [Fact]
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

                Assert.Equal(60, back.Length);
                Assert.Equal(data, back.AsSpan(0, 45).ToArray());
                for (int i = 45; i < 60; i++)
                {
                    Assert.Equal(0x00, back[i]);
                }

                ZosmfException asPds = await Assert.ThrowsAsync<ZosmfException>(() => client.ListMembersAsync(name));
                _out.WriteLine("member list of a sequential data set: " + asPds.Message);
            }
            finally
            {
                await client.DeleteAsync(name);
            }
        }

        [Fact]
        public async Task PagedDataSetListMatchesTheListInOneAnswer()
        {
            using ZosmfClient client = _mvs.NewClient();

            ZosmfPage<DataSetInfo> whole = await client.ListDataSetsPageAsync("SYS1.P*", 0);
            List<DataSetInfo> paged = await client.ListDataSetsAsync("SYS1.P*", 2);

            Assert.False(whole.MoreRows);
            Assert.True(whole.Items.Count > 2);
            Assert.Equal(whole.Items.Count, paged.Count);
            for (int i = 0; i < paged.Count; i++)
            {
                Assert.Equal(whole.Items[i].Name, paged[i].Name);
            }
        }

        [Fact]
        public async Task AJobRunsToOutputAndItsSpoolCanBeReadThenPurged()
        {
            using ZosmfClient client = _mvs.NewClient();

            // MSGCLASS=X keeps the output on the spool; with MSGCLASS=A it was printed and gone (measured).
            JobInfo job = await client.SubmitJobAsync("//RIOBR14 JOB (1),CLASS=A,MSGCLASS=X\n//S1 EXEC PGM=IEFBR14\n");
            JobInfo done = await client.WaitForOutputAsync(job.JobName, job.JobId, TimeSpan.FromSeconds(60));
            Assert.Equal("CC 0000", done.RetCode);

            List<SpoolFileInfo> files = await client.ListSpoolFilesAsync(job.JobName, job.JobId);
            int log = -1;
            for (int i = 0; i < files.Count; i++)
            {
                if (files[i].DdName == "JESMSGLG")
                {
                    log = files[i].Id;
                }
            }

            Assert.True(log > 0, "no JESMSGLG");
            string text = await client.ReadSpoolFileAsync(job.JobName, job.JobId, log);
            Assert.Contains("J O B   L O G", text, StringComparison.Ordinal);

            List<JobInfo> listed = await client.ListJobsAsync(_mvs.Settings.User, "RIOBR*", 0);
            Assert.True(listed.Count >= 1);

            JobFeedback purged = await client.PurgeJobAsync(job.JobName, job.JobId);
            Assert.Equal(0, purged.Status);
            _out.WriteLine("purge: " + purged.Message);
            ZosmfException gone = await Assert.ThrowsAsync<ZosmfException>(() => client.GetJobAsync(job.JobName, job.JobId));
            Assert.Equal(ZosmfErrorKind.NotFound, gone.Kind);
        }

        [Fact]
        public async Task CancelIsNotThereOnMvsMf130AndAHeldJobCanStillBePurged()
        {
            using ZosmfClient client = _mvs.NewClient();
            JobInfo job = await client.SubmitJobAsync("//RIOHOLD JOB (1),CLASS=A,MSGCLASS=X,TYPRUN=HOLD\n//S1 EXEC PGM=IEFBR14\n");
            Assert.Null(job.RetCode);

            ZosmfInfo info = await client.GetInfoAsync();
            ZosmfException noCancel = await Assert.ThrowsAsync<ZosmfException>(() => client.CancelJobAsync(job.JobName, job.JobId));

            // mvsMF added cancel in 1.4.0 (its CHANGELOG, #417); the container has 1.3.0.
            Assert.Equal("1.3.0", info.FullVersion);
            Assert.Equal(ZosmfErrorKind.NotFound, noCancel.Kind);
            Assert.Equal(7, noCancel.Reason);

            JobFeedback purged = await client.PurgeJobAsync(job.JobName, job.JobId);
            Assert.Equal("Request was successful.", purged.Message);
        }

        [Fact]
        public async Task JclWithoutAJobCardIsABadRequest()
        {
            using ZosmfClient client = _mvs.NewClient();

            ZosmfException e = await Assert.ThrowsAsync<ZosmfException>(() => client.SubmitJobAsync("JUST TEXT\n"));

            Assert.Equal(ZosmfErrorKind.BadRequest, e.Kind);
            Assert.Equal("No valid JOB card found in submitted JCL", e.ServerMessage);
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
