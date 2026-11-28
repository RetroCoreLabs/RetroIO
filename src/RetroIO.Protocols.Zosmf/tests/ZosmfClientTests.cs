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
using System.Text;
using System.Threading.Tasks;

using Xunit;

namespace RetroIO.Protocols.Zosmf.Tests
{
    /// <summary>
    /// The client against a fake server that answers with the bodies and headers measured on mvsMF 1.3.0
    /// (RetroTerm docs/spec/IBM3270/MVSMF.md). Bodies are copied byte for byte where MVSMF.md gives them.
    /// </summary>
    public class ZosmfClientTests
    {
        private static readonly Uri Base = new Uri("http://127.0.0.1:28080");

        // Measured /zosmf/info body (MVSMF.md "Measured: login").
        private const string InfoBody = "{\"zosmf_hostname\":\"127.0.0.1\",\"zosmf_port\":\"18080\",\"zosmf_version\":\"1\",\"zosmf_full_version\":\"1.3.0\",\"plugins\":[],\"zosmf_saf_realm\":\"SAFRealm\",\"api_version\":\"1\",\"zos_version\":\"MVS 3.8j\"}";

        private static ZosmfClient Client(FakeZosmfHandler fake)
        {
            return new ZosmfClient(Base, "HERC01", "SECRET", fake);
        }

