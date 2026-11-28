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
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RetroIO.Protocols.Zosmf.Tests
{
    /// <summary>
    /// One request the fake handler saw, copied before the client disposes it.
    /// </summary>
    internal sealed class SeenRequest
    {
        public string Method { get; init; } = string.Empty;

        public string PathAndQuery { get; init; } = string.Empty;

        public Dictionary<string, string> Headers { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public byte[] Body { get; init; } = Array.Empty<byte>();

        public string? ContentType { get; init; }

        public string? Header(string name)
        {
            return Headers.TryGetValue(name, out string? v) ? v : null;
        }
    }

    /// <summary>
    /// A fake HTTP server: answers requests from a queue of canned answers, in order, and records what
    /// it was sent. The answers in the tests are copied from the measured ones in MVSMF.md.
    /// </summary>
    internal sealed class FakeZosmfHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpResponseMessage>> _answers = new Queue<Func<HttpResponseMessage>>();

        public List<SeenRequest> Seen { get; } = new List<SeenRequest>();

        /// <summary>
        /// The measured cookie line (MVSMF.md "Measured: login").
        /// </summary>
        public static string Cookie(string token)
        {
            return "LtpaToken2=" + token + "; Path=/; HttpOnly; SameSite=Strict";
        }

        public FakeZosmfHandler Answer(HttpStatusCode status, string body, string contentType = "application/json", params string[] setCookies)
        {
            return AnswerBytes(status, Encoding.ASCII.GetBytes(body), contentType, setCookies);
        }

        public FakeZosmfHandler AnswerBytes(HttpStatusCode status, byte[] body, string contentType, params string[] setCookies)
        {
            _answers.Enqueue(() =>
            {
                var response = new HttpResponseMessage(status) { Content = new ByteArrayContent(body) };
                response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
                response.Headers.TryAddWithoutValidation("Server", "HTTPD Server");
                response.Headers.TryAddWithoutValidation("X-Powered-By", "MVSLOVERS");
                for (int i = 0; i < setCookies.Length; i++)
                {
                    response.Headers.TryAddWithoutValidation("Set-Cookie", setCookies[i]);
                }

                return response;
            });
            return this;
        }

        /// <summary>
        /// The measured 401: empty body and the Basic challenge with the system name as realm.
        /// </summary>
        public FakeZosmfHandler Answer401()
        {
            _answers.Enqueue(() =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new ByteArrayContent(Array.Empty<byte>()) };
                response.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("Basic", "realm=\"TK5R\""));
                return response;
            });
            return this;
        }

        public FakeZosmfHandler Throw(Exception e)
        {
            _answers.Enqueue(() => throw e);
            return this;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (IEnumerator<KeyValuePair<string, IEnumerable<string>>> e = request.Headers.GetEnumerator())
            {
                while (e.MoveNext())
                {
                    headers[e.Current.Key] = string.Join(", ", e.Current.Value);
                }
            }

            byte[] body = request.Content == null ? Array.Empty<byte>() : await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            Seen.Add(new SeenRequest
            {
                Method = request.Method.Method,
                PathAndQuery = request.RequestUri!.PathAndQuery,
                Headers = headers,
                Body = body,
                ContentType = request.Content?.Headers.ContentType?.MediaType,
            });

            if (_answers.Count == 0)
            {
                throw new InvalidOperationException("The fake server has no answer left for " + request.Method + " " + request.RequestUri);
            }

            return _answers.Dequeue()();
        }
    }
}
