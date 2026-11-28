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
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RetroIO.Protocols.Zosmf
{
    /// <summary>
    /// A client for the z/OSMF REST routes for data sets and JES jobs, as mvsMF on MVS 3.8J answers them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every rule here comes from what the server was measured to answer (RetroTerm repository,
    /// docs/spec/IBM3270/MVSMF.md), and where a rule was taken from mvsMF's own documentation without a
    /// measurement the comment says so.
    /// </para>
    /// <para>
    /// Login: the first request carries Basic credentials (mvsMF refuses even <c>/zosmf/info</c>
    /// without them), every answer sets the <c>LtpaToken2</c> cookie, sometimes twice in one answer, and
    /// from then on the client sends the cookie instead of the password. If the server refuses the
    /// cookie (expired or logged out), the request is sent once more with Basic credentials.
    /// </para>
    /// <para>
    /// The client keeps the cookie itself and never uses a shared cookie container, so two clients for
    /// two users never mix their logins.
    /// </para>
    /// <para>
    /// Not safe for use from several threads at once: the token field is plain state.
    /// </para>
    /// </remarks>
    public sealed class ZosmfClient : IDisposable
    {
        /// <summary>
        /// The cookie name z/OSMF and mvsMF use for the login token.
        /// </summary>
        public const string TokenCookieName = "LtpaToken2";

        // What a cookie is set to when the server ends it (measured on logout:
        // "Set-Cookie: LtpaToken2=deleted; ...; expires=Thu, 01 Jan 1970 00:00:00 GMT").
        private const string DeletedTokenValue = "deleted";

        private readonly HttpClient _http;
        private readonly string _basic;
        private string? _token;

        /// <summary>
        /// Initializes a new instance of the <see cref="ZosmfClient"/> class.
        /// </summary>
        /// <param name="baseAddress">
        /// The server, for example <c>http://127.0.0.1:8080/</c>. The routes are added under it
        /// (<c>zosmf/...</c>).
        /// </param>
        /// <param name="user">
        /// The user id.
        /// </param>
        /// <param name="password">
        /// The password. It is kept in memory only to log in again when the token is refused.
        /// </param>
        /// <param name="handler">
        /// The HTTP handler to send through, or null for a new one with cookies turned off. A test passes a
        /// fake handler here.
        /// </param>
        /// <param name="timeout">
        /// The time one request may take, or null for 100 seconds.
        /// </param>
        public ZosmfClient(Uri baseAddress, string user, string password, HttpMessageHandler? handler = null, TimeSpan? timeout = null)
        {
            ArgumentNullException.ThrowIfNull(baseAddress);
            ArgumentNullException.ThrowIfNull(user);
            ArgumentNullException.ThrowIfNull(password);
            string text = baseAddress.ToString();
            Uri root = text.EndsWith('/') ? baseAddress : new Uri(text + "/");
            _http = new HttpClient(handler ?? NewHandler(), disposeHandler: handler == null)
            {
                BaseAddress = root,
                Timeout = timeout ?? TimeSpan.FromSeconds(100),
            };
            _basic = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + password));
        }

        /// <summary>
        /// Gets the login token the client holds (the <c>LtpaToken2</c> cookie value), or null when it holds
        /// none and the next request will send Basic credentials.
        /// </summary>
        public string? Token => _token;

        /// <summary>
        /// Gets or sets the time between two status requests in <see cref="WaitForOutputAsync"/>.
        /// </summary>
        public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(500);

        /// <summary>
        /// Asks an address whether z/OSMF or mvsMF is there, without a login.
        /// </summary>
        /// <remarks>
        /// mvsMF answers <c>GET /zosmf/info</c> with no login as 401 with
        /// <c>WWW-Authenticate: Basic realm="TK5R"</c> and an empty body (measured); real z/OSMF answers it
        /// with 200. Both mean "it is here". Anything else that answers is <see cref="ZosmfPresence.NotZosmf"/>,
        /// and nothing answering before <paramref name="timeout"/> is <see cref="ZosmfPresence.NoAnswer"/>.
        /// </remarks>
        /// <param name="baseAddress">
        /// The server address.
        /// </param>
        /// <param name="timeout">
        /// How long to wait for the answer.
        /// </param>
        /// <param name="handler">
        /// The HTTP handler, or null for a new one. A handler passed in is not disposed.
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the probe; a cancel by the caller throws, a timeout does not.
        /// </param>
        /// <returns>
        /// What was found.
        /// </returns>
        public static async Task<ZosmfDiscovery> DiscoverAsync(Uri baseAddress, TimeSpan timeout, HttpMessageHandler? handler = null, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(baseAddress);
            using var http = new HttpClient(handler ?? NewHandler(), disposeHandler: handler == null) { Timeout = Timeout.InfiniteTimeSpan };
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);
            string text = baseAddress.ToString();
            var url = new Uri((text.EndsWith('/') ? text : text + "/") + "zosmf/info");
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                using HttpResponseMessage response = await http.SendAsync(request, limit.Token).ConfigureAwait(false);
                string body = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    AuthenticationHeaderValue[] challenges = ToArray(response.Headers.WwwAuthenticate);
                    for (int i = 0; i < challenges.Length; i++)
                    {
                        if (string.Equals(challenges[i].Scheme, "Basic", StringComparison.OrdinalIgnoreCase))
                        {
                            return new ZosmfDiscovery { Presence = ZosmfPresence.LoginRequired, Realm = RealmOf(challenges[i].Parameter) };
                        }
                    }

                    return new ZosmfDiscovery { Presence = ZosmfPresence.NotZosmf };
                }

                if (response.StatusCode == HttpStatusCode.OK && TryParseInfo(body, out ZosmfInfo? info))
                {
                    return new ZosmfDiscovery { Presence = ZosmfPresence.Found, Info = info };
                }

                return new ZosmfDiscovery { Presence = ZosmfPresence.NotZosmf };
            }
            catch (HttpRequestException)
            {
                // Refused, reset or not a HTTP server at all: nobody answered as HTTP.
                return new ZosmfDiscovery { Presence = ZosmfPresence.NoAnswer };
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Our own deadline, not the caller's cancel.
                return new ZosmfDiscovery { Presence = ZosmfPresence.NoAnswer };
            }
        }

        /// <summary>
        /// Splits a binary read into its records. A binary read of a fixed-record data set is the raw
        /// EBCDIC records back to back with no line ends (measured: 2480 bytes for 31 records of 80), so
        /// the record length from the data set list is what cuts them.
        /// </summary>
        /// <param name="data">
        /// The bytes from <see cref="ReadBinaryAsync"/>.
        /// </param>
        /// <param name="lrecl">
        /// The record length.
        /// </param>
        /// <returns>
        /// The records. A last record shorter than <paramref name="lrecl"/> is returned as it is.
        /// </returns>
        public static byte[][] SplitRecords(ReadOnlySpan<byte> data, int lrecl)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lrecl, 0);
            int count = (data.Length + lrecl - 1) / lrecl;
            var records = new byte[count][];
            for (int i = 0; i < count; i++)
            {
                int start = i * lrecl;
                int length = Math.Min(lrecl, data.Length - start);
                records[i] = data.Slice(start, length).ToArray();
            }

            return records;
        }

        /// <summary>
        /// Logs in with <c>POST /zosmf/services/authenticate</c> and keeps the token. Measured answer: 200,
        /// <c>{"returnCode":0,"reasonCode":0,"message":"Success."}</c> and a fresh <c>LtpaToken2</c>.
        /// </summary>
        /// <param name="cancellationToken">
        /// Cancels the request.
        /// </param>
        /// <returns>
        /// The token.
        /// </returns>
        public async Task<string> LoginAsync(CancellationToken cancellationToken = default)
        {
            _token = null;
            using HttpResponseMessage response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, "zosmf/services/authenticate"), "Logging in", cancellationToken).ConfigureAwait(false);
            if (_token == null)
            {
                throw Unexpected("Logging in", "the server said yes but sent no " + TokenCookieName + " cookie.");
            }

            return _token;
        }

        /// <summary>
        /// Logs out with <c>DELETE /zosmf/services/authenticate</c>, sending the token only, and forgets it.
        /// Measured: 204 and the cookie set to <c>deleted</c>; the token is refused afterwards. With no token
        /// held nothing is sent.
        /// </summary>
        /// <param name="cancellationToken">
        /// Cancels the request.
        /// </param>
        /// <returns>
        /// A task that completes when the server has answered.
        /// </returns>
        public async Task LogoutAsync(CancellationToken cancellationToken = default)
        {
            string? token = _token;
            if (token == null)
            {
                return;
            }

            // Never with Basic, and never retried: a logout is about this token alone.
            using var request = new HttpRequestMessage(HttpMethod.Delete, "zosmf/services/authenticate");
            request.Headers.Add("Cookie", TokenCookieName + "=" + token);
            AddCommonHeaders(request);
            using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            _token = null;
            if (!response.IsSuccessStatusCode)
            {
                string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                throw ZosmfException.FromAnswer(response.StatusCode, body, "Logging out");
            }
        }

        /// <summary>
        /// Reads <c>GET /zosmf/info</c>.
        /// </summary>
        /// <param name="cancellationToken">
        /// Cancels the request.
        /// </param>
        /// <returns>
        /// The info.
        /// </returns>
        public async Task<ZosmfInfo> GetInfoAsync(CancellationToken cancellationToken = default)
        {
            const string what = "Reading the server information";
            using JsonDocument json = await GetJsonAsync("zosmf/info", null, what, cancellationToken).ConfigureAwait(false);
            return ZosmfJson.Info(json.RootElement);
        }

        /// <summary>
        /// Reads one page of <c>GET /zosmf/restfiles/ds?dslevel=...</c>.
        /// </summary>
        /// <param name="pattern">
        /// The name pattern, for example <c>HERC01</c> or <c>SYS1.P*</c>.
        /// </param>
        /// <param name="maxItems">
        /// The page size sent as <c>X-IBM-Max-Items</c>, or 0 for everything in one answer.
        /// </param>
        /// <param name="start">
        /// The name to start at, or null. The server includes the start name itself (measured).
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the request.
        /// </param>
        /// <returns>
        /// The page.
        /// </returns>
        public async Task<ZosmfPage<DataSetInfo>> ListDataSetsPageAsync(string pattern, int maxItems, string? start = null, CancellationToken cancellationToken = default)
        {
            CheckName(pattern, true, nameof(pattern));
            string path = "zosmf/restfiles/ds?dslevel=" + Escape(pattern);
            if (start != null)
            {
                CheckName(start, false, nameof(start));
                path += "&start=" + Escape(start);
            }

            using JsonDocument json = await GetJsonAsync(path, maxItems, "Listing data sets " + pattern, cancellationToken).ConfigureAwait(false);
            return ZosmfJson.Page(json.RootElement, ZosmfJson.DataSet);
        }

        /// <summary>
        /// Lists every data set matching a pattern, page by page until the server stops saying
        /// <c>moreRows</c>.
        /// </summary>
        /// <param name="pattern">
        /// The name pattern.
        /// </param>
        /// <param name="pageSize">
        /// The page size, at least 2: the next page starts AT the last name of the one before (the
        /// server includes the start name), so a page of 1 would never move on.
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the listing.
        /// </param>
        /// <returns>
        /// All the data sets, in the server's order.
        /// </returns>
        public Task<List<DataSetInfo>> ListDataSetsAsync(string pattern, int pageSize = 500, CancellationToken cancellationToken = default)
        {
            return PageAllAsync(
                (start, ct) => ListDataSetsPageAsync(pattern, pageSize, start, ct),
                static d => d.Name,
                pageSize,
                cancellationToken);
        }

        /// <summary>
        /// Reads one page of <c>GET /zosmf/restfiles/ds/{name}/member</c>. Names only: measured, even with
        /// <c>X-IBM-Attributes: base</c>.
        /// </summary>
        /// <param name="dataSet">
        /// The partitioned data set.
        /// </param>
        /// <param name="maxItems">
        /// The page size, or 0 for everything.
        /// </param>
        /// <param name="start">
        /// The member to start at, or null; included in the answer (measured).
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the request.
        /// </param>
        /// <returns>
        /// The page of member names.
        /// </returns>
        public async Task<ZosmfPage<string>> ListMembersPageAsync(string dataSet, int maxItems, string? start = null, CancellationToken cancellationToken = default)
        {
            CheckName(dataSet, false, nameof(dataSet));
            string path = "zosmf/restfiles/ds/" + Escape(dataSet) + "/member";
            if (start != null)
            {
                CheckName(start, false, nameof(start));
                path += "?start=" + Escape(start);
            }

            using JsonDocument json = await GetJsonAsync(path, maxItems, "Listing the members of " + dataSet, cancellationToken).ConfigureAwait(false);
            return ZosmfJson.Page(json.RootElement, static e => ZosmfJson.Text(e, "member"));
        }

        /// <summary>
        /// Lists every member of a partitioned data set, page by page.
        /// </summary>
        /// <param name="dataSet">
        /// The partitioned data set.
        /// </param>
        /// <param name="pageSize">
        /// The page size, at least 2 (see <see cref="ListDataSetsAsync"/>).
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the listing.
        /// </param>
        /// <returns>
        /// The member names.
        /// </returns>
        public Task<List<string>> ListMembersAsync(string dataSet, int pageSize = 500, CancellationToken cancellationToken = default)
        {
            return PageAllAsync(
                (start, ct) => ListMembersPageAsync(dataSet, pageSize, start, ct),
                static m => m,
                pageSize,
                cancellationToken);
        }

        /// <summary>
        /// Reads a data set or member as text. Measured: ASCII lines ending in LF with trailing blanks
        /// removed.
        /// </summary>
        /// <param name="dataSet">
        /// The data set.
        /// </param>
        /// <param name="member">
        /// The member, or null for a sequential data set.
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the request.
        /// </param>
        /// <returns>
        /// The text.
        /// </returns>
        public async Task<string> ReadTextAsync(string dataSet, string? member = null, CancellationToken cancellationToken = default)
        {
            string path = DataSetPath(dataSet, member);
            string what = "Reading " + Display(dataSet, member);
            using HttpResponseMessage response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, path), what, cancellationToken).ConfigureAwait(false);
            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Reads a data set or member as raw bytes (<c>X-IBM-Data-Type: binary</c>): EBCDIC records back to
        /// back with no line ends (measured). Cut them with <see cref="SplitRecords"/>.
        /// </summary>
        /// <param name="dataSet">
        /// The data set.
        /// </param>
        /// <param name="member">
        /// The member, or null.
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the request.
        /// </param>
        /// <returns>
        /// The bytes.
        /// </returns>
        public async Task<byte[]> ReadBinaryAsync(string dataSet, string? member = null, CancellationToken cancellationToken = default)
        {
            string path = DataSetPath(dataSet, member);
            string what = "Reading " + Display(dataSet, member);
            using HttpResponseMessage response = await SendAsync(
                () =>
                {
                    var request = new HttpRequestMessage(HttpMethod.Get, path);
                    request.Headers.Add("X-IBM-Data-Type", "binary");
                    return request;
                },
                what,
                cancellationToken).ConfigureAwait(false);
            return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Writes text to a data set or member with <c>PUT</c>; the server turns it into EBCDIC records,
        /// one per line. Measured: 204; a line ends at LF or CRLF; a member that does not exist is
        /// created; a sequential write to a partitioned data set is 400 reason 1.
        /// </summary>
        /// <param name="dataSet">
        /// The data set.
        /// </param>
        /// <param name="member">
        /// The member, or null for a sequential data set.
        /// </param>
        /// <param name="text">
        /// The text. Only ASCII is accepted: that is all that was measured, and the server's translation
        /// of anything else is not known here, so other characters are refused rather than sent.
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the request.
        /// </param>
        /// <returns>
        /// A task that completes when the server has stored the data.
        /// </returns>
        public async Task WriteTextAsync(string dataSet, string? member, string text, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(text);
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] > 0x7F)
                {
                    throw new ArgumentException("Only ASCII text can be written; character " + i + " is U+" + ((int)text[i]).ToString("X4") + ".", nameof(text));
                }
            }

            byte[] body = Encoding.ASCII.GetBytes(text);
            await WriteAsync(dataSet, member, body, "text/plain", null, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Writes raw bytes to a data set or member (<c>X-IBM-Data-Type: binary</c>); the server cuts them
        /// into records of the data set's record length. Measured: 45 bytes to a data set of 20-byte
        /// records read back as 60 bytes, the last record filled with X'00'.
        /// </summary>
        /// <param name="dataSet">
        /// The data set.
        /// </param>
        /// <param name="member">
        /// The member, or null.
        /// </param>
        /// <param name="data">
        /// The bytes, normally EBCDIC.
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the request.
        /// </param>
        /// <returns>
        /// A task that completes when the server has stored the data.
        /// </returns>
        public Task WriteBinaryAsync(string dataSet, string? member, byte[] data, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(data);
            return WriteAsync(dataSet, member, data, "application/octet-stream", "binary", cancellationToken);
        }

        /// <summary>
        /// Creates a data set with <c>POST /zosmf/restfiles/ds/{name}</c>. Measured: 201 with an empty body;
        /// a name that already exists answers 500, rc 900, category 8, reason 7, "Dynamic allocation Error".
        /// </summary>
        /// <param name="dataSet">
        /// The new data set's name.
        /// </param>
        /// <param name="allocation">
        /// Its format and space.
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the request.
        /// </param>
        /// <returns>
        /// A task that completes when the data set exists.
        /// </returns>
        public async Task CreateDataSetAsync(string dataSet, DataSetAllocation allocation, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(allocation);
            string path = DataSetPath(dataSet, null);
            byte[] body = AllocationJson(allocation);
            using HttpResponseMessage response = await SendAsync(
                () => new HttpRequestMessage(HttpMethod.Post, path) { Content = Body(body, "application/json") },
                "Creating " + dataSet,
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Deletes a data set, or one member of a partitioned data set. Measured: 204; a second delete is
        /// 404 (data set: reason 4, member: reason 5).
        /// </summary>
        /// <param name="dataSet">
        /// The data set.
        /// </param>
        /// <param name="member">
        /// The member, or null to delete the whole data set.
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the request.
        /// </param>
        /// <returns>
        /// A task that completes when it is gone.
        /// </returns>
        public async Task DeleteAsync(string dataSet, string? member = null, CancellationToken cancellationToken = default)
        {
            string path = DataSetPath(dataSet, member);
            using HttpResponseMessage response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Delete, path), "Deleting " + Display(dataSet, member), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Lists jobs with <c>GET /zosmf/restjobs/jobs</c>. The answer is a bare JSON array (measured).
        /// </summary>
        /// <param name="owner">
        /// One user id or <c>*</c>, or null for the server's default (the logged-in user).
        /// </param>
        /// <param name="prefix">
        /// A job name prefix such as <c>RT*</c>, or null.
        /// </param>
        /// <param name="maxJobs">
        /// The most jobs to return, or 0 for the server's default.
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the request.
        /// </param>
        /// <returns>
        /// The jobs.
        /// </returns>
        public async Task<List<JobInfo>> ListJobsAsync(string? owner = null, string? prefix = null, int maxJobs = 0, CancellationToken cancellationToken = default)
        {
            var query = new StringBuilder("zosmf/restjobs/jobs");
            char separator = '?';
            if (owner != null)
            {
                // Sent as typed, like the measured owner=* and prefix=RT* (a %2A was not measured).
                CheckName(owner, true, nameof(owner));
                query.Append(separator).Append("owner=").Append(Escape(owner));
                separator = '&';
            }

            if (prefix != null)
            {
                CheckName(prefix, true, nameof(prefix));
                query.Append(separator).Append("prefix=").Append(Escape(prefix));
                separator = '&';
            }

            if (maxJobs > 0)
            {
                query.Append(separator).Append("max-jobs=").Append(maxJobs);
            }

            using JsonDocument json = await GetJsonAsync(query.ToString(), null, "Listing jobs", cancellationToken).ConfigureAwait(false);
            return JobArray(json.RootElement, "Listing jobs");
        }

        /// <summary>
        /// Submits JCL with <c>PUT /zosmf/restjobs/jobs</c>. Measured: 200 (real z/OSMF: 201, both
        /// accepted) with <c>Connection: close</c>, the job object as the body; text with no job card is
        /// 400 "No valid JOB card found in submitted JCL".
        /// </summary>
        /// <param name="jcl">
        /// The JCL, lines ending in LF. ASCII only, as for <see cref="WriteTextAsync"/>.
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the request.
        /// </param>
        /// <returns>
        /// The job as the server first reports it; it may still say <c>ACTIVE</c>.
        /// </returns>
        public async Task<JobInfo> SubmitJobAsync(string jcl, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(jcl);
            byte[] body = Encoding.ASCII.GetBytes(jcl);
            using HttpResponseMessage response = await SendAsync(
                () => new HttpRequestMessage(HttpMethod.Put, "zosmf/restjobs/jobs") { Content = Body(body, "text/plain") },
                "Submitting the job",
                cancellationToken).ConfigureAwait(false);
            using JsonDocument json = await ReadJsonAsync(response, "Submitting the job", cancellationToken).ConfigureAwait(false);
            return ZosmfJson.Job(json.RootElement);
        }

        /// <summary>
        /// Reads one job's status with <c>GET /zosmf/restjobs/jobs/{name}/{id}</c>. A missing job is 404,
        /// rc 4, reason 2 (measured).
        /// </summary>
        /// <param name="jobName">
        /// The job name.
        /// </param>
        /// <param name="jobId">
        /// The job id, upper case.
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the request.
        /// </param>
        /// <returns>
        /// The job.
        /// </returns>
        public async Task<JobInfo> GetJobAsync(string jobName, string jobId, CancellationToken cancellationToken = default)
        {
            using JsonDocument json = await GetJsonAsync(JobPath(jobName, jobId), null, "Reading job " + jobName + "(" + jobId + ")", cancellationToken).ConfigureAwait(false);
            return ZosmfJson.Job(json.RootElement);
        }

        /// <summary>
        /// Asks for a job's status every <see cref="PollInterval"/> until it is <c>OUTPUT</c>. A first answer
        /// can say <c>ACTIVE</c> while already carrying a return code (measured), so the status is what
        /// counts.
        /// </summary>
        /// <param name="jobName">
        /// The job name.
        /// </param>
        /// <param name="jobId">
        /// The job id.
        /// </param>
        /// <param name="timeout">
        /// How long to keep asking.
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the wait.
        /// </param>
        /// <returns>
        /// The finished job.
        /// </returns>
        /// <exception cref="TimeoutException">
        /// The job was not on the output queue in time.
        /// </exception>
        public async Task<JobInfo> WaitForOutputAsync(string jobName, string jobId, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
            while (true)
            {
                JobInfo job = await GetJobAsync(jobName, jobId, cancellationToken).ConfigureAwait(false);
                if (job.IsDone)
                {
                    return job;
                }

                if (Environment.TickCount64 >= deadline)
                {
                    throw new TimeoutException("Job " + jobName + "(" + jobId + ") was still " + job.Status + " after " + timeout.TotalSeconds + " seconds.");
                }

                await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Lists a job's spool files with <c>GET .../jobs/{name}/{id}/files</c>.
        /// </summary>
        /// <param name="jobName">
        /// The job name.
        /// </param>
        /// <param name="jobId">
        /// The job id.
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the request.
        /// </param>
        /// <returns>
        /// The spool files.
        /// </returns>
        public async Task<List<SpoolFileInfo>> ListSpoolFilesAsync(string jobName, string jobId, CancellationToken cancellationToken = default)
        {
            string what = "Listing the output of " + jobName + "(" + jobId + ")";
            using JsonDocument json = await GetJsonAsync(JobPath(jobName, jobId) + "/files", null, what, cancellationToken).ConfigureAwait(false);
            JsonElement root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Array)
            {
                throw Unexpected(what, "the answer was not a list.");
            }

            int count = root.GetArrayLength();
            var files = new List<SpoolFileInfo>(count);
            for (int i = 0; i < count; i++)
            {
                files.Add(ZosmfJson.SpoolFile(root[i]));
            }

            return files;
        }

        /// <summary>
        /// Reads one spool file as text with <c>GET .../files/{id}/records</c>.
        /// </summary>
        /// <param name="jobName">
        /// The job name.
        /// </param>
        /// <param name="jobId">
        /// The job id.
        /// </param>
        /// <param name="fileId">
        /// The spool file's <see cref="SpoolFileInfo.Id"/>.
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the request.
        /// </param>
        /// <returns>
        /// The text.
        /// </returns>
        public async Task<string> ReadSpoolFileAsync(string jobName, string jobId, int fileId, CancellationToken cancellationToken = default)
        {
            string path = JobPath(jobName, jobId) + "/files/" + fileId + "/records";
            using HttpResponseMessage response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, path), "Reading the output of " + jobName + "(" + jobId + ")", cancellationToken).ConfigureAwait(false);
            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Cancels a job with <c>PUT .../jobs/{name}/{id}</c> and <c>{"request":"cancel","version":"2.0"}</c>
        /// (mvsMF docs/endpoints/jobs/cancel.md, mvsMF 1.4.0 and later). Measured on mvsMF 1.3.0: the route
        /// does not exist there, and the answer is 404, rc 4, category 6, reason 7, "Not Found", which this
        /// method throws as <see cref="ZosmfErrorKind.NotFound"/>.
        /// </summary>
        /// <param name="jobName">
        /// The job name.
        /// </param>
        /// <param name="jobId">
        /// The job id.
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the request.
        /// </param>
        /// <returns>
        /// The server's answer.
        /// </returns>
        public async Task<JobFeedback> CancelJobAsync(string jobName, string jobId, CancellationToken cancellationToken = default)
        {
            string path = JobPath(jobName, jobId);
            byte[] body = Encoding.ASCII.GetBytes("{\"request\":\"cancel\",\"version\":\"2.0\"}");
            string what = "Cancelling job " + jobName + "(" + jobId + ")";
            using HttpResponseMessage response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Put, path) { Content = Body(body, "application/json") }, what, cancellationToken).ConfigureAwait(false);
            using JsonDocument json = await ReadJsonAsync(response, what, cancellationToken).ConfigureAwait(false);
            return ZosmfJson.Feedback(json.RootElement);
        }

        /// <summary>
        /// Purges a job and its output with <c>DELETE .../jobs/{name}/{id}</c>. Measured: 200,
        /// <c>{"jobid":"JOB00043","message":"Request was successful.",...,"status":0}</c>; a second purge is
        /// 404 reason 2. Works on a held job that never ran (measured).
        /// </summary>
        /// <param name="jobName">
        /// The job name.
        /// </param>
        /// <param name="jobId">
        /// The job id.
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the request.
        /// </param>
        /// <returns>
        /// The server's answer.
        /// </returns>
        public async Task<JobFeedback> PurgeJobAsync(string jobName, string jobId, CancellationToken cancellationToken = default)
        {
            string path = JobPath(jobName, jobId);
            string what = "Purging job " + jobName + "(" + jobId + ")";
            using HttpResponseMessage response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Delete, path), what, cancellationToken).ConfigureAwait(false);
            using JsonDocument json = await ReadJsonAsync(response, what, cancellationToken).ConfigureAwait(false);
            return ZosmfJson.Feedback(json.RootElement);
        }

        /// <summary>
        /// Releases the HTTP client. Does not log out; call <see cref="LogoutAsync"/> first for that.
        /// </summary>
        public void Dispose()
        {
            _http.Dispose();
        }

        /// <summary>
        /// Takes the <c>LtpaToken2</c> value out of the answer's <c>Set-Cookie</c> headers. Measured: an
        /// answer can carry two identical ones; they are the same token. <c>deleted</c> means the server
        /// ended it.
        /// </summary>
        /// <param name="response">
        /// The answer.
        /// </param>
        /// <param name="current">
        /// The token held before.
        /// </param>
        /// <returns>
        /// The token to hold now.
        /// </returns>
        internal static string? TokenFrom(HttpResponseMessage response, string? current)
        {
            if (!response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? values))
            {
                return current;
            }

            string[] cookies = values as string[] ?? new List<string>(values).ToArray();
            string? token = current;
            string prefix = TokenCookieName + "=";
            for (int i = 0; i < cookies.Length; i++)
            {
                string cookie = cookies[i].TrimStart();
                if (!cookie.StartsWith(prefix, StringComparison.Ordinal))
                {
                    continue;
                }

                int end = cookie.IndexOf(';');
                string value = end < 0 ? cookie.Substring(prefix.Length) : cookie.Substring(prefix.Length, end - prefix.Length);
                token = value == DeletedTokenValue || value.Length == 0 ? null : value;
            }

            return token;
        }

        private static SocketsHttpHandler NewHandler()
        {
            // Cookies off: the client keeps its one token itself (see the class remarks).
            return new SocketsHttpHandler { UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10) };
        }

        private static string RealmOf(string? parameter)
        {
            // realm="TK5R" (measured).
            if (parameter == null)
            {
                return string.Empty;
            }

            int at = parameter.IndexOf("realm=", StringComparison.OrdinalIgnoreCase);
            if (at < 0)
            {
                return string.Empty;
            }

            string rest = parameter.Substring(at + 6).Trim();
            if (rest.StartsWith('"'))
            {
                int close = rest.IndexOf('"', 1);
                return close < 0 ? rest.Substring(1) : rest.Substring(1, close - 1);
            }

            int comma = rest.IndexOf(',');
            return comma < 0 ? rest : rest.Substring(0, comma);
        }

        private static AuthenticationHeaderValue[] ToArray(HttpHeaderValueCollection<AuthenticationHeaderValue> values)
        {
            var list = new List<AuthenticationHeaderValue>(values.Count);
            using IEnumerator<AuthenticationHeaderValue> e = values.GetEnumerator();
            while (e.MoveNext())
            {
                list.Add(e.Current);
            }

            return list.ToArray();
        }

        private static bool TryParseInfo(string body, out ZosmfInfo? info)
        {
            info = null;
            string trimmed = body.TrimStart();
            if (trimmed.Length == 0 || trimmed[0] != '{')
            {
                return false;
            }

            try
            {
                using JsonDocument json = JsonDocument.Parse(body);
                if (!json.RootElement.TryGetProperty("zosmf_version", out _) && !json.RootElement.TryGetProperty("api_version", out _))
                {
                    return false;
                }

                info = ZosmfJson.Info(json.RootElement);
                return true;
            }
            catch (JsonException)
            {
                // A 200 that is not JSON is some other web server: the caller is told NotZosmf.
                return false;
            }
        }

        /// <summary>
        /// Checks a data set name, member name or pattern before it goes into a URL: MVS names are
        /// letters, digits, the national characters <c>@ # $</c>, dots and hyphens, and a pattern may add
        /// <c>*</c> and <c>%</c>. Anything else is refused here rather than sent.
        /// </summary>
        private static void CheckName(string name, bool pattern, string parameter)
        {
            ArgumentException.ThrowIfNullOrEmpty(name, parameter);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') ||
                          c == '@' || c == '#' || c == '$' || c == '.' || c == '-' ||
                          (pattern && (c == '*' || c == '%'));
                if (!ok)
                {
                    throw new ArgumentException("'" + name + "' is not a valid MVS name: character '" + c + "' is not allowed.", parameter);
                }
            }
        }

        /// <summary>
        /// Puts a checked name into a URL. Only <c>#</c> needs escaping (it would start a URL fragment);
        /// how mvsMF reads <c>%23</c> was NOT measured, and <c>%</c> in a pattern is sent as <c>%25</c>.
        /// </summary>
        private static string Escape(string name)
        {
            return name.Replace("%", "%25", StringComparison.Ordinal).Replace("#", "%23", StringComparison.Ordinal);
        }

        private static string DataSetPath(string dataSet, string? member)
        {
            CheckName(dataSet, false, nameof(dataSet));
            if (member == null)
            {
                return "zosmf/restfiles/ds/" + Escape(dataSet);
            }

            CheckName(member, false, nameof(member));
            return "zosmf/restfiles/ds/" + Escape(dataSet) + "(" + Escape(member) + ")";
        }

        private static string Display(string dataSet, string? member)
        {
            return member == null ? dataSet : dataSet + "(" + member + ")";
        }

        private static string JobPath(string jobName, string jobId)
        {
            CheckName(jobName, false, nameof(jobName));
            CheckName(jobId, false, nameof(jobId));
            return "zosmf/restjobs/jobs/" + Escape(jobName) + "/" + Escape(jobId);
        }

        private static ByteArrayContent Body(byte[] bytes, string mediaType)
        {
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
            return content;
        }

        private static byte[] AllocationJson(DataSetAllocation a)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("dsorg", a.Dsorg);
                writer.WriteString("recfm", a.Recfm);
                writer.WriteNumber("lrecl", a.Lrecl);
                writer.WriteNumber("blksize", a.BlockSize);
                writer.WriteNumber("primary", a.Primary);
                writer.WriteNumber("secondary", a.Secondary);
                writer.WriteNumber("dirblk", a.DirectoryBlocks);
                writer.WriteString("alcunit", a.AllocationUnit);
                writer.WriteEndObject();
            }

            return stream.ToArray();
        }

        private static ZosmfException Unexpected(string what, string detail)
        {
            return new ZosmfException(ZosmfErrorKind.UnexpectedAnswer, 0, what + " failed: " + detail, string.Empty, -1, -1, -1, string.Empty);
        }

        private static void AddCommonHeaders(HttpRequestMessage request)
        {
            // Real z/OSMF refuses a request without this header; mvsMF's docs send it in their curl
            // examples. Its value is not checked by z/OSMF.
            request.Headers.Add("X-CSRF-ZOSMF-HEADER", "true");
        }

        private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, string what, CancellationToken cancellationToken)
        {
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return JsonDocument.Parse(body);
            }
            catch (JsonException)
            {
                throw new ZosmfException(ZosmfErrorKind.UnexpectedAnswer, (int)response.StatusCode, what + " failed: the answer was not JSON.", string.Empty, -1, -1, -1, body);
            }
        }

        private static List<JobInfo> JobArray(JsonElement root, string what)
        {
            if (root.ValueKind != JsonValueKind.Array)
            {
                throw Unexpected(what, "the answer was not a list.");
            }

            int count = root.GetArrayLength();
            var jobs = new List<JobInfo>(count);
            for (int i = 0; i < count; i++)
            {
                jobs.Add(ZosmfJson.Job(root[i]));
            }

            return jobs;
        }

        private static async Task<List<T>> PageAllAsync<T>(Func<string?, CancellationToken, Task<ZosmfPage<T>>> page, Func<T, string> nameOf, int pageSize, CancellationToken cancellationToken)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 2);
            var all = new List<T>();
            string? start = null;
            while (true)
            {
                ZosmfPage<T> got = await page(start, cancellationToken).ConfigureAwait(false);
                IReadOnlyList<T> items = got.Items;
                for (int i = 0; i < items.Count; i++)
                {
                    // The start name comes back as the first row of the next page (measured); skip it.
                    if (i == 0 && start != null && nameOf(items[0]) == start)
                    {
                        continue;
                    }

                    all.Add(items[i]);
                }

                if (!got.MoreRows || items.Count == 0)
                {
                    return all;
                }

                string next = nameOf(items[items.Count - 1]);
                if (next == start)
                {
                    throw Unexpected("Listing", "the server said there was more but sent nothing new after " + start + ".");
                }

                start = next;
            }
        }

        private async Task WriteAsync(string dataSet, string? member, byte[] body, string mediaType, string? dataType, CancellationToken cancellationToken)
        {
            string path = DataSetPath(dataSet, member);
            using HttpResponseMessage response = await SendAsync(
                () =>
                {
                    var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = Body(body, mediaType) };
                    if (dataType != null)
                    {
                        request.Headers.Add("X-IBM-Data-Type", dataType);
                    }

                    return request;
                },
                "Writing " + Display(dataSet, member),
                cancellationToken).ConfigureAwait(false);
        }

        private async Task<JsonDocument> GetJsonAsync(string path, int? maxItems, string what, CancellationToken cancellationToken)
        {
            using HttpResponseMessage response = await SendAsync(
                () =>
                {
                    var request = new HttpRequestMessage(HttpMethod.Get, path);
                    if (maxItems is > 0)
                    {
                        request.Headers.Add("X-IBM-Max-Items", maxItems.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }

                    return request;
                },
                what,
                cancellationToken).ConfigureAwait(false);
            return await ReadJsonAsync(response, what, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Sends a request with the token when one is held, else with Basic credentials; takes any new
        /// token from the answer; and when a token is refused, forgets it and sends once more with Basic.
        /// An error answer is thrown as <see cref="ZosmfException"/>.
        /// </summary>
        private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> make, string what, CancellationToken cancellationToken)
        {
            for (int attempt = 0; ; attempt++)
            {
                using HttpRequestMessage request = make();
                AddCommonHeaders(request);
                bool usedToken = _token != null;
                if (usedToken)
                {
                    request.Headers.Add("Cookie", TokenCookieName + "=" + _token);
                }
                else
                {
                    request.Headers.TryAddWithoutValidation("Authorization", _basic);
                }

                HttpResponseMessage response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                _token = TokenFrom(response, _token);
                if (response.IsSuccessStatusCode)
                {
                    return response;
                }

                if (response.StatusCode == HttpStatusCode.Unauthorized && usedToken && attempt == 0)
                {
                    // The token ran out or was logged out: log in again with the password.
                    response.Dispose();
                    _token = null;
                    continue;
                }

                string body;
                using (response)
                {
                    body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                }

                throw ZosmfException.FromAnswer(response.StatusCode, body, what);
            }
        }
    }
}