        [Fact]
        public async Task TheFirstRequestSendsBasicAndLaterOnesSendOnlyTheCookie()
        {
            var fake = new FakeZosmfHandler()
                .Answer(HttpStatusCode.OK, InfoBody, "application/json", FakeZosmfHandler.Cookie("TOKEN1"), FakeZosmfHandler.Cookie("TOKEN1"))
                .Answer(HttpStatusCode.OK, InfoBody);
            using ZosmfClient client = Client(fake);

            ZosmfInfo info = await client.GetInfoAsync();
            await client.GetInfoAsync();

            Assert.Equal("1.3.0", info.FullVersion);
            Assert.Equal("MVS 3.8j", info.ZosVersion);
            Assert.Equal("TOKEN1", client.Token);
            Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("HERC01:SECRET")), fake.Seen[0].Header("Authorization"));
            Assert.Null(fake.Seen[0].Header("Cookie"));
            Assert.Equal("LtpaToken2=TOKEN1", fake.Seen[1].Header("Cookie"));
            Assert.Null(fake.Seen[1].Header("Authorization"));
            Assert.Equal("/zosmf/info", fake.Seen[0].PathAndQuery);
        }

        [Fact]
        public async Task LoginKeepsTheFreshTokenAndLogoutSendsTheCookieOnlyAndForgetsIt()
        {
            var fake = new FakeZosmfHandler()
                .Answer(HttpStatusCode.OK, "{\"returnCode\":0,\"reasonCode\":0,\"message\":\"Success.\"}", "application/json", FakeZosmfHandler.Cookie("QEv+pZOvQqzx8go6oJV7jnycquEdTAsdjWTJAKtXbE8="), FakeZosmfHandler.Cookie("QEv+pZOvQqzx8go6oJV7jnycquEdTAsdjWTJAKtXbE8="))
                .Answer(HttpStatusCode.NoContent, string.Empty, "application/json", "LtpaToken2=deleted; Path=/; HttpOnly; SameSite=Strict; expires=Thu, 01 Jan 1970 00:00:00 GMT");
            using ZosmfClient client = Client(fake);

            string token = await client.LoginAsync();
            await client.LogoutAsync();

            Assert.Equal("QEv+pZOvQqzx8go6oJV7jnycquEdTAsdjWTJAKtXbE8=", token);
            Assert.Equal("POST", fake.Seen[0].Method);
            Assert.Equal("/zosmf/services/authenticate", fake.Seen[0].PathAndQuery);
            Assert.Equal("DELETE", fake.Seen[1].Method);
            Assert.Equal("LtpaToken2=" + token, fake.Seen[1].Header("Cookie"));
            Assert.Null(fake.Seen[1].Header("Authorization"));
            Assert.Null(client.Token);
        }

        [Fact]
        public async Task ARefusedTokenIsDroppedAndTheRequestIsSentOnceMoreWithBasic()
        {
            var fake = new FakeZosmfHandler()
                .Answer(HttpStatusCode.OK, InfoBody, "application/json", FakeZosmfHandler.Cookie("OLD"))
                .Answer401()
                .Answer(HttpStatusCode.OK, InfoBody, "application/json", FakeZosmfHandler.Cookie("NEW"));
            using ZosmfClient client = Client(fake);

            await client.GetInfoAsync();
            await client.GetInfoAsync();

            Assert.Equal(3, fake.Seen.Count);
            Assert.Equal("LtpaToken2=OLD", fake.Seen[1].Header("Cookie"));
            Assert.NotNull(fake.Seen[2].Header("Authorization"));
            Assert.Equal("NEW", client.Token);
        }

        [Fact]
        public async Task AWrongPasswordIsALoginRefusedErrorEvenWithAPlainTextBody()
        {
            var fake = new FakeZosmfHandler().Answer(HttpStatusCode.Unauthorized, "401 Unauthorized", "text/plain");
            using ZosmfClient client = Client(fake);

            ZosmfException e = await Assert.ThrowsAsync<ZosmfException>(() => client.GetInfoAsync());

            Assert.Equal(ZosmfErrorKind.LoginRefused, e.Kind);
            Assert.Equal(401, e.StatusCode);
            Assert.Single(fake.Seen);
            Assert.Contains("refused", e.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task DiscoveryCountsA401WithABasicChallengeAsMvsMfBeingThere()
        {
            var fake = new FakeZosmfHandler().Answer401();

            ZosmfDiscovery found = await ZosmfClient.DiscoverAsync(Base, TimeSpan.FromSeconds(5), fake);

            Assert.Equal(ZosmfPresence.LoginRequired, found.Presence);
            Assert.Equal("TK5R", found.Realm);
            Assert.Null(fake.Seen[0].Header("Authorization"));
        }

        [Fact]
        public async Task DiscoveryReadsTheInfoWhenTheServerAnswersWithoutALogin()
        {
            var fake = new FakeZosmfHandler().Answer(HttpStatusCode.OK, InfoBody);

            ZosmfDiscovery found = await ZosmfClient.DiscoverAsync(Base, TimeSpan.FromSeconds(5), fake);

            Assert.Equal(ZosmfPresence.Found, found.Presence);
            Assert.Equal("1.3.0", found.Info!.FullVersion);
        }

        [Fact]
        public async Task DiscoverySaysNotZosmfForSomeOtherWebServerAndNoAnswerForARefusedConnection()
        {
            var other = new FakeZosmfHandler().Answer(HttpStatusCode.OK, "<html>hello</html>", "text/html");
            var refused = new FakeZosmfHandler().Throw(new HttpRequestException("refused"));

            ZosmfDiscovery a = await ZosmfClient.DiscoverAsync(Base, TimeSpan.FromSeconds(5), other);
            ZosmfDiscovery b = await ZosmfClient.DiscoverAsync(Base, TimeSpan.FromSeconds(5), refused);

            Assert.Equal(ZosmfPresence.NotZosmf, a.Presence);
            Assert.Equal(ZosmfPresence.NoAnswer, b.Presence);
        }

        [Fact]
        public async Task DataSetListPagesWithMaxItemsAndStartsTheNextPageAtTheLastName()
        {
            // Measured: start is included in the answer, and moreRows is only sent when true.
            var fake = new FakeZosmfHandler()
                .Answer(HttpStatusCode.OK, "{\"items\":[{\"dsname\":\"SYS1.PARMLIB\",\"lrecl\":\"80\",\"cdate\":\"2023/07/16\",\"edate\":\"***None***\"},{\"dsname\":\"SYS1.PL1LIB\"}],\"returnedRows\":2,\"moreRows\":true,\"JSONversion\":1}")
                .Answer(HttpStatusCode.OK, "{\"items\":[{\"dsname\":\"SYS1.PL1LIB\"},{\"dsname\":\"SYS1.PPLIB\"}],\"returnedRows\":2,\"moreRows\":true,\"JSONversion\":1}")
                .Answer(HttpStatusCode.OK, "{\"items\":[{\"dsname\":\"SYS1.PPLIB\"}],\"returnedRows\":1,\"JSONversion\":1}");
            using ZosmfClient client = Client(fake);

            List<DataSetInfo> all = await client.ListDataSetsAsync("SYS1.P*", 2);

            Assert.Equal(3, all.Count);
            Assert.Equal("SYS1.PARMLIB", all[0].Name);
            Assert.Equal("SYS1.PL1LIB", all[1].Name);
            Assert.Equal("SYS1.PPLIB", all[2].Name);
            Assert.Equal(80, all[0].LreclValue);
            Assert.Equal("***None***", all[0].ExpiryDate);
            Assert.Equal("/zosmf/restfiles/ds?dslevel=SYS1.P*", fake.Seen[0].PathAndQuery);
            Assert.Equal("2", fake.Seen[0].Header("X-IBM-Max-Items"));
            Assert.Equal("/zosmf/restfiles/ds?dslevel=SYS1.P*&start=SYS1.PL1LIB", fake.Seen[1].PathAndQuery);
            Assert.Equal("/zosmf/restfiles/ds?dslevel=SYS1.P*&start=SYS1.PPLIB", fake.Seen[2].PathAndQuery);
        }

        [Fact]
        public async Task APageOfOneIsRefusedBecauseItCouldNeverMoveOn()
        {
            using ZosmfClient client = Client(new FakeZosmfHandler());

            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.ListMembersAsync("SYS1.PARMLIB", 1));
        }

        [Fact]
        public async Task MemberListReadsNames()
        {
            var fake = new FakeZosmfHandler()
                .Answer(HttpStatusCode.OK, "{\"items\":[{\"member\":\"COMMND00\"},{\"member\":\"COMMND01\"}],\"returnedRows\":2,\"moreRows\":true,\"JSONversion\":1}")
                .Answer(HttpStatusCode.OK, "{\n  \"items\": [\n    {\n      \"member\": \"COMMND01\"\n    }\n  ],\n  \"returnedRows\": 1,\n  \"JSONversion\": 1\n} \n");
            using ZosmfClient client = Client(fake);

            List<string> members = await client.ListMembersAsync("SYS1.PARMLIB", 2);

            Assert.Equal(new[] { "COMMND00", "COMMND01" }, members.ToArray());
            Assert.Equal("/zosmf/restfiles/ds/SYS1.PARMLIB/member", fake.Seen[0].PathAndQuery);
            Assert.Equal("/zosmf/restfiles/ds/SYS1.PARMLIB/member?start=COMMND01", fake.Seen[1].PathAndQuery);
        }

        [Fact]
        public async Task ReadsAMemberAsTextAndAsBinary()
        {
            byte[] ebcdic = { 0xD3, 0xC9, 0xD5, 0xC5, 0x40, 0xD6, 0xD5, 0xC5 };
            var fake = new FakeZosmfHandler()
                .Answer(HttpStatusCode.OK, "LINE ONE\nLINE TWO\n", "text/plain")
                .AnswerBytes(HttpStatusCode.OK, ebcdic, "application/octet-stream");
            using ZosmfClient client = Client(fake);

            string text = await client.ReadTextAsync("HERC01.RIOTEST.PDS", "MEMA");
            byte[] raw = await client.ReadBinaryAsync("HERC01.RIOTEST.PDS", "MEMA");

            Assert.Equal("LINE ONE\nLINE TWO\n", text);
            Assert.Equal(ebcdic, raw);
            Assert.Equal("/zosmf/restfiles/ds/HERC01.RIOTEST.PDS(MEMA)", fake.Seen[0].PathAndQuery);
            Assert.Null(fake.Seen[0].Header("X-IBM-Data-Type"));
            Assert.Equal("binary", fake.Seen[1].Header("X-IBM-Data-Type"));
        }

        [Fact]
        public void SplitRecordsCutsAtTheRecordLengthAndKeepsAShortLastRecord()
        {
            byte[] data = new byte[45];
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = (byte)i;
            }

            byte[][] records = ZosmfClient.SplitRecords(data, 20);

            Assert.Equal(3, records.Length);
            Assert.Equal(20, records[0].Length);
            Assert.Equal(20, records[1][0]);
            Assert.Equal(5, records[2].Length);
            Assert.Equal(44, records[2][4]);
        }

        [Fact]
        public async Task WriteSendsPutWithTheRightTypeAndBody()
        {
            var fake = new FakeZosmfHandler()
                .Answer(HttpStatusCode.NoContent, string.Empty)
                .Answer(HttpStatusCode.NoContent, string.Empty);
            using ZosmfClient client = Client(fake);

            await client.WriteTextAsync("HERC01.RIOTEST.PDS", "MEMA", "LINE ONE\nLINE TWO   \n");
            await client.WriteBinaryAsync("HERC01.RIOTEST.SEQ", null, new byte[] { 0xC1, 0xC2 });

            Assert.Equal("PUT", fake.Seen[0].Method);
            Assert.Equal("text/plain", fake.Seen[0].ContentType);
            Assert.Equal(Encoding.ASCII.GetBytes("LINE ONE\nLINE TWO   \n"), fake.Seen[0].Body);
            Assert.Equal("application/octet-stream", fake.Seen[1].ContentType);
            Assert.Equal("binary", fake.Seen[1].Header("X-IBM-Data-Type"));
            Assert.Equal("/zosmf/restfiles/ds/HERC01.RIOTEST.SEQ", fake.Seen[1].PathAndQuery);
        }

        [Fact]
        public async Task TextThatIsNotAsciiIsRefusedBeforeAnythingIsSent()
        {
            var fake = new FakeZosmfHandler();
            using ZosmfClient client = Client(fake);

            await Assert.ThrowsAsync<ArgumentException>(() => client.WriteTextAsync("HERC01.X", null, "BLÅBÆR"));
            Assert.Empty(fake.Seen);
        }

        [Fact]
        public async Task CreateSendsTheAllocationAsJson()
        {
            var fake = new FakeZosmfHandler().Answer(HttpStatusCode.Created, string.Empty);
            using ZosmfClient client = Client(fake);

            await client.CreateDataSetAsync("HERC01.RIOTEST.PDS", new DataSetAllocation { Dsorg = "PO", Recfm = "FB", Lrecl = 80, BlockSize = 3120, Primary = 5, Secondary = 1, DirectoryBlocks = 5 });

            Assert.Equal("POST", fake.Seen[0].Method);
            Assert.Equal("application/json", fake.Seen[0].ContentType);
            Assert.Equal("{\"dsorg\":\"PO\",\"recfm\":\"FB\",\"lrecl\":80,\"blksize\":3120,\"primary\":5,\"secondary\":1,\"dirblk\":5,\"alcunit\":\"TRK\"}", Encoding.UTF8.GetString(fake.Seen[0].Body));
        }

        [Fact]
        public async Task CreatingADataSetThatExistsGivesTheServersErrorInPlainWords()
        {
            var fake = new FakeZosmfHandler().Answer(HttpStatusCode.InternalServerError, "{\"rc\":900,\"category\":8,\"reason\":7,\"message\":\"Dynamic allocation Error\"}");
            using ZosmfClient client = Client(fake);

            ZosmfException e = await Assert.ThrowsAsync<ZosmfException>(() => client.CreateDataSetAsync("HERC01.RIOTEST.PDS", new DataSetAllocation()));

            Assert.Equal(ZosmfErrorKind.ServerError, e.Kind);
            Assert.Equal(900, e.Rc);
            Assert.Equal(8, e.Category);
            Assert.Equal(7, e.Reason);
            Assert.Equal("Creating HERC01.RIOTEST.PDS failed: Dynamic allocation Error (HTTP 500, rc 900, category 8, reason 7).", e.Message);
        }

        [Fact]
        public async Task AMissingMemberIsNotFoundWithReason5()
        {
            var fake = new FakeZosmfHandler().Answer(HttpStatusCode.NotFound, "{\"rc\":8,\"category\":6,\"reason\":5,\"message\":\"PDS member not found\"}");
            using ZosmfClient client = Client(fake);

            ZosmfException e = await Assert.ThrowsAsync<ZosmfException>(() => client.DeleteAsync("HERC01.RIOTEST.PDS", "MEMA"));

            Assert.Equal(ZosmfErrorKind.NotFound, e.Kind);
            Assert.Equal(5, e.Reason);
            Assert.Equal("DELETE", fake.Seen[0].Method);
            Assert.Equal("/zosmf/restfiles/ds/HERC01.RIOTEST.PDS(MEMA)", fake.Seen[0].PathAndQuery);
        }

        [Fact]
        public async Task ANameWithAQuoteOrASpaceIsRefusedBeforeAnythingIsSent()
        {
            var fake = new FakeZosmfHandler();
            using ZosmfClient client = Client(fake);

            await Assert.ThrowsAsync<ArgumentException>(() => client.ReadTextAsync("HERC01.A B"));
            await Assert.ThrowsAsync<ArgumentException>(() => client.ReadTextAsync("'HERC01.A'"));
            Assert.Empty(fake.Seen);
        }

        [Fact]
        public async Task SubmitAcceptsTheMeasured200AndReadsANullRetcode()
        {
            // Measured answer to a TYPRUN=HOLD job, byte for byte.
            const string body = "{\"subsystem\":\"JES2\",\"jobname\":\"RIOHOLD\",\"jobid\":\"JOB00043\",\"owner\":\"HERC01\",\"type\":\"JOB\",\"class\":\"A\",\"url\":\"http://127.0.0.1:28080/zosmf/restjobs/jobs/RIOHOLD/JOB00043\",\"files-url\":\"http://127.0.0.1:28080/zosmf/restjobs/jobs/RIOHOLD/JOB00043/files\",\"status\":\"ACTIVE\",\"retcode\":null}";
            var fake = new FakeZosmfHandler().Answer(HttpStatusCode.OK, body);
            using ZosmfClient client = Client(fake);

            JobInfo job = await client.SubmitJobAsync("//RIOHOLD JOB (1),CLASS=A,MSGCLASS=A,TYPRUN=HOLD\n//S1 EXEC PGM=IEFBR14\n");

            Assert.Equal("JOB00043", job.JobId);
            Assert.Equal("ACTIVE", job.Status);
            Assert.Null(job.RetCode);
            Assert.False(job.IsDone);
            Assert.Equal("PUT", fake.Seen[0].Method);
            Assert.Equal("/zosmf/restjobs/jobs", fake.Seen[0].PathAndQuery);
            Assert.Equal("text/plain", fake.Seen[0].ContentType);
        }

        [Fact]
        public async Task SubmitAccepts201AsRealZosmfAnswers()
        {
            var fake = new FakeZosmfHandler().Answer(HttpStatusCode.Created, "{\"jobname\":\"A\",\"jobid\":\"JOB00001\",\"status\":\"INPUT\",\"retcode\":null}");
            using ZosmfClient client = Client(fake);

            JobInfo job = await client.SubmitJobAsync("//A JOB\n");

            Assert.Equal("INPUT", job.Status);
        }

        [Fact]
        public async Task JclWithNoJobCardIsABadRequestWithTheServersSentence()
        {
            var fake = new FakeZosmfHandler().Answer(HttpStatusCode.BadRequest, "{\"rc\":8,\"category\":6,\"reason\":4,\"message\":\"No valid JOB card found in submitted JCL\"}");
            using ZosmfClient client = Client(fake);

            ZosmfException e = await Assert.ThrowsAsync<ZosmfException>(() => client.SubmitJobAsync("JUST TEXT\n"));

            Assert.Equal(ZosmfErrorKind.BadRequest, e.Kind);
            Assert.Equal("No valid JOB card found in submitted JCL", e.ServerMessage);
        }

        [Fact]
        public async Task WaitForOutputAsksUntilTheStatusIsOutputEvenWhenActiveCarriesARetcode()
        {
            var fake = new FakeZosmfHandler()
                .Answer(HttpStatusCode.OK, "{\"jobname\":\"RIOBR14\",\"jobid\":\"JOB00045\",\"status\":\"ACTIVE\",\"retcode\":\"CC 0000\"}")
                .Answer(HttpStatusCode.OK, "{\"jobname\":\"RIOBR14\",\"jobid\":\"JOB00045\",\"status\":\"OUTPUT\",\"retcode\":\"CC 0000\"}");
            using ZosmfClient client = Client(fake);
            client.PollInterval = TimeSpan.Zero;

            JobInfo job = await client.WaitForOutputAsync("RIOBR14", "JOB00045", TimeSpan.FromSeconds(30));

            Assert.True(job.IsDone);
            Assert.Equal("CC 0000", job.RetCode);
            Assert.Equal(2, fake.Seen.Count);
            Assert.Equal("/zosmf/restjobs/jobs/RIOBR14/JOB00045", fake.Seen[0].PathAndQuery);
        }

        [Fact]
        public async Task JobListIsABareArrayAndSendsTheFilters()
        {
            var fake = new FakeZosmfHandler().Answer(HttpStatusCode.OK, "[{\"jobname\":\"RTJOB\",\"jobid\":\"JOB00002\",\"owner\":\"HERC01\",\"status\":\"OUTPUT\",\"retcode\":\"ABEND S806\"}]");
            using ZosmfClient client = Client(fake);

            List<JobInfo> jobs = await client.ListJobsAsync("HERC01", "RT*", 2);

            Assert.Single(jobs);
            Assert.Equal("ABEND S806", jobs[0].RetCode);
            Assert.Equal("/zosmf/restjobs/jobs?owner=HERC01&prefix=RT*&max-jobs=2", fake.Seen[0].PathAndQuery);
        }

        [Fact]
        public async Task SpoolFilesReadANullByteCountAndTheRecords()
        {
            // The first entry of the measured answer for a one-step IEFBR14 job, byte for byte.
            const string files = "[{\"recfm\":\"F\",\"records-url\":\"http://127.0.0.1:28080/zosmf/restjobs/jobs/RIOBR14/JOB00045/files/1/records\",\"subsystem\":\"JES2\",\"byte-count\":null,\"lrecl\":80,\"jobid\":\"JOB00045\",\"ddname\":\"JESJCLIN\",\"id\":1,\"record-count\":3,\"class\":\"X\",\"jobname\":\"RIOBR14\",\"stepname\":\"JES2\",\"procstep\":null}]";
            var fake = new FakeZosmfHandler()
                .Answer(HttpStatusCode.OK, files)
                .Answer(HttpStatusCode.OK, "   J O B   L O G\n", "text/plain");
            using ZosmfClient client = Client(fake);

            List<SpoolFileInfo> list = await client.ListSpoolFilesAsync("RIOBR14", "JOB00045");
            string text = await client.ReadSpoolFileAsync("RIOBR14", "JOB00045", list[0].Id);

            Assert.Single(list);
            Assert.Equal("JESJCLIN", list[0].DdName);
            Assert.Null(list[0].ByteCount);
            Assert.Equal(3L, list[0].RecordCount);
            Assert.Equal(80, list[0].Lrecl);
            Assert.Null(list[0].ProcStep);
            Assert.Equal("   J O B   L O G\n", text);
            Assert.Equal("/zosmf/restjobs/jobs/RIOBR14/JOB00045/files/1/records", fake.Seen[1].PathAndQuery);
        }

        [Fact]
        public async Task PurgeReadsTheMeasuredAnswer()
        {
            var fake = new FakeZosmfHandler().Answer(HttpStatusCode.OK, "{\"jobid\":\"JOB00043\",\"message\":\"Request was successful.\",\"original-jobid\":\"JOB00043\",\"jobname\":\"RIOHOLD\",\"owner\":\"HERC01\",\"status\":0}");
            using ZosmfClient client = Client(fake);

            JobFeedback done = await client.PurgeJobAsync("RIOHOLD", "JOB00043");

            Assert.Equal("Request was successful.", done.Message);
            Assert.Equal("HERC01", done.Owner);
            Assert.Equal(0, done.Status);
            Assert.Equal("DELETE", fake.Seen[0].Method);
        }

        [Fact]
        public async Task CancelSendsTheRequestBodyAndOnMvsMf130IsNotFound()
        {
            var fake = new FakeZosmfHandler().Answer(HttpStatusCode.NotFound, "{\"rc\":4,\"category\":6,\"reason\":7,\"message\":\"Not Found\"}");
            using ZosmfClient client = Client(fake);

            ZosmfException e = await Assert.ThrowsAsync<ZosmfException>(() => client.CancelJobAsync("RIOHOLD", "JOB00043"));

            Assert.Equal(ZosmfErrorKind.NotFound, e.Kind);
            Assert.Equal(7, e.Reason);
            Assert.Equal("PUT", fake.Seen[0].Method);
            Assert.Equal("{\"request\":\"cancel\",\"version\":\"2.0\"}", Encoding.ASCII.GetString(fake.Seen[0].Body));
        }
    }
}
